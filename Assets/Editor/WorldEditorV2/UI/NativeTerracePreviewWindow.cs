using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.UI
{
    internal sealed class NativeTerracePreviewWindow : EditorWindow
    {
        private static readonly int[] EXTENTS = { 512, 1024, 2048, 4096, 8192 };
        private WorldEditorV2Window _owner;
        private ValleyTerraceProposal _proposal;
        private Func<bool> _isCurrent;
        private NativeTerraceSurface _surface;
        private WorldEdenErosion _eden;
        private RegionalEdenErosion _edenTest;
        private RegionalFloodplainErosion _floodplain;
        internal bool IsFloodplain => _floodplain != null;
        internal bool IsEden => _eden != null || _edenTest != null;
        internal bool IsEdenTest => _edenTest != null;
        private NativeTerrainRefinement _refinement;
        private NativeTerrainRefinement.Settings? _appliedRefinement;
        private float _refinementStrength = NativeTerrainRefinement.Settings.Default.Strength;
        private float _refinementRadius = NativeTerrainRefinement.Settings.Default.Radius;
        private float _refinementDisplacement = NativeTerrainRefinement.Settings.Default.MaximumDisplacement;
        private RefinementMetrics _refinementMetrics;
        private enum PreviewSurface { Original, Reconstructed, Refined }
        private PreviewSurface _view = PreviewSurface.Reconstructed;
        private double _elevationOrigin;
        private PreviewRenderUtility _preview;
        private Material[] _materials;
        private Mesh _originalMesh, _proposedMesh, _refinedMesh;
        private Mesh _referenceMesh;
        private Material _referenceMaterial;
        private float _originalReferenceHeight, _proposedReferenceHeight, _refinedReferenceHeight;
        private int _cell, _extent;
        private bool _frameOnRepaint;
        private float _yaw = 45f, _pitch = 35f, _distance, _radius;
        private Vector3 _target;
        private Bounds _bounds;
        private string _error;
        private Metrics _metrics;
        private string _generation;
        private Vector2 _metricsScroll;
        private float _previewAspect = 1f;

        private sealed class Metrics
        {
            internal int X, Z, Width, Depth, Cells;
            internal long LandVertices, Changed;
            internal double OriginalMin = double.PositiveInfinity, OriginalMax = double.NegativeInfinity;
            internal double ProposedMin = double.PositiveInfinity, ProposedMax = double.NegativeInfinity;
            internal double MaxCut, AllArea, BeforeArea, AfterArea, GainedArea, LostArea;
            internal double TargetMean, RealizedMean, MaxMeanError;
            internal double IntendedArea, IntendedGentleBefore, IntendedGentleAfter;
            internal double IntendedExcessBefore, IntendedExcessAfter, MeanAbsCutError;
        }

        private sealed class RefinementMetrics
        {
            internal long Changed;
            internal double MaxLowering, MaxRaising, MeanAbsChange, AllGentleBefore, AllGentleAfter, GentleLost, GentleGained;
            internal double IntendedGentleBefore, IntendedGentleAfter, MeanBendBefore, MeanBendAfter;
            internal int BendSamples;
        }

        internal static NativeTerracePreviewWindow Open(WorldEditorV2Window owner,
            ValleyTerraceProposal proposal, int cell, Func<bool> isCurrent)
        {
            var window = CreateInstance<NativeTerracePreviewWindow>();
            try
            {
                window._owner = owner; window._proposal = proposal; window._cell = cell;
                window._generation = owner.NativeTerraceGeneration;
                window._isCurrent = isCurrent; window._surface = new NativeTerraceSurface(proposal);
                window._refinement = new NativeTerrainRefinement(window._surface);
                window.titleContent = new GUIContent($"Terrace cell {cell}");
                window.minSize = new Vector2(720f, 480f);
                window.Initialize();
                window.Show();
                return window;
            }
            catch
            {
                window.Close();
                if (window != null) DestroyImmediate(window);
                throw;
            }
        }

        internal static NativeTerracePreviewWindow OpenEden(WorldEditorV2Window owner, WorldEdenErosion result, int cell, Func<bool> isCurrent)
        {
            var window = CreateInstance<NativeTerracePreviewWindow>();
            try
            {
                window._owner = owner; window._eden = result; window._proposal = result.Input.Input;
                window._surface = new NativeTerraceSurface(window._proposal); window._cell = cell;
                window._generation = result.GenerationID; window._isCurrent = isCurrent;
                window.titleContent = new GUIContent($"EDEN cell {cell}"); window.minSize = new Vector2(720f, 480f);
                window.Initialize(); window.Show(); return window;
            }
            catch { window.Close(); if (window != null) DestroyImmediate(window); throw; }
        }

        internal static NativeTerracePreviewWindow OpenEdenTest(WorldEditorV2Window owner,
            RegionalEdenErosion result, Func<bool> isCurrent)
        {
            var window = CreateInstance<NativeTerracePreviewWindow>();
            try
            {
                window._owner = owner; window._edenTest = result; window._proposal = result.Input.Input;
                window._surface = new NativeTerraceSurface(window._proposal); window._cell = result.Cell;
                window._generation = "Temporary regional test"; window._isCurrent = isCurrent;
                window.titleContent = new GUIContent($"EDEN test cell {result.Cell}");
                window.minSize = new Vector2(720f, 480f);
                window.Initialize(); window.Show(); return window;
            }
            catch { window.Close(); if (window != null) DestroyImmediate(window); throw; }
        }

        internal static NativeTerracePreviewWindow OpenFloodplain(WorldEditorV2Window owner,
            RegionalFloodplainErosion result, Func<bool> isCurrent)
        {
            var window = CreateInstance<NativeTerracePreviewWindow>();
            try
            {
                window._owner = owner; window._floodplain = result;
                window._proposal = result.Input.Input.Input;
                window._surface = new NativeTerraceSurface(window._proposal);
                window._cell = result.Cell;
                window._generation = result.Input.GenerationID;
                window._isCurrent = isCurrent;
                window.titleContent = new GUIContent($"Floodplain erosion cell {result.Cell}");
                window.minSize = new Vector2(720f, 480f);
                window.Initialize();
                window.Show();
                return window;
            }
            catch { window.Close(); if (window != null) DestroyImmediate(window); throw; }
        }

        private void Initialize()
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) throw new InvalidOperationException("The URP Lit shader is unavailable. Enable the project's Universal Render Pipeline before opening the terrace preview.");
            _materials = new Material[3];
            var colours = new[] { new Color(.50f, .65f, .43f), new Color(.25f, .49f, .65f), new Color(.64f, .59f, .47f) };
            for (var i = 0; i < _materials.Length; i++)
            {
                _materials[i] = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                _materials[i].SetColor("_BaseColor", colours[i]);
                _materials[i].SetFloat("_Smoothness", .05f);
            }
            _referenceMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _referenceMaterial.SetColor("_BaseColor", new Color(1f, .18f, .05f));
            _referenceMaterial.SetFloat("_Smoothness", .05f);
            _referenceMesh = BuildReferenceMesh();
            _preview = new PreviewRenderUtility();
            _preview.camera.fieldOfView = 40f;
            _preview.camera.orthographic = false;
            _preview.lights[0].intensity = 1.15f;
            _preview.lights[0].transform.rotation = Quaternion.Euler(45f, 35f, 0f);
            _preview.lights[1].intensity = .45f;
            _preview.lights[1].transform.rotation = Quaternion.Euler(340f, 220f, 0f);
            _preview.ambientColor = new Color(.32f, .32f, .32f);
            var spacing = _surface.Grid.Spacing;
            var extent = 512;
            if (1024 / spacing + 1 <= 513) extent = 1024;
            Rebuild(_floodplain != null ? _floodplain.Extent : _edenTest != null ? _edenTest.Extent : extent);
        }

        private static void DestroyMesh(Mesh mesh)
        {
            if (mesh != null) DestroyImmediate(mesh);
        }

        private static Mesh BuildReferenceMesh()
        {
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                mesh.vertices = new[]
                {
                    new Vector3(-.2f, 0f, -.2f), new Vector3(.2f, 0f, -.2f),
                    new Vector3(.2f, 0f, .2f), new Vector3(-.2f, 0f, .2f),
                    new Vector3(-.2f, 2f, -.2f), new Vector3(.2f, 2f, -.2f),
                    new Vector3(.2f, 2f, .2f), new Vector3(-.2f, 2f, .2f)
                };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 7, 6,
                    0, 5, 1, 0, 4, 5, 1, 6, 2, 1, 5, 6,
                    2, 7, 3, 2, 6, 7, 3, 4, 0, 3, 7, 4 };
                mesh.RecalculateNormals(); mesh.RecalculateBounds();
                return mesh;
            }
            catch { DestroyMesh(mesh); throw; }
        }

        private void Rebuild(int extent, NativeTerrainRefinement.Settings? refinement = null)
        {
            var m = _proposal.Input.Input.Morphology; var grid = _surface.Grid;
            var k = TerrainMorphology.CELL_SIZE / grid.Spacing;
            var cellsX = Math.Min(m.Width, extent / TerrainMorphology.CELL_SIZE); var cellsZ = Math.Min(m.Depth, extent / TerrainMorphology.CELL_SIZE);
            var cx0 = Math.Clamp(_cell % m.Width - cellsX / 2, 0, m.Width - cellsX);
            var cz0 = Math.Clamp(_cell / m.Width - cellsZ / 2, 0, m.Depth - cellsZ);
            var x = cx0 * k; var z = cz0 * k; var width = cellsX * k + 1; var depth = cellsZ * k + 1;
            if (_floodplain != null)
            {
                x = _floodplain.X; z = _floodplain.Z;
                width = depth = _floodplain.Side;
                cx0 = x / k; cz0 = z / k;
                cellsX = cellsZ = (width - 1) / k;
            }
            if (_edenTest != null)
            {
                x = _edenTest.X; z = _edenTest.Z;
                width = depth = _edenTest.Side;
                cx0 = x / k; cz0 = z / k;
                cellsX = cellsZ = (width - 1) / k;
            }
            var count = checked(width * depth);
            var original = new float[count]; var proposed = new float[count]; var types = new byte[count];
            var refined = refinement.HasValue ? new float[count] : null;
            if (_floodplain != null) _floodplain.CopyTo(original, proposed, types);
            else if (_edenTest != null) _edenTest.CopyTo(original, proposed, types);
            else if (_eden != null)
            {
                var otherTypes = new byte[count];
                _eden.Input.ReadRegion(x, z, width, depth, original, types);
                _eden.ReadRegion(x, z, width, depth, proposed, otherTypes);
                for (var p = 0; p < count; p++) if (types[p] != otherTypes[p]) throw new InvalidOperationException("EDEN preview classes differ from refinement.");
            }
            else if (refinement.HasValue) _refinement.ReadRegion(x, z, width, depth, refinement.Value, original, proposed, refined, types);
            else if (!IsEden) _surface.ReadRegion(x, z, width, depth, original, proposed, types);
            var metrics = IsEden || IsFloodplain ? new Metrics { X = x, Z = z, Width = width, Depth = depth }
                : Measure(original, proposed, types, x, z, width, depth, cellsX, cellsZ, cx0, cz0, k);
            var refinementMetrics = IsFloodplain ? null
                : IsEden ? MeasureRefinement(original, proposed, types, x, z, width, depth, k)
                : refined == null ? null : MeasureRefinement(proposed, refined, types, x, z, width, depth, k);
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            for (var i = 0; i < count; i++)
            {
                min = Math.Min(min, Math.Min(original[i], proposed[i]));
                max = Math.Max(max, Math.Max(original[i], proposed[i]));
                if (refined != null) { min = Math.Min(min, refined[i]); max = Math.Max(max, refined[i]); }
            }
            var origin = (min + max) * .5d;
            var triangles = new[] { new List<int>(), new List<int>(), new List<int>() };
            for (var j = 0; j < depth - 1; j++)
            for (var i = 0; i < width - 1; i++)
            {
                var a = j * width + i; var b = a + 1; var c = a + width; var d = c + 1;
                AddTriangle(triangles, types, a, c, b);
                AddTriangle(triangles, types, b, c, d);
            }
            Mesh before = null, after = null, refinedMesh = null;
            try
            {
                before = BuildMesh(original, width, depth, grid.Spacing, origin, triangles);
                after = BuildMesh(proposed, width, depth, grid.Spacing, origin, triangles);
                if (refined != null) refinedMesh = BuildMesh(refined, width, depth, grid.Spacing, origin, triangles);
                var bounds = before.bounds; bounds.Encapsulate(after.bounds);
                if (refinedMesh != null) bounds.Encapsulate(refinedMesh.bounds);
                var centre = depth / 2 * width + width / 2;
                var originalHeight = (float)(original[centre] - origin);
                var proposedHeight = (float)(proposed[centre] - origin);
                var refinedHeight = refined == null ? 0f : (float)(refined[centre] - origin);
                var oldBefore = _originalMesh; var oldAfter = _proposedMesh; var oldRefined = _refinedMesh;
                var sameExtent = _originalMesh != null && extent == _extent;
                if (sameExtent) _target.y += (float)(_elevationOrigin - origin);
                _originalMesh = before; _proposedMesh = after; _refinedMesh = refinedMesh; before = after = refinedMesh = null;
                _originalReferenceHeight = originalHeight; _proposedReferenceHeight = proposedHeight;
                _refinedReferenceHeight = refinedHeight; _elevationOrigin = origin;
                _bounds = bounds;
                if (!sameExtent) _target = new Vector3(0f, ReferenceHeight(), 0f);
                _radius = Mathf.Max(1f, bounds.extents.magnitude + Vector3.Distance(bounds.center, _target));
                _metrics = metrics; _refinementMetrics = refinementMetrics; _extent = extent; _error = null;
                _appliedRefinement = refinement;
                if (!sameExtent) _frameOnRepaint = true;
                DestroyMesh(oldBefore); DestroyMesh(oldAfter); DestroyMesh(oldRefined);
            }
            finally { DestroyMesh(before); DestroyMesh(after); DestroyMesh(refinedMesh); }
        }

        private static void AddTriangle(List<int>[] triangles, byte[] types, int a, int b, int c)
        {
            var type = types[a];
            var group = type == types[b] && type == types[c]
                ? type == CoastlineConditionedFields.LAND ? 0 : 1 : 2;
            triangles[group].Add(a); triangles[group].Add(b); triangles[group].Add(c);
        }

        private static Mesh BuildMesh(float[] heights, int width, int depth, int spacing, double origin, List<int>[] triangles)
        {
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            try
            {
                var vertices = new Vector3[heights.Length];
                for (var z = 0; z < depth; z++)
                    for (var x = 0; x < width; x++)
                        vertices[z * width + x] = new Vector3((float)((x - (width - 1) / 2d) * spacing),
                            (float)(heights[z * width + x] - origin), (float)((z - (depth - 1) / 2d) * spacing));
                mesh.vertices = vertices; mesh.subMeshCount = 3;
                for (var i = 0; i < 3; i++) mesh.SetTriangles(triangles[i], i);
                mesh.RecalculateNormals(); mesh.RecalculateBounds();
                return mesh;
            }
            catch { DestroyMesh(mesh); throw; }
        }

        private Metrics Measure(float[] original, float[] proposed, byte[] types, int x, int z,
            int width, int depth, int cellsX, int cellsZ, int cx0, int cz0, int k)
        {
            var result = new Metrics { X = x, Z = z, Width = width, Depth = depth };
            var spacing = _surface.Grid.Spacing; var land = CoastlineConditionedFields.LAND;
            for (var i = 0; i < original.Length; i++)
            {
                if (types[i] != land) continue;
                result.LandVertices++;
                var cut = (double)original[i] - proposed[i];
                if (cut > .001d) result.Changed++;
                result.MaxCut = Math.Max(result.MaxCut, cut);
                result.OriginalMin = Math.Min(result.OriginalMin, original[i]);
                result.OriginalMax = Math.Max(result.OriginalMax, original[i]);
                result.ProposedMin = Math.Min(result.ProposedMin, proposed[i]);
                result.ProposedMax = Math.Max(result.ProposedMax, proposed[i]);
            }
            var triangleArea = spacing * (double)spacing / 2000000d;
            var goal = _proposal.Input.GradePercent;
            var m = _proposal.Input.Input.Morphology;
            void Triangle(int a, int b, int c, int right, bool intended)
            {
                if (types[a] != land || types[b] != land || types[c] != land) return;
                double Slope(float[] heights)
                {
                    var dx = ((double)heights[a] - heights[right]) / spacing;
                    var dz = ((double)heights[b] - heights[right]) / spacing;
                    return 100d * Math.Sqrt(dx * dx + dz * dz);
                }
                var beforeSlope = Slope(original); var afterSlope = Slope(proposed);
                var before = beforeSlope <= goal; var after = afterSlope <= goal;
                result.AllArea += triangleArea;
                if (before) result.BeforeArea += triangleArea;
                if (after) result.AfterArea += triangleArea;
                if (after && !before) result.GainedArea += triangleArea;
                if (before && !after) result.LostArea += triangleArea;
                if (intended)
                {
                    result.IntendedArea += triangleArea;
                    if (before) result.IntendedGentleBefore += triangleArea;
                    if (after) result.IntendedGentleAfter += triangleArea;
                    result.IntendedExcessBefore += triangleArea * Math.Max(0d, beforeSlope - goal);
                    result.IntendedExcessAfter += triangleArea * Math.Max(0d, afterSlope - goal);
                }
            }
            for (var j = 0; j < depth - 1; j++)
            for (var i = 0; i < width - 1; i++)
            {
                var a = j * width + i; var b = a + 1; var c = a + width; var d = c + 1;
                var coarse = ((z + j) / k) * m.Width + (x + i) / k;
                var intended = _surface.IsNativeFloorAt(coarse);
                Triangle(b, c, a, a, intended); Triangle(c, b, d, d, intended);
            }
            if (result.IntendedArea > 0d)
            {
                result.IntendedExcessBefore /= result.IntendedArea;
                result.IntendedExcessAfter /= result.IntendedArea;
            }
            double targetSum = 0d, realizedSum = 0d, totalUnits = 0d, absErrorSum = 0d;
            for (var cz = 0; cz < cellsZ; cz++)
            for (var cx = 0; cx < cellsX; cx++)
            {
                var coarse = (cz0 + cz) * m.Width + cx0 + cx;
                var target = _proposal.CutAt(coarse);
                if (target <= 0d) continue;
                double sum = 0d; long units = 0;
                for (var j = 0; j <= k; j++)
                for (var i = 0; i <= k; i++)
                {
                    var p = (cz * k + j) * width + cx * k + i;
                    if (types[p] != land) continue;
                    var weight = (i == 0 || i == k ? 1 : 2) * (j == 0 || j == k ? 1 : 2);
                    units += weight; sum += weight * ((double)original[p] - proposed[p]);
                }
                if (units == 0) continue;
                var mean = sum / units;
                result.Cells++; totalUnits += units; targetSum += target * units; realizedSum += sum;
                absErrorSum += units * Math.Abs(target - mean);
                result.MaxMeanError = Math.Max(result.MaxMeanError, Math.Abs(target - mean));
            }
            if (totalUnits > 0d)
            { result.TargetMean = targetSum / totalUnits; result.RealizedMean = realizedSum / totalUnits; result.MeanAbsCutError = absErrorSum / totalUnits; }
            return result;
        }

        private RefinementMetrics MeasureRefinement(float[] baseline, float[] refined, byte[] types,
            int x, int z, int width, int depth, int k)
        {
            var result = new RefinementMetrics(); var land = CoastlineConditionedFields.LAND;
            var spacing = _surface.Grid.Spacing; var goal = _proposal.Input.GradePercent;
            var area = spacing * (double)spacing / 2000000d; var m = _proposal.Input.Input.Morphology;
            long landCount = 0; double absChange = 0d;
            for (var p = 0; p < baseline.Length; p++)
            {
                if (types[p] != land) continue;
                var delta = (double)refined[p] - baseline[p]; var magnitude = Math.Abs(delta);
                landCount++; absChange += magnitude; if (magnitude > .001d) result.Changed++;
                result.MaxRaising = Math.Max(result.MaxRaising, delta); result.MaxLowering = Math.Max(result.MaxLowering, -delta);
            }
            if (landCount > 0) result.MeanAbsChange = absChange / landCount;
            bool Gentle(float[] heights, int r, int a, int b)
            {
                var dx = ((double)heights[a] - heights[r]) / spacing; var dz = ((double)heights[b] - heights[r]) / spacing;
                return 100d * Math.Sqrt(dx * dx + dz * dz) <= goal;
            }
            void Triangle(int r, int a, int b, bool intended)
            {
                if (types[r] != land || types[a] != land || types[b] != land) return;
                var before = Gentle(baseline, r, a, b); var after = Gentle(refined, r, a, b);
                if (before) result.AllGentleBefore += area; if (after) result.AllGentleAfter += area;
                if (before && !after) result.GentleLost += area; if (!before && after) result.GentleGained += area;
                if (intended) { if (before) result.IntendedGentleBefore += area; if (after) result.IntendedGentleAfter += area; }
            }
            for (var j = 0; j < depth - 1; j++)
            for (var i = 0; i < width - 1; i++)
            {
                var a = j * width + i; var b = a + 1; var c = a + width; var d = c + 1;
                var intended = _surface.IsNativeFloorAt(((z + j) / k) * m.Width + (x + i) / k);
                Triangle(a, b, c, intended); Triangle(d, c, b, intended);
            }
            if (result.GentleLost != 0d || result.IntendedGentleBefore != result.IntendedGentleAfter)
                throw new InvalidOperationException(IsEden ? "EDEN erosion changed protected gentle terrain or intended floors."
                    : "Refinement changed protected gentle terrain or intended floors.");
            void Bend(int a, int b, int c)
            {
                if (types[a] != land || types[b] != land || types[c] != land
                    || Math.Abs((double)baseline[a] - refined[a]) <= .001d
                    && Math.Abs((double)baseline[b] - refined[b]) <= .001d
                    && Math.Abs((double)baseline[c] - refined[c]) <= .001d) return;
                var scale = spacing * (double)spacing;
                result.MeanBendBefore += Math.Abs((double)baseline[a] - 2d * baseline[b] + baseline[c]) / scale;
                result.MeanBendAfter += Math.Abs((double)refined[a] - 2d * refined[b] + refined[c]) / scale;
                result.BendSamples++;
            }
            for (var j = 0; j < depth; j++)
                for (var i = 1; i < width - 1; i++) { var p = j * width + i; Bend(p - 1, p, p + 1); }
            for (var j = 1; j < depth - 1; j++)
                for (var i = 0; i < width; i++) { var p = j * width + i; Bend(p - width, p, p + width); }
            if (result.BendSamples > 0) { result.MeanBendBefore /= result.BendSamples; result.MeanBendAfter /= result.BendSamples; }
            return result;
        }

        private float ReferenceHeight() => _view == PreviewSurface.Original ? _originalReferenceHeight
            : _view == PreviewSurface.Refined ? _refinedReferenceHeight : _proposedReferenceHeight;

        private void ClearRefinement()
        {
            DestroyMesh(_refinedMesh); _refinedMesh = null; _appliedRefinement = null; _refinementMetrics = null;
            if (_view == PreviewSurface.Refined) _view = PreviewSurface.Reconstructed;
            _bounds = _originalMesh.bounds; _bounds.Encapsulate(_proposedMesh.bounds);
            _radius = Mathf.Max(1f, _bounds.extents.magnitude + Vector3.Distance(_bounds.center, _target));
        }

        private void Update()
        {
            if (_isCurrent != null && (_owner == null || !_isCurrent())) Close();
        }

        private void OnDisable()
        {
            _isCurrent = null; _owner = null; _proposal = null; _surface = null; _refinement = null;
            _eden = null; _edenTest = null; _floodplain = null;
            DestroyMesh(_refinedMesh); _refinedMesh = null; _appliedRefinement = null; _refinementMetrics = null;
            DestroyMesh(_originalMesh); DestroyMesh(_proposedMesh);
            DestroyMesh(_referenceMesh); _referenceMesh = null;
            if (_referenceMaterial != null) DestroyImmediate(_referenceMaterial);
            _referenceMaterial = null;
            _originalMesh = _proposedMesh = null;
            if (_materials != null)
                foreach (var material in _materials) if (material != null) DestroyImmediate(material);
            _materials = null;
            if (_preview != null) { _preview.Cleanup(); _preview = null; }
        }

        private void ResetCamera(float aspect)
        {
            _yaw = 45f; _pitch = 35f;
            _target.y = ReferenceHeight();
            _radius = Mathf.Max(1f, _bounds.extents.magnitude + Vector3.Distance(_bounds.center, _target));
            var vertical = 20f * Mathf.Deg2Rad;
            var horizontal = Mathf.Atan(Mathf.Tan(vertical) * Mathf.Max(.01f, aspect));
            _distance = _radius / Mathf.Sin(Mathf.Min(vertical, horizontal)) * 1.25f;
        }

        private void OnGUI()
        {
            if (_isCurrent == null || _owner == null || !_isCurrent()) { Close(); return; }
            var spacing = _surface.Grid.Spacing;
            var extents = new List<int>(); var labels = new List<string>();
            foreach (var extent in EXTENTS)
                if (extent / spacing + 1 <= 513) { extents.Add(extent); labels.Add($"{extent} m"); }
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            if (_edenTest == null && _floodplain == null)
            {
                var selected = extents.IndexOf(_extent);
                var choice = EditorGUILayout.Popup(selected, labels.ToArray(), EditorStyles.toolbarPopup, GUILayout.Width(100f));
                if (choice != selected && choice >= 0)
                {
                    try { Rebuild(extents[choice], _appliedRefinement); }
                    catch (Exception e) { _error = e.Message; }
                }
            }
            else GUILayout.Label($"{(_floodplain != null ? _floodplain.Extent : _edenTest.Extent)} m (test)", GUILayout.Width(120f));
            _view = (PreviewSurface)GUILayout.Toolbar((int)_view,
                IsFloodplain ? new[] { "EDEN input", "Floodplain cut" }
                : IsEden ? new[] { "Refined input", "EDEN result" }
                : _refinedMesh == null ? new[] { "Original", "Reconstructed" }
                : new[] { "Original", "Reconstructed", "Refined" }, EditorStyles.toolbarButton);
            if (GUILayout.Button("Reset view", EditorStyles.toolbarButton, GUILayout.Width(85f))) ResetCamera(_previewAspect);
            EditorGUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(_error)) EditorGUILayout.HelpBox(_error, MessageType.Error);
            EditorGUILayout.BeginHorizontal();
            var rect = GUILayoutUtility.GetRect(100f, 10000f, 100f, 10000f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            DrawPreview(rect);
            _metricsScroll = EditorGUILayout.BeginScrollView(_metricsScroll, GUILayout.Width(255f));
            DrawMetrics();
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndHorizontal();
        }

        private void DrawPreview(Rect rect)
        {
            var e = Event.current;
            if (rect.Contains(e.mousePosition) && e.type == EventType.MouseDrag && e.button == 0)
            {
                _yaw += e.delta.x * .4f; _pitch = Mathf.Clamp(_pitch - e.delta.y * .4f, -35f, 85f);
                e.Use(); Repaint();
            }
            if (rect.Contains(e.mousePosition) && e.type == EventType.ScrollWheel)
            {
                _distance = Mathf.Clamp(_distance * Mathf.Exp(e.delta.y * .08f), 2f, _radius * 10f);
                e.Use(); Repaint();
            }
            if (e.type != EventType.Repaint || rect.width <= 0f || rect.height <= 0f) return;
            _previewAspect = rect.width / rect.height;
            if (_frameOnRepaint)
            {
                ResetCamera(_previewAspect);
                _frameOnRepaint = false;
            }
            var camera = _preview.camera;
            var rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            camera.transform.rotation = rotation; camera.transform.position = _target - rotation * Vector3.forward * _distance;
            camera.nearClipPlane = Mathf.Max(.05f, _distance - _radius * 2f);
            camera.farClipPlane = _distance + _radius * 3f + 100f;
            var begun = false;
            try
            {
                _preview.BeginPreview(rect, GUIStyle.none); begun = true;
                var mesh = _view == PreviewSurface.Original ? _originalMesh : _view == PreviewSurface.Refined ? _refinedMesh : _proposedMesh;
                for (var i = 0; i < 3; i++) _preview.DrawMesh(mesh, Matrix4x4.identity, _materials[i], i);
                var referenceHeight = ReferenceHeight();
                _preview.DrawMesh(_referenceMesh, Matrix4x4.Translate(new Vector3(0f, referenceHeight, 0f)), _referenceMaterial, 0);
                _preview.Render(true);
            }
            finally { if (begun) _preview.EndAndDrawPreview(rect); }
        }

        private void DrawMetrics()
        {
            var m = _metrics; var grid = _surface.Grid;
            if (IsFloodplain)
            {
                var r = _floodplain;
                EditorGUILayout.LabelField($"Selected cell {_cell}", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("EDEN generation", _generation);
                EditorGUILayout.LabelField($"Floodplain P <= {TerrainContours.FLOODPLAIN_POSITION:F2}; {grid.Spacing} m spacing");
                EditorGUILayout.LabelField($"Footprint / eligible: {r.FootprintSamples:N0} / {r.EligibleSamples:N0}");
                EditorGUILayout.LabelField($"Changed vertices: {r.ChangedSamples:N0}");
                EditorGUILayout.LabelField($"Mean / maximum cut: {r.MeanCut:F3} / {r.MaximumCut:F3} m");
                EditorGUILayout.LabelField($"Limited ceiling samples: {r.LimitedSamples:N0}");
                EditorGUILayout.LabelField($"Interior grade violations: {r.BeforeGradeViolations:N0} to {r.AfterGradeViolations:N0} / {r.GradeEdges:N0}",
                    EditorStyles.wordWrappedLabel);
                EditorGUILayout.HelpBox("Temporary cut-only surface. No terrain raised or water generated. "
                    + "Narrow regions and constrained grades may remain unresolved.", MessageType.None);
                return;
            }
            if (IsEden)
            {
                var r = _refinementMetrics;
                EditorGUILayout.LabelField($"Selected cell {_cell}", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("Refinement generation", (_edenTest != null ? _edenTest.Input : _eden.Input).GenerationID);
                EditorGUILayout.LabelField("EDEN generation", _generation);
                var s = _edenTest != null ? _edenTest.Applied : _eden.Applied;
                EditorGUILayout.LabelField($"Seed {s.Solver.Seed}; {s.Solver.ParticlePercent}% particles; spacing {grid.Spacing} m; extent {_extent} m", EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField($"Changed land vertices: {r.Changed:N0}");
                EditorGUILayout.LabelField($"Mean / max lower / raise: {r.MeanAbsChange:F3} / {r.MaxLowering:F3} / {r.MaxRaising:F3} m", EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField($"Gentle before / after: {r.AllGentleBefore:F3} / {r.AllGentleAfter:F3} km²", EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField(r.BendSamples == 0 ? "Mean curvature: N/A" : $"Mean curvature: {r.MeanBendBefore:F5} / {r.MeanBendAfter:F5} 1/m");
                EditorGUILayout.HelpBox(_edenTest != null ? "Temporary regional result; no world checkpoint written."
                    : "Saved heightfields; no GPU dispatch in preview.", MessageType.None);
                return;
            }
            EditorGUILayout.LabelField($"Selected cell {_cell}", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Applied generation", _generation);
            EditorGUILayout.LabelField($"Cut {_proposal.MaximumCut:F0} m; transition {_proposal.TransitionPercent:F1}%");
            EditorGUILayout.LabelField($"Inland width {_proposal.MinimumWidth} m; grade {_proposal.Input.GradePercent:F1}%");
            EditorGUILayout.LabelField($"Sample spacing: {grid.Spacing} m");
            EditorGUILayout.LabelField("Orange marker: 2 m tall");
            EditorGUILayout.LabelField($"X: {grid.MinX + m.X * (double)grid.Spacing:N0} to {grid.MinX + (m.X + m.Width - 1) * (double)grid.Spacing:N0} m");
            EditorGUILayout.LabelField($"Z: {grid.MinZ + m.Z * (double)grid.Spacing:N0} to {grid.MinZ + (m.Z + m.Depth - 1) * (double)grid.Spacing:N0} m");
            EditorGUILayout.Space();
            EditorGUILayout.LabelField($"Land vertices: {m.LandVertices:N0}");
            EditorGUILayout.LabelField($"Changed vertices: {m.Changed:N0}");
            EditorGUILayout.LabelField($"Largest realized cut: {m.MaxCut:F2} m");
            if (m.LandVertices != 0)
            {
                EditorGUILayout.LabelField($"Original land: {m.OriginalMin:F1} to {m.OriginalMax:F1} m");
                EditorGUILayout.LabelField($"Reconstructed: {m.ProposedMin:F1} to {m.ProposedMax:F1} m");
            }
            EditorGUILayout.Space();
            EditorGUILayout.LabelField($"All-land triangles: {m.AllArea:F3} km²");
            EditorGUILayout.LabelField($"Gentle before / after: {m.BeforeArea:F3} / {m.AfterArea:F3} km²");
            EditorGUILayout.LabelField($"Gentle gained / lost: {m.GainedArea:F3} / {m.LostArea:F3} km²");
            EditorGUILayout.LabelField($"Native triangle slope goal: {_proposal.Input.GradePercent:F1}%");
            EditorGUILayout.LabelField(m.IntendedArea == 0d ? "Intended floor area: N/A" : $"Intended floor area: {m.IntendedArea:F3} km²");
            EditorGUILayout.LabelField(m.IntendedArea == 0d ? "Intended gentle before / after: N/A" : $"Intended gentle: {m.IntendedGentleBefore:F3} / {m.IntendedGentleAfter:F3} km²");
            EditorGUILayout.LabelField(m.IntendedArea == 0d ? "Mean floor slope excess: N/A" : $"Floor slope excess: {m.IntendedExcessBefore:F2} / {m.IntendedExcessAfter:F2} pp");
            EditorGUILayout.Space();
            EditorGUILayout.LabelField($"Assessed modified cells: {m.Cells:N0}");
            EditorGUILayout.LabelField(m.Cells == 0 ? "Mean cut transfer: N/A" : $"Mean target / realized: {m.TargetMean:F2} / {m.RealizedMean:F2} m");
            EditorGUILayout.LabelField(m.Cells == 0 ? "Weighted mean absolute cut error: N/A" : $"Weighted mean absolute cut error: {m.MeanAbsCutError:F2} m");
            EditorGUILayout.LabelField(m.Cells == 0 ? "Maximum mean error: N/A" : $"Maximum mean error: {m.MaxMeanError:F2} m");
            EditorGUILayout.Space();
            EditorGUILayout.HelpBox("Constrained elevation fitting. Protected and zero-cut cells and water are fixed; intended floors are fitted to continuous elevation and native slope targets. Native grade and mean cuts are measured, not guaranteed.", MessageType.None);
            EditorGUILayout.LabelField("Green-grey: land; blue: water-class terrain; tan: mixed", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("Blue shows terrain geometry, not a water surface.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Geometric refinement", EditorStyles.boldLabel);
            _refinementStrength = EditorGUILayout.Slider("Refinement strength", _refinementStrength, 0f, 1f);
            _refinementRadius = EditorGUILayout.Slider("Refinement radius (m)", _refinementRadius, 8f, 32f);
            _refinementDisplacement = EditorGUILayout.Slider("Maximum refinement displacement (m)", _refinementDisplacement, 0f, 8f);
            EditorGUILayout.LabelField("Transitions only; gentle terrain, intended floors, coastlines and protected relief are fixed. Refinement is not erosion.", EditorStyles.wordWrappedMiniLabel);
            if (_appliedRefinement.HasValue)
            {
                var applied = _appliedRefinement.Value;
                EditorGUILayout.LabelField($"Applied: {applied.Strength:F2}, {applied.Radius:F1} m, {applied.MaximumDisplacement:F1} m");
                if (applied.Strength != _refinementStrength || applied.Radius != _refinementRadius || applied.MaximumDisplacement != _refinementDisplacement)
                    EditorGUILayout.LabelField("Draft differs from applied refinement.", EditorStyles.wordWrappedMiniLabel);
            }
            if (GUILayout.Button(_appliedRefinement.HasValue ? "Rebuild refinement" : "Apply refinement"))
            {
                try
                {
                    var settings = new NativeTerrainRefinement.Settings(_refinementStrength, _refinementRadius, _refinementDisplacement);
                    Rebuild(_extent, settings); _view = PreviewSurface.Refined;
                }
                catch (Exception e) { _error = e.Message; }
            }
            if (_appliedRefinement.HasValue && GUILayout.Button("Clear refinement")) ClearRefinement();
            if (_refinementMetrics != null)
            {
                var r = _refinementMetrics;
                EditorGUILayout.LabelField("Reconstructed → refined", EditorStyles.boldLabel);
                EditorGUILayout.LabelField($"Changed land vertices: {r.Changed:N0}");
                EditorGUILayout.LabelField($"Mean absolute change: {r.MeanAbsChange:F3} m");
                EditorGUILayout.LabelField($"Max lowering / raising: {r.MaxLowering:F3} / {r.MaxRaising:F3} m");
                EditorGUILayout.LabelField($"Gentle before / after: {r.AllGentleBefore:F3} / {r.AllGentleAfter:F3} km²");
                EditorGUILayout.LabelField($"Gentle gained / lost: {r.GentleGained:F3} / {r.GentleLost:F3} km²");
                EditorGUILayout.LabelField($"Intended gentle before / after: {r.IntendedGentleBefore:F3} / {r.IntendedGentleAfter:F3} km²");
                EditorGUILayout.LabelField(r.BendSamples == 0 ? "Mean curvature magnitude: N/A"
                    : $"Mean curvature: {r.MeanBendBefore:F5} / {r.MeanBendAfter:F5} 1/m");
                if (r.Changed == 0) EditorGUILayout.LabelField("No measurable change in this region.", EditorStyles.wordWrappedMiniLabel);
            }
        }
    }
}
