# Ninth Age — Phase 2 Implementation Plan

**Phase:** 2 — Core Playable Vertical Slice  
**Branch:** `dev`  
**Status:** Current implementation plan — owner-approved gameplay sequence, implementation ongoing  
**Last updated:** 2026-12-13  
**Parent roadmap:** [Project Roadmap](Project-Roadmap.md)  
**Audit baseline:** dev Git tree `df9a772844b092a2a435a637447e8a4fe9aaf8ec`

## 1. Objective

Complete the fundamental MMORPG gameplay loop in a deliberately small playable content slice. Implement and revise systems in the order in which a new player encounters them: enter the world, obtain a quest, fight enemies, collect loot, complete quests, level up, upgrade equipment, learn spells and repeat. A player must also be able to die, recover and relog without losing meaningful progression.

This is the current gameplay implementation sequence within Phase 2, not a replacement for the broader roadmap scope or the approved subsystem PDDs. Existing Phase 1 foundations must be consumed and extended rather than duplicated. The deferred Phase 1.10 and 1.11 qualification obligations remain outstanding, not passed.

## 2. Authority and implementation rules

- Follow [AGENTS.md](../../AGENTS.md), [C# Architecture](../CSharp-Architecture.md), [C# Style Conventions](../CSharp-Style-Conventions.md), [GitHub Issue and Workflow Guide](../GitHub-Issue-and-Workflow-Guide.md), and the applicable [subsystem PDDs](../pdd/).
- Retain working architecture unless a specific defect or approved design change requires revision.
- Maintain server authority over gameplay-changing interactions and the Master Server persistence boundary.
- Use focused, dependency-ordered issues; separate C# implementation from Unity asset authoring and obtain separate owner validation as required. Third-party source and assets are read-only.
- Include durable progression updates in each relevant feature; do not defer them to a final persistence stage.
- Status below describes source-code maturity, not owner acceptance or runtime test results. Implemented means substantial functionality exists; partial means foundations exist but additional work is needed; missing means no substantive end-to-end gameplay implementation was identified.

## 3. Current codebase assessment

| # | Objective | Audit status | Existing implementation / remaining work |
|---|---|---|---|
| 1 | Starting spells and items | Partial | CharacterCreationService grants all ClassSpellList entries at rank 1; initial items are empty despite persistence command support. Replace the all-class-spell grant with one universal starting spell set shared across every class, race and heritage. Resolve race/class starter items from RaceDefinition, equip equippable items, place other items in inventory, and persist at character creation. |
| 2 | Initial player spawning | Implemented | Race starting locations, authoritative world admission and saved-position restoration exist. Validate authored locations for all playable races. |
| 3 | Spellbook and action bar | Partial | Known spells, context-menu assignment, casting hotkeys and cooldown presentation exist. Add spellbook, initial assignments, drag/drop, persistence and consumable support. |
| 4 | Tooltips | Implemented | Central manager, simple/complex, weapon, armour, spell and target tooltips exist, including attack/power/resistances. Validate visual consistency, integrations and comparison needs. |
| 5 | NPC interaction | Partial | Client pointer targeting and faction-based interaction exist. Add authoritative range/context/eligibility validation and extensible NPC services and quest indicators. |
| 6 | Dialogue window revision | Partial | Dialogue graph, choices, conditions and UI exist. Revise presentation and integrate quest/service actions, authoritative gameplay-changing choices and interaction termination. |
| 7 | Quest pickup, tracking and persistence | Partial | Definitions, PlayerQuests, quest log, state loading and replication exist. Implement acceptance, eligibility, tracker, abandonment, lifecycle states and durable mutations. |
| 8 | Nameplates revision | Implemented | Nameplates, health/cast bars, targeting, hovering, stacking and settings exist. Revise presentation and quest/faction indicators. |
| 9 | NPC combat behaviour | Implemented | Aggro, threat, targeting, pursuit, navigation and resets exist. Validate and tune encounters, disengagement and reset. |
| 10 | Player resource regeneration | Implemented | ServerResourceManager implements periodic regeneration, combat-dependent health/mana recovery, stat bonuses, injury recovery and offline policies. ResourceRegenSystem is an empty scaffold, not evidence that regeneration is absent. Balance and validate. |
| 11 | Consumables | Missing | ItemType.Consumable and inventory/spell/aura foundations exist. Non-equipment right-click is TODO. Add authored effects, server use, cooldowns, stack consumption and action-bar support. |
| 12 | Quest objective progression | Partial | Kill/item definitions and progress arrays exist; NPC death directly increments matching kill counters. Add threshold/completion logic, item objectives, appropriate attribution and prevent progress after completion. |
| 13 | Experience gains from NPCs | Partial | NPC death grants full base XP to every player in threat table. Add scaling, eligibility, contribution/proximity rules and durable XP. Party distribution follows approved scope. |
| 14 | NPC drops and looting | Partial | Loot tables, rolling and direct inventory distribution exist. Implement corpse loot contents, ownership, interaction, loot UI, loot-all, full-inventory behaviour and corpse expiration. |
| 15 | Inventory and equipment interactions | Implemented | Stack, split, merge, move, equip/unequip, automatic slot selection, stat changes, replication and item checkpoints exist. Validate restrictions and edge cases; refine UI. |
| 16 | NPC respawning | Missing | Spawn points and commands exist. OnServerActorDespawned removes the reservation but does not requeue it. Add scheduled respawn, corpse lifecycle and chunk/instance-safe handling. |
| 17 | Player death and resurrection | Partial | Health depletion, dead state, regeneration gating and persistence exist. Add death UI, recovery options, resurrection validation, resource restoration and approved penalties. |
| 18 | Quest turn-in | Missing | CompleteQuest sets a flag only. Implement validated turn-in, objective/item requirements, completion history and follow-on eligibility. |
| 19 | Quest rewards | Partial | Gold, XP, reputation and item reward definitions and UI panels exist. Grant rewards atomically with turn-in, including selection, inventory capacity and duplicate prevention. |
| 20 | Level-up revisions | Partial | Thresholds, level increments, stat recalculation and XP UI exist. Add level-up event/presentation, resource/progression unlocks, talent points where approved, durable updates and max-level handling. |
| 21 | NPC vendors | Missing | Sellability and sell-price data exist. Add vendor stock, currency transactions, UI, purchase/sale, buyback and repair where required by the slice. |
| 22 | Spell training systems | Partial | LearnSpell, known spells, RPC surfaces and restoration exist. Add trainer definitions/UI, eligibility, prerequisites, cost and durable learning; revise initial spell grants first. |
| 23 | Progression persistence | Partial | Master state loading and reconnect bootstrap exist. Current live checkpoint captures position, resources, death, cooldowns, persistent auras and items; it does not capture live XP, levels, quests, spells, weapon skills, talents or reputation. Integrate durable writes with each progression feature. |

Audit totals: 6 implemented, 13 partial, 4 missing. These are not estimates of development effort.

## 4. Current implementation sequence

The following 18 numbered implementation packages consolidate the audited objectives. Package 2.1 is divided into three sequential subpackages. They are ordered by first player encounter, subject to the stated dependencies. They are not individual GitHub issues; each package may require multiple focused C# and asset issues.

### Stage A — Entering the world

#### 2.1 — Initial character state and world-location authoring

Complete 2.1a, then 2.1b, then 2.1c before proceeding to 2.2. The existing test starting location remains usable during 2.1a.

- [ ] **2.1a Starting spells and items.** Grant the same universal starting spell set to every new character, independently of class, race or heritage. Resolve starting items from the selected race definition's class-specific loadout; equip all equippable starter items and place non-equippable starter items in inventory. Resolve and commit spells and item instances, including their equipment/inventory locations, in the existing authoritative character-creation transaction, never on first world entry.

  **Design decision (13 December 2026):**
  - Starting spells are universal, not derived from ClassSpellList or race/heritage. Ordinary class abilities remain trainer-learned.
  - RaceDefinition owns the per-class starter-item configuration using an authored class-to-item-tag mapping (e.g. `starter_arhin_sorcerer`). Extend the existing SpellDefinition/AuraDefinition authored string-tag pattern to ItemDefinition; enable ItemEditorWindow's existing generic editor tag filtering and sorting hooks (SupportsTags/GetTags); provide exact tag matching through ItemDefinitionLibrary. Resolve the matching definitions on the authoritative server. Item tags and their editor integration are required deliverables of 2.1a; reuse existing conventions rather than building a separate tagging architecture.
  - Validate that each authored race/class kit has compatible equipment slots and no unresolved conflicts. Do not silently leave equippable starter items in the bag.
  - Create and persist starter items and spells exactly once when creating the character; world entry only restores the committed state. Relogging or changing authored loadouts must not regrant items or spells.
  - Preserve the existing starter-quality, economic-value and starting-money rules in the Character Creation and Identity PDD.
- [ ] **2.1b World location authoring system.** Retain WorldLocationDefinition and WorldLocationDefinitionLibrary as the canonical, globally resolvable named-location data source. Implement a dedicated World Location Editor and scene-based WorldLocationMarker authoring workflow with explicit marker-to-definition synchronisation, consistency validation and a Race Editor selector restricted to locations with the Starting purpose. Resolve scene/tile-local position and facing into absolute double-precision WorldPosition using the existing centre-anchored grid and coordinate conventions; derive tile coordinates from absolute position using GameConfiguration.ChunkSize. Do not depend on a loaded scene or a floating-origin-adjusted Transform for runtime location resolution. Preserve map identity, existing purpose flags and the current public-map resolver/persistence contracts. Keep ordinary NPC spawn points separate. Generalised cross-map travel and new gameplay-specific destination purposes are outside this subpackage.

- [ ] **2.1c Racial starting location authoring and validation.** After 2.1b is implemented and owner-validated, use the authoring workflow to define the actual starting locations for the playable races and assign their RaceDefinition.StartingLocationID references. Both Arhin and Eldani currently reference wloc_test; retain that test configuration until approved replacement locations are authored. Validate scene/map identity, tile conversion, facing, destination terrain readiness and correct spawning in the streamed world. Resolve and persist initial position at character creation through the existing Master-backed transaction; first world entry restores it and must not overwrite existing character positions. No replacement starting-location runtime or persistence schema is required. Exact destination coordinates and content are owner-authored/approved, not invented by this plan.

- [ ] **2.2 Spellbook and action bar revisions.** Expose learned spells, initialise starting assignments, support assignment and persistence, and extend to consumables in 2.8.

### Stage B — Receiving the first quest

- [ ] **2.3 NPC interaction architecture.** Establish reusable authoritative interaction validation and service entry points before dialogue, quests, loot, vendors and training depend on them.
- [ ] **2.4 Dialogue window revision.** Retain the existing graph and revise the player-facing layout and service/quest integration.
- [ ] **2.5 Quest acceptance, tracking and persistence.** Implement authoritative acceptance, eligibility, journal/tracker state, abandonment and durable lifecycle state. Provide extension points for objectives and turn-in.
- [ ] **2.6 Nameplates revision.** Refine existing faction, target, health/cast and quest indicator presentation.

### Stage C — Combat

- [ ] **2.7 Resource regeneration balancing and validation.** Retain ServerResourceManager; validate class/resource rates, combat state, injury and offline behaviour.
- [ ] **2.8 Consumable system.** Author effects; validate and consume inventory items server-side; integrate cooldowns, replication and action bars.
- [ ] **2.9 Quest objective progression.** Track eligible kills and collected items; evaluate thresholds, completion eligibility and persistence. Integrate final item progress with loot acquisition in 2.11.
- [ ] **2.10 NPC experience rewards.** Replace provisional full-XP-per-threat-entry behaviour with approved kill credit, scaling and durable awards.

### Stage D — After combat

- [ ] **2.11 NPC drops, corpse interaction and looting.** Retain table rolling; associate eligible loot with corpses, provide loot UI and safe inventory transfer, handle capacity and expiration.
- [ ] **2.12 Inventory and equipment refinements.** Validate and refine existing movement, stack, equip, restriction, capacity and comparison behaviour.
- [ ] **2.13 NPC respawning.** Schedule corpse removal and respawn against the correct spawn reservation; respect chunk and instance lifecycle.
- [ ] **2.14 Player death and resurrection.** Complete the recovery lifecycle, UI, approved penalties, authoritative restoration and durable state.

### Stage E — Completing the progression cycle

- [ ] **2.15 Quest turn-in and rewards.** Validate the giver and objectives, consume required items, grant selected rewards and commit completion together without duplicate claims.
- [ ] **2.16 Level-up revisions.** Complete progression notifications, stat/resource changes, approved talent/ability unlocks and durable level state.
- [ ] **2.17 NPC vendors and currency transactions.** Implement stock, prices, purchases, sales, buyback and repair where required; validate funds and inventory atomically.
- [ ] **2.18 Spell training system.** Build trainer services and UI with approved eligibility, costs, rank/prerequisite rules and durable spell learning.

Initial player spawning, tooltips and NPC combat behaviour are existing-system validation targets rather than standalone redevelopment packages. Initial spawn validation is included in 2.1c. Progression persistence is a requirement within the relevant packages, not a nineteenth package.

## 5. Cross-cutting acceptance requirements

| Requirement | Application |
|---|---|
| Authoritative interactions | Dialogue, quest acceptance/turn-in, looting, vendors and trainers validate current actor, context, range, availability and eligibility at the appropriate owner. |
| Durable character mutations | XP, level, quests, currency, known spells and other progression use the existing Master authority and authorised persistence boundary. Reconnect bootstrap is not a substitute for durable write-back. |
| Atomic gameplay transactions | Quest rewards, purchases, consumable usage and spell training must not produce partial grants, lost costs or duplicate rewards on retries or failure. |
| Existing runtime foundations | Retain spatial indexing, simulation scheduling, replication, actor lifetime and instance identity. Do not introduce competing owners. |

### Persistence audit baseline

| State | Loading/restoration | Live checkpoint capture |
|---|---|---|
| World position, resources, death state | Yes | Yes |
| Cooldowns and persistent auras | Yes | Yes |
| Inventory and equipment | Yes | Yes |
| Known spells, level and XP | Yes | Not included |
| Weapon skills, reputation, talents, quests | Yes | Not included |
| Action bar | Not identified | Not included |

The inspected gameplay mutation paths do not demonstrate durable write-back for XP, newly learned spells or quest progress. This finding concerns the Unity-side integration; verify the Master backend contracts before specifying persistence changes.

## 6. Vertical-slice exit milestone

A new player can create a character, enter a streamed multiplayer world at the correct starting location, use starting equipment and spells, accept and track quests, defeat server-authoritative NPCs, earn XP, loot and equip items, use consumables, observe NPC respawns, die and recover, turn in quests, receive rewards, level up, use vendors and train spells. Logging out and back in retains all meaningful progression.

Use a deliberately small region, settlement/service area, several creature archetypes, at least one elite encounter and sufficient authored items, spells and quests to exercise the loop. Preserve the broader Phase 2 movement, combat, NPC, UI and content requirements in the parent roadmap; validate these existing or adjacent foundations as part of the slice. Crafting, professions, player trading, auction houses, achievements, mounts, group quests, dungeons and PvP are deferred from this initial gameplay sequence, not removed from the product.

## 7. Evidence and limitations

Static audit of the dev source tree on 13 December 2026; Unity was not run, the project was not compiled and tests were not executed. Authored assets and runtime behaviour were not exhaustively verified. The separate Master backend was not audited. No implementation completion or owner acceptance is inferred from the audit.

Key source evidence (relative to repository root):

- [CharacterCreationService](../../Assets/Runtime/Server/Services/CharacterCreationService.cs), [CharacterStartingLocationResolver](../../Assets/Runtime/Server/Persistence/CharacterStartingLocationResolver.cs), [EnterWorldService](../../Assets/Runtime/Server/Services/EnterWorldService.cs).
- [Action bars](../../Assets/Runtime/Client/UI/ActionBars), [Tooltips](../../Assets/Runtime/Client/UI/Tooltip), [ClientInputController](../../Assets/Runtime/Client/Core/Controllers/ClientInputController.cs), [Dialogue UI](../../Assets/Runtime/Client/UI/Dialogue), [Nameplates](../../Assets/Runtime/Client/UI/Nameplates).
- [PlayerQuests](../../Assets/Runtime/Shared/Runtime/Actors/PlayerQuests.cs), [QuestDefinition](../../Assets/Runtime/Shared/Data/QuestDefinition.cs), [ActorDeathBindings](../../Assets/Runtime/Server/Networking/ActorDeathBindings.cs).
- [ServerResourceManager](../../Assets/Runtime/Server/Core/ServerResourceManager.cs), [ServerActorManager](../../Assets/Runtime/Server/Core/ServerActorManager.cs), [ServerActorManager_NPCMovement](../../Assets/Runtime/Server/Core/ServerActorManager_NPCMovement.cs), [ServerSpawnManager](../../Assets/Runtime/Server/Core/ServerSpawnManager.cs).
- [CharacterExperienceService](../../Assets/Runtime/Server/Services/CharacterExperienceService.cs), [PartyLootService](../../Assets/Runtime/Server/Services/PartyLootService.cs), [PlayerInventory](../../Assets/Runtime/Shared/Runtime/Actors/PlayerInventory.cs), [PlayerEquipment](../../Assets/Runtime/Shared/Runtime/Actors/PlayerEquipment.cs), [ActorSpellcaster](../../Assets/Runtime/Shared/Runtime/Actors/ActorSpellcaster.cs).
- [CharacterLiveCheckpointCapture](../../Assets/Runtime/Server/Persistence/CharacterLiveCheckpointCapture.cs), [WorldPersistenceCheckpoint](../../Assets/Runtime/Server/Persistence/WorldPersistenceCheckpoint.cs), [CharacterPersistenceProjection](../../Assets/Runtime/Server/Persistence/CharacterPersistenceProjection.cs), [PlayerReconnectStatePublisher](../../Assets/Runtime/Server/Networking/PlayerReconnectStatePublisher.cs).

The immediate implementation priority is 2.1a (starting spells and items), then 2.1b (world location authoring system), then 2.1c (racial starting location authoring and validation), followed by 2.2 and 2.3.
