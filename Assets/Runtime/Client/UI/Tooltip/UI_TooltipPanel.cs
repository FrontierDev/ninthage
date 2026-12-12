using TMPro;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;

namespace Game.Client.UI
{
    /// <summary>
    /// Provides the client-side <c>UI_TooltipPanel</c> implementation.
    /// </summary>
    public class UI_TooltipPanel : UI_Panel
    {
        [FormerlySerializedAs("tooltipHeader")]
        [SerializeField] private TMP_Text _tooltipHeader;
        [FormerlySerializedAs("tooltipBody")]
        [SerializeField] private GameObject _tooltipBody;
        [FormerlySerializedAs("tooltipFooter")]
        [SerializeField] private TMP_Text _tooltipFooter;
        [FormerlySerializedAs("tooltipIcon")]
        [SerializeField] private Image _tooltipIcon;

        [FormerlySerializedAs("singleLinePrefab")]
        [SerializeField] private GameObject _singleLinePrefab;
        [FormerlySerializedAs("doubleLinePrefab")]
        [SerializeField] private GameObject _doubleLinePrefab;
    }
}
