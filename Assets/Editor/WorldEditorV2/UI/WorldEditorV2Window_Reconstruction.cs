using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private void DrawReconstructionControls()
        {
            if (!AlignmentComplete)
            {
                EditorGUILayout.HelpBox("Build aligned fields first.", MessageType.Info);
                return;
            }
            if (!GeologySaved)
            {
                EditorGUILayout.HelpBox("Generate and save the geological model before coastline conditioning.", MessageType.Info);
                return;
            }
            if (_reconstructionOperation == 1)
            {
                DrawDequantisationControls();
                return;
            }
            if (_reconstructionOperation == 2)
            {
                DrawElevationControls();
                return;
            }
            if (_reconstructionOperation == 3)
            {
                DrawResamplingControls();
                return;
            }
            if (_reconstructionOperation == 4)
            {
                DrawLandformControls();
                return;
            }
            if (_reconstructionOperation != 0)
            {
                EditorGUILayout.HelpBox("This reconstruction operation has not been implemented.", MessageType.Info);
                return;
            }
            DrawCoastProfileControls();
            using (new EditorGUI.DisabledScope(IsBusy || CoastCurrent
                || EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button(CoastCurrent ? "Coastline applied" : "Analyse & apply coastline conditioning"))
                    QueueCoastline();
            if (_coastFields == null) return;
            DrawInspectorHeading("Map preview");
            _showCoastPreview = EditorGUILayout.ToggleLeft("Show conditioned preview", _showCoastPreview);
            EditorGUILayout.LabelField("Teal = ocean depth; blue = enclosed water; shaded land = conditioned elevation.", EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("Ocean depth is synthetic. Enclosed water elevations are untouched.", EditorStyles.wordWrappedLabel);
        }

        private void DrawReconstructionDiagnostics()
        {
            if (_reconstructionOperation == 1)
            {
                DrawDequantisationDiagnostics();
                return;
            }
            if (_reconstructionOperation == 2)
            {
                DrawElevationDiagnostics();
                return;
            }
            if (_reconstructionOperation == 3)
            {
                DrawResamplingDiagnostics();
                return;
            }
            if (_reconstructionOperation == 4)
            {
                DrawLandformDiagnostics();
                return;
            }
            if (_reconstructionOperation != 0)
            {
                EditorGUILayout.HelpBox("This reconstruction operation has not been implemented.", MessageType.Info);
                return;
            }
            DrawInspectorHeading("Applied coastline result");
            if (_coastFields == null)
            {
                EditorGUILayout.LabelField("No applied coastline result.", EditorStyles.wordWrappedLabel);
                return;
            }
            var r = _coastFields;
            DrawInspectorMetric("Applied sea level", $"{r.Applied.Sea:F1} m");
            DrawInspectorMetric("Automatic stretches", $"{r.AppliedStretchCount:N0}");
            DrawInspectorMetric("Open-ocean depth", $"{r.PreviewDepth:F1} m");
            DrawInspectorMetric("Ocean samples", $"{r.OceanSamples:N0}");
            DrawInspectorMetric("Enclosed water samples", $"{r.InlandWaterSamples:N0}");
            DrawInspectorMetric("Land samples (unchanged)", $"{r.Source.LandSamples:N0}");
            DrawInspectorMetric("Land samples raised", $"{r.RaisedLandSamples:N0}");
            DrawInspectorMetric("Maximum land uplift", $"{r.MaxLandUplift:F2} m");
            DrawInspectorMetric("Land at/below sea", $"{r.LowLandSamples:N0}");
            DrawInspectorMetric("Conditioned bed range", $"{r.MinElevation:F1}–{r.MaxElevation:F1} m");
            DrawCoastCharacterDiagnostics();
            DrawInspectorHeading("Interpretation");
            EditorGUILayout.LabelField("Coastal distance is approximate at native sample spacing. Ocean depth is synthetic; enclosed water elevations are untouched.", EditorStyles.wordWrappedLabel);
        }
    }
}

