#if UNITY_EDITOR
using Debug = Game.Shared.Utility.FormattedDebug;
#endif
using System;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI.Tooltip
{
    /// <summary>Hosts the currently selected complex tooltip layout.</summary>
    public sealed class UI_ComplexTooltip : MonoBehaviour
    {
        [SerializeField] private CanvasGroup _canvasGroup;
        [SerializeField] private RectTransform _contentRoot;
        private MonoBehaviour _activePrefab;
        private MonoBehaviour _activeContent;

        internal CanvasGroup Group => _canvasGroup;

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (_canvasGroup == null || _canvasGroup.gameObject != gameObject
                || _contentRoot == null || !_contentRoot.IsChildOf(transform)
                || _contentRoot == transform || _contentRoot.childCount != 0)
            {
                Debug.Error($"'{name}' requires its canvas group and an empty owned content root.");
            }
        }
#endif

        internal bool Bind<T>(T prefab, Func<T, bool> bind) where T : MonoBehaviour
        {
            if (prefab == null)
                throw new ArgumentNullException(nameof(prefab));
            if (bind == null)
                throw new ArgumentNullException(nameof(bind));

            bool layoutDirty = _activePrefab != prefab;
            if (layoutDirty)
            {
                if (_activeContent != null)
                {
                    _activeContent.gameObject.SetActive(false);
                    Destroy(_activeContent.gameObject);
                }
                _activePrefab = null;
                _activeContent = null;
                _activeContent = Instantiate(prefab, _contentRoot, false);
                _activePrefab = prefab;
            }

            bool contentDirty = bind((T)_activeContent);
            if (layoutDirty || contentDirty)
                LayoutRebuilder.ForceRebuildLayoutImmediate(_contentRoot);
            return layoutDirty || contentDirty;
        }
    }
}
