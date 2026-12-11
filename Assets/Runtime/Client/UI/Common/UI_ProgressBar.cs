using Game.Shared.Data;
using Game.Shared.Runtime.Actors;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_ProgressBar</c> implementation.
    /// </summary>
    public abstract class UI_ProgressBar : MonoBehaviour
    {
        [FormerlySerializedAs("canvasGroup")]
        [SerializeField] private CanvasGroup _canvasGroup;
        [SerializeField] internal Image graphics;
        private Material _materialInstance;

        /// <summary>
        /// Sets the value managed by <c>SetMaterial</c>.
        /// </summary>
        public virtual void SetMaterial(Material material)
        {
            if (graphics == null || material == null || _materialInstance != null)
                return;

            _materialInstance = new Material(material);
            graphics.material = _materialInstance;
        }

        protected virtual void OnDestroy()
        {
            if (_materialInstance != null)
                Destroy(_materialInstance);
        }

        /// <summary>
        /// Executes the client-side <c>Show</c> operation.
        /// </summary>
        public void Show()
        {
            _canvasGroup.alpha = 1f;
        }

        /// <summary>
        /// Executes the client-side <c>Hide</c> operation.
        /// </summary>
        public void Hide()
        {
            _canvasGroup.alpha = 0f;
        }

        /// <summary>Resolves the display fraction for an available resource, hiding zero Injury.</summary>
        protected static bool TryGetResourceDisplayProgress(
            ActorResourceContainer resources, ResourceDefinition definition,
            ResourceInstance resource, out float progress)
        {
            if (definition.DefinitionID != "injury")
            {
                progress = resource.EffectiveMaximum > 0f
                    ? resource.CurrentValue / resource.EffectiveMaximum : 0f;
                return true;
            }

            progress = 0f;
            if (resource.CurrentValue <= 0f || resource.EffectiveMaximum <= 0f
                || !resources.TryGetResource("health", out var health)
                || health.EffectiveMaximum <= 0f)
                return false;

            progress = resource.CurrentValue / health.EffectiveMaximum;
            return true;
        }

        /// <summary>
        /// Sets the value managed by <c>SetProgress</c>.
        /// </summary>
        public void SetProgress(float progress)
        {
            progress = Mathf.Clamp01(progress);

            UIShaderProperties.SetFillAmount(graphics, progress);
        }

        /// <summary>
        /// Sets the value managed by <c>SetColor</c>.
        /// </summary>
        public void SetColor(Color color)
        {
            UIShaderProperties.SetMainColor(graphics, color);
        }
    }
}
