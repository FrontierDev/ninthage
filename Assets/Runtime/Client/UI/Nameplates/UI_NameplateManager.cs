using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Client.Performance;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Performance;
using Game.Shared.Runtime.Actors;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Game.Client.UI
{
    /// <summary>
    /// Defines the client-side <c>NameplateHealthBarDisplayMode</c> options.
    /// </summary>
    public enum NameplateHealthBarDisplayMode
    {
        Always,
        InCombat,
        OnHover,
        Never
    }

    /// <summary>
    /// Defines the client-side <c>NameplateNameDisplayMode</c> options.
    /// </summary>
    public enum NameplateNameDisplayMode
    {
        Always,
        OnHover,
        Never
    }

    /// <summary>
    /// Defines the client-side <c>NameplateCastBarDisplayMode</c> options.
    /// </summary>
    public enum NameplateCastBarDisplayMode
    {
        Always,
        OnHover,
        Never
    }

    /// <summary>
    /// Defines the client-side <c>NameplateOverlapMode</c> options.
    /// </summary>
    public enum NameplateOverlapMode
    {
        Overlap,
        Stack
    }

    /// <summary>
    /// Provides the client-side <c>UI_NameplateManager</c> implementation.
    /// </summary>
    public class UI_NameplateManager : UI_WorldSpaceUIManager
    {
        private static readonly PerformanceMarker LATE_UPDATE_MARKER = new(
            ClientPerformanceMetrics.NAMEPLATE_UPDATE_DURATION,
            "Client.NameplateManager.LateUpdate");
        private static UI_NameplateManager _instance;
        /// <summary>
        /// Gets the shared client-side instance.
        /// </summary>
        public static UI_NameplateManager Instance => _instance;

        // The prefab for nameplates.
        /// <summary>
        /// Stores the <c>nameplatePrefab</c> value.
        /// </summary>
        public GameObject nameplatePrefab;

        // Visibility settings.
        /// <summary>
        /// Stores the <c>healthBarDisplayMode</c> value.
        /// </summary>
        public NameplateHealthBarDisplayMode healthBarDisplayMode = NameplateHealthBarDisplayMode.Always;
        /// <summary>
        /// Stores the <c>nameDisplayMode</c> value.
        /// </summary>
        public NameplateNameDisplayMode nameDisplayMode = NameplateNameDisplayMode.Always;
        /// <summary>
        /// Stores the <c>castBarDisplayMode</c> value.
        /// </summary>
        public NameplateCastBarDisplayMode castBarDisplayMode = NameplateCastBarDisplayMode.Always;
        /// <summary>
        /// Stores the <c>overlapMode</c> value.
        /// </summary>
        public NameplateOverlapMode overlapMode = NameplateOverlapMode.Overlap;
        /// <summary>
        /// Stores the <c>showOwnNameplate</c> value.
        /// </summary>
        public bool showOwnNameplate = false;

        /// <summary>
        /// Gets the active nameplates keyed by actor.
        /// </summary>
        public Dictionary<Actor, UI_Nameplate> activeNameplates = new();
        /// <summary>
        /// Stores the <c>hoveredActor</c> value.
        /// </summary>
        public Actor hoveredActor;
        private Actor _targetedActor => ClientAccountManager.PlayerActor?.Target;

        private void Awake()
        {
            if (_instance != null) return;
            _instance = this;
        }

        private void Start()
        {
            // Subscribe to actor spawn events
            ActorEndpoint.onActorSpawned += OnActorSpawned;
            ActorEndpoint.onActorDespawned += OnActorDespawned;
            ActorEndpoint.onClientHoveredActorChanged += SetHoveredActor;
            ActorEndpoint.onClientLateTargetedActorChanged += OnLateTargetChanged;
            ActorEndpoint.onSpellCastStarted += OnSpellCastStarted;
            ActorEndpoint.onSpellCastInterrupted += OnSpellCastInterrupted;
            ActorEndpoint.onSpellCastCompleted += OnSpellCastCompleted;
            ResourceEndpoint.onResourcesUpdated += OnResourcesUpdated;
            ClientSettingsManager.onSettingChanged += OnSettingChanged;
            ClientSettingsManager.onSettingsLoaded += OnSettingsLoaded;
        }

        private void OnDestroy()
        {
            ActorEndpoint.onActorSpawned -= OnActorSpawned;
            ActorEndpoint.onActorDespawned -= OnActorDespawned;
            ActorEndpoint.onClientHoveredActorChanged -= SetHoveredActor;
            ActorEndpoint.onClientLateTargetedActorChanged -= OnLateTargetChanged;
            ActorEndpoint.onSpellCastStarted -= OnSpellCastStarted;
            ActorEndpoint.onSpellCastInterrupted -= OnSpellCastInterrupted;
            ActorEndpoint.onSpellCastCompleted -= OnSpellCastCompleted;
            ResourceEndpoint.onResourcesUpdated -= OnResourcesUpdated;
            ClientSettingsManager.onSettingChanged -= OnSettingChanged;
            ClientSettingsManager.onSettingsLoaded -= OnSettingsLoaded;

            foreach (UI_Nameplate nameplate in activeNameplates.Values)
            {
                if (nameplate != null)
                    nameplate.Released -= OnNameplateReleased;
            }
            activeNameplates.Clear();
            _staleNameplateActors.Clear();

            if (_instance == this)
                _instance = null;
        }

        private void LateUpdate()
        {
            RemoveStaleNameplates();

            Camera cam = Camera.main;
            if (cam == null) return;
            using var markerScope = LATE_UPDATE_MARKER.Begin();
            var positionManager = ClientPositionManager.Instance;

            foreach (var kvp in activeNameplates)
            {
                if (kvp.Key == null || kvp.Value == null) continue;

                bool presentationReady = positionManager != null
                    && positionManager.HasPresentationState(kvp.Key);
                kvp.Value.SetPresentationVisible(presentationReady);
                if (!presentationReady) continue;

                kvp.Value.UpdatePresentation(cam);
            }

            Vector3 camPos = cam.transform.position;

            foreach (var kvp in activeNameplates)
            {
                if (kvp.Key == null || kvp.Value == null || !kvp.Value.PresentationVisible) continue;

                float dist = Vector3.SqrMagnitude(kvp.Key.transform.position - camPos);
                kvp.Value.SortingDistance = dist;
            }

            // Sort so further nameplates are drawn first (behind), closer ones drawn last (on top)
            // Targeted actor's nameplate always renders on top.
            var container = UI_WorldSpace.Instance.nameplateContainer;
            int childCount = container.childCount;
            for (int i = 1; i < childCount; i++)
            {
                var child = container.GetChild(i);
                var nameplate = child.GetComponent<UI_Nameplate>();
                if (nameplate == null) continue;

                int j = i;
                while (j > 0)
                {
                    var prev = container.GetChild(j - 1).GetComponent<UI_Nameplate>();
                    if (prev == null || prev.SortingDistance >= nameplate.SortingDistance) break;
                    j--;
                }

                if (j != i) child.SetSiblingIndex(j);
            }

            if (_targetedActor != null && activeNameplates.TryGetValue(_targetedActor, out var targetNameplate))
            {
                targetNameplate.transform.SetAsLastSibling();
            }

            // Own nameplate always renders closest to camera (on top of everything)
            var playerActor = ClientAccountManager.PlayerActor;
            if (playerActor != null && activeNameplates.TryGetValue(playerActor, out var ownNameplate))
            {
                ownNameplate.transform.SetAsLastSibling();
            }

            // Stacking: offset nameplates so they don't overlap on screen
            if (overlapMode == NameplateOverlapMode.Stack)
                ResolveStacking(cam);
            else
            {
                foreach (var kvp in activeNameplates)
                {
                    if (kvp.Value != null)
                        kvp.Value.StackOffset = 0f;
                }
            }

            RecordPresentationCounts();
        }

        private readonly List<UI_Nameplate> _sortedForStacking = new();
        private readonly List<Actor> _staleNameplateActors = new();

        private void ResolveStacking(Camera cam)
        {
            _sortedForStacking.Clear();

            foreach (var kvp in activeNameplates)
            {
                if (kvp.Key == null || kvp.Value == null) continue;
                if (kvp.Key == ClientAccountManager.PlayerActor) continue;
                if (!kvp.Value.PresentationVisible) continue;
                kvp.Value.StackOffset = 0f;
                _sortedForStacking.Add(kvp.Value);
            }

            if (_sortedForStacking.Count < 2) return;

            // Priority: targeted first, then closer actors
            _sortedForStacking.Sort((a, b) =>
            {
                bool aTargeted = a.Actor == _targetedActor;
                bool bTargeted = b.Actor == _targetedActor;
                if (aTargeted != bTargeted) return aTargeted ? -1 : 1;
                return a.SortingDistance.CompareTo(b.SortingDistance);
            });

            // Compute base screen positions (actor pos + heightOffset, no stack offset)
            // and screen heights for each nameplate
            int count = _sortedForStacking.Count;
            var screenYPositions = new float[count];
            var screenHeights = new float[count];
            var screenXPositions = new float[count];
            var behind = new bool[count];

            for (int i = 0; i < count; i++)
            {
                var np = _sortedForStacking[i];
                Vector3 baseWorldPos = np.Actor.transform.position + Vector3.up * np.HeightOffset;
                Vector3 screenPos = cam.WorldToScreenPoint(baseWorldPos);
                behind[i] = screenPos.z <= 0f;
                screenXPositions[i] = screenPos.x;
                screenYPositions[i] = screenPos.y;
                screenHeights[i] = GetScreenHeight(np, cam);
            }

            // Walk through sorted list; for each nameplate, push it above any higher-priority one it overlaps
            for (int i = 1; i < count; i++)
            {
                if (behind[i]) continue;

                float currentHeight = screenHeights[i];
                float currentWidth = currentHeight * 3f; // approximate width as 3x height

                for (int j = 0; j < i; j++)
                {
                    if (behind[j]) continue;

                    float otherHeight = screenHeights[j];
                    float otherWidth = otherHeight * 3f;

                    float minSepX = (currentWidth + otherWidth) * 0.5f;
                    float minSepY = (currentHeight + otherHeight) * 0.5f;

                    float dx = Mathf.Abs(screenXPositions[i] - screenXPositions[j]);
                    if (dx >= minSepX) continue;

                    float dy = screenYPositions[i] - screenYPositions[j];
                    if (dy >= minSepY) continue; // already above and clear

                    // Push current nameplate above the other
                    screenYPositions[i] = screenYPositions[j] + minSepY;
                }
            }

            // Convert screen Y offsets back to world-space StackOffset
            for (int i = 0; i < count; i++)
            {
                if (behind[i]) continue;

                var np = _sortedForStacking[i];
                Vector3 baseWorldPos = np.Actor.transform.position + Vector3.up * np.HeightOffset;
                Vector3 baseScreenPos = cam.WorldToScreenPoint(baseWorldPos);
                float screenDelta = screenYPositions[i] - baseScreenPos.y;

                if (Mathf.Abs(screenDelta) < 0.5f) continue;

                float dist = Vector3.Distance(cam.transform.position, baseWorldPos);
                float frustumHeight = 2f * dist * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                np.StackOffset = (screenDelta / Screen.height) * frustumHeight;
            }
        }

        private void OnSettingsLoaded()
        {
            // Apply settings on load
            OnSettingChanged("nameplate_health_bar_display_mode", ClientSettingsManager.GetSetting("nameplate_health_bar_display_mode", healthBarDisplayMode));
            OnSettingChanged("nameplate_name_display_mode", ClientSettingsManager.GetSetting("nameplate_name_display_mode", nameDisplayMode));
            OnSettingChanged("nameplate_cast_bar_display_mode", ClientSettingsManager.GetSetting("nameplate_cast_bar_display_mode", castBarDisplayMode));
            OnSettingChanged("nameplate_show_own", ClientSettingsManager.GetSetting("nameplate_show_own", showOwnNameplate));
            OnSettingChanged("nameplate_overlap_mode", ClientSettingsManager.GetSetting("nameplate_overlap_mode", overlapMode));
        }

        private void OnActorSpawned(Actor actor)
        {
            if (actor == null) return;

            if (actor == ClientAccountManager.PlayerActor && !showOwnNameplate)
                return;

            // Instantiate nameplate from prefab as child of world canvas
            GameObject nameplate = Instantiate(nameplatePrefab, UI_WorldSpace.Instance.nameplateContainer);

            // Initialize the nameplate
            var nameplateView = nameplate.GetComponent<UI_Nameplate>();
            if (nameplateView != null)
            {
                nameplateView.Initialize(actor, UI_WorldSpace.Instance.root);
                nameplateView.Released += OnNameplateReleased;
                activeNameplates[actor] = nameplateView;
                if (PerformanceTelemetry.IsEnabled)
                    PerformanceTelemetry.TryRecord(ClientPerformanceMetrics.NAMEPLATE_SPAWN_COUNT, 1);
                RecordPresentationCounts();
            }
        }

        private void OnResourcesUpdated(Actor actor, ActorResourceContainer resources)
        {
            if (activeNameplates.TryGetValue(actor, out var nameplate))
            {
                nameplate.OnResourcesUpdated(actor, resources);
            }
        }

        private void OnSettingChanged(string settingKey, object newValue)
        {
            if (settingKey == "nameplate_health_bar_display_mode" && newValue is NameplateHealthBarDisplayMode mode)
            {
                healthBarDisplayMode = mode;
                foreach (var nameplate in activeNameplates.Values)
                {
                    nameplate.EvaluateHealthBarVisibility();
                }
            }
            else if (settingKey == "nameplate_name_display_mode" && newValue is NameplateNameDisplayMode nameMode)
            {
                nameDisplayMode = nameMode;
                foreach (var nameplate in activeNameplates.Values)
                {
                    nameplate.EvaluateNameVisibility();
                }
            }
            else if (settingKey == "nameplate_cast_bar_display_mode" && newValue is NameplateCastBarDisplayMode castMode)
            {
                castBarDisplayMode = castMode;
                foreach (var nameplate in activeNameplates.Values)
                {
                    nameplate.EvaluateCastBarVisibility();
                }
            }
            else if (settingKey == "nameplate_show_own" && newValue is bool showOwn)
            {
                showOwnNameplate = showOwn;

                if (ClientAccountManager.PlayerActor != null)
                {
                    if (showOwn)
                    {
                        // If enabling own nameplate, spawn it immediately
                        if (!activeNameplates.ContainsKey(ClientAccountManager.PlayerActor))
                        {
                            OnActorSpawned(ClientAccountManager.PlayerActor);
                        }
                    }
                    else
                    {
                        // If disabling own nameplate, remove it if it exists
                        RemoveNameplateForActor(ClientAccountManager.PlayerActor);
                    }
                }

                foreach (var nameplate in activeNameplates.Values)
                {
                    nameplate.EvaluateNameVisibility();
                }
            }
            else if (settingKey == "nameplate_overlap_mode" && newValue is NameplateOverlapMode overlap)
            {
                overlapMode = overlap;
                // Overlap mode changes are handled in LateUpdate by sorting nameplates based on distance.
            }
        }

        /// <summary>
        /// Sets the value managed by <c>SetHoveredActor</c>.
        /// </summary>
        public void SetHoveredActor(Actor actor)
        {
            RemoveStaleNameplates();
            if (ReferenceEquals(hoveredActor, actor)) return;

            hoveredActor = actor;

            foreach (var kvp in activeNameplates)
            {
                kvp.Value.EvaluateHealthBarVisibility();
                kvp.Value.EvaluateNameVisibility();
                kvp.Value.EvaluateCastBarVisibility();
            }
        }

        private void RemoveStaleNameplates()
        {
            _staleNameplateActors.Clear();
            foreach (var pair in activeNameplates)
            {
                if (pair.Key == null || pair.Value == null)
                    _staleNameplateActors.Add(pair.Key);
            }

            foreach (Actor actor in _staleNameplateActors)
                RemoveNameplateForActor(actor);
            _staleNameplateActors.Clear();
        }

        private void OnActorDespawned(Actor actor)
        {
            RemoveNameplateForActor(actor);
        }

        private void RemoveNameplateForActor(Actor actor)
        {
            if (ReferenceEquals(actor, null))
                return;

            if (ReferenceEquals(hoveredActor, actor))
                hoveredActor = null;

            if (!activeNameplates.TryGetValue(actor, out var nameplate))
                return;

            activeNameplates.Remove(actor);
            if (nameplate != null)
            {
                nameplate.Released -= OnNameplateReleased;
                Destroy(nameplate.gameObject);
            }

            RecordPresentationCounts();
        }

        /// <summary>
        /// Handles the <c>OnLateTargetChanged</c> callback.
        /// </summary>
        public void OnLateTargetChanged(Actor previousActor, Actor actor)
        {
            var prevNameplate = previousActor != null && activeNameplates.TryGetValue(previousActor, out var prev) ? prev : null;

            // Untarget previous actor if it exists
            if (prevNameplate != null)
            {
                prevNameplate.EvaluateHealthBarVisibility();
                prevNameplate.EvaluateNameVisibility();
                prevNameplate.EvaluateCastBarVisibility();
                prevNameplate.SetTargetedIndicatorVisibility(false);
            }

            // Target new actor
            if (actor != null && activeNameplates.TryGetValue(actor, out var newNameplate))
            {
                newNameplate.EvaluateHealthBarVisibility();
                newNameplate.EvaluateNameVisibility();
                newNameplate.EvaluateCastBarVisibility();
                newNameplate.SetTargetedIndicatorVisibility(true);
            }
        }

        private void OnSpellCastStarted(Actor actor, string spellID, float duration)
        {
            if (!activeNameplates.TryGetValue(actor, out var nameplate)) return;

            var spellDef = SpellDefinitionLibrary.Instance.GetDefinition(spellID);
            bool reverse = spellDef != null && spellDef.IsChanneled;
            nameplate.StartCast(duration, reverse);
        }

        private void OnSpellCastInterrupted(Actor actor)
        {
            if (!activeNameplates.TryGetValue(actor, out var nameplate)) return;
            nameplate.InterruptCast();
        }

        private void OnSpellCastCompleted(Actor actor)
        {
            if (!activeNameplates.TryGetValue(actor, out var nameplate)) return;
            nameplate.FinishCast();
        }

        private void RecordPresentationCounts()
        {
            if (!PerformanceTelemetry.IsEnabled)
                return;

            int nameplateCount = activeNameplates.Count;
            PerformanceTelemetry.TryRecord(ClientPerformanceMetrics.NAMEPLATE_COUNT, nameplateCount);
        }

        private void OnNameplateReleased(UI_Nameplate nameplate)
        {
            if (ReferenceEquals(nameplate, null))
                return;

            Actor releasedActor = null;
            bool foundActor = false;
            foreach (var pair in activeNameplates)
            {
                if (ReferenceEquals(pair.Value, nameplate))
                {
                    releasedActor = pair.Key;
                    foundActor = true;
                    break;
                }
            }

            if (foundActor)
            {
                activeNameplates.Remove(releasedActor);
                if (ReferenceEquals(hoveredActor, releasedActor))
                    hoveredActor = null;
            }

            if (PerformanceTelemetry.IsEnabled)
                PerformanceTelemetry.TryRecord(ClientPerformanceMetrics.NAMEPLATE_RELEASE_COUNT, 1);
            RecordPresentationCounts();
        }
    }
}
