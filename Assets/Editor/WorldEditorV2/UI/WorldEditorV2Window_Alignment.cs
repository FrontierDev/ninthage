using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private void DrawAlignmentControls()
        {
            if (!ImportComplete)
            {
                EditorGUILayout.HelpBox("Import both original sources first.", MessageType.Info);
                return;
            }
            if (!GeologySaved)
            {
                EditorGUILayout.HelpBox("Generate and save the geological model before building aligned fields.", MessageType.Info);
                return;
            }
            var d = _provider.Definition;
            DrawInspectorHeading("Grid alignment");
            DrawInspectorMetric("Target grid", $"{d.SourceWidth:N0} × {d.SourceHeight:N0}");
            DrawInspectorMetric("Elevation units", "Metres");
            DrawInspectorMetric("Land mask", "0 = water, 1 = land");
            EditorGUILayout.LabelField("Native elevation grid. No elevation resampling or coastline conditioning.", EditorStyles.wordWrappedLabel);
            if (_mask.Width != d.SourceWidth || _mask.Height != d.SourceHeight)
                EditorGUILayout.HelpBox("Mask dimensions differ. Nearest-neighbour alignment assumes the same physical extent and orientation.", MessageType.Warning);
            using (new EditorGUI.DisabledScope(IsBusy || AlignmentComplete || EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button(AlignmentComplete ? "Aligned fields built" : "Build aligned fields"))
                    QueueAlignment();
            if (!AlignmentComplete) return;
            DrawInspectorHeading("Map preview");
            _showAlignedMask = EditorGUILayout.ToggleLeft("Show water mask overlay", _showAlignedMask);
            EditorGUILayout.LabelField("Blue = water; transparent = land. Original elevations are unchanged.", EditorStyles.wordWrappedLabel);
        }

        private void DrawAlignmentDiagnostics()
        {
            DrawInspectorHeading("Aligned fields");
            if (!AlignmentComplete)
            {
                EditorGUILayout.LabelField("No aligned result.", EditorStyles.wordWrappedLabel);
                return;
            }
            DrawInspectorMetric("Samples per field", $"{(long)_alignedFields.Width * _alignedFields.Depth:N0}");
            DrawInspectorMetric("X spacing", $"{_alignedFields.SpacingX:F2} m");
            DrawInspectorMetric("Z spacing", $"{_alignedFields.SpacingZ:F2} m");
            DrawInspectorMetric("Observed elevation", $"{_alignedFields.MinElevation:F1}–{_alignedFields.MaxElevation:F1} m");
            DrawInspectorMetric("Aligned land samples", $"{_alignedFields.LandFraction:P1}");
            DrawInspectorMetric("Mask mapping", _alignedFields.MaskResampled ? "Nearest neighbour" : "Exact native grid");
            if (_alignedMaskOverlay.width != _alignedFields.Width || _alignedMaskOverlay.height != _alignedFields.Depth)
                DrawInspectorMetric("Display-only preview", $"{_alignedMaskOverlay.width} × {_alignedMaskOverlay.height}");
        }
    }
}
