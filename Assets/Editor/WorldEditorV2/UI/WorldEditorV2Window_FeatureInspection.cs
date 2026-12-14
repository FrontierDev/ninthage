using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private bool _featureInspectionPending;
        private string _featureInspectionError;
        private int _profilePlacement;
        private TerrainFeaturePosition? _profileA, _profileB;
        private double[] _profileDistance;
        private float[] _profileOriginal, _profileBase;

        private bool HasFeatureDraft => _featureEditing || _featureTool != FeatureTool.Select;
        private bool CanInspectFeatureResult => TerrainFeatureStage && ResamplingCurrent
            && _featureDocument != null && !IsBusy && !HasFeatureDraft
            && !EditorApplication.isPlayingOrWillChangePlaymode;

        private void ClearFeatureProfileSamples()
        {
            _profileDistance = null;
            _profileOriginal = _profileBase = null;
        }

        private void ReleaseFeatureInspection()
        {
            ClearFeatureProfileSamples();
            _profileA = _profileB = null;
            _profilePlacement = 0;
            _featureInspectionError = null;
        }

        private static void FeatureProgress(string title, string message, float fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar(title, message, fraction))
                throw new OperationCanceledException(title + " canceled.");
        }

        private static float ProfileBilinear(float a, float b, float c, float d, double fx, double fz)
        {
            var lower = a + ((double)b - a) * fx;
            var upper = c + ((double)d - c) * fx;
            return (float)(lower + (upper - lower) * fz);
        }

        private void FeatureProfileClick(double x, double z, double metresPerPoint)
        {
            if (!CanInspectFeatureResult || _profilePlacement == 0 || _featureDocument == null
                || !_featureDocument.Contains(x, z)) return;
            var point = new TerrainFeaturePosition(x, z);
            if (_profilePlacement == 1) _profileA = point;
            else _profileB = point;
            _profilePlacement = 0;
            ClearFeatureProfileSamples();
            Repaint();
        }

        private void DrawFeatureInspectionOverlay(Func<double, double, Vector2> project)
        {
            if (_showTerrainFeatures) DrawTerrainFeatureOverlay(project);
            Vector2 a = default, b = default;
            var hasA = _profileA.HasValue && TryProject(_profileA.Value, project, out a);
            var hasB = _profileB.HasValue && TryProject(_profileB.Value, project, out b);
            if (hasA && hasB)
            {
                using (new Handles.DrawingScope(new Color(0.06f, 0.08f, 0.10f, 0.95f)))
                    Handles.DrawLine(a, b, 4f);
                using (new Handles.DrawingScope(Color.white)) Handles.DrawLine(a, b, 1.5f);
            }
            void Endpoint(Vector2 p, string label)
            {
                var rect = new Rect(p.x - 9f, p.y - 9f, 18f, 18f);
                EditorGUI.DrawRect(rect, new Color(0.06f, 0.08f, 0.10f, 0.95f));
                var style = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter };
                style.normal.textColor = Color.white;
                GUI.Label(rect, label, style);
            }
            if (hasA) Endpoint(a, "A");
            if (hasB) Endpoint(b, "B");
        }

        private void QueueFeatureProfile()
        {
            if (!CanInspectFeatureResult || !_profileA.HasValue || !_profileB.HasValue) return;
            var a = _profileA.Value;
            var b = _profileB.Value;
            var dx = b.X - a.X;
            var dz = b.Z - a.Z;
            var length = Math.Sqrt(dx * dx + dz * dz);
            if (length <= 0d)
            {
                _featureInspectionError = "Profile endpoints must be distinct.";
                return;
            }
            var input = _resampledFields;
            var provider = _provider;
            var n = (int)Math.Min(1025d, Math.Max(2d, Math.Ceiling(length / input.Spacing) + 1d));
            var token = ++_actionToken;
            _featureInspectionPending = true;
            _profilePlacement = 0;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                try
                {
                    if (!_featureInspectionPending || !ReferenceEquals(_resampledFields, input)
                        || !ResamplingCurrent || !ReferenceEquals(_provider, provider)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    var definition = provider.Definition;
                    var elevationRange = (double)definition.MaxHeight - definition.MinHeight;
                    var distance = new double[n];
                    var original = new float[n];
                    var baseHeight = new float[n];
                    var baseSamples = new float[4];
                    var types = new byte[4];
                    for (var i = 0; i < n; i++)
                    {
                        if ((i & 31) == 0) FeatureProgress("Elevation profile", $"Sample {i + 1}/{n}", (float)i / n);
                        var t = (double)i / (n - 1);
                        var x = a.X + dx * t;
                        var z = a.Z + dz * t;
                        var u = Math.Clamp((x - input.MinX) / input.Spacing, 0d, input.Width - 1d);
                        var v = Math.Clamp((z - input.MinZ) / input.Spacing, 0d, input.Depth - 1d);
                        var ix = Math.Min(input.Width - 2, (int)Math.Floor(u));
                        var iz = Math.Min(input.Depth - 2, (int)Math.Floor(v));
                        input.ReadRegion(ix, iz, 2, 2, baseSamples, types);
                        distance[i] = t * length;
                        original[i] = (float)(definition.MinHeight + provider.Sample(x, z) * elevationRange);
                        baseHeight[i] = ProfileBilinear(baseSamples[0], baseSamples[1],
                            baseSamples[2], baseSamples[3], u - ix, v - iz);
                    }
                    _profileDistance = distance;
                    _profileOriginal = original;
                    _profileBase = baseHeight;
                    _featureInspectionError = null;
                }
                catch (Exception exception) { _featureInspectionError = exception.Message; }
                finally
                {
                    EditorUtility.ClearProgressBar();
                    _featureInspectionPending = false;
                    Repaint();
                }
            };
        }

        private void DrawFeatureProfile()
        {
            if (_profileDistance == null) return;
            var n = _profileDistance.Length;
            var length = _profileDistance[n - 1];
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            void Range(float[] values)
            {
                foreach (var v in values) { min = Math.Min(min, v); max = Math.Max(max, v); }
            }
            Range(_profileOriginal);
            Range(_profileBase);
            if (max - min < 1f) { min -= 0.5f; max += 0.5f; }
            DrawInspectorMetric("Profile interval", $"{length / (n - 1):F1} m");
            if (!ResamplingCurrent) EditorGUILayout.HelpBox("Profile belongs to the stale resampled result.", MessageType.Warning);
            var rect = GUILayoutUtility.GetRect(1f, 180f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(rect, new Color(0.12f, 0.14f, 0.15f));
                var plot = new Rect(rect.x + 47f, rect.y + 12f, Mathf.Max(1f, rect.width - 57f), rect.height - 37f);
                var style = new GUIStyle(EditorStyles.miniLabel);
                style.normal.textColor = Color.white;
                Handles.BeginGUI();
                try
                {
                    for (var i = 0; i <= 4; i++)
                    {
                        var t = i / 4f;
                        var y = Mathf.Lerp(plot.yMax, plot.yMin, t);
                        using (new Handles.DrawingScope(new Color(1f, 1f, 1f, 0.18f)))
                            Handles.DrawLine(new Vector3(plot.xMin, y), new Vector3(plot.xMax, y));
                        GUI.Label(new Rect(rect.x + 2f, y - 8f, 45f, 16f), $"{Mathf.Lerp(min, max, t):F0}", style);
                    }
                    void Curve(float[] values, Color color)
                    {
                        Vector3 Point(int i) => new(plot.x + (float)(_profileDistance[i] / length) * plot.width,
                            plot.yMax - (values[i] - min) / (max - min) * plot.height, 0f);
                        using (new Handles.DrawingScope(color))
                            for (var i = 1; i < n; i++) Handles.DrawLine(Point(i - 1), Point(i), 2f);
                    }
                    Curve(_profileOriginal, new Color(0.93f, 0.73f, 0.32f));
                    Curve(_profileBase, new Color(0.76f, 0.77f, 0.79f));
                }
                finally { Handles.EndGUI(); }
                GUI.Label(new Rect(plot.x, plot.yMax + 4f, 75f, 16f), "0 km (A)", style);
                var end = new GUIStyle(style) { alignment = TextAnchor.MiddleRight };
                GUI.Label(new Rect(plot.xMax - 105f, plot.yMax + 4f, 105f, 16f), $"{length / 1000d:F2} km (B)", end);
            }
            EditorGUILayout.LabelField("Elevation (m) vs distance (km)", EditorStyles.miniLabel);
            DrawSidebarMarker(new Color(0.93f, 0.73f, 0.32f), "Original imported", _inspectorContentWidth);
            DrawSidebarMarker(new Color(0.76f, 0.77f, 0.79f), "Resampled base", _inspectorContentWidth);
        }

        private void DrawFeatureProfileControls()
        {
            DrawInspectorHeading("Elevation cross-section");
            using (new EditorGUI.DisabledScope(!CanInspectFeatureResult))
            {
                EditorGUILayout.BeginHorizontal();
                try
                {
                    if (GUILayout.Button("Set A")) _profilePlacement = 1;
                    if (GUILayout.Button("Set B")) _profilePlacement = 2;
                    if (GUILayout.Button("Clear"))
                    {
                        _profileA = _profileB = null;
                        _profilePlacement = 0;
                        ClearFeatureProfileSamples();
                    }
                }
                finally { EditorGUILayout.EndHorizontal(); }
                if (_profilePlacement != 0)
                    EditorGUILayout.HelpBox(_profilePlacement == 1 ? "Click the map to place A." : "Click the map to place B.", MessageType.Info);
                using (new EditorGUI.DisabledScope(!_profileA.HasValue || !_profileB.HasValue))
                    if (GUILayout.Button("Sample elevation profile")) QueueFeatureProfile();
            }
            if (_profileA.HasValue) DrawInspectorMetric("A (X, Z)", $"{_profileA.Value.X:F0}, {_profileA.Value.Z:F0} m");
            if (_profileB.HasValue) DrawInspectorMetric("B (X, Z)", $"{_profileB.Value.X:F0}, {_profileB.Value.Z:F0} m");
            if (!string.IsNullOrEmpty(_featureInspectionError))
                EditorGUILayout.HelpBox(_featureInspectionError, MessageType.Error);
            DrawFeatureProfile();
        }
    }
}
