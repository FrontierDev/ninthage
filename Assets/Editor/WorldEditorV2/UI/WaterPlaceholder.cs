using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.TerrainTools;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// Shows water bodies in the Scene view before they are baked onto the tiles: a solid, blank surface at the water level that
    /// the terrain hides wherever it is higher, and a line where the two meet on every open tile. The surface is drawn straight
    /// into the Scene view's cameras, so nothing is added to any scene or saved. A body that is already baked as it stands is
    /// left to its real water.
    /// </summary>
    internal sealed class WaterPlaceholder : IDisposable
    {
        private const string SHADER = "Universal Render Pipeline/Unlit";
        private const float LIFT = 0.02f;         // metres above the level, so a baked surface at the same height doesn't flicker through
        private const float LINE_LIFT = 0.05f;    // metres above the level, so the ground doesn't break the line up
        private const float LINE_WIDTH = 5f;      // pixels
        private static readonly Color SurfaceColour = new(0.62f, 0.8f, 0.9f, 1f);
        private static readonly Color LineColour = new(1f, 0.42f, 0.05f, 1f);
        private static readonly Color HiddenLineColour = new(1f, 0.42f, 0.05f, 0.25f);

        private sealed class Surface
        {
            internal float Level;
            internal Vector2[] Outline;
            internal List<RiverPoint> Course;   // a river's, else null
            internal Vector3 Centre;         // where the mesh is drawn; its vertices are relative to this
            internal Mesh Mesh;
            internal List<Vector3[]> Line;   // null until worked out for the terrain as it is
        }

        private readonly Dictionary<int, Surface> _surfaces = new();   // by body ID
        private readonly Material _material;

        internal WaterPlaceholder()
        {
            var shader = Shader.Find(SHADER);
            if (shader != null)
            {
                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                _material.SetColor("_BaseColor", SurfaceColour);
                _material.SetFloat("_Cull", (float)CullMode.Off);
            }
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;
            TerrainCallbacks.heightmapChanged += OnHeightsChanged;
            EditorSceneManager.sceneOpened += OnSceneOpened;
            EditorSceneManager.sceneClosed += OnSceneClosed;
            Undo.undoRedoPerformed += ForgetLines;
        }

        public void Dispose()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            TerrainCallbacks.heightmapChanged -= OnHeightsChanged;
            EditorSceneManager.sceneOpened -= OnSceneOpened;
            EditorSceneManager.sceneClosed -= OnSceneClosed;
            Undo.undoRedoPerformed -= ForgetLines;
            Show(null, null);
            if (_material != null) UnityEngine.Object.DestroyImmediate(_material);
        }

        /// <summary>
        /// Shows every body of <paramref name="document"/> that differs from the one baked on the tiles
        /// (<paramref name="applied"/>, null when none is), and drops the rest. Only changed bodies are rebuilt.
        /// A river's bed is not cut yet, so its surface is laid over <paramref name="ground"/>; without that, rivers are left out.
        /// </summary>
        internal void Show(WaterDocument document, WaterDocument applied, WaterGround ground = null)
        {
            var stale = new HashSet<int>(_surfaces.Keys);
            if (document != null)
                foreach (var body in document.Bodies)
                {
                    if (body.Kind == WaterKind.Marsh) continue;   // its pools are only known once it is printed
                    var baked = applied?.Find(body.ID);
                    if (body.Kind == WaterKind.River)
                    {
                        if (ground == null || body.Course.Count < 2 || baked != null && SameCourse(body, baked)) continue;
                        if (!_surfaces.TryGetValue(body.ID, out var strip) || strip.Course != body.Course)
                        {
                            if (strip != null) UnityEngine.Object.DestroyImmediate(strip.Mesh);
                            _surfaces[body.ID] = Build(body, ground);
                        }
                        stale.Remove(body.ID);
                        continue;
                    }
                    if (baked != null && Same(body, baked.Level, baked.Outline)) continue;
                    if (_surfaces.TryGetValue(body.ID, out var surface) && Same(body, surface.Level, surface.Outline))
                    {
                        stale.Remove(body.ID);
                        continue;
                    }
                    var triangles = WaterGeometry.Triangulate(body.Outline);
                    if (triangles == null) continue;   // the outline crosses itself: nothing would be baked either
                    if (surface != null) UnityEngine.Object.DestroyImmediate(surface.Mesh);
                    _surfaces[body.ID] = Build(body, triangles);
                    stale.Remove(body.ID);
                }
            foreach (var id in stale)
            {
                UnityEngine.Object.DestroyImmediate(_surfaces[id].Mesh);
                _surfaces.Remove(id);
            }
        }

        /// <summary>Draws the lines where the surfaces meet the open tiles. Call from a Scene view repaint.</summary>
        internal void DrawLines()
        {
            if (_surfaces.Count == 0) return;
            var previousTest = Handles.zTest;
            foreach (var surface in _surfaces.Values)
            {
                surface.Line ??= Waterline(surface);
                // Faint where a hill is in front of it, solid where it is in view.
                Handles.zTest = CompareFunction.Greater;
                Handles.color = HiddenLineColour;
                foreach (var line in surface.Line) Handles.DrawAAPolyLine(LINE_WIDTH, line);
                Handles.zTest = CompareFunction.LessEqual;
                Handles.color = LineColour;
                foreach (var line in surface.Line) Handles.DrawAAPolyLine(LINE_WIDTH, line);
            }
            Handles.zTest = previousTest;
        }

        private static bool Same(WaterBody body, float level, IReadOnlyList<Vector2> outline)
        {
            if (body.Level != level || body.Outline.Count != outline.Count) return false;
            for (var i = 0; i < outline.Count; i++)
                if (body.Outline[i].x != outline[i].x || body.Outline[i].y != outline[i].y) return false;
            return true;
        }

        private static bool SameCourse(WaterBody river, WaterBody baked)
        {
            if (river.Course.Count != baked.Course.Count || river.Plain != baked.Plain) return false;
            for (var i = 0; i < river.Course.Count; i++)
            {
                RiverPoint a = river.Course[i], b = baked.Course[i];
                if ((a.Position - b.Position).sqrMagnitude > 1e-4f || Mathf.Abs(a.Level - b.Level) > 0.01f || Mathf.Abs(a.HalfWidth - b.HalfWidth) > 0.01f) return false;
            }
            return true;
        }

        // A river's strip of water, laid over the ground it has yet to cut into.
        private static Surface Build(WaterBody river, WaterGround ground)
        {
            const int ACROSS = 6;
            var course = river.Course;
            var middle = river.Bounds().center;
            var centre = new Vector3(middle.x, course[0].Level, middle.y);
            var vertices = new Vector3[course.Count * (ACROSS + 1)];
            var triangles = new List<int>(course.Count * ACROSS * 6);
            for (var i = 0; i < course.Count; i++)
            {
                var side = RiverCourse.Left((course[Mathf.Min(i + 1, course.Count - 1)].Position - course[Mathf.Max(i - 1, 0)].Position).normalized) * course[i].HalfWidth;
                for (var k = 0; k <= ACROSS; k++)
                {
                    var v = i * (ACROSS + 1) + k;
                    vertices[v] = RiverPreview.On(ground, course[i].Position + side * (2f * k / ACROSS - 1f), course[i].Level) - centre;
                    if (i == 0 || k == 0) continue;
                    var below = v - ACROSS - 1;
                    triangles.AddRange(new[] { below - 1, v, v - 1, below - 1, below, v });
                }
            }
            var mesh = new Mesh { name = "Water Placeholder", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return new Surface { Course = course, Centre = centre, Mesh = mesh, Line = new List<Vector3[]>() };
        }

        private static Surface Build(WaterBody body, List<int> triangles)
        {
            var centre = body.Bounds().center;
            var vertices = new Vector3[body.Outline.Count];
            for (var i = 0; i < vertices.Length; i++) vertices[i] = new Vector3(body.Outline[i].x - centre.x, 0f, body.Outline[i].y - centre.y);
            for (var i = 0; i < triangles.Count; i += 3) (triangles[i + 1], triangles[i + 2]) = (triangles[i + 2], triangles[i + 1]);   // to face up
            var mesh = new Mesh { name = "Water Placeholder", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return new Surface { Level = body.Level, Outline = body.Outline.ToArray(), Centre = new Vector3(centre.x, body.Level + LIFT, centre.y), Mesh = mesh };
        }

        // Where the ground of every open tile crosses the surface, inside the outline.
        private static List<Vector3[]> Waterline(Surface surface)
        {
            var lines = new List<Vector3[]>();
            Vector2 min = surface.Outline[0], max = min;
            foreach (var point in surface.Outline)
            {
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
            foreach (var terrain in Terrain.activeTerrains)
            {
                if (terrain.name != TerrainChunkExport.TERRAIN_OBJECT_NAME || terrain.terrainData == null) continue;
                var data = terrain.terrainData;
                var origin = terrain.transform.position;
                var spacing = data.heightmapScale.x;
                var last = data.heightmapResolution - 1;
                int x0 = Mathf.Max(0, Mathf.FloorToInt((min.x - origin.x) / spacing)), x1 = Mathf.Min(last, Mathf.CeilToInt((max.x - origin.x) / spacing));
                int z0 = Mathf.Max(0, Mathf.FloorToInt((min.y - origin.z) / spacing)), z1 = Mathf.Min(last, Mathf.CeilToInt((max.y - origin.z) / spacing));
                if (x1 <= x0 || z1 <= z0) continue;
                var heights = data.GetHeights(x0, z0, x1 - x0 + 1, z1 - z0 + 1);
                var corner = new Vector2(origin.x + x0 * spacing, origin.z + z0 * spacing);
                foreach (var line in WaterGeometry.Waterline(heights, (surface.Level - origin.y) / data.size.y, corner, spacing, surface.Outline))
                {
                    var points = new Vector3[line.Count];
                    for (var i = 0; i < points.Length; i++) points[i] = new Vector3(line[i].x, surface.Level + LINE_LIFT, line[i].y);
                    lines.Add(points);
                }
            }
            return lines;
        }

        private void OnBeginCamera(ScriptableRenderContext context, Camera camera)
        {
            if (_material == null || camera.cameraType != CameraType.SceneView) return;
            foreach (var surface in _surfaces.Values)
                Graphics.DrawMesh(surface.Mesh, Matrix4x4.Translate(surface.Centre), _material, 0, camera, 0, null, ShadowCastingMode.Off, false);
        }

        // While a brush stroke is still on the GPU the heights can't be read; the last call of a stroke has them.
        private void OnHeightsChanged(Terrain terrain, RectInt region, bool synched)
        {
            if (synched) ForgetLines();
        }

        private void OnSceneOpened(Scene scene, OpenSceneMode mode) => ForgetLines();

        private void OnSceneClosed(Scene scene) => ForgetLines();

        private void ForgetLines()
        {
            foreach (var surface in _surfaces.Values)
                if (surface.Course == null) surface.Line = null;
        }
    }
}
