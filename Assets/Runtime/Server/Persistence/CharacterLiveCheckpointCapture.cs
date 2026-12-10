using Game.Server.Core;
using Game.Server.Networking;
using Game.Server.Networking.Master;
using Game.Server.Systems;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Runtime.Actors;
using Game.Shared.Runtime.Items;
using Game.Shared.Utility;
using System;
using System.Collections.Generic;
using Unity.Entities;
using UnityEngine;

namespace Game.Server.Persistence
{
    /// <summary>Captures a checkpoint from a live authoritative player actor.</summary>
    internal static class CharacterLiveCheckpointCapture
    {
        private const string RESOURCE_HEALTH = "health";

        /// <summary>
        /// Captures the current authoritative actor state for persistence.
        /// The caller must invoke this synchronously on the Unity server main thread.
        /// </summary>
        /// <param name="session">The online character session to capture.</param>
        /// <param name="capturedAtUtc">The single canonical UTC observation for this capture.</param>
        /// <param name="checkpoint">Receives the immutable checkpoint when capture succeeds.</param>
        /// <param name="failureReason">Receives the reason capture failed.</param>
        /// <returns><see langword="true"/> when a complete checkpoint was captured.</returns>
        internal static bool TryCapture(
            PlayerSessionData session,
            DateTimeOffset capturedAtUtc,
            out WorldPersistenceCheckpoint checkpoint,
            out string failureReason)
        {
            checkpoint = null;
            failureReason = null;

            if (session.PlayerActor is not PlayerActor actor || actor == null)
                return Fail("the session has no live PlayerActor", out failureReason);
            if (ServerECSManager.IsMutationBoundaryActive)
                return Fail("checkpoint capture cannot run during an active ECS mutation boundary", out failureReason);

            ActorSpatialContext context = actor.SpatialContext;
            if (!ServerActorManager.Instance.TryGetAcceptedWorldPosition(
                actor.ID, out WorldPosition position, out Entity actorEntity))
            {
                return Fail("the player actor has no live accepted ECS world position", out failureReason);
            }

            if (!TryNormalizeFacing(actor.transform.rotation, out Quaternion facing))
                return Fail("the player actor facing is not a finite quaternion with positive norm", out failureReason);

            ActorResourceContainer resourceContainer = actor.GetComponent<ActorResourceContainer>();
            if (!resourceContainer.TryGetResource(RESOURCE_HEALTH, out _))
                return Fail("the player actor has no health resource", out failureReason);

            WorldPersistenceCheckpoint.Resource[] resources =
                CaptureResources(resourceContainer, capturedAtUtc);

            if (!TryCaptureCooldowns(
                actorEntity, capturedAtUtc,
                out WorldPersistenceCheckpoint.Cooldown[] cooldowns,
                out failureReason))
                return false;

            if (!ServerAuraManager.Instance.TryCapturePersistentAuras(
                actor.ID, capturedAtUtc,
                out WorldPersistenceCheckpoint.PersistentAura[] persistentAuras,
                out failureReason))
                return false;

            if (!TryCaptureItems(actor, out WorldPersistenceCheckpoint.Item[] items, out failureReason))
                return false;

            Guid? instanceID = context.InstanceID == Guid.Empty ? null : context.InstanceID;
            WorldPersistenceCheckpoint.WorldStateSnapshot worldState =
                new(context.MapID, instanceID,
                    position.x, position.y, position.z,
                    facing.x, facing.y, facing.z, facing.w,
                    session.CurrentSafeReturnLocationID, capturedAtUtc);

            checkpoint = new WorldPersistenceCheckpoint(
                worldState, resources, actor.isDead, cooldowns, persistentAuras, items);
            return true;
        }

        private static bool TryCaptureItems(
            PlayerActor actor,
            out WorldPersistenceCheckpoint.Item[] items,
            out string failureReason)
        {
            items = null;
            failureReason = null;

            PlayerInventory inventory = actor.GetComponent<PlayerInventory>();
            PlayerEquipment equipment = actor.GetComponent<PlayerEquipment>();
            List<WorldPersistenceCheckpoint.Item> capturedItems = new();

            void AddItem(
                ItemInstance item,
                MasterPersistenceProtocol.CharacterItemLocationKind locationKind,
                int slotIndex)
            {
                capturedItems.Add(new WorldPersistenceCheckpoint.Item(
                    Guid.Parse(item.GUID),
                    item.BaseItem.DefinitionID,
                    item.CurrentStackSize,
                    item.Durability,
                    item.Modifications.ToArray(),
                    locationKind,
                    slotIndex));
            }

            foreach (KeyValuePair<int, ItemInstance> entry in inventory.Inventory)
            {
                if (entry.Key >= inventory.MaxSlots)
                    return Fail($"the player actor has an inventory slot outside its capacity: {entry.Key}", out failureReason);

                AddItem(entry.Value,
                    MasterPersistenceProtocol.CharacterItemLocationKind.Inventory,
                    entry.Key);
            }

            foreach (KeyValuePair<ItemSlot, ItemInstance> entry in equipment.Equipment)
            {
                if (entry.Value == null)
                    continue;

                AddItem(entry.Value,
                    MasterPersistenceProtocol.CharacterItemLocationKind.Equipment,
                    (int)entry.Key);
            }

            capturedItems.Sort((first, second) =>
            {
                int locationComparison = first.LocationKind.CompareTo(second.LocationKind);
                if (locationComparison != 0)
                    return locationComparison;

                int slotComparison = first.SlotIndex.CompareTo(second.SlotIndex);
                return slotComparison != 0
                    ? slotComparison
                    : first.ItemInstanceID.CompareTo(second.ItemInstanceID);
            });
            items = capturedItems.Count == 0
                ? Array.Empty<WorldPersistenceCheckpoint.Item>()
                : capturedItems.ToArray();
            return true;
        }

