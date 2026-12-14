using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private const int INVENTORY_PAGE_SIZE = 12;
        private static readonly string[] INVENTORY_FILTERS = { "All reviews", "Minor pit", "Coastal / steep",
            "Substantial basin", "Other drainage" };
        private static readonly string[] INVENTORY_SORTS = { "Area descending", "Maximum depth descending",
            "Mean depth descending", "Fill volume descending", "Max member accumulation descending", "ID ascending" };
        private DepressionInventory _depressionInventory;
        private bool _inventoryPending, _showInventory;
        private string _inventoryError;
        private int _inventoryFilter, _inventorySort, _inventoryPage, _inventorySelected;
        private float _inventoryMinArea, _inventoryMinDepth;
        private bool _inventoryNearOcean, _inventoryNearLake, _inventorySteep;
        private readonly List<int> _inventoryMatches = new();
        private Texture2D _inventoryRegion;
        private Rect _inventoryRegionBounds;
        private bool _inventoryRegionClipped;

        private bool InventoryCurrent => HydrologyCurrent && _depressionInventory != null
            && ReferenceEquals(_depressionInventory.Input, _drainageFields);

        private void ReleaseInventoryRegion()
        {
            if (_inventoryRegion != null) DestroyImmediate(_inventoryRegion);
            _inventoryRegion = null;
            _inventoryRegionBounds = default;
            _inventoryRegionClipped = false;
        }

        private void ReleaseDepressionInventory()
        {
            ReleaseTreatments();
            ReleaseInventoryRegion();
            _depressionInventory = null;
            _inventoryMatches.Clear();
            _inventorySelected = _inventoryPage = 0;
            _inventoryError = null;
        }

        private void QueueDepressionInventory()
        {
            if (IsBusy || !HydrologyCurrent || _checkpoints == null
                || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var input = _drainageFields;
            var token = ++_actionToken;
            _inventoryPending = true;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                try
                {
                    if (!_inventoryPending || !HydrologyCurrent || !ReferenceEquals(input, _drainageFields)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    using var checkpoint = Checkpoints.Begin(WorldPipelineCheckpoints.INVENTORY);
                    var inventory = DepressionInventory.Build(input);
                    checkpoint.Commit(inventory.WriteCheckpoint);
                    ReleaseDepressionInventory();
                    _depressionInventory = inventory;
                    OpenTreatmentOverrides();
                    RefreshInventoryMatches();
                    CheckpointPublished();
                }
                catch (Exception exception) { _inventoryError = exception.Message; }
                finally
                {
                    EditorUtility.ClearProgressBar();
                    _inventoryPending = false;
                    Repaint();
                }
            };
        }

        private void RefreshInventoryMatches()
        {
            _inventoryMatches.Clear();
            _inventoryPage = 0;
            var inventory = _depressionInventory;
            if (inventory == null) return;
            var input = inventory.Input;
            for (var id = 1; id <= inventory.Count; id++)
            {
                var e = inventory.Get(id);
                if (!MatchesTreatment(id) || _inventoryFilter != 0 && (int)e.Review(input) != _inventoryFilter - 1
                    || e.Area(input) < _inventoryMinArea || e.Depression.MaxDepth < _inventoryMinDepth
                    || _inventoryNearOcean && !e.NearOcean(input.Input.Spacing)
                    || _inventoryNearLake && !e.NearLake(input.Input.Spacing)
                    || _inventorySteep && !e.Steep) continue;
                _inventoryMatches.Add(id);
            }

            double Key(DepressionInventory.Entry e) => _inventorySort switch
            {
                0 => e.Area(input),
                1 => e.Depression.MaxDepth,
                2 => e.MeanDepth(input),
                3 => e.Volume,
                4 => e.MaxMemberArea,
                _ => 0d
            };
            _inventoryMatches.Sort((a, b) =>
            {
                var cmp = Key(inventory.Get(b)).CompareTo(Key(inventory.Get(a)));
                return cmp != 0 ? cmp : a.CompareTo(b);
            });
        }

        private void SelectInventoryDepression(int id)
        {
            if (_depressionInventory == null || id < 1 || id > _depressionInventory.Count) return;
            ReleaseInventoryRegion();
            _inventorySelected = id;
            _inventoryError = null;
        }

        private void InspectInventoryRegion()
        {
            if (IsBusy || !InventoryCurrent || _inventorySelected == 0 || _viewport == null) return;
            var inventory = _depressionInventory;
            var entry = inventory.Get(_inventorySelected);
            var input = inventory.Input;
            var grid = input.Input;
            Texture2D texture = null;
            try
            {
                // Inspect an exact canonical rectangle around the selected
                // basin, capped at 1024 samples per axis. Large basins are
                // cropped about their representative spill, never resampled.
                var b = entry.Bounds;
                const int PAD = 8, LIMIT = 1024;
                var x0 = Math.Max(0, b.xMin - PAD);
                var z0 = Math.Max(0, b.yMin - PAD);
                var x1 = Math.Min(grid.Width, b.xMax + PAD);
                var z1 = Math.Min(grid.Depth, b.yMax + PAD);
                var spillX = entry.Depression.Spill % grid.Width;
                var spillZ = entry.Depression.Spill / grid.Width;
                if (x1 - x0 > LIMIT)
                {
                    x0 = Math.Clamp(spillX - LIMIT / 2, x0, x1 - LIMIT);
                    x1 = x0 + LIMIT;
                }
                if (z1 - z0 > LIMIT)
                {
                    z0 = Math.Clamp(spillZ - LIMIT / 2, z0, z1 - LIMIT);
                    z1 = z0 + LIMIT;
                }
                var w = x1 - x0;
                var d = z1 - z0;
                var count = checked(w * d);
                var labels = new int[count];
                var heights = new float[count];
                var types = new byte[count];
                input.ReadDepressionLabels(x0, z0, w, d, labels);
                grid.ReadRegion(x0, z0, w, d, heights, types);
                var pixels = new Color32[count];
                var low = float.PositiveInfinity;
                var high = float.NegativeInfinity;
                for (var i = 0; i < count; i++)
                    if (types[i] == CoastlineConditionedFields.LAND)
                    {
                        low = Math.Min(low, heights[i]);
                        high = Math.Max(high, heights[i]);
                    }
                var range = Math.Max(1f, high - low);
                for (var i = 0; i < count; i++)
                {
                    if (types[i] == CoastlineConditionedFields.OCEAN) pixels[i] = new Color32(38, 65, 92, 255);
                    else if (types[i] == CoastlineConditionedFields.INLAND_WATER) pixels[i] = new Color32(75, 120, 166, 255);
                    else
                    {
                        var v = Mathf.Clamp01((heights[i] - low) / range);
                        var shade = (byte)Mathf.RoundToInt(65f + 150f * v);
                        pixels[i] = labels[i] == entry.ID ? new Color32(255, 164, 64, 255)
                            : labels[i] != 0 ? new Color32(124, 101, 83, 255)
                            : new Color32(shade, shade, shade, 255);
                    }
                }
                texture = new Texture2D(w, d, TextureFormat.RGBA32, false, true)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                texture.SetPixels32(pixels);
                texture.Apply(false, true);
                var bounds = new Rect((float)(grid.MinX + x0 * (double)grid.Spacing),
                    (float)(grid.MinZ + z0 * (double)grid.Spacing),
                    (w - 1) * grid.Spacing, (d - 1) * grid.Spacing);
                ReleaseInventoryRegion();
                _inventoryRegion = texture;
                texture = null;
                _inventoryRegionBounds = bounds;
                _inventoryRegionClipped = b.xMin < x0 || b.xMax > x1 || b.yMin < z0 || b.yMax > z1;
                _hydrologyView = 5;
                _viewport.RestoreCheckpointView(bounds.center.x, bounds.center.y,
                    Math.Max(0.125d, Math.Max(bounds.width, bounds.height) / 400d));
                _needsFrame = false;
                _inventoryError = null;
                Repaint();
            }
            catch (Exception exception) { _inventoryError = exception.Message; }
            finally { if (texture != null) DestroyImmediate(texture); }
        }

        private Texture2D InventoryRegionalPreview => HydrologyStage && _showInventory && !ShowingTreatmentMap && _hydrologyView == 5
            ? _inventoryRegion : null;

        private void DrawInventoryBounds(Func<double, double, Vector2> project)
        {
            if (!_showInventory || _hydrologyView != 5 || _depressionInventory == null || _inventorySelected == 0) return;
            var e = _depressionInventory.Get(_inventorySelected);
            var grid = _depressionInventory.Input.Input;
            var b = e.Bounds;
            var a = project(grid.MinX + b.xMin * (double)grid.Spacing, grid.MinZ + b.yMin * (double)grid.Spacing);
            var c = project(grid.MinX + (b.xMax - 1) * (double)grid.Spacing,
                grid.MinZ + (b.yMax - 1) * (double)grid.Spacing);
            var s = project(grid.MinX + (e.Depression.Spill % grid.Width) * (double)grid.Spacing,
                grid.MinZ + (e.Depression.Spill / grid.Width) * (double)grid.Spacing);
            using (new Handles.DrawingScope(new Color(1f, 0.65f, 0.25f)))
            {
                Handles.DrawAAPolyLine(2f, new Vector3(a.x, a.y), new Vector3(c.x, a.y),
                    new Vector3(c.x, c.y), new Vector3(a.x, c.y), new Vector3(a.x, a.y));
                Handles.DrawSolidDisc(s, Vector3.forward, 5f);
            }
        }

        private void DrawDepressionInventoryControls()
        {
            DrawInspectorHeading("Depression inventory");
            _showInventory = EditorGUILayout.Foldout(_showInventory, "Review depressions", true);
            if (!_showInventory) return;
            using (new EditorGUI.DisabledScope(IsBusy || !HydrologyCurrent || _checkpoints == null
                || EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button(_depressionInventory == null ? "Build inventory" : "Rebuild inventory"))
                    QueueDepressionInventory();
            if (!string.IsNullOrEmpty(_inventoryError)) EditorGUILayout.HelpBox(_inventoryError, MessageType.Warning);
            var inv = _depressionInventory;
            if (inv == null) return;
            if (!InventoryCurrent) EditorGUILayout.HelpBox("Inventory belongs to stale drainage.", MessageType.Warning);
            var input = inv.Input;
            DrawInspectorMetric("Inventory records", inv.Count.ToString("N0"));
            DrawInspectorMetric("Inventory build", $"{inv.Seconds:F2} s");
            DrawTreatmentControls();
            EditorGUILayout.LabelField("Advisory only. Minor ≤4096 m² and ≤2 m depth; coastal / steep ≤10000 m² and near ocean or ≥35°; substantial ≥0.1 km² and ≥5 m. Coastal / steep takes priority. No category creates water.",
                EditorStyles.wordWrappedMiniLabel);
            EditorGUI.BeginChangeCheck();
            _inventoryFilter = EditorGUILayout.Popup("Review", _inventoryFilter, INVENTORY_FILTERS);
            _inventorySort = EditorGUILayout.Popup("Sort", _inventorySort, INVENTORY_SORTS);
            _inventoryMinArea = Mathf.Max(0f, EditorGUILayout.FloatField("Min area (m²)", _inventoryMinArea));
            _inventoryMinDepth = Mathf.Max(0f, EditorGUILayout.FloatField("Min max depth (m)", _inventoryMinDepth));
            if (!float.IsFinite(_inventoryMinArea)) _inventoryMinArea = 0f;
            if (!float.IsFinite(_inventoryMinDepth)) _inventoryMinDepth = 0f;
            _inventoryNearOcean = EditorGUILayout.ToggleLeft("Within 256 m of ocean (grid L1)", _inventoryNearOcean);
            _inventoryNearLake = EditorGUILayout.ToggleLeft("Within 256 m of inland water (grid L1)", _inventoryNearLake);
            _inventorySteep = EditorGUILayout.ToggleLeft("Local slope ≥35°", _inventorySteep);
            if (EditorGUI.EndChangeCheck()) RefreshInventoryMatches();
            var pages = Math.Max(1, (_inventoryMatches.Count + INVENTORY_PAGE_SIZE - 1) / INVENTORY_PAGE_SIZE);
            DrawInspectorMetric("Matching", _inventoryMatches.Count.ToString("N0"));
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(_inventoryPage == 0))
                    if (GUILayout.Button("Previous")) _inventoryPage--;
                GUILayout.Label($"{_inventoryPage + 1}/{pages}", EditorStyles.miniLabel);
                using (new EditorGUI.DisabledScope(_inventoryPage + 1 >= pages))
                    if (GUILayout.Button("Next")) _inventoryPage++;
            }
            for (var i = _inventoryPage * INVENTORY_PAGE_SIZE;
                i < Math.Min(_inventoryMatches.Count, (_inventoryPage + 1) * INVENTORY_PAGE_SIZE); i++)
            {
                var e = inv.Get(_inventoryMatches[i]);
                if (GUILayout.Button($"#{e.ID}  {e.Area(input):N0} m²  {e.Depression.MaxDepth:F2} m",
                    e.ID == _inventorySelected ? EditorStyles.miniButtonMid : EditorStyles.miniButton))
                    SelectInventoryDepression(e.ID);
            }
            if (_drainageSelection >= 0 && _drainageSample.Depression > 0
                && GUILayout.Button("Review clicked depression"))
                SelectInventoryDepression(_drainageSample.Depression);
            if (_inventorySelected == 0) return;
            var selected = inv.Get(_inventorySelected);
            var dep = selected.Depression;
            DrawInspectorHeading($"Depression #{selected.ID}");
            DrawInspectorMetric("Review", DepressionInventory.ReviewName(selected.Review(input)));
            DrawInspectorMetric("Area", $"{selected.Area(input):N0} m²");
            DrawInspectorMetric("Samples", dep.Samples.ToString("N0"));
            DrawInspectorMetric("Mean depth", $"{selected.MeanDepth(input):F3} m");
            DrawInspectorMetric("Maximum depth", $"{dep.MaxDepth:F3} m");
            DrawInspectorMetric("Fill volume", $"{selected.Volume:N0} m³");
            DrawInspectorMetric("Analytical spill level", $"{dep.Level:F2} m");
            DrawInspectorMetric("Spill (X, Z)", DrainagePositionText(dep.Spill));
            DrawInspectorMetric("Spill receiver", DrainagePositionText(dep.Receiver));
            DrawInspectorMetric("Max member accumulation", $"{input.AreaSquareMetres(selected.MaxMemberArea) / 1000000d:N6} km²");
            string Distance(int steps) => steps == int.MaxValue ? ">256 m / absent" : $"{steps * input.Input.Spacing:N0} m";
            DrawInspectorMetric("Nearest ocean (grid L1)", Distance(selected.OceanSteps));
            DrawInspectorMetric("Nearest inland water (grid L1)", Distance(selected.LakeSteps));
            DrawInspectorMetric("Steepest local land edge", $"{selected.SlopeDegrees:F1}°");
            DrawSelectedTreatment(selected.ID);
            EditorGUILayout.LabelField("Max member accumulation is not total unique upstream area. Local slope includes member-to-land edges, not water-bed drops. Water proximity is truncated Manhattan distance between samples.",
                EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUI.DisabledScope(IsBusy || !InventoryCurrent || EditorApplication.isPlayingOrWillChangePlaymode))
                if (GUILayout.Button("Inspect canonical region")) InspectInventoryRegion();
            if (_inventoryRegion != null)
            {
                EditorGUILayout.LabelField(_inventoryRegionClipped ? "Region cropped about spill (1024 sample cap)."
                    : "Selected depression and local surroundings.", EditorStyles.wordWrappedMiniLabel);
                DrawSidebarMarker(new Color32(255, 164, 64, 255), "Selected depression", _inspectorContentWidth);
                DrawSidebarMarker(new Color32(124, 101, 83, 255), "Other depressions", _inspectorContentWidth);
                if (GUILayout.Button("Hide regional view")) ReleaseInventoryRegion();
            }
            if (GUILayout.Button("Clear review selection"))
            {
                _inventorySelected = 0;
                ReleaseInventoryRegion();
            }
        }
    }
}
