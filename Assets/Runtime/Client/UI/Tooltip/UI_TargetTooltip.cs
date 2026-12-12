#if UNITY_EDITOR
using Debug = Game.Shared.Utility.FormattedDebug;
#endif
using Game.Shared.Data;
using Game.Shared.Runtime.Actors;
using TMPro;
using UnityEngine;

namespace Game.Client.UI.Tooltip
{
    /// <summary>Displays information about the hovered world actor.</summary>
    public sealed class UI_TargetTooltip : MonoBehaviour
    {
        [SerializeField] private CanvasGroup _canvasGroup;
        [SerializeField] private TMP_Text _nameText;
        [SerializeField] private TMP_Text _titleText;
        [SerializeField] private TMP_Text _levelText;
        [SerializeField] private TMP_Text _raceClassText;
        [SerializeField] private TMP_Text _guildText;
        [SerializeField] private TMP_Text _classificationText;

        internal CanvasGroup Group => _canvasGroup;

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (_canvasGroup == null || _canvasGroup.gameObject != gameObject
                || _nameText == null || _titleText == null || _levelText == null
                || _raceClassText == null || _guildText == null || _classificationText == null
                || _nameText == _titleText || _nameText == _levelText || _nameText == _raceClassText
                || _nameText == _guildText || _nameText == _classificationText
                || _titleText == _levelText || _titleText == _raceClassText
                || _titleText == _guildText || _titleText == _classificationText
                || _levelText == _raceClassText || _levelText == _guildText || _levelText == _classificationText
                || _raceClassText == _guildText || _raceClassText == _classificationText
                || _guildText == _classificationText
                || !_nameText.transform.IsChildOf(transform) || _nameText.transform == transform
                || !_titleText.transform.IsChildOf(transform) || _titleText.transform == transform
                || !_levelText.transform.IsChildOf(transform) || _levelText.transform == transform
                || !_raceClassText.transform.IsChildOf(transform) || _raceClassText.transform == transform
                || !_guildText.transform.IsChildOf(transform) || _guildText.transform == transform
                || !_classificationText.transform.IsChildOf(transform) || _classificationText.transform == transform)
            {
                Debug.Error($"'{name}' requires its canvas group and six distinct descendant text fields.");
            }
        }
#endif

        internal bool Bind(Actor actor)
        {
            string title = string.Empty;
            string raceClass = string.Empty;
            string guild = string.Empty;
            string classification = string.Empty;
            if (actor is PlayerActor player)
            {
                title = player.Title;
                var race = string.IsNullOrEmpty(player.raceID.value) ? null
                    : RaceDefinitionLibrary.Instance.GetDefinition(player.raceID.value);
                var characterClass = string.IsNullOrEmpty(player.classID.value) ? null
                    : ClassDefinitionLibrary.Instance.GetDefinition(player.classID.value);
                string raceName = race != null ? race.DisplayName : string.Empty;
                string className = characterClass != null ? characterClass.DisplayName : string.Empty;
                raceClass = string.IsNullOrEmpty(raceName) ? className
                    : string.IsNullOrEmpty(className) ? raceName : $"{raceName} {className}";
                // No authoritative guild display-name contract exists yet.
            }
            else
            {
                var creatureType = actor.GetCreatureType();
                if (creatureType != CreatureType.None)
                    classification = creatureType.ToString();
            }

            bool dirty = TooltipText.Set(_nameText, actor.GetName());
            dirty |= TooltipText.Set(_titleText, title);
            int level = actor.GetLevel();
            dirty |= TooltipText.Set(_levelText, level > 0 ? $"Level {level}" : string.Empty);
            dirty |= TooltipText.Set(_raceClassText, raceClass);
            dirty |= TooltipText.Set(_guildText, guild);
            dirty |= TooltipText.Set(_classificationText, classification);
            return dirty;
        }
    }
}
