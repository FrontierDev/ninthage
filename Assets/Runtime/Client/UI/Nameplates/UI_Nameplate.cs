using System;
using Game.Shared;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_Nameplate</c> implementation.
    /// </summary>
    public class UI_Nameplate : MonoBehaviour
    {
        /// <summary>Raised when this nameplate is released by Unity.</summary>
        internal Action<UI_Nameplate> Released;

        private bool _initialized = false;

        [FormerlySerializedAs("heightOffset")]
        [SerializeField] private float _heightOffset = 2f; // Height above actor's head
        [FormerlySerializedAs("screenSize")]
        [SerializeField] private float _screenSize = 0.02f; // Fraction of screen height

        [Header("UI References")]
        [FormerlySerializedAs("nameText")]
        [SerializeField] private TextMeshProUGUI _nameText;
        [FormerlySerializedAs("barsContainer")]
        [SerializeField] private GameObject _barsContainer;
        [FormerlySerializedAs("healthBar")]
        [SerializeField] private UI_NameplateHealthBar _healthBar;
        [FormerlySerializedAs("castBar")]
        [SerializeField] private UI_NameplateCastBar _castBar;

        private Actor _actor;
        private RectTransform _rectTransform;
        private Canvas _canvas;
        private bool _isCasting;
        private bool _presentationVisible;

        /// <summary>
        /// Gets the <c>SortingDistance</c> value.
        /// </summary>
        public float SortingDistance { get; set; }
        /// <summary>
        /// Gets the <c>Actor</c> value.
        /// </summary>
        public Actor Actor => _actor;
        /// <summary>
        /// Gets the <c>RectTransform</c> value.
        /// </summary>
        public RectTransform RectTransform => _rectTransform;
        /// <summary>
        /// Gets the <c>HeightOffset</c> value.
        /// </summary>
        public float HeightOffset => _heightOffset;
        /// <summary>
        /// Gets the <c>StackOffset</c> value.
        /// </summary>
        public float StackOffset { get; set; }
        /// <summary>Gets whether the nameplate has an authoritative presentation position.</summary>
        internal bool PresentationVisible => _presentationVisible;

        private void Awake()
        {
            ActorEndpoint.onPlayerActorAssigned += OnPlayerActorAssigned;
        }

        private void OnDestroy()
        {
            ActorEndpoint.onPlayerActorAssigned -= OnPlayerActorAssigned;
            Action<UI_Nameplate> released = Released;
            Released = null;
            released?.Invoke(this);
        }

        private void OnPlayerActorAssigned(Actor playerActor)
        {
            if (!_initialized)
            {
                var relation = _actor.GetFactionRelation(playerActor.GetComponent<PlayerReputation>());
                _healthBar.SetRelation(relation);
                OnResourcesUpdated(_actor, _actor.GetComponent<ActorResourceContainer>());
                _initialized = true;
            }
        }

        /// <summary>
        /// Executes the client-side <c>Initialize</c> operation.
        /// </summary>
        public void Initialize(Actor target, Canvas worldCanvas)
        {
            _actor = target;
            _canvas = worldCanvas;
            _rectTransform = GetComponent<RectTransform>();
            _presentationVisible = false;
            gameObject.SetActive(false);

            // Display the actor's name
            if (_nameText != null)
                _nameText.text = _actor.GetName();

            _healthBar.SetName(_actor.GetName());
            _healthBar.SetLevel(_actor.GetLevel());

            var playerActor = ClientAccountManager.PlayerActor;
            if (playerActor != null)
            {
                var relation = _actor.GetFactionRelation(playerActor.GetComponent<PlayerReputation>());
                _healthBar.SetRelation(relation);
                OnResourcesUpdated(_actor, _actor.GetComponent<ActorResourceContainer>());
                _initialized = true;
            }

            EvaluateHealthBarVisibility();
            EvaluateNameVisibility();
            EvaluateCastBarVisibility();
        }

        internal void SetPresentationVisible(bool visible)
        {
            _presentationVisible = visible;
            if (gameObject.activeSelf != visible)
                gameObject.SetActive(visible);
        }

        private void Update()
        {
            if (_actor == null)
            {
                Destroy(gameObject);
                return;
            }
        }

        internal void UpdatePresentation(Camera mainCamera)
        {
            if (mainCamera == null)
                throw new ArgumentNullException(nameof(mainCamera));
            if (_actor == null)
                return;

            // Position nameplate above actor's head in world space
            Vector3 targetPosition = _actor.transform.position + Vector3.up * (_heightOffset + StackOffset);
            transform.position = targetPosition;

            // Face camera, but use camera's up so text stays screen-aligned
            transform.rotation = mainCamera.transform.rotation;

            // Scale to maintain constant screen size regardless of distance
            float dist = Vector3.Distance(mainCamera.transform.position, targetPosition);
            float frustumHeight = 2f * dist * Mathf.Tan(mainCamera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float scale = frustumHeight * _screenSize;
            transform.localScale = Vector3.one * scale;
        }

        /// <summary>
        /// Handles the <c>OnResourcesUpdated</c> callback.
        /// </summary>
        public void OnResourcesUpdated(Actor actor, ActorResourceContainer resources)
        {
            if (_actor != actor)
                return;

            float progress = resources.TryGetResource("health", out var health)
                && health.EffectiveMaximum > 0f
                ? health.CurrentValue / health.EffectiveMaximum : 0f;
            _healthBar.SetHealthPercent(progress);
        }

        /// <summary>
        /// Executes the client-side <c>EvaluateNameVisibility</c> operation.
        /// </summary>
        public void EvaluateNameVisibility()
        {
            EvaluateVisibility();
        }

        /// <summary>
        /// Executes the client-side <c>EvaluateHealthBarVisibility</c> operation.
        /// </summary>
        public void EvaluateHealthBarVisibility()
        {
            EvaluateVisibility();
        }

        /// <summary>
        /// Executes the client-side <c>EvaluateCastBarVisibility</c> operation.
        /// </summary>
        public void EvaluateCastBarVisibility()
        {
            EvaluateVisibility();
        }

        private void EvaluateVisibility()
        {
            var manager = UI_NameplateManager.Instance;
            bool isHovered = manager.hoveredActor == _actor;
            bool isTargeted = ClientAccountManager.PlayerActor != null && ClientAccountManager.PlayerActor.Target == _actor;

            // Determine health bar visibility
            bool showHealthBar = false;
            switch (manager.healthBarDisplayMode)
            {
                case NameplateHealthBarDisplayMode.Always:
                    showHealthBar = true;
                    break;
                case NameplateHealthBarDisplayMode.InCombat:
                    break;
                case NameplateHealthBarDisplayMode.OnHover:
                    showHealthBar = isHovered;
                    break;
                case NameplateHealthBarDisplayMode.Never:
                    break;
            }

            if (isTargeted && manager.healthBarDisplayMode != NameplateHealthBarDisplayMode.Never)
                showHealthBar = true;

            // Determine cast bar visibility
            bool showCastBar = false;
            if (_isCasting)
            {
                switch (manager.castBarDisplayMode)
                {
                    case NameplateCastBarDisplayMode.Always:
                        showCastBar = true;
                        break;
                    case NameplateCastBarDisplayMode.OnHover:
                        showCastBar = isHovered;
                        break;
                    case NameplateCastBarDisplayMode.Never:
                        break;
                }

                if (isTargeted && manager.castBarDisplayMode != NameplateCastBarDisplayMode.Never)
                    showCastBar = true;
            }

            // Cast bar requires the health bar to be visible so it sits directly beneath it
            if (showCastBar)
                showHealthBar = true;

            // Determine name visibility
            bool showName = false;
            switch (manager.nameDisplayMode)
            {
                case NameplateNameDisplayMode.Always:
                    showName = true;
                    break;
                case NameplateNameDisplayMode.OnHover:
                    showName = isHovered;
                    break;
                case NameplateNameDisplayMode.Never:
                    break;
            }

            if (isTargeted && manager.nameDisplayMode != NameplateNameDisplayMode.Never)
                showName = true;

            // Bars container and name are mutually exclusive; bars take priority
            if (showHealthBar)
            {
                _barsContainer.SetActive(true);
                _nameText.gameObject.SetActive(false);
            }
            else
            {
                _barsContainer.SetActive(false);
                _nameText.gameObject.SetActive(showName);
            }

            if (showCastBar)
                _castBar.Show();
            else
                _castBar.Hide();
        }

        /// <summary>
        /// Sets the value managed by <c>SetTargetedIndicatorVisibility</c>.
        /// </summary>
        public void SetTargetedIndicatorVisibility(bool isVisible)
        {
            float amount = isVisible ? 1f : 0f;
            UIShaderProperties.SetSelectedAmount(_healthBar.graphics, amount);
        }

        /// <summary>
        /// Executes the client-side <c>StartCast</c> operation.
        /// </summary>
        public void StartCast(float duration, bool reverse)
        {
            _isCasting = true;
            _castBar.StartCast(duration, reverse);
            EvaluateCastBarVisibility();
        }

        /// <summary>
        /// Executes the client-side <c>InterruptCast</c> operation.
        /// </summary>
        public void InterruptCast()
        {
            _isCasting = false;
            _castBar.InterruptCast();
            EvaluateCastBarVisibility();
        }

        /// <summary>
        /// Executes the client-side <c>FinishCast</c> operation.
        /// </summary>
        public void FinishCast()
        {
            _isCasting = false;
            _castBar.FinishCast();
            EvaluateCastBarVisibility();
        }
    }
}
