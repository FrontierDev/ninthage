using Debug = Game.Shared.Utility.FormattedDebug;
using Game.Client.UI;
using Game.Shared;
using Game.Shared.Networking;
using Game.Shared.Runtime;
using Game.Shared.Runtime.Actors;
using PurrNet;
using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace Game.Client
{
    /// <summary>
    /// Defines the client-side <c>InputMode</c> options.
    /// </summary>
    public enum InputMode
    {
        GameplayMovement,
        UINavigation,
        TextInput,
        Disabled
    }

    /// <summary>
    /// Provides the client-side <c>ClientInputController</c> implementation.
    /// </summary>
    public class ClientInputController : MonoBehaviour
    {
        private static ClientInputController _instance;
        /// <summary>
        /// Gets the shared client-side instance.
        /// </summary>
        public static ClientInputController Instance => _instance;

        private InputMode _currentMode = InputMode.Disabled;
        /// <summary>
        /// Gets the <c>CurrentMode</c> value.
        /// </summary>
        public InputMode CurrentMode => _currentMode;

        /// <summary>
        /// Raised by the client-side <c>onInputModeChanged</c> event.
        /// </summary>
        public event System.Action<InputMode> onInputModeChanged;
        /// <summary>
        /// Raised by the client-side <c>onMovementInput</c> event.
        /// </summary>
        public event System.Action<Vector2> onMovementInput;
        /// <summary>
        /// Raised by the client-side <c>onJumpInput</c> event.
        /// </summary>
        public event System.Action onJumpInput;
        /// <summary>
        /// Raised by the client-side <c>onInteractInput</c> event.
        /// </summary>
        public event System.Action onInteractInput;
        /// <summary>Raised when the validation-instance toggle key is pressed.</summary>
        public event Action onInstanceValidationToggleInput;
        /// <summary>
        /// Raised by the client-side <c>onCancelInput</c> event.
        /// </summary>
        public event System.Action onCancelInput;
        /// <summary>
        /// Raised by the client-side <c>onHoverInteractable</c> event.
        /// </summary>
        public event System.Action<Game.Shared.Runtime.IInteractable> onHoverInteractable;
        /// <summary>
        /// Raised by the client-side <c>onActionBarInput</c> event.
        /// </summary>
        public event System.Action<int, int> onActionBarInput;
        /// <summary>
        /// Raised by the client-side <c>onInterfaceHotkeyInput</c> event.
        /// </summary>
        public event System.Action<string> onInterfaceHotkeyInput;

        private InputActionMap _gameplayMap;
        private InputActionMap _uiNavMap;
        private InputActionMap _interfaceMap;
        private InputAction _moveAction;

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(this.gameObject);
                return;
            }
            _instance = this;

            var actions = InputSystem.actions;

            _gameplayMap = actions.FindActionMap("Gameplay");
            _uiNavMap = actions.FindActionMap("UINav");
            _interfaceMap = actions.FindActionMap("Interface");

            _moveAction = _gameplayMap.FindAction("Move");
            _gameplayMap.FindAction("Jump").performed += ctx => onJumpInput?.Invoke();
            _gameplayMap.FindAction("Cancel").performed += ctx => onCancelInput?.Invoke();

            // Bar 0: ActionBar1-ActionBar12 (unmodified keys)
            for (int i = 1; i <= 12; i++)
            {
                int slot = i - 1;
                _gameplayMap.FindAction($"ActionBar1_{i}").performed += ctx => onActionBarInput?.Invoke(0, slot);
            }

            // Interface Hotkeys
            _interfaceMap.FindAction("Inventory").performed += ctx => onInterfaceHotkeyInput?.Invoke("InventoryWindow");
            _interfaceMap.FindAction("Character").performed += ctx => onInterfaceHotkeyInput?.Invoke("CharacterWindow");
            _interfaceMap.FindAction("Talents").performed += ctx => onInterfaceHotkeyInput?.Invoke("TalentWindow");
            _interfaceMap.FindAction("Reputation").performed += ctx => onInterfaceHotkeyInput?.Invoke("ReputationWindow");
            _interfaceMap.FindAction("Quests").performed += ctx => onInterfaceHotkeyInput?.Invoke("QuestLogWindow");

            _gameplayMap.Disable();
            _uiNavMap.Disable();
            _interfaceMap.Disable();

            // Start in disabled mode until the player enters the world.
            AccountEndpoint.onEnteringWorld += OnEnteringWorld;
            AccountEndpoint.onEnteredWorld += OnEnteredWorld;
            ActorEndpoint.onPlayerActorAssigned += OnPlayerActorAssignedForGameplay;
            ActorEndpoint.onPlayerActorAssigned += OnPlayerActorAssignedForUI;
        }

        private void OnDestroy()
        {
            ActorEndpoint.onPlayerActorAssigned -= OnPlayerActorAssignedForGameplay;
            ActorEndpoint.onPlayerActorAssigned -= OnPlayerActorAssignedForUI;
            AccountEndpoint.onEnteringWorld -= OnEnteringWorld;
            AccountEndpoint.onEnteredWorld -= OnEnteredWorld;

            _gameplayMap?.Disable();
            _uiNavMap?.Disable();
        }

        private void OnPlayerActorAssignedForGameplay(Actor playerActor)
        {
            TryEnableGameplayInput();
        }

        private void OnEnteringWorld(Game.Shared.Persistence.CharacterData characterData, string sceneName)
        {
            SetInputMode(InputMode.Disabled);
        }

        private void OnEnteredWorld()
        {
            TryEnableGameplayInput();
        }

        private void TryEnableGameplayInput()
        {
            var playerActor = ClientAccountManager.PlayerActor;
            if (playerActor == null
                || NetworkManager.main == null
                || !playerActor.Owner.HasValue
                || playerActor.Owner.Value != NetworkManager.main.localPlayer
                || !ClientWorldManager.Initialized
                || !ClientWorldManager.Instance.IsWorldReady)
            {
                return;
            }

            SetInputMode(InputMode.GameplayMovement);
        }

        private void OnPlayerActorAssignedForUI(Actor playerActor)
        {
            UI_Manager.Instance.Initialize();
        }

        /// <summary>
        /// Sets the value managed by <c>SetInputMode</c>.
        /// </summary>
        public void SetInputMode(InputMode mode)
        {
            if (_currentMode == mode) return;
            _currentMode = mode;
            if (mode != InputMode.GameplayMovement)
                ActorEndpoint.onClientHoveredActorChanged?.Invoke(null);

            _gameplayMap.Disable();
            _uiNavMap.Disable();

            switch (mode)
            {
                case InputMode.GameplayMovement:
                    _gameplayMap.Enable();
                    _interfaceMap.Enable();
                    break;
                case InputMode.UINavigation:
                    _uiNavMap.Enable();
                    _interfaceMap.Enable();
                    break;
            }

            if (mode != InputMode.GameplayMovement)
                onMovementInput?.Invoke(Vector2.zero);

            onInputModeChanged?.Invoke(mode);
        }

        private void Update()
        {
            if (_currentMode != InputMode.GameplayMovement) return;

            if (Keyboard.current != null && Keyboard.current.yKey.wasPressedThisFrame)
                onInstanceValidationToggleInput?.Invoke();

            onMovementInput?.Invoke(_moveAction.ReadValue<Vector2>());

            bool pointerOverUI = EventSystem.current != null
                && EventSystem.current.IsPointerOverGameObject();

            var camera = Camera.main;
            var mouse = Mouse.current;

            if (pointerOverUI || camera == null || mouse == null)
            {
                ActorEndpoint.onClientHoveredActorChanged?.Invoke(null);
                return;
            }

            var ray = camera.ScreenPointToRay(mouse.position.ReadValue());

            IInteractable interactable = null;
            if (Physics.Raycast(ray, out RaycastHit hit))
                interactable = hit.collider.GetComponent<IInteractable>();

            if (interactable != null)
                interactable.OnPointerEnter(ClientAccountManager.PlayerActor);
            if (!(interactable is Actor))
                ActorEndpoint.onClientHoveredActorChanged?.Invoke(null);

            if (mouse.leftButton.wasPressedThisFrame)
            {
                if (interactable != null)
                    interactable.OnPointerClick(ClientAccountManager.PlayerActor);
                else
                    ActorEndpoint.onClientTargetedActorChanged?.Invoke(null);
            }

            if (mouse.rightButton.wasPressedThisFrame)
            {
                var playerActor = ClientAccountManager.PlayerActor;
                if (interactable != null)
                {
                    interactable.OnPointerClick(playerActor);

                    if (interactable is Actor targetActor)
                    {
                        var relation = targetActor.GetFactionRelation(playerActor.GetComponent<PlayerReputation>());
                        if (relation == FactionRelationState.Hostile || relation == FactionRelationState.Neutral)
                            ClientCombatManager.Instance.StartAutoAttack();
                        else
                            UI_DialogueWindow.Instance.StartDialogue(targetActor);
                    }

                }
                else if (playerActor.Target != null)
                {
                    ClientCombatManager.Instance.StopAutoAttack();
                    UI_DialogueWindow.Instance.Hide();
                }
            }
        }
    }
}
