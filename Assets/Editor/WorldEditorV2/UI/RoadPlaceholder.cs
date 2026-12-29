using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// Shows roads in the Scene view before they are on the tiles: a solid, blank strip as wide as the road, at the height of its
    /// surface where that is above the ground and laid over the ground where the road is still to be cut into it. It is drawn
    /// straight into the Scene view's cameras, so nothing is added to any scene or saved.
    /// </summary>
    internal sealed class RoadPlaceholder : IDisposable
    {
        private const string SHADER = "Universal Render Pipeline/Unlit";
        private const int ACROSS = 6;   // pieces across the road
        private static readonly Color SurfaceColour = new(0.93f, 0.84f, 0.66f, 1f);

        private sealed class Surface
        {
            internal List<RoadPoint> Course;
            internal Vector3 Centre;   // where the mesh is drawn; its vertices are relative to this
            internal Mesh Mesh;
        }

        private readonly Dictionary<int, Surface> _surfaces = new();   // by road ID
        private readonly Material _material;

        internal RoadPlaceholder()
        {
            var shader = Shader.Find(SHADER);
            if (shader != null)
            {
                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                _material.SetColor("_BaseColor", SurfaceColour);
                _material.SetFloat("_Cull", (float)CullMode.Off);
            }
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;
        }

        public void Dispose()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            Clear();
            if (_material != null) UnityEngine.Object.DestroyImmediate(_material);
        }

        /// <summary>Drops every strip, so that <see cref="Show"/> lays them again: call after the ground has changed.</summary>
        internal void Clear()
        {
            foreach (var surface in _surfaces.Values) UnityEngine.Object.DestroyImmediate(surface.Mesh);
            _surfaces.Clear();
        }

        /// <summary>
        /// Shows these roads and drops the rest. Only roads whose course changed are built again; one whose course is being worked
        /// out keeps the strip it had. Without <paramref name="ground"/> nothing is shown.
        /// </summary>
        internal void Show(IReadOnlyList<Road> roads, WaterGround ground)
        {
            var stale = new HashSet<int>(_surfaces.Keys);
            if (roads != null && ground != null)
                foreach (var road in roads)
                {
                    _surfaces.TryGetValue(road.ID, out var surface);
                    if (road.Course.Count > 1 && surface?.Course != road.Course)
                    {
                        if (surface != null) UnityEngine.Object.DestroyImmediate(surface.Mesh);
                        _surfaces[road.ID] = Build(road, ground);
                    }
                    stale.Remove(road.ID);
                }
            foreach (var id in stale)
            {
                UnityEngine.Object.DestroyImmediate(_surfaces[id].Mesh);
                _surfaces.Remove(id);
            }
        }

        private static Surface Build(Road road, WaterGround ground)
        {
            var course = road.Course;
            var middle = road.Bounds().center;
            var centre = new Vector3(middle.x, course[0].Level, middle.y);
            var vertices = new Vector3[course.Count * (ACROSS + 1)];
            var triangles = new List<int>(course.Count * ACROSS * 6);
            for (var i = 0; i < course.Count; i++)
            {
                var side = RoadPreview.Side(course, i) * RoadLayout.HalfAt(road, i);
                for (var k = 0; k <= ACROSS; k++)
                {
                    var v = i * (ACROSS + 1) + k;
                    vertices[v] = RoadPreview.Lay(ground, course[i].Position + side * (2f * k / ACROSS - 1f), course[i].Level) - centre;
                    if (i == 0 || k == 0) continue;
                    var below = v - ACROSS - 1;
                    triangles.AddRange(new[] { below - 1, v, v - 1, below - 1, below, v });
                }
            }
            var mesh = new Mesh { name = "Road Placeholder", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return new Surface { Course = course, Centre = centre, Mesh = mesh };
        }

        private void OnBeginCamera(ScriptableRenderContext context, Camera camera)
        {
            if (_material == null || camera.cameraType != CameraType.SceneView) return;
            foreach (var surface in _surfaces.Values)
                Graphics.DrawMesh(surface.Mesh, Matrix4x4.Translate(surface.Centre), _material, 0, camera, 0, null, ShadowCastingMode.Off, false);
        }
    }
}