        private static WorldPersistenceCheckpoint.Resource[] CaptureResources(
            ActorResourceContainer resourceContainer,
            DateTimeOffset capturedAtUtc)
        {
            List<WorldPersistenceCheckpoint.Resource> resources = new();
            foreach (var entry in resourceContainer.All)
            {
                resources.Add(new WorldPersistenceCheckpoint.Resource(
                    entry.Key, entry.Value.CurrentValue, capturedAtUtc));
            }

            resources.Sort((first, second) => StringComparer.Ordinal.Compare(
                first.ResourceDefinitionID, second.ResourceDefinitionID));
            return resources.ToArray();
        }

        private static bool TryCaptureCooldowns(
            Entity actorEntity,
            DateTimeOffset capturedAtUtc,
            out WorldPersistenceCheckpoint.Cooldown[] cooldowns,
            out string failureReason)
        {
            cooldowns = null;
            failureReason = null;

            EntityManager entityManager = ServerECSManager.DefaultWorld.EntityManager;
            if (!entityManager.IsComponentEnabled<CooldownElement>(actorEntity))
            {
                cooldowns = Array.Empty<WorldPersistenceCheckpoint.Cooldown>();
                return true;
            }

            DynamicBuffer<CooldownElement> cooldownBuffer =
                entityManager.GetBuffer<CooldownElement>(actorEntity, true);
            SpellDefinitionLibrary spellLibrary = SpellDefinitionLibrary.Instance;
            float fixedTickDuration = GameConfigurationManager.Config.ServerSimulationTickDuration;
            long currentTickID = ServerSimulationClock.CurrentTickID;
            List<WorldPersistenceCheckpoint.Cooldown> capturedCooldowns = new();

            for (int index = 0; index < cooldownBuffer.Length; index++)
            {
                CooldownElement entry = cooldownBuffer[index];
                if (entry.ExpiryTickID <= currentTickID)
                    continue;

                string definitionID = entry.SpellID.ToString();
                if (StringComparer.Ordinal.Equals(definitionID, ServerCooldownManager.GCD_ID))
                    continue;

                SpellDefinition definition = spellLibrary.GetDefinition(definitionID);
                if (definition == null)
                    continue;
                if (!Enum.IsDefined(
                        typeof(SpellCooldownPersistencePolicy),
                        definition.CooldownPersistencePolicy))
                {
                    return Fail(
                        $"spell '{definitionID}' has an unrecognized cooldown persistence policy",
                        out failureReason);
                }
                if (definition.CooldownPersistencePolicy != SpellCooldownPersistencePolicy.PersistAcrossActorLifetime)
                    continue;
                if (definition.UseCooldownCharges)
                {
                    return Fail(
                        $"spell '{definitionID}' opts into persistent cooldowns but uses unsupported cooldown charges",
                        out failureReason);
                }

                long remainingTicks = checked(entry.ExpiryTickID - currentTickID);
                double remainingSeconds = remainingTicks * (double)fixedTickDuration;
                DateTimeOffset expiresAtUtc = capturedAtUtc.AddSeconds(remainingSeconds);

                capturedCooldowns.Add(new WorldPersistenceCheckpoint.Cooldown(
                    definitionID, 0, expiresAtUtc));
            }

            capturedCooldowns.Sort(
                (first, second) =>
                {
                    int definitionComparison = StringComparer.Ordinal.Compare(
                        first.CooldownDefinitionID,
                        second.CooldownDefinitionID);
                    return definitionComparison != 0
                        ? definitionComparison
                        : first.ChargeIndex.CompareTo(second.ChargeIndex);
                });
            cooldowns = capturedCooldowns.ToArray();
            return true;
        }

        private static bool TryNormalizeFacing(
            Quaternion rawFacing,
            out Quaternion normalizedFacing)
        {
            normalizedFacing = default;
            double x = rawFacing.x;
            double y = rawFacing.y;
            double z = rawFacing.z;
            double w = rawFacing.w;
            double squaredNorm = x * x + y * y + z * z + w * w;
            if (!(squaredNorm > 1e-8d) || double.IsInfinity(squaredNorm))
                return false;

            double norm = Math.Sqrt(squaredNorm);
            normalizedFacing = new Quaternion(
                (float)(x / norm), (float)(y / norm),
                (float)(z / norm), (float)(w / norm));
            return true;
        }

        private static bool Fail(string reason, out string failureReason)
        {
            failureReason = reason;
            return false;
        }
    }
}
