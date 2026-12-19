using System;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] HYDROLOGY_VIEWS = { "Resampled elevation", "Contributing area",
            "Depression fill depth", "Flow direction", "Outlet catchments", "Filled depression IDs" };
        private DrainageFields _drainageFields;
        private Texture2D[] _drainageViews;
        private bool _hydrologyPending;
        private string _hydrologyError;
        private int _hydrologyView = 1, _drainageSelection = -1;
        private DrainageFields.Sample _drainageSample;
        private DrainageFields.DepressionRecord _drainageDepression;
        private byte _drainageOutlet;
        private float _drainageBase;

        private bool HydrologyStage => _selectedStage == PipelineStage.Hydrology;
        private bool HydrologyCurrent => LandformCurrent && _drainageFields != null
            && ReferenceEquals(_drainageFields.Input, _landformFields);
        private Texture2D HydrologyMapPreview => ShowingMorphology ? _conditioningViews[0]
            : ShowingValleys ? _conditioningViews[0]
            : ShowingRunoffMap ? _runoffViews[_runoffView]
            : ShowingConditionedMap ? _conditioningViews[_conditioningView]
            : ShowingTreatmentMap ? _treatmentPreview
            : _drainageViews != null && _hydrologyView > 0
            ? _drainageViews[_hydrologyView - 1] : _landformPreview != null ? _landformPreview : _resampledPreview != null ? _resampledPreview : _reconstructedPreview;
        private bool CanInspectHydrology => HydrologyStage && HydrologyCurrent && !IsBusy
            && !EditorApplication.isPlayingOrWillChangePlaymode;

        private static void DestroyDrainageViews(Texture2D[] views)
        {
            if (views == null) return;
            foreach (var view in views)
                if (view != null) DestroyImmediate(view);
        }

        private static Texture2D[] CreateDrainageViews(DrainageFields result, Color32[][] pixels)
        {
            var views = new Texture2D[DrainageFields.VIEW_COUNT];
            try
            {
                for (var i = 0; i < views.Length; i++)
                {
                    var texture = new Texture2D(result.Input.PreviewWidth, result.Input.PreviewDepth, TextureFormat.RGBA32, false, true)
                    {
                        hideFlags = HideFlags.HideAndDontSave,
                        filterMode = FilterMode.Point,
                        wrapMode = TextureWrapMode.Clamp
                    };
                    views[i] = texture;
                    texture.SetPixels32(pixels[i]);
                    texture.Apply(false, true);
                }
                return views;
            }
            catch
            {
                DestroyDrainageViews(views);
                throw;
            }
        }

        private void ReleaseHydrology()
        {
            ReleaseDepressionInventory();
            DestroyDrainageViews(_drainageViews);
            _drainageViews = null;
            _drainageFields = null;
            _drainageSelection = -1;
            _hydrologyError = null;
        }

        private void QueueHydrology()
        {
            if (IsBusy || !LandformCurrent || EditorApplication.isPlayingOrWillChangePlaymode
                || DrainageFields.AdmissionError(_landformFields) != null) return;
            var input = _landformFields;
            var token = ++_actionToken;
            _hydrologyPending = true;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                Texture2D[] views = null;
                try
                {
                    if (!_hydrologyPending || !LandformCurrent || !ReferenceEquals(_landformFields, input)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    using var checkpoint = Checkpoints.Begin(WorldPipelineCheckpoints.HYDROLOGY);
                    var result = DrainageFields.Build(input, checkpoint.DirectoryPath, out var pixels);
                    if (EditorUtility.DisplayCancelableProgressBar("Global drainage analysis", "Create map views", 0.995f))
                        throw new OperationCanceledException("Drainage analysis canceled.");
                    views = CreateDrainageViews(result, pixels);
                    checkpoint.Commit(result.WriteCheckpoint);
                    ReleaseHydrology();
                    _drainageFields = result;
                    _drainageViews = views;
                    views = null;
                    _hydrologyView = 1;
                    CheckpointPublished();
                }
                catch (Exception exception) { _hydrologyError = exception.Message; }
                finally
                {
                    DestroyDrainageViews(views);
                    EditorUtility.ClearProgressBar();
                    _hydrologyPending = false;
                    Repaint();
                }
            };
        }

        private TerrainFeaturePosition DrainagePosition(int index)
        {
            var input = _drainageFields.Input;
            return new TerrainFeaturePosition(input.MinX + (index % input.Width) * (double)input.Spacing,
                input.MinZ + (index / input.Width) * (double)input.Spacing);
        }

        private string DrainagePositionText(int index)
        {
            var p = DrainagePosition(index);
            return $"{p.X:F0}, {p.Z:F0} m";
        }

        private void HydrologyClick(double x, double z, double metresPerPoint)
        {
            if (!CanInspectHydrology) return;
            if (ShowingMorphology)
            {
                InspectMorphology(x, z);
                if (ShowingTerrainContours)
                {
                    _hydrologyControlPage = 2;
                    ResetInspectorScroll();
                    Repaint();
                }
                return;
            }
            if (ShowingValleys) { InspectValley(x, z, metresPerPoint); return; }
            if (ShowingRunoffMap) { InspectRunoffSample(x, z); return; }
            if (ShowingConditionedMap)
            {
                InspectConditionedSample(x, z);
                return;
            }
            var result = _drainageFields;
            var input = result.Input;
            var u = (int)Math.Clamp(Math.Floor((x - input.MinX) / input.Spacing + 0.5d), 0d, input.Width - 1d);
            var v = (int)Math.Clamp(Math.Floor((z - input.MinZ) / input.Spacing + 0.5d), 0d, input.Depth - 1d);
            var index = v * input.Width + u;
            try
            {
                var sample = result.ReadSample(index);
                var dep = sample.Depression > 0 ? result.ReadDepression(sample.Depression) : default;
                var outlet = sample.Catchment > 0 ? result.ReadSample(sample.Catchment - 1).Direction : sample.Direction;
                var heights = new float[1];
                var types = new byte[1];
                input.ReadRegion(u, v, 1, 1, heights, types);
                _drainageSelection = index;
                _drainageSample = sample;
                _drainageDepression = dep;
                _drainageOutlet = outlet;
                _drainageBase = heights[0];
                _hydrologyError = null;
            }
            catch (Exception exception) { _hydrologyError = exception.Message; }
            Repaint();
        }

        private void DrawHydrologyOverlay(Func<double, double, Vector2> project)
        {
            if (ShowingMorphology) { DrawMorphologyMarker(project); return; }
            if (ShowingValleys)
            {
                if (_selectedValleySample >= 0)
                {
                    var point = DrainagePosition(_selectedValleySample); var p = project(point.X, point.Z);
                    if (float.IsFinite(p.x) && float.IsFinite(p.y))
                    {
                        using (new Handles.DrawingScope(Color.white)) Handles.DrawSolidDisc(p, Vector3.forward, 4f);
                        GUI.Label(new Rect(p.x + 8f, p.y - 10f, 130f, 20f), $"Valley {_selectedValleyID}", EditorStyles.whiteMiniLabel);
                    }
                }
                return;
            }
            if (ShowingRunoffMap)
            {
                if (_runoffSample >= 0)
                {
                    var position = DrainagePosition(_runoffSample); var p = project(position.X, position.Z);
                    if (float.IsFinite(p.x) && float.IsFinite(p.y))
                    {
                        using (new Handles.DrawingScope(Color.white)) Handles.DrawSolidDisc(p, Vector3.forward, 4f);
                        GUI.Label(new Rect(p.x + 8f, p.y - 10f, 130f, 20f), "Runoff sample", EditorStyles.whiteMiniLabel);
                    }
                }
                return;
            }
            // Original depression / spill / outlet overlays refer to the
            // old graph and must not be drawn over the new analysis.
            if (ShowingConditionedMap)
            {
                if (_conditioningSample >= 0)
                {
                    var position = DrainagePosition(_conditioningSample);
                    var p = project(position.X, position.Z);
                    if (float.IsFinite(p.x) && float.IsFinite(p.y))
                    {
                        using (new Handles.DrawingScope(Color.white))
                            Handles.DrawSolidDisc(p, Vector3.forward, 4f);
                        GUI.Label(new Rect(p.x + 8f, p.y - 10f, 130f, 20f), "Comparison sample", EditorStyles.whiteMiniLabel);
                    }
                }
                return;
            }
            DrawInventoryBounds(project);
            DrawTreatmentPath(project);
            if (_drainageFields == null || _drainageSelection < 0) return;
            void Marker(int index, string label, Color colour)
            {
                var position = DrainagePosition(index);
                var p = project(position.X, position.Z);
                if (!float.IsFinite(p.x) || !float.IsFinite(p.y)) return;
                using (new Handles.DrawingScope(new Color(0.06f, 0.08f, 0.1f, 0.95f)))
                    Handles.DrawSolidDisc(p, Vector3.forward, 7f);
                using (new Handles.DrawingScope(colour))
                    Handles.DrawSolidDisc(p, Vector3.forward, 4f);
                GUI.Label(new Rect(p.x + 8f, p.y - 10f, 100f, 20f), label, EditorStyles.whiteMiniLabel);
            }
            if (_drainageSample.Catchment > 0)
                Marker(_drainageSample.Catchment - 1, "Outlet", new Color(0.25f, 0.85f, 1f));
            if (_drainageSample.Depression > 0)
                Marker(_drainageDepression.Spill, "Spill", new Color(1f, 0.64f, 0.22f));
            Marker(_drainageSelection, "Sample", Color.white);
        }

        private const int SETUP_DRAINAGE = 0, SETUP_TREATMENTS = 1, SETUP_CONDITIONING = 2,
            SETUP_RUNOFF = 3, SETUP_VALLEYS = 4, SETUP_MORPHOLOGY = 5,
            SETUP_COASTAL = 6, SETUP_CONTOURS = 7, SETUP_EXPANSION = 8, SETUP_TERRACES = 9;

        private static readonly string[] HYDROLOGY_SETUP_GROUPS =
        {
            "1. Drainage / depression inventory", "2. Depression treatments",
            "3. Local conditioning", "4. Climate-weighted runoff",
            "5. Valley identification", "6. Terrain morphology",
            "7. Coastal morphology", "8. Terrain contours",
            "9. Expansion assessment", "10. Terraced surface"
        };

        private int _hydrologySetupGroup = SETUP_DRAINAGE;

        private static readonly string[] HYDROLOGY_CONTROL_PAGES = { "Setup", "Review", "Sample" };
        private static readonly string[] HYDROLOGY_DIAGNOSTIC_PAGES = { "Drainage", "Treatments" };
        private int _hydrologyControlPage, _hydrologyDiagnosticPage;
        private bool _showHydrologyLegend, _showDrainageOutlets, _showFlatDiagnostics;

        private bool HydrologyButton(string label)
            => GUILayout.Button(label, GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));

        private void HydrologyCaption(string value)
            => EditorGUILayout.LabelField(value, EditorStyles.wordWrappedMiniLabel,
                GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));

        private int HydrologyPopup(string label, int value, string[] options)
        {
            HydrologyCaption(label);
            return EditorGUILayout.Popup(value, options, GUILayout.Width(_inspectorContentWidth));
        }

        // Put labels above sliders rather than competing with the slider
        // and numeric field in the narrow inspector column.
        private float HydrologySlider(string label, float value, float min, float max)
        {
            HydrologyCaption(label);
            var fieldWidth = EditorGUIUtility.fieldWidth;
            try
            {
                EditorGUIUtility.fieldWidth = 56f;
                return EditorGUILayout.Slider(value, min, max, GUILayout.Width(_inspectorContentWidth));
            }
            finally { EditorGUIUtility.fieldWidth = fieldWidth; }
        }

        private int HydrologyIntSlider(string label, int value, int min, int max)
        {
            HydrologyCaption(label);
            var fieldWidth = EditorGUIUtility.fieldWidth;
            try
            {
                EditorGUIUtility.fieldWidth = 56f;
                return EditorGUILayout.IntSlider(value, min, max, GUILayout.Width(_inspectorContentWidth));
            }
            finally { EditorGUIUtility.fieldWidth = fieldWidth; }
        }

        private void DrawHydrologyInspectorNavigation(float width)
        {
            if (_drainageFields != null) DrawCombinedHydrologyMapSelector(width);

            if (ShowingTerrainContours) DrawContourViewNavigation(width);
            else if (ShowingMorphology) DrawMorphologyMapNavigation(width);

            if (_inspectorTab == 0)
            {
                var selected = GUILayout.Toolbar(_hydrologyControlPage, HYDROLOGY_CONTROL_PAGES,
                    GUILayout.Width(width));
                if (selected != _hydrologyControlPage)
                {
                    _hydrologyControlPage = selected;
                    ResetInspectorScroll();
                }
                if (_hydrologyControlPage == 0)
                {
                    var next = EditorGUILayout.Popup(_hydrologySetupGroup, HYDROLOGY_SETUP_GROUPS,
                        GUILayout.Width(width));
                    if (next != _hydrologySetupGroup)
                    {
                        _hydrologySetupGroup = next;
                        ResetInspectorScroll();
                    }
                }
                return;
            }

            if (ShowingTerrainContours) return; // diagnostics directly belongs to contour result
            var diagnostic = GUILayout.Toolbar(_hydrologyDiagnosticPage, HYDROLOGY_DIAGNOSTIC_PAGES,
                GUILayout.Width(width));
            if (diagnostic == _hydrologyDiagnosticPage) return;
            _hydrologyDiagnosticPage = diagnostic;
            ResetInspectorScroll();
        }

        private void DrawHydrologyControls()
        {
            switch (_hydrologyControlPage)
            {
                case 0:
                    DrawHydrologySetup();
                    break;
                case 1:
                    DrawHydrologyLegend();
                    if (ShowingTerrainContours)
                        DrawContourReview();
                    else if (ShowingMorphology)
                        DrawMorphologyReview();
                    else if (ShowingValleys || ShowingRunoffMap || ShowingConditionedMap)
                        HydrologyCaption("Click the map to inspect a sample, then use Sample.");
                    else
                        DrawDepressionInventoryControls();
                    break;
                case 2:
                    DrawHydrologyLegend();
                    DrawHydrologySample();
                    break;
            }
        }

        private void DrawDrainageSetup()
        {
            HydrologyCaption("Analyse drainage, build the inventory, then propose treatments. No elevations or water classes are changed.");
            DrawInspectorHeading("1. Drainage");
            var admission = DrainageFields.AdmissionError(_landformFields);
            DrawInspectorMetric("State", _drainageFields == null ? "Not analysed" : HydrologyCurrent ? "Current" : "Stale");
            if (!LandformCurrent) HydrologyCaption("Apply current landform enhancement after resampling.");
            if (admission != null) EditorGUILayout.HelpBox(admission, MessageType.Warning);
            if (_landformFields != null)
            {
                DrawInspectorMetric("Canonical samples", _landformFields.SampleCount.ToString("N0"));
                DrawInspectorMetric("Estimated working set", $"{DrainageFields.EstimatedWorkingBytes(_landformFields) / (1024d * 1024d * 1024d):F2} GiB");
            }
            using (new EditorGUI.DisabledScope(IsBusy || !LandformCurrent || admission != null
                || _checkpoints == null || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(_drainageFields == null ? "Analyse drainage" : "Reanalyse drainage")) QueueHydrology();

            DrawInspectorHeading("2. Depression inventory");
            DrawInspectorMetric("State", _depressionInventory == null ? "Not built" : InventoryCurrent ? "Current" : "Stale");
            if (!string.IsNullOrEmpty(_inventoryError)) EditorGUILayout.HelpBox(_inventoryError, MessageType.Warning);
            using (new EditorGUI.DisabledScope(IsBusy || !HydrologyCurrent || _checkpoints == null
                || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton(_depressionInventory == null ? "Build inventory" : "Rebuild inventory"))
                    QueueDepressionInventory();
        }

        private void DrawHydrologySetup()
        {
            switch (_hydrologySetupGroup)
            {
                case SETUP_DRAINAGE: DrawDrainageSetup(); break;
                case SETUP_TREATMENTS: DrawTreatmentControls(); break;
                case SETUP_CONDITIONING: DrawConditioningControls(); break;
                case SETUP_RUNOFF: DrawRunoffControls(); break;
                case SETUP_VALLEYS: DrawValleyControls(); break;
                case SETUP_MORPHOLOGY: DrawMorphologyControls(); break;
                case SETUP_COASTAL: DrawCoastalMorphologyControls(); break;
                case SETUP_CONTOURS: DrawContourControls(); break;
                case SETUP_EXPANSION: DrawExpansionControls(); break;
                case SETUP_TERRACES: DrawTerraceControls(); break;
            }
        }

        private void DrawHydrologyLegend()
        {
            if (ShowingMorphology) { DrawMorphologyLegend(); return; }
            if (ShowingValleys) { DrawValleyLegend(); return; }
            if (ShowingRunoffMap)
            {
                HydrologyCaption(RUNOFF_MAPS[_runoffView]);
                HydrologyCaption(_runoffView == 0 ? "Dark to cyan: logarithmic index?km?." : "Dark to orange: logarithmic missing climate km?.");
                HydrologyCaption("Blue backgrounds are water. Max-pooled overview; click for exact values. Incomplete coverage is not measured zero.");
                return;
            }
            if (ShowingConditionedMap)
            {
                HydrologyCaption(CONDITIONING_MAPS[_conditioningView] + (ConditioningCurrent ? "" : " (stale)"));
                if (_conditioningView == 1) HydrologyCaption("Green: raised; orange: lowered. Strongest absolute change per preview footprint.");
                else if (_conditioningView >= 2) HydrologyCaption("Analytical drainage of conditioned terrain; no new water levels or lake classes.");
                return;
            }
            if (_drainageFields == null) return;
            _showHydrologyLegend = EditorGUILayout.Foldout(_showHydrologyLegend, "Map legend", true);
            if (!_showHydrologyLegend) return;
            if (ShowingTreatmentMap)
            {
                for (var i = 0; i <= (int)DepressionTreatmentPlan.Decision.PreserveDryBasin; i++)
                {
                    var kind = (DepressionTreatmentPlan.Decision)i;
                    DrawSidebarMarker(DepressionTreatmentPlan.Colour(kind), DecisionName(kind), _inspectorContentWidth);
                }
                HydrologyCaption("Largest depression per preview footprint; nearest water class may hide small pits.");
                if (!TreatmentCurrent) HydrologyCaption("Displayed proposals are stale.");
                return;
            }
            if (InventoryRegionalPreview != null)
            {
                DrawSidebarMarker(new Color32(255, 164, 64, 255), "Selected depression", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(124, 101, 83, 255), "Other depressions", _inspectorContentWidth);
                HydrologyCaption(_inventoryRegionClipped ? "Canonical crop around spill." : "Canonical regional view.");
                return;
            }
            var result = _drainageFields;
            switch (_hydrologyView)
            {
                case 1:
                    DrawSidebarMarker(new Color32(32, 44, 37, 255), "Small contributing area", _inspectorContentWidth);
                    DrawSidebarMarker(new Color32(98, 231, 245, 255),
                        $"{result.AreaSquareMetres(result.MaxAreaUnits) / 1000000d:N2} km² maximum", _inspectorContentWidth);
                    EditorGUILayout.LabelField("Log colour; maximum area per preview footprint. Potential drainage, not discharge.", EditorStyles.wordWrappedMiniLabel);
                    break;
                case 2:
                    DrawSidebarMarker(new Color32(32, 44, 37, 255), "No analytical filling", _inspectorContentWidth);
                    DrawSidebarMarker(new Color32(255, 154, 62, 255), $"{result.MaxDepth:F2} m maximum", _inspectorContentWidth);
                    EditorGUILayout.LabelField("Maximum depth per preview footprint; square-root scaling.", EditorStyles.wordWrappedMiniLabel);
                    break;
                case 3:
                    for (byte k = 0; k < 8; k++)
                        DrawSidebarMarker(Color.HSVToRGB(k / 8f, 0.75f, 0.9f), DrainageFields.DirectionName(k), _inspectorContentWidth);
                    DrawSidebarMarker(new Color32(20, 220, 245, 255), "Ocean outlet", _inspectorContentWidth);
                    DrawSidebarMarker(new Color32(205, 155, 255, 255), "Inland-water outlet", _inspectorContentWidth);
                    DrawSidebarMarker(new Color32(255, 220, 110, 255), "World-edge outlet", _inspectorContentWidth);
                    break;
                case 4:
                    EditorGUILayout.LabelField("One label per terminal land sample, not water body. Colours are categorical.", EditorStyles.wordWrappedMiniLabel);
                    break;
                case 5:
                    EditorGUILayout.LabelField("Connected raised samples with the same fill level; not nested depressions.", EditorStyles.wordWrappedMiniLabel);
                    break;
            }
            if (_hydrologyView > 0)
                EditorGUILayout.LabelField("Water background uses nearest canonical class; small coastal channels may be hidden.", EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawHydrologySample()
        {
            if (ShowingMorphology) { DrawMorphologySample(); return; }
            if (ShowingValleys) { DrawValleySample(); return; }
            if (ShowingRunoffMap) { DrawRunoffSample(); return; }
            if (ShowingConditionedMap)
            {
                DrawConditioningSample();
                return;
            }
            DrawInspectorHeading("Canonical sample");
            var result = _drainageFields;
            if (result == null)
            {
                EditorGUILayout.LabelField("Analyse drainage in Setup first.", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            if (!HydrologyCurrent)
                EditorGUILayout.HelpBox("Sample belongs to stale drainage.", MessageType.Warning);
            EditorGUILayout.LabelField("Click map to inspect actual grid values, not the overview pixel.", EditorStyles.wordWrappedMiniLabel);
            if (_drainageSelection < 0) return;
            var sample = _drainageSample;
            DrawInspectorMetric("Position (X, Z)", DrainagePositionText(_drainageSelection));
            DrawInspectorMetric("Base elevation / bed", $"{_drainageBase:F2} m");
            DrawInspectorMetric("Receiver", DrainageFields.DirectionName(sample.Direction));
            if (DrainageFields.IsLand(sample.Direction))
            {
                DrawInspectorMetric("Analytical elevation", $"{sample.Filled:F2} m");
                DrawInspectorMetric("Fill depth", $"{sample.Depth:F3} m");
                DrawInspectorMetric("Contributing area", $"{result.AreaSquareMetres(sample.AreaUnits) / 1000000d:N6} km²");
                DrawInspectorMetric("Catchment ID", sample.Catchment.ToString());
                DrawInspectorMetric("Outlet (X, Z)", DrainagePositionText(sample.Catchment - 1));
                DrawInspectorMetric("Terminal kind", DrainageFields.DirectionName(_drainageOutlet));
                DrawInspectorMetric("Depression ID", sample.Depression == 0 ? "None" : sample.Depression.ToString());
                if (sample.Depression > 0)
                {
                    var dep = _drainageDepression;
                    DrawInspectorMetric("Spill (X, Z)", DrainagePositionText(dep.Spill));
                    DrawInspectorMetric("Spill receiver (X, Z)", DrainagePositionText(dep.Receiver));
                    DrawInspectorMetric("Analytical spill level", $"{dep.Level:F2} m");
                    DrawInspectorMetric("Depression max depth", $"{dep.MaxDepth:F2} m");
                    DrawInspectorMetric("Depression area", $"{result.AreaSquareMetres(dep.AreaUnits) / 1000000d:N6} km²");
                }
            }
            else EditorGUILayout.LabelField("Water excluded from land flow; bed is not a water surface.", EditorStyles.wordWrappedMiniLabel);
            if (_depressionInventory != null && sample.Depression > 0
                && sample.Depression <= _depressionInventory.Count)
            {
                if (HydrologyButton("Review this depression"))
                {
                    _hydrologyControlPage = 1;
                    SelectInventoryDepression(sample.Depression);
                }
            }
            if (HydrologyButton("Clear sample")) _drainageSelection = -1;

        }

        private void DrawHydrologyDiagnostics()
        {
            if (ShowingTerrainContours)
            {
                DrawContourDiagnostics();
                return;
            }
            if (_hydrologyDiagnosticPage == 0) DrawDrainageDiagnostics();
            else
            {
                DrawConditioningDiagnostics();
                DrawTreatmentDiagnostics();
                DrawRunoffDiagnostics();
                DrawValleyDiagnostics();
                DrawMorphologyDiagnostics();
            }
        }

        private void DrawDrainageDiagnostics()
        {
            DrawInspectorHeading("Drainage summary");
            var r = _drainageFields;
            if (r == null)
            {
                EditorGUILayout.LabelField("No applied drainage analysis.", EditorStyles.wordWrappedLabel);
                return;
            }
            string Area(ulong units) => $"{r.AreaSquareMetres(units) / 1000000d:N3} km²";
            DrawInspectorMetric("State", HydrologyCurrent ? "Current" : "Stale");
            DrawInspectorMetric("Spacing", $"{r.Input.Spacing} m");
            DrawInspectorMetric("Filled depressions", r.DepressionCount.ToString("N0"));
            DrawInspectorMetric("Analytically raised samples", r.RaisedSamples.ToString("N0"));
            DrawInspectorMetric("Maximum fill depth", $"{r.MaxDepth:F2} m");
            DrawInspectorMetric("Analytical fill volume", $"{r.FillVolume:N0} m³");
            DrawInspectorMetric("Total contributing land", Area(r.LandAreaUnits));
            DrawInspectorMetric("Max contributing area", Area(r.MaxAreaUnits));
            DrawInspectorMetric("Analysis + payload + overview", $"{r.BuildSeconds:F2} s");
            DrawInspectorMetric("Drainage payload", $"{r.PayloadBytes / (1024d * 1024d):N1} MiB");
            if (_depressionInventory != null)
            {
                DrawInspectorMetric("Inventory records", _depressionInventory.Count.ToString("N0"));
                DrawInspectorMetric("Inventory build", $"{_depressionInventory.Seconds:F2} s");
                DrawInspectorMetric("Inventory", InventoryCurrent ? "Current" : "Stale");
            }

            _showDrainageOutlets = EditorGUILayout.Foldout(_showDrainageOutlets, "Outlet distribution", true);
            if (_showDrainageOutlets)
            {
                DrawInspectorMetric("Ocean terminal cells", r.OceanOutlets.ToString("N0"));
                DrawInspectorMetric("Inland-water terminal cells", r.LakeOutlets.ToString("N0"));
                DrawInspectorMetric("World-edge terminal cells", r.EdgeOutlets.ToString("N0"));
                DrawInspectorMetric("To ocean shores", Area(r.OceanAreaUnits));
                DrawInspectorMetric("To inland water", Area(r.LakeAreaUnits));
                DrawInspectorMetric("To world edges", Area(r.EdgeAreaUnits));
                DrawInspectorMetric("Area conservation", "Exact quarter-cell units");
            }

            _showFlatDiagnostics = EditorGUILayout.Foldout(_showFlatDiagnostics, "Flat drainage resolution", true);
            if (_showFlatDiagnostics)
            {
                DrawInspectorMetric("Flat-routed land samples", r.FlatSamples.ToString("N0"));
                DrawInspectorMetric("Raised flat samples", r.RaisedFlatSamples.ToString("N0"));
                DrawInspectorMetric("Unraised flat samples", (r.FlatSamples - r.RaisedFlatSamples).ToString("N0"));
                DrawInspectorMetric("Different from flood parent", r.ChangedFlatSamples.ToString("N0"));
                DrawInspectorMetric("No higher flat boundary", r.NoHigherFlatSamples.ToString("N0"));
                DrawInspectorMetric("Max graph distance to exit", $"{r.MaxFlatDistance:N0} steps");
                DrawInspectorMetric("Direction resolution", $"{r.DirectionSeconds:F2} s");
                DrawInspectorMetric("Topology + accumulation", $"{r.TopologySeconds:F2} s");
                EditorGUILayout.LabelField("Flat distances are graph steps, not physical channel lengths. A changed direction is not proof of improved morphology. Filled depressions remain analytical candidates, not lakes.",
                    EditorStyles.wordWrappedMiniLabel);
            }
            EditorGUILayout.LabelField("Timing excludes texture upload and checkpoint seal/verification. Fill volume is geometric, not actual water volume.", EditorStyles.wordWrappedMiniLabel);
        }

    }
}
