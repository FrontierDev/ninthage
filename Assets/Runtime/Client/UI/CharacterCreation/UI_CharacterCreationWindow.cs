using Classes = Game.Shared.Data.ClassDefinitionLibrary;
using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Client.UI.CharacterCreation;
using Game.Shared;
using Game.Shared.Data;
using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_CharacterCreationWindow</c> implementation.
    /// </summary>
    public sealed class UI_CharacterCreationWindow : UI_Window
    {
        public enum CreationStage
        {
            Race = 0,
            Class = 1,
            Appearance = 2,
            Finalise = 3
        }

        private static readonly string[] STAGE_PANEL_NAMES =
        {
            "RaceSelection",
            "ClassSelection",
            "AppearanceSelection",
            "FinalizeCharacter"
        };

        private static readonly string[] STAGE_INFO_PANEL_NAMES =
        {
            "RaceInfo",
            "ClassInfo",
            null,
            null
        };

        private static UI_CharacterCreationWindow _instance;
        /// <summary>
        /// Gets the shared client-side instance.
        /// </summary>
        public static UI_CharacterCreationWindow Instance => _instance;
        private static bool _initialized = false;
        /// <summary>
        /// Gets the <c>Initialized</c> value.
        /// </summary>
        public static bool Initialized => _initialized;

        // Actions
        /// <summary>
        /// Stores the <c>onClassSelected</c> value.
        /// </summary>
        public Action<ClassDefinition> onClassSelected;
        /// <summary>
        /// Stores the <c>onRaceSelected</c> value.
        /// </summary>
        public Action<RaceDefinition> onRaceSelected;

        private CreationStage _stage;
        [SerializeField] private GameObject _detailsBackdropGradient;

        /// <summary>
        /// Gets the active character-creation stage.
        /// </summary>
        public CreationStage CurrentStage => _stage;

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(this.gameObject);
                return;
            }
            _instance = this;
            _initialized = true;
        }

        protected override void Start()
        {
            base.Start();
            RefreshStage();
            ResetFinalizePanel();
        }

        /// <summary>
        /// Begins a new character-creation session at the race stage.
        /// </summary>
        public void BeginCreation()
        {
            _stage = CreationStage.Race;
            if (panels != null)
            {
                RefreshStage();
                onRaceSelected?.Invoke(null);
                onClassSelected?.Invoke(null);
                ResetFinalizePanel();
            }
            if (_detailsBackdropGradient != null)
                _detailsBackdropGradient.SetActive(false);
        }

        /// <summary>
        /// Attempts to move to another character-creation stage.
        /// </summary>
        public bool TrySetStage(CreationStage stage)
        {
            if (stage == _stage)
                return CanTransitionTo(stage);

            if (!CanTransitionTo(stage))
                return false;

            _stage = stage;
            RefreshStage();
            return true;
        }

        /// <summary>
        /// Refreshes stage visibility from the current stage and selections.
        /// </summary>
        public void RefreshStage()
        {
            if (!GameContentBootstrap.IsInitialized)
            {
                Debug.Error("Character Creation UI was shown before required content was published; launch through the normal bootstrap flow.");
                return;
            }

            if (!CanShowStage(_stage))
            {
                Debug.Error($"Cannot refresh character-creation stage '{_stage}' because its required panel is unavailable.");
                return;
            }

            HideStagePanels();
            ShowPanel(STAGE_PANEL_NAMES[(int)_stage]);
            ShowSelectedInfoPanel(_stage);
            if (_detailsBackdropGradient != null)
                _detailsBackdropGradient.SetActive(HasSelectionForInfoPanel(_stage));
            UpdateNavigation();
        }

        private bool CanTransitionTo(CreationStage stage)
        {
            if (!Enum.IsDefined(typeof(CreationStage), stage))
                return false;

            if (CharacterCreationManager.Instance != null &&
                CharacterCreationManager.Instance.IsCreationRequestPending)
            {
                return false;
            }

            if (stage == _stage)
                return true;

            if ((int)stage > (int)_stage &&
                ((int)stage != (int)_stage + 1 || !HasRequiredSelections(stage)))
            {
                return false;
            }

            return CanShowStage(stage);
        }

        private bool CanShowStage(CreationStage stage)
        {
            if (!Enum.IsDefined(typeof(CreationStage), stage) || panels == null ||
                !HasPanel(STAGE_PANEL_NAMES[(int)stage]))
                return false;

            string infoPanelName = STAGE_INFO_PANEL_NAMES[(int)stage];
            return !HasSelectionForInfoPanel(stage) || HasPanel(infoPanelName);
        }

        private bool HasPanel(string panelName)
        {
            return Array.Exists(panels, panel => panel != null && panel.PanelName == panelName);
        }

        private static bool HasRequiredSelections(CreationStage stage)
        {
            CharacterCreationManager manager = CharacterCreationManager.Instance;
            if (manager == null || string.IsNullOrEmpty(manager.GetCurrentRaceID()))
                return false;

            return stage == CreationStage.Class || stage == CreationStage.Race ||
                !string.IsNullOrEmpty(manager.GetCurrentClassID());
        }

        private static bool HasSelectionForInfoPanel(CreationStage stage)
        {
            CharacterCreationManager manager = CharacterCreationManager.Instance;
            if (manager == null)
                return false;

            return stage switch
            {
                CreationStage.Race => !string.IsNullOrEmpty(manager.GetCurrentRaceID()),
                CreationStage.Class => !string.IsNullOrEmpty(manager.GetCurrentClassID()),
                _ => false
            };
        }

        private void HideStagePanels()
        {
            foreach (string panelName in STAGE_PANEL_NAMES)
            {
                if (panelName != STAGE_PANEL_NAMES[(int)_stage] && HasPanel(panelName) &&
                    TryGetPanel(panelName, out UI_Panel panel))
                {
                    panel.HideImmediate();
                }
            }

            foreach (string panelName in STAGE_INFO_PANEL_NAMES)
            {
                if (!string.IsNullOrEmpty(panelName) &&
                    (panelName != STAGE_INFO_PANEL_NAMES[(int)_stage] || !HasSelectionForInfoPanel(_stage)) &&
                    HasPanel(panelName) && TryGetPanel(panelName, out UI_Panel panel))
                {
                    panel.HideImmediate();
                }
            }
        }

        private void ShowSelectedInfoPanel(CreationStage stage)
        {
            string panelName = STAGE_INFO_PANEL_NAMES[(int)stage];
            if (HasSelectionForInfoPanel(stage) && !string.IsNullOrEmpty(panelName))
                ShowPanel(panelName);
        }

        private void ResetFinalizePanel()
        {
            if (HasPanel("FinalizeCharacter") && TryGetPanel("FinalizeCharacter", out UI_Panel panel) &&
                panel is UI_CC_FinalizePanel finalizePanel)
            {
                finalizePanel.ResetForNewCreation();
            }
        }

        private void UpdateNavigation()
        {
            foreach (UI_CC_StageButton stageButton in GetComponentsInChildren<UI_CC_StageButton>(true))
                stageButton.UpdateStageState(_stage, CanTransitionTo(stageButton.TargetStage));

            bool canGoBack = _stage != CreationStage.Race &&
                CanTransitionTo((CreationStage)((int)_stage - 1));
            foreach (UI_CC_BackStageButton backButton in GetComponentsInChildren<UI_CC_BackStageButton>(true))
                backButton.SetAvailable(canGoBack);

            if (UI_CC_NextStageButton.Instance == null)
                return;

            bool canAdvance = (int)_stage < STAGE_PANEL_NAMES.Length - 1 &&
                CanTransitionTo((CreationStage)((int)_stage + 1));
            UI_CC_NextStageButton.Instance.SetAvailable(canAdvance);
        }

        /// <inheritdoc/>
        public override void Show()
        {
            base.Show();
            RefreshStage();
        }

        /// <inheritdoc/>
        public override void ShowImmediate()
        {
            base.ShowImmediate();
            if (panels != null)
                RefreshStage();
        }
    }
}
