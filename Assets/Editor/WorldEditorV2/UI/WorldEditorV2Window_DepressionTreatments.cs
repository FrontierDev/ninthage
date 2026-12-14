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
        private bool _treatmentPending, _showTreatmentMap, _showTreatmentParameters, _showCandidateDetails;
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
            ReleaseLocalConditioning();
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
            DrawInspectorHeading("3. Treatment proposals");
            DrawInspectorMetric("State", _treatmentPlan == null ? "Not analysed" : TreatmentCurrent ? "Current" : "Stale");
            if (!string.IsNullOrEmpty(_treatmentOverrideError)) EditorGUILayout.HelpBox(_treatmentOverrideError, MessageType.Error);
            if (!string.IsNullOrEmpty(_treatmentError)) EditorGUILayout.HelpBox(_treatmentError, MessageType.Warning);
            if (_treatmentOverrides == null)
            {
                if (_depressionInventory == null)
                    HydrologyCaption("Build the inventory first.");
                else using (new EditorGUI.DisabledScope(IsBusy || !InventoryCurrent))
                    if (HydrologyButton("Retry opening treatment overrides")) OpenTreatmentOverrides();
                return;
            }
            DrawInspectorMetric("Explicit overrides", _treatmentOverrides.Count.ToString("N0"));
            var s = _treatmentSettings;
            using (new EditorGUI.DisabledScope(IsBusy || !InventoryCurrent || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                _showTreatmentParameters = EditorGUILayout.Foldout(_showTreatmentParameters, "Treatment parameters", true);
                if (_showTreatmentParameters)
                {
                    HydrologyCaption("Local conditioning");
                    var fill = HydrologySlider("Maximum local fill (m)", s.FillDepth, 0f, 5f);
                    var smallArea = HydrologySlider("Maximum local pit area (m²)", s.SmallArea, 1024f, 10000f);
                    var sensitive = HydrologySlider("Soft-protected delta (m)", s.SensitiveDepth, 0f, 1f);
                    HydrologyCaption("Regional breach search");
                    var cut = HydrologySlider("Maximum cut (m)", s.CutDepth, 1f, 100f);
                    var length = HydrologySlider("Maximum path (m)", s.Length, 32f, 2048f);
                    var ratio = HydrologySlider("Cut + fill / full fill", s.Ratio, 0.05f, 1f);
                    var budget = HydrologyIntSlider("Regional budget (million cells)", s.BudgetMillions, 64, 1024);
                    _treatmentSettings = new DepressionTreatmentPlan.Settings(fill, cut, length, ratio, smallArea, sensitive, budget);
                    HydrologyCaption("Micro pass: up to 1024 m², three-edge notches. Existing water, immediately adjacent land and world edges remain protected.");
                }
                using (new EditorGUI.DisabledScope(_featureDocument == null || HasFeatureDraft || _checkpoints == null))
                    if (HydrologyButton(_treatmentPlan == null ? "Analyse treatments" : "Reanalyse treatments")) QueueTreatments();
            }
            if (_featureDocument == null) HydrologyCaption("Open the feature document first; an empty document is valid.");
            else if (HasFeatureDraft) HydrologyCaption("Save or cancel the feature draft first.");
            if (_treatmentPlan != null && !TreatmentCurrent)
                HydrologyCaption("Parameters or authoring changed. Previous proposals remain until reanalysis.");
            if (_treatmentPlan != null && HydrologyButton("View treatment diagnostics"))
            {
                _inspectorTab = 1;
                _hydrologyDiagnosticPage = 1;
                ResetInspectorScroll();
            }
        }

        private void DrawProposalFilter()
        {
            if (_treatmentPlan == null) return;
            var labels = new string[_treatmentCounts.Length + 1];
            labels[0] = "All proposals";
            for (var i = 0; i < _treatmentCounts.Length; i++)
                labels[i + 1] = $"{DecisionName((DepressionTreatmentPlan.Decision)i)} ({_treatmentCounts[i]:N0})";
            var filter = HydrologyPopup("Treatment", _treatmentFilter, labels);
            if (filter != _treatmentFilter)
            {
                _treatmentFilter = filter;
                RefreshInventoryMatches();
            }
        }

        private void DrawTreatmentDiagnostics()
        {
            DrawInspectorHeading("Treatment summary");
            if (_treatmentPlan == null)
            {
                HydrologyCaption("Analyse treatments in Setup first.");
                return;
            }
            DrawInspectorMetric("State", TreatmentCurrent ? "Current" : "Stale");
            if (!TreatmentCurrent) EditorGUILayout.HelpBox("These statistics describe the previous applied proposals.", MessageType.Warning);
            DrawInspectorMetric("Analysis + overview", $"{_treatmentPlan.Seconds:F2} s");
            DrawInspectorMetric("Search-limited records", _treatmentLimited.ToString("N0"));
            DrawInspectorMetric("Unmatched breach points", _treatmentPlan.UnmatchedBreaches.ToString("N0"));
            DrawInspectorHeading("Proposals by treatment");
            for (var i = 0; i < _treatmentCounts.Length; i++)
            {
                var kind = (DepressionTreatmentPlan.Decision)i;
                DrawSidebarMarker(DepressionTreatmentPlan.Colour(kind),
                    $"{DecisionName(kind)} ({_treatmentCounts[i]:N0})", _inspectorContentWidth);
            }
            DrawInspectorHeading("Local cleanup and search");
            DrawCleanupDiagnostics(_treatmentPlan);
            _showAppliedTreatmentSettings = EditorGUILayout.Foldout(_showAppliedTreatmentSettings, "Applied parameters", true);
            if (_showAppliedTreatmentSettings)
            {
                var a = _treatmentPlan.Applied;
                DrawInspectorMetric("Maximum local fill", $"{a.FillDepth:F2} m");
                DrawInspectorMetric("Maximum cut", $"{a.CutDepth:F2} m");
                DrawInspectorMetric("Maximum path", $"{a.Length:N0} m");
                DrawInspectorMetric("Cut+fill / full fill", $"{a.Ratio:F2}");
                DrawInspectorMetric("Maximum local pit area", $"{a.SmallArea:N0} m²");
                DrawInspectorMetric("Soft-protected delta", $"{a.SensitiveDepth:F2} m");
                DrawInspectorMetric("Regional budget", $"{a.BudgetMillions:N0} M cells");
            }
        }

        private bool _showAppliedTreatmentSettings;
        private bool _showCleanupSizes, _showCleanupLimits, _showCleanupCoverage;

        private void DrawCleanupDiagnostics(DepressionTreatmentPlan plan)
        {
            var summary = plan.Summary;
            DrawInspectorMetric("Regional charged cells",
                $"{plan.ChargedCells / 1000000d:N2} / {plan.Applied.BudgetMillions:N0} M");
            DrawInspectorMetric("Local fill proposals", summary.LocalFills.ToString("N0"));
            DrawInspectorMetric("Soft-context local fills", summary.SensitiveFills.ToString("N0"));
            DrawInspectorMetric("Local notch proposals", summary.LocalNotches.ToString("N0"));
            DrawInspectorMetric("Micro pits needing review", summary.MicroDeferred.ToString("N0"));
            _showCleanupSizes = EditorGUILayout.Foldout(_showCleanupSizes, "Unresolved by size", true);
            if (_showCleanupSizes)
            {
                var sizeNames = new[] { "≤64 m²", "64–1024 m²", "1024–10000 m²", ">10000 m²" };
                for (var i = 0; i < sizeNames.Length; i++)
                {
                    var all = summary.BySize(i);
                    var unresolved = summary.Unresolved(i);
                    DrawInspectorHeading(sizeNames[i]);
                    DrawInspectorMetric("Unresolved / total", $"{unresolved.Count:N0} / {all.Count:N0}");
                    DrawInspectorMetric("Unresolved member area", $"{unresolved.Area / 1000000d:N4} / {all.Area / 1000000d:N4} km²");
                    DrawInspectorMetric("Unresolved full-fill volume", $"{unresolved.FillVolume:N0} / {all.FillVolume:N0} m³");
                }
            }
            _showCleanupLimits = EditorGUILayout.Foldout(_showCleanupLimits, "Regional search limits", true);
            if (_showCleanupLimits)
            {
                DrawInspectorMetric("Budget exhausted", summary.LimitCount(0).ToString("N0"));
                DrawInspectorMetric("Region cap", summary.LimitCount(1).ToString("N0"));
                DrawInspectorMetric("Path length / repetition", summary.LimitCount(2).ToString("N0"));
                DrawInspectorMetric("Waypoint beyond search", summary.LimitCount(3).ToString("N0"));
                EditorGUILayout.LabelField("Limit counts can overlap. Micro pits deferred by policy are not regional budget failures.",
                    EditorStyles.wordWrappedMiniLabel);
            }
            _showCleanupCoverage = EditorGUILayout.Foldout(_showCleanupCoverage, "Area and volume by treatment", true);
            if (_showCleanupCoverage)
            {
                for (var i = 0; i <= (int)DepressionTreatmentPlan.Decision.PreserveDryBasin; i++)
                {
                    var kind = (DepressionTreatmentPlan.Decision)i;
                    var t = summary.ByDecision(kind);
                    EditorGUILayout.LabelField(DecisionName(kind), EditorStyles.miniBoldLabel);
                    DrawInspectorMetric("Member area", $"{t.Area / 1000000d:N4} km²");
                    DrawInspectorMetric("Original full-fill volume", $"{t.FillVolume:N0} m³");
                }
                EditorGUILayout.LabelField("Area and volume describe the original depression members, not applied corrections or predicted lake extent.",
                    EditorStyles.wordWrappedMiniLabel);
            }
        }

        private bool MatchesTreatment(int id) => _treatmentFilter == 0 || _treatmentPlan == null
            || (int)_treatmentPlan.Get(id).Kind == _treatmentFilter - 1;

        private void DrawSelectedTreatment(int id)
        {
            if (_treatmentOverrides == null) return;
            DrawInspectorHeading("Treatment intent");
            var intent = _treatmentOverrides.Get(id);
            using (new EditorGUI.DisabledScope(IsBusy || !InventoryCurrent || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                var next = (DepressionTreatmentIntent)HydrologyPopup("Treatment override", (int)intent, TREATMENT_INTENTS);
                if (next != intent)
                    try { _treatmentOverrides.Set(id, next); _treatmentError = null; }
                    catch (Exception e) { _treatmentError = e.Message; }
            }
            if (_treatmentPlan == null)
            {
                HydrologyCaption("No treatment proposal yet. Analyse in Setup.");
                return;
            }
            if (!TreatmentCurrent) HydrologyCaption("Proposal shown below is stale.");
            if (_treatmentOverrides.Get(id) != DepressionTreatmentIntent.Automatic)
                HydrologyCaption("Saved override is specific to the current drainage-data fingerprint.");
            var p = _treatmentPlan.Get(id);
            DrawInspectorMetric("Proposal", DecisionName(p.Kind));
            DrawInspectorMetric("Reason", p.Why.ToString());
            DrawInspectorMetric("Search", p.Search.ToString());
            if (p.Limits != DepressionTreatmentPlan.LimitKind.None)
                DrawInspectorMetric("Regional limits", p.Limits.ToString());
            if (p.Why == DepressionTreatmentPlan.Reason.MicroNeedsReview)
                EditorGUILayout.LabelField("Micro review found no admissible economical local treatment. Set Drain only if you intend a regional breach search; it does not bypass the regional protection caps.",
                    EditorStyles.wordWrappedMiniLabel);
            if (p.Why == DepressionTreatmentPlan.Reason.LocalFill)
            {
                HydrologyCaption("Proposed full fill equals the original fill volume and maximum depth above.");
            }
            DrawInspectorMetric("Authored polygon", p.PolygonFlags == 3 ? "Conflict" : p.PolygonFlags == 1 ? "Lake" : p.PolygonFlags == 2 ? "Closed" : "None");
            DrawInspectorMetric("Required breach", p.Waypoint == -2 ? "Conflicting points" : p.Waypoint < 0
                ? "None" : DrainagePositionText(p.Waypoint));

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
            if (p.Pure == null && p.Mixed == null) return;
            _showCandidateDetails = EditorGUILayout.Foldout(_showCandidateDetails, "Breach / combined candidates", true);
            if (_showCandidateDetails)
            {
                Candidate("Breach (orange)", p.Pure);
                Candidate("Combined (yellow)", p.Mixed);
                HydrologyCaption("One-sample-wide level cuts; no graded channel, downstream feasibility, whole-basin connectivity or water balance proven.");
            }
        }

        private void DrawTreatmentPath(Func<double, double, Vector2> project)
        {
            if (_treatmentPlan == null || _inventorySelected <= 0
                || (!ShowingTreatmentMap && _hydrologyView != 5)) return;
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

        private bool ShowingTreatmentMap => _showTreatmentMap && _treatmentPreview != null;
    }
}
