#if UNITY_EDITOR
using Debug = Game.Shared.Utility.FormattedDebug;
#endif
using Game.Shared.Data;
using Game.Shared.Networking;
using Game.Shared.Runtime.Actors;
using Game.Shared.Runtime.Items;
using System;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.UI.Tooltip
{
    /// <summary>Owns the client tooltip surface, its source and its placement.</summary>
    public sealed class UI_TooltipManager : MonoBehaviour
    {
        private const float SOURCE_GAP = 4f;
        private static UI_TooltipManager _instance;
        [SerializeField] private UI_SimpleTooltip _simpleTooltip;
        [SerializeField] private UI_TargetTooltip _targetTooltip;
        [SerializeField] private UI_ComplexTooltip _complexTooltip;
        [SerializeField] private UI_WeaponTooltip _weaponPrefab;
        [SerializeField] private UI_ArmourTooltip _armourPrefab;
        [SerializeField] private UI_ItemTooltipContent _otherItemPrefab;
        [SerializeField] private UI_SpellTooltip _spellPrefab;

        private readonly Vector3[] _sourceCorners = new Vector3[4];
        private RectTransform _root;
        private Component _owner;
        private RectTransform _anchor;
        private CanvasGroup _visibleGroup;
        private bool _fixedPosition;

        /// <summary>Gets the tooltip manager belonging to the client UI root.</summary>
        public static UI_TooltipManager Instance => _instance;

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (transform is not RectTransform)
                Debug.Error($"'{name}' requires a RectTransform.");

            if (_simpleTooltip == null)
            {
                Debug.Error($"'{name}' requires a simple tooltip.");
                return;
            }

            if (_simpleTooltip.transform is not RectTransform
                || _simpleTooltip.transform.parent != transform)
            {
                Debug.Error(
                    $"'{name}' requires the simple tooltip to be a direct RectTransform child.");
            }

            if (_targetTooltip == null)
            {
                Debug.Error($"'{name}' requires a target tooltip.");
                return;
            }

            if (_targetTooltip.transform is not RectTransform
                || _targetTooltip.transform.parent != transform)
            {
                Debug.Error(
                    $"'{name}' requires the target tooltip to be a direct RectTransform child.");
            }

            if (_complexTooltip == null)
            {
                Debug.Error($"'{name}' requires a complex tooltip.");
                return;
            }

            if (_complexTooltip.transform is not RectTransform
                || _complexTooltip.transform.parent != transform)
            {
                Debug.Error(
                    $"'{name}' requires the complex tooltip to be a direct RectTransform child.");
            }

            if (_weaponPrefab == null || _armourPrefab == null || _otherItemPrefab == null
                || !_weaponPrefab.gameObject.activeSelf || !_armourPrefab.gameObject.activeSelf
                || !_otherItemPrefab.gameObject.activeSelf || _otherItemPrefab is UI_WeaponTooltip
                || _otherItemPrefab is UI_ArmourTooltip
                || _weaponPrefab.transform.parent != null || _armourPrefab.transform.parent != null
                || _otherItemPrefab.transform.parent != null
                || _weaponPrefab.gameObject == _armourPrefab.gameObject
                || _weaponPrefab.gameObject == _otherItemPrefab.gameObject
                || _armourPrefab.gameObject == _otherItemPrefab.gameObject)
                Debug.Error($"'{name}' requires three distinct active item layout prefabs.");

            if (_spellPrefab == null || !_spellPrefab.gameObject.activeSelf
                || _spellPrefab.transform is not RectTransform || _spellPrefab.transform.parent != null
                || (_weaponPrefab != null && _spellPrefab.gameObject == _weaponPrefab.gameObject)
                || (_armourPrefab != null && _spellPrefab.gameObject == _armourPrefab.gameObject)
                || (_otherItemPrefab != null && _spellPrefab.gameObject == _otherItemPrefab.gameObject))
                Debug.Error($"'{name}' requires a distinct active spell layout prefab with a root RectTransform.");
        }
#endif

        private void Awake()
        {
            if (Game.Shared.Runtime.Runtime.IsServer())
                return;

            if (_instance != null && _instance != this)
                throw new InvalidOperationException(
                    "Only one UI_TooltipManager is permitted.");

            _root = (RectTransform)transform;
            InitializeSurface(_simpleTooltip.Group);
            InitializeSurface(_targetTooltip.Group);
            InitializeSurface(_complexTooltip.Group);

            ActorEndpoint.onPlayerActorAssigned += OnPlayerActorAssigned;
            ActorEndpoint.onClientHoveredActorChanged += OnHoveredActorChanged;
            ActorEndpoint.onActorDespawned += OnActorDespawned;

            _instance = this;
        }

        private void InitializeSurface(CanvasGroup group)
        {
            group.alpha = 0f;
            group.interactable = false;
            group.blocksRaycasts = false;
        }

        private void OnPlayerActorAssigned(Actor actor) => HideAll();
        private void OnHoveredActorChanged(Actor actor)
        {
            if (!isActiveAndEnabled)
                return;
            if (actor == null)
            {
                if (_visibleGroup == _targetTooltip.Group)
                    HideAll();
                return;
            }
            bool dirty = _targetTooltip.Bind(actor);
            ShowTooltip(actor, null, _targetTooltip.Group, dirty, true);
        }

        private void OnActorDespawned(Actor actor) => Hide(actor);
        private void OnDisable() => HideAll();

        private void OnDestroy()
        {
            if (_instance != this)
                return;
            ActorEndpoint.onPlayerActorAssigned -= OnPlayerActorAssigned;
            ActorEndpoint.onClientHoveredActorChanged -= OnHoveredActorChanged;
            ActorEndpoint.onActorDespawned -= OnActorDespawned;
            _instance = null;
        }

        /// <summary>Shows the three optional simple-tooltip text fields for a UI source.</summary>
        public void ShowSimple(Component owner, RectTransform anchor, string title, string body, string usage = null)
        {
            if (owner == null || anchor == null || !isActiveAndEnabled)
                return;
            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body)
                && string.IsNullOrWhiteSpace(usage))
            {
                Hide(owner);
                return;
            }
            bool dirty = _simpleTooltip.Bind(title, body, usage);
            ShowTooltip(owner, anchor, _simpleTooltip.Group, dirty, false);
        }

        /// <summary>Shows the typed layout for the supplied current item instance.</summary>
        public void ShowItem(Component owner, RectTransform anchor, ItemInstance item)
        {
            if (owner == null || anchor == null || !isActiveAndEnabled)
                return;
            var definition = item?.BaseItem;
            if (definition == null)
            {
                Hide(owner);
                return;
            }
            var player = ClientAccountManager.PlayerActor as PlayerActor;
            switch (definition.ItemType)
            {
                case ItemType.Weapon:
                    ShowComplex(owner, anchor, _weaponPrefab, view => view.Bind(item, player));
                    break;
                case ItemType.Armor:
                    ShowComplex(owner, anchor, _armourPrefab, view => view.Bind(item, player));
                    break;
                default:
                    ShowComplex(owner, anchor, _otherItemPrefab, view => view.Bind(item, player));
                    break;
            }
        }

        /// <summary>Shows the spell layout with optional runtime overrides and fixed-corner placement.</summary>
        public void ShowSpell(Component owner, RectTransform anchor, SpellDefinition definition,
            SpellOverride effective = null, int rank = 0, bool resolveDescription = true,
            bool fixedPosition = false)
        {
            if (owner == null || anchor == null || !isActiveAndEnabled)
                return;

            if (definition == null)
            {
                Hide(owner);
                return;
            }

            if (effective != null && effective.BaseDefinition != definition)
                throw new ArgumentException("Spell override does not match the requested spell.", nameof(effective));

            ShowComplex(owner, anchor, _spellPrefab,
                view => view.Bind(definition, effective, rank, resolveDescription), fixedPosition);
        }

        private void ShowComplex<T>(Component owner, RectTransform anchor, T prefab,
            Func<T, bool> bind, bool fixedPosition = false) where T : MonoBehaviour
        {
            if (owner == null || anchor == null || !isActiveAndEnabled)
                return;
            bool dirty;
            try
            {
                dirty = _complexTooltip.Bind(prefab, bind);
            }
            catch
            {
                if (_visibleGroup == _complexTooltip.Group)
                    HideAll();
                throw;
            }
            ShowTooltip(owner, anchor, _complexTooltip.Group, dirty, fixedPosition);
        }

        /// <summary>Returns whether the supplied component currently owns a visible tooltip.</summary>
        public bool IsOwnedBy(Component owner) => owner != null && _owner == owner && _visibleGroup != null;

        /// <summary>Dismisses the tooltip only when the supplied owner still owns it.</summary>
        public void Hide(Component owner)
        {
            if (IsOwnedBy(owner))
                HideAll();
        }

        /// <summary>Dismisses a tooltip sourced by the specified UI subtree.</summary>
        public void HideUnder(Transform ancestor)
        {
            if (_owner != null && ancestor != null && _owner.transform.IsChildOf(ancestor))
                HideAll();
        }

        /// <summary>Dismisses the visible tooltip without deleting its content.</summary>
        public void HideAll()
        {
            if (_visibleGroup != null)
                _visibleGroup.alpha = 0f;
            _visibleGroup = null;
            _owner = null;
            _anchor = null;
            _fixedPosition = false;
        }

        private void ShowTooltip(Component owner, RectTransform anchor, CanvasGroup group, bool dirty, bool fixedPosition)
        {
            bool surfaceChanged = _visibleGroup != group;
            bool sourceChanged = _owner != owner || _anchor != anchor;
            bool placementChanged = _fixedPosition != fixedPosition;
            if (surfaceChanged)
                HideAll();
            _owner = owner;
            _anchor = anchor;
            _visibleGroup = group;
            _fixedPosition = fixedPosition;
            var rect = (RectTransform)group.transform;
            if (surfaceChanged || dirty)
                LayoutRebuilder.ForceRebuildLayoutImmediate(rect);
            if (surfaceChanged || sourceChanged || dirty || placementChanged)
            {
                bool positioned = fixedPosition
                    ? group != _complexTooltip.Group || TryUpdateFixedComplexPosition(rect)
                    : TryUpdatePosition(rect);
                if (!positioned)
                {
                    HideAll();
                    return;
                }
            }
            group.alpha = 1f;
        }

        private void LateUpdate()
        {
            if (_visibleGroup == null)
                return;
            if (_owner == null || !_owner.gameObject.activeInHierarchy
                || (_owner is Behaviour behaviour && !behaviour.isActiveAndEnabled))
            {
                HideAll();
                return;
            }
            if (_fixedPosition)
            {
                if (_visibleGroup == _complexTooltip.Group
                    && !TryUpdateFixedComplexPosition((RectTransform)_visibleGroup.transform))
                    HideAll();
            }
            else if (_anchor == null || !_anchor.gameObject.activeInHierarchy
                || !TryUpdatePosition((RectTransform)_visibleGroup.transform))
            {
                HideAll();
            }
        }

        private bool TryUpdateFixedComplexPosition(RectTransform tooltip)
        {
            Rect bounds = _root.rect;
            float width = tooltip.rect.width;
            float height = tooltip.rect.height;
            if (width > bounds.width || height > bounds.height)
                return false;

            var target = (RectTransform)_targetTooltip.Group.transform;
            Vector3 corner = _root.InverseTransformPoint(
                target.TransformPoint(target.rect.xMax, target.rect.yMin, 0f));

            float x = Mathf.Clamp(corner.x - width, bounds.xMin, bounds.xMax - width);
            float y = Mathf.Clamp(corner.y + height, bounds.yMin + height, bounds.yMax);
            tooltip.position = _root.TransformPoint(new Vector3(x, y, 0f));
            return true;
        }

        private bool TryUpdatePosition(RectTransform tooltip)
        {
            Rect bounds = _root.rect;
            float width = tooltip.rect.width;
            float height = tooltip.rect.height;
            if (width > bounds.width || height > bounds.height)
                return false;
            _anchor.GetWorldCorners(_sourceCorners);
            Vector3 bottomLeft = _root.InverseTransformPoint(_sourceCorners[0]);
            Vector3 topRight = _root.InverseTransformPoint(_sourceCorners[2]);
            float x = topRight.x + SOURCE_GAP;
            if (x + width > bounds.xMax)
                x = bottomLeft.x - width - SOURCE_GAP;
            x = Mathf.Clamp(x, bounds.xMin, bounds.xMax - width);
            float y = Mathf.Clamp(topRight.y, bounds.yMin + height, bounds.yMax);
            tooltip.position = _root.TransformPoint(new Vector3(x, y, 0f));
            return true;
        }
    }
}
