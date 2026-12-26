using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// The studio's own 3D view: models in a row on plain ground, beside a figure as tall as the player. Drag to turn, scroll to
    /// come closer, drag with the right or middle button to move.
    /// </summary>
    internal sealed class StudioViewport : VisualElement, IDisposable
    {
        internal const int ALL = -1;
        private const float FOV = 30f;
        private const float PLAYER_HEIGHT = 2f;
        private const float GAP = 0.12f;              // between neighbours, as a share of their width
        private const float LEAST_GAP = 0.4f;         // metres
        private const float LOWEST_EYE = 0.25f;       // metres above the ground
        private const long WIND_STEP_MS = 33;

        private static readonly Color SKY = new(0.36f, 0.41f, 0.45f), GROUND = new(0.24f, 0.26f, 0.15f), FIGURE = new(0.32f, 0.35f, 0.42f);

        private readonly IMGUIContainer _picture;
        private readonly IVisualElementScheduledItem _wind;
        private readonly List<Object> _own = new();   // the ground's and the figure's
        private PreviewRenderUtility _preview;
        private StudioModels _models;
        private GameObject _ground, _figure;
        private Bounds _bounds = new(Vector3.up, Vector3.one * 2f);
        private float _yaw = 25f, _pitch = 8f, _zoom = 1f;
        private Vector2 _shift;                       // in view heights
        private int _shown = ALL, _level;

        internal StudioViewport()
        {
            style.overflow = Overflow.Hidden;
            _picture = new IMGUIContainer(Draw);
            _picture.style.flexGrow = 1f;
            Add(_picture);
            _wind = schedule.Execute(_picture.MarkDirtyRepaint).Every(WIND_STEP_MS);
            _wind.Pause();
        }

        /// <summary>Shows these models and destroys the ones before. Null leaves the view empty.</summary>
        internal void Show(StudioModels models)
        {
            Prepare();
            _models?.Destroy();
            _models = models;
            if (models != null)
                foreach (var thing in models.Things) Adopt(thing);
            Arrange();
        }

        /// <summary>Shows one model, or all of them, at a distance level. Keeps the angle.</summary>
        internal void Pick(int shown, int level)
        {
            _shown = shown;
            _level = level;
            Arrange();
        }

        internal void Repaint() => _picture.MarkDirtyRepaint();

        internal void PlayWind(bool play)
        {
            if (play) _wind.Resume();
            else _wind.Pause();
        }

        /// <summary>Back to where everything that is shown can be seen.</summary>
        internal void ResetView()
        {
            _yaw = 25f;
            _pitch = 8f;
            _zoom = 1f;
            _shift = Vector2.zero;
            Repaint();
        }

        /// <summary>What the models that are shown cost at the distance level that is shown, for the line under the view.</summary>
        internal string Facts()
        {
            if (_models == null || _models.Things.Count == 0) return "";
            long most = 0, bytes = 0;
            for (var i = 0; i < _models.Things.Count; i++)
            {
                if (_shown != ALL && _shown != i) continue;
                long triangles = 0;
                var levels = _models.Things[i].GetComponent<LODGroup>().GetLODs();
                foreach (var renderer in levels[Mathf.Min(_level, levels.Length - 1)].renderers) triangles += Indices(renderer) / 3;
                most = Math.Max(most, triangles);
                foreach (var filter in _models.Things[i].GetComponentsInChildren<MeshFilter>(true))
                {
                    var mesh = filter.sharedMesh;
                    bytes += (long)mesh.vertexCount * mesh.GetVertexBufferStride(0) + Indices(filter.GetComponent<Renderer>()) * 2;
                }
            }
            var each = _shown == ALL && _models.Things.Count > 1 ? "up to " : "";
            return $"{each}{most:N0} triangles, {bytes / 1024f:N0} KB";
        }

        public void Dispose()
        {
            _wind.Pause();
            _models?.Destroy();
            _models = null;
            foreach (var made in _own)
                if (made != null) Object.DestroyImmediate(made);
            _own.Clear();
            _preview?.Cleanup();
            _preview = null;
        }

        private static long Indices(Renderer renderer)
        {
            var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
            long count = 0;
            for (var i = 0; i < mesh.subMeshCount; i++) count += mesh.GetIndexCount(i);
            return count;
        }

        #region Scene

        private void Prepare()
        {
            if (_preview != null) return;
            _preview = new PreviewRenderUtility();
            var camera = _preview.camera;
            camera.fieldOfView = FOV;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = SKY;
            _preview.ambientColor = new Color(0.34f, 0.38f, 0.44f);
            _preview.lights[0].intensity = 1.5f;
            _preview.lights[0].color = new Color(1f, 0.95f, 0.86f);
            _preview.lights[0].transform.rotation = Quaternion.Euler(42f, -35f, 0f);
            _preview.lights[1].intensity = 0.25f;

            _ground = Prop(PrimitiveType.Plane, GROUND);
            _figure = Prop(PrimitiveType.Capsule, FIGURE);   // 2 m tall and 1 m across as Unity makes it
            _figure.transform.localScale = new Vector3(0.5f, PLAYER_HEIGHT * 0.5f, 0.5f);
        }

        private GameObject Prop(PrimitiveType shape, Color colour)
        {
            var prop = GameObject.CreatePrimitive(shape);
            Object.DestroyImmediate(prop.GetComponent<Collider>());
            var material = new Material(GraphicsSettings.currentRenderPipeline.defaultMaterial) { hideFlags = HideFlags.HideAndDontSave, color = colour };
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.1f);
            prop.GetComponent<Renderer>().sharedMaterial = material;
            Adopt(prop);
            _own.Add(prop);
            _own.Add(material);
            return prop;
        }

        private void Adopt(GameObject thing)
        {
            foreach (var part in thing.GetComponentsInChildren<Transform>(true)) part.gameObject.hideFlags = HideFlags.HideAndDontSave;
            _preview.AddSingleGO(thing);
        }

        // Stands what is shown in a row along X, with the figure in front of the first gap.
        private void Arrange()
        {
            if (_preview == null) return;
            var things = _models?.Things;
            if (_shown != ALL && (things == null || _shown >= things.Count)) _shown = ALL;
            var edge = 0f;
            var front = 0f;
            var first = true;
            _bounds = new Bounds(Vector3.up * (PLAYER_HEIGHT * 0.5f), new Vector3(1f, PLAYER_HEIGHT, 1f));
            for (var i = 0; things != null && i < things.Count; i++)
            {
                var visible = _shown == ALL || _shown == i;
                things[i].SetActive(visible);
                if (!visible) continue;
                things[i].transform.position = Vector3.zero;
                things[i].GetComponent<LODGroup>().ForceLOD(_level);
                var size = Measure(things[i]);
                var gap = Mathf.Max(LEAST_GAP, size.size.x * GAP);
                var step = first ? 0f : edge + gap - size.min.x;
                things[i].transform.position = Vector3.right * step;
                size.center += Vector3.right * step;
                edge = size.max.x;
                front = Mathf.Min(front, size.min.z);
                if (first) _bounds = size;
                else _bounds.Encapsulate(size);
                first = false;
            }
            var beside = new Vector3(_bounds.min.x + Mathf.Min(1f, _bounds.size.x * 0.1f), PLAYER_HEIGHT * 0.5f, first ? 0f : front - 0.6f);
            _figure.transform.position = beside;
            _bounds.Encapsulate(new Bounds(beside, new Vector3(0.5f, PLAYER_HEIGHT, 0.5f)));
            _bounds.min = new Vector3(_bounds.min.x, 0f, _bounds.min.z);
            _ground.transform.position = new Vector3(_bounds.center.x, 0f, _bounds.center.z);
            _ground.transform.localScale = Vector3.one * (Mathf.Max(_bounds.size.x, _bounds.size.y) * 0.6f);   // a plane is 10 m across
            Repaint();
        }

        private static Bounds Measure(GameObject thing)
        {
            var renderers = thing.GetComponentsInChildren<Renderer>();
            var bounds = renderers[0].bounds;
            foreach (var renderer in renderers) bounds.Encapsulate(renderer.bounds);
            return bounds;
        }

        #endregion

        #region Drawing and mouse

        private void Draw()
        {
            var area = new Rect(0f, 0f, _picture.contentRect.width, _picture.contentRect.height);
            if (_preview == null || !(area.width > 8f) || !(area.height > 8f)) return;
            Steer(area);
            if (Event.current.type != EventType.Repaint) return;

            var halfHeight = Mathf.Tan(FOV * 0.5f * Mathf.Deg2Rad);
            var turn = Quaternion.Euler(_pitch, _yaw, 0f);
            // Far enough to see all of the row from the front, whatever the shape of the view.
            float across = _bounds.extents.x * Mathf.Abs(Mathf.Cos(_yaw * Mathf.Deg2Rad)) + _bounds.extents.z * Mathf.Abs(Mathf.Sin(_yaw * Mathf.Deg2Rad));
            var distance = _zoom * (1.12f * Mathf.Max(_bounds.extents.y, across * area.height / area.width) / halfHeight + _bounds.extents.z);
            var target = _bounds.center + turn * new Vector3(_shift.x, _shift.y, 0f) * (2f * halfHeight * distance);
            var eye = target - turn * Vector3.forward * distance;
            eye.y = Mathf.Max(eye.y, LOWEST_EYE);

            _preview.BeginPreview(area, GUIStyle.none);
            var camera = _preview.camera;
            camera.transform.SetPositionAndRotation(eye, turn);
            camera.nearClipPlane = Mathf.Max(0.02f, distance * 0.02f);
            camera.farClipPlane = distance * 4f + _bounds.size.magnitude * 6f;
            _preview.Render(true);
            _preview.EndAndDrawPreview(area);
        }

        private void Steer(Rect area)
        {
            var id = GUIUtility.GetControlID(FocusType.Passive);
            var now = Event.current;
            switch (now.GetTypeForControl(id))
            {
                case EventType.MouseDown when area.Contains(now.mousePosition):
                    if (now.clickCount == 2) ResetView();
                    GUIUtility.hotControl = id;
                    now.Use();
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == id:
                    GUIUtility.hotControl = 0;
                    now.Use();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == id:
                    if (now.button == 0)
                    {
                        _yaw += now.delta.x * 0.4f;
                        _pitch = Mathf.Clamp(_pitch + now.delta.y * 0.4f, -25f, 85f);
                    }
                    else _shift += new Vector2(-now.delta.x, now.delta.y) / area.height;
                    now.Use();
                    Repaint();
                    break;
                case EventType.ScrollWheel when area.Contains(now.mousePosition):
                    _zoom = Mathf.Clamp(_zoom * Mathf.Exp(now.delta.y * 0.05f), 0.05f, 3f);
                    now.Use();
                    Repaint();
                    break;
            }
        }

        #endregion
    }
}
