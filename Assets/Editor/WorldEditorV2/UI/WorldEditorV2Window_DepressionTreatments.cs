using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] TREATMENT_INTENTS = { "Automatic", "Lake", "Dry basin", "Drain", "Correct" };
        private DepressionTreatmentOverrides _treatmentOverrides;
        private DepressionTreatmentPlan _treatmentPlan;
        private DepressionTreatmentPlan.Settings _treatmentSettings = DepressionTreatmentPlan.Settings.Default;
        private Texture2D _treatmentPreview;
        private bool _treatmentPending, _showTreatmentMap, _showTreatments;
        private string _treatmentError, _treatmentOverrideError;
        private int[] _treatmentCounts;
        private int _treatmentFilter, _treatmentLimited;

        private bool TreatmentCurrent => InventoryCurrent && _treatmentPlan != null && _treatmentOverrides != null
            && _featureDocument != null && ReferenceEquals(_treatmentPlan.Input, _depressionInventory)
            && _treatmentPlan.Identity == _treatmentOverrides.Identity
            && _treatmentPlan.FeatureKey == _featureDocument.ContentKey
            && _treatmentPlan.OverrideKey == _treatmentOverrides.ContentKey
            && _treatmentPlan.Applied.Equals(_treatmentSettings);

        private void OpenTreatmentOverrides()
        {
            _treatmentOverrides = null; _treatmentOverrideError = null;
            try
            {
                var identity = Checkpoints.TreatmentIdentity(_depressionInventory.Input.Input);
                _treatmentOverrides = DepressionTreatmentOverrides.Open(identity, _depressionInventory.Count);
            }
            catch (Exception e) { _treatmentOverrideError = e.Message; }
        }

        private void ReleaseTreatmentPlan()
        {
            if (_treatmentPreview != null) DestroyImmediate(_treatmentPreview);
            _treatmentPreview = null; _treatmentPlan = null; _treatmentCounts = null;
            _showTreatmentMap = false; _treatmentError = null; _treatmentFilter = 0; _treatmentLimited = 0;
        }

        private void ReleaseTreatments()
        {
            ReleaseTreatmentPlan();
            _treatmentOverrides = null; _treatmentOverrideError = null;
        }

        private static Texture2D CreateTreatmentPreview(DepressionTreatmentPlan plan, Color32[] pixels)
        {
            var g = plan.Input.Input.Input;
            var texture = new Texture2D(g.PreviewWidth, g.PreviewDepth, TextureFormat.RGBA32, false, true)
            { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            try { texture.SetPixels32(pixels); texture.Apply(false, true); return texture; }
            catch { DestroyImmediate(texture); throw; }
        }

        private static int[] TreatmentCounts(DepressionTreatmentPlan plan, out int limited)
        {
            var counts = new int[(int)DepressionTreatmentPlan.Decision.PreserveDryBasin + 1];
            limited = 0;
            for (var i = 1; i <= plan.Count; i++)
            {
                var p = plan.Get(i);
                counts[(int)p.Kind]++;
                if (p.Search == DepressionTreatmentPlan.SearchState.Limited) limited++;
            }
            return counts;
        }

        private void QueueTreatments()
        {
            if (IsBusy || !InventoryCurrent || _treatmentOverrides == null || _featureDocument == null
                || HasFeatureDraft || _checkpoints == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var input = _depressionInventory; var features = _featureDocument;
            var overrides = _treatmentOverrides; var settings = _treatmentSettings;
            var token = ++_actionToken;
            _treatmentPending = true; _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D preview = null;
                try
                {
                    if (!_treatmentPending || !InventoryCurrent || !ReferenceEquals(input, _depressionInventory)
                        || !ReferenceEquals(features, _featureDocument) || !ReferenceEquals(overrides, _treatmentOverrides)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    using var checkpoint = Checkpoints.Begin(WorldPipelineCheckpoints.TREATMENTS);
                    var result = DepressionTreatmentPlan.Build(input, features, overrides, settings, out var pixels);
                    preview = CreateTreatmentPreview(result, pixels);
                    var counts = TreatmentCounts(result, out var limited);
                    features.EnsureUnchangedForTreatment(); overrides.EnsureUnchanged();
                    checkpoint.Commit(w => result.WriteCheckpoint(w, pixels));
                    ReleaseTreatmentPlan();
                    _treatmentPlan = result; _treatmentPreview = preview; preview = null;
                    _treatmentCounts = counts; _treatmentLimited = limited; _showTreatmentMap = true;
                    RefreshInventoryMatches(); CheckpointPublished();
                }
                catch (Exception e) { _treatmentError = e.Message; }
                finally
                {
                    if (preview != null) DestroyImmediate(preview);
                    EditorUtility.ClearProgressBar(); _treatmentPending = false; Repaint();
                }
            };
        }

        private static string DecisionName(DepressionTreatmentPlan.Decision kind) => kind switch
        {
            DepressionTreatmentPlan.Decision.Correct => "Local correction",
            DepressionTreatmentPlan.Decision.Breach => "Breach candidate",
            DepressionTreatmentPlan.Decision.Combined => "Fill + breach candidate",
            DepressionTreatmentPlan.Decision.LakeCandidate => "Automatic lake candidate",
            DepressionTreatmentPlan.Decision.PreserveLake => "Authored lake intent",
            DepressionTreatmentPlan.Decision.PreserveDryBasin => "Authored dry basin intent",
            _ => "Unresolved"
        };

        private void DrawTreatmentControls()
        {
            DrawInspectorHeading("Depression treatment");
            _showTreatments = EditorGUILayout.Foldout(_showTreatments, "Review automatic proposals", true);
            if (!_showTreatments) return;
            if (!string.IsNullOrEmpty(_treatmentOverrideError)) EditorGUILayout.HelpBox(_treatmentOverrideError, MessageType.Error);
            if (!string.IsNullOrEmpty(_treatmentError)) EditorGUILayout.HelpBox(_treatmentError, MessageType.Warning);
            if (_treatmentOverrides == null)
            {
                using (new EditorGUI.DisabledScope(IsBusy || !InventoryCurrent))
                    if (GUILayout.Button("Retry opening treatment overrides")) OpenTreatmentOverrides();
                return;
            }
            DrawInspectorMetric("Explicit overrides", _treatmentOverrides.Count.ToString("N0"));
            EditorGUILayout.LabelField("All others are automatic. Overrides belong to an exact data fingerprint. Changed data opens a new document; old override files are retained, never silently remapped.", EditorStyles.wordWrappedMiniLabel);
            var s = _treatmentSettings;
            using (new EditorGUI.DisabledScope(IsBusy || !InventoryCurrent || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                var fill = EditorGUILayout.Slider("Max local fill (m)", s.FillDepth, 0f, 5f);
                var cut = EditorGUILayout.Slider("Max cut (m)", s.CutDepth, 1f, 100f);
                var length = EditorGUILayout.Slider("Max path (m)", s.Length, 32f, 2048f);
                var ratio = EditorGUILayout.Slider("Cut+fill / full fill", s.Ratio, 0.05f, 1f);
                _treatmentSettings = new DepressionTreatmentPlan.Settings(fill, cut, length, ratio);
                using (new EditorGUI.DisabledScope(_featureDocument == null || HasFeatureDraft))
                    if (GUILayout.Button(_treatmentPlan == null ? "Analyse treatments" : "Reanalyse treatments")) QueueTreatments();
            }
            if (_featureDocument == null) EditorGUILayout.HelpBox("Open feature document before analysis (empty is valid).", MessageType.Warning);
            if (_treatmentPlan == null) return;
            if (!TreatmentCurrent) EditorGUILayout.HelpBox("Proposals are stale. Reanalyse before use.", MessageType.Warning);
            _showTreatmentMap = EditorGUILayout.ToggleLeft("Show treatment overview instead of selected map", _showTreatmentMap);
            DrawInspectorMetric("Analysis + overview", $"{_treatmentPlan.Seconds:F2} s");
            DrawInspectorMetric("Search-limited records", _treatmentLimited.ToString("N0"));
            DrawInspectorMetric("Unmatched breach points", _treatmentPlan.UnmatchedBreaches.ToString("N0"));
            var labels = new string[_treatmentCounts.Length + 1]; labels[0] = "All proposals";
            for (var i = 0; i < _treatmentCounts.Length; i++)
            {
                var kind = (DepressionTreatmentPlan.Decision)i;
                labels[i + 1] = DecisionName(kind);
                DrawSidebarMarker(DepressionTreatmentPlan.Colour(kind),
                    $"{DecisionName(kind)} ({_treatmentCounts[i]:N0})", _inspectorContentWidth);
            }
            var filter = EditorGUILayout.Popup("Proposal filter", _treatmentFilter, labels);
            if (filter != _treatmentFilter) { _treatmentFilter = filter; RefreshInventoryMatches(); }
            EditorGUILayout.LabelField("Largest depression per preview footprint; nearest water background may hide coastal pits. Disable overview to see canonical regional view.", EditorStyles.wordWrappedMiniLabel);
        }

        private bool MatchesTreatment(int id) => _treatmentFilter == 0 || _treatmentPlan == null
            || (int)_treatmentPlan.Get(id).Kind == _treatmentFilter - 1;

        private void DrawSelectedTreatment(int id)
        {
            if (!_showTreatments || _treatmentOverrides == null) return;
            DrawInspectorHeading("Treatment intent");
            var intent = _treatmentOverrides.Get(id);
            using (new EditorGUI.DisabledScope(IsBusy || !InventoryCurrent || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                var next = (DepressionTreatmentIntent)EditorGUILayout.Popup("Override", (int)intent, TREATMENT_INTENTS);
                if (next != intent)
                    try { _treatmentOverrides.Set(id, next); _treatmentError = null; }
                    catch (Exception e) { _treatmentError = e.Message; }
            }
            if (_treatmentPlan == null) return;
            var p = _treatmentPlan.Get(id);
            DrawInspectorMetric("Proposal", DecisionName(p.Kind));
            DrawInspectorMetric("Reason", p.Why.ToString());
            DrawInspectorMetric("Search", p.Search.ToString());
            DrawInspectorMetric("Authored polygon", p.PolygonFlags == 3 ? "Conflict" : p.PolygonFlags == 1 ? "Lake" : p.PolygonFlags == 2 ? "Closed" : "None");
            DrawInspectorMetric("Required breach", p.Waypoint == -2 ? "Conflicting points" : p.Waypoint < 0
                ? "None" : DrainagePositionText(p.Waypoint));
            DrawInspectorMetric("Full fill comparison", $"{_depressionInventory.Get(id).Volume:N0} m³");
            void Candidate(string name, DepressionTreatmentPlan.Candidate c)
            {
                DrawInspectorHeading(name);
                if (c == null) { EditorGUILayout.LabelField("No candidate found."); return; }
                DrawInspectorMetric("Level-cut target", $"{c.Level:F2} m");
                DrawInspectorMetric("Length", $"{(c.Count - 1) * (double)_resampledFields.Spacing:N0} m");
                DrawInspectorMetric("Cut volume", $"{c.CutVolume:N1} m³");
                DrawInspectorMetric("Max cut", $"{c.MaxCut:F2} m");
                DrawInspectorMetric("Partial fill volume", $"{c.FillVolume:N1} m³");
                DrawInspectorMetric("Max partial fill", $"{c.MaxFill:F2} m");
                DrawInspectorMetric("Exit (X, Z)", DrainagePositionText(c.GetPoint(c.Count - 1)));
            }
            Candidate("Breach (orange)", p.Pure);
            Candidate("Combined (yellow)", p.Mixed);
            EditorGUILayout.LabelField("One-sample-wide level cuts; no graded channel, downstream feasibility, whole-basin connectivity or water balance proven.", EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawTreatmentPath(Func<double, double, Vector2> project)
        {
            if (!_showTreatments || !_showInventory || _treatmentPlan == null || _inventorySelected <= 0) return;
            var p = _treatmentPlan.Get(_inventorySelected);
            void Path(DepressionTreatmentPlan.Candidate c, Color color)
            {
                if (c == null) return;
                var vertices = new Vector3[c.Count];
                for (var i = 0; i < vertices.Length; i++)
                {
                    var point = DrainagePosition(c.GetPoint(i)); var v = project(point.X, point.Z);
                    vertices[i] = new Vector3(v.x, v.y);
                }
                using (new Handles.DrawingScope(color)) Handles.DrawAAPolyLine(3f, vertices);
            }
            Path(p.Pure, new Color(1f, 0.55f, 0.2f));
            Path(p.Mixed, new Color(1f, 0.95f, 0.3f));
        }

        private bool ShowingTreatmentMap => _showInventory && _showTreatments && _showTreatmentMap && _treatmentPreview != null;
    }
}
