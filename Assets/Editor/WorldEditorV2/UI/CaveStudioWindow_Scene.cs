using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// The Cave Studio in the Scene view, edited like a river: the nodes as dots on the curve of the passages, picked by clicking,
    /// moved by the arrows, removed with Ctrl+click and inserted at the small dots between them; new nodes built on from the
    /// selected one with a click while adding; the selected node's section, or its chamber, as a box resized by its faces; and a
    /// rough shell of the open cave, rebuilt a moment after each change.
    /// </summary>
    internal sealed partial class CaveStudioWindow
    {
        private const float PREVIEW_CELL = 3f;        // metres between the samples of the rough shell
        private const double PREVIEW_DELAY = 0.4;     // seconds after the last change before the rough shell is built again
        private const float NODE_SIZE = 0.12f;        // the dots' size, as a share of the handle size where they are

        private static readonly Color NodeColour = new(0.6f, 1f, 0.7f, 0.95f);
        private static readonly Color ChamberColour = new(0.55f, 0.85f, 1f, 0.9f);
        private static readonly Color MouthColour = new(1f, 0.6f, 0.25f, 1f);
        private static readonly Color SelectedColour = new(1f, 0.85f, 0.2f, 1f);
        private static readonly Color UnreachableColour = new(1f, 0.25f, 0.2f, 1f);

        private readonly List<Mesh> _preview = new();
        private Material _previewMaterial;
        private bool _showShell = true;
        private double _previewDue = -1.0;
        private WaterGround _ground;
        private BoxBoundsHandle _box;

        private void PreviewChanged()
        {
            _previewDue = EditorApplication.timeSinceStartup + PREVIEW_DELAY;
            if (Open == null) ClearPreview();
        }

        // Builds the rough shell once the changes have stopped for a moment.
        private void UpdatePreview()
        {
            if (_previewDue < 0.0 || EditorApplication.timeSinceStartup < _previewDue) return;
            _previewDue = -1.0;
            ClearPreview();
            if (!_showShell || Open == null || Open.Chambers.Count + Open.Passages.Count == 0) return;
            var before = Before();
            var mouths = CaveMouths.Find(Open, before);   // so the holes show, and the portals' rock
            var field = CaveField.Build(Open, PREVIEW_CELL, mouths != null ? CaveGround.Predicted(mouths, before) : before, mouths);
            // The land's surface is open air in the field; leave its skin out, so only the cave is drawn.
            bool Cave(Vector3 a, Vector3 b, Vector3 c, Vector3 d) => field.Ours((a + b + c + d) * 0.25f);
            foreach (var piece in CaveMesher.Build(field, 4096f, (place, normal) => Vector2.zero, "CavePreview", Cave))
            {
                piece.Mesh.hideFlags = HideFlags.HideAndDontSave;
                _preview.Add(piece.Mesh);
            }
            SceneView.RepaintAll();
        }

        private void ClearPreview()
        {
            foreach (var mesh in _preview) DestroyImmediate(mesh);
            _preview.Clear();
            if (_previewMaterial != null) DestroyImmediate(_previewMaterial);
            _previewMaterial = null;
        }

        private void OnSceneGui(SceneView view)
        {
            if (_state == null) return;
            if (_placing) PlaceMouth();
            var cave = Open;
            if (cave == null) return;
            if (Event.current.type == EventType.Repaint) DrawPreview(view.camera);
            DrawCave(cave);
            EditNode();
            if (_adding && !_placing) Adding();
            DrawReport();
        }

        // Where a click in the Scene view lands on the ground, or on the level of a node when no ground is under it.
        private bool Spot(Vector2 mouse, float level, out Vector3 spot)
        {
            var ray = HandleUtility.GUIPointToWorldRay(mouse);
            _ground ??= WaterGround.Open();
            if (_ground != null && _ground.Look(ray, out spot)) return true;
            if (Physics.Raycast(ray, out var hit, 10000f))
            {
                spot = hit.point;
                return true;
            }
            var plane = new Plane(Vector3.up, new Vector3(0f, level, 0f));
            if (plane.Raycast(ray, out var distance))
            {
                spot = ray.GetPoint(distance);
                return true;
            }
            spot = Vector3.zero;
            return false;
        }

        // Esc stops placing or adding.
        private bool Escaped()
        {
            var current = Event.current;
            if (current.type != EventType.KeyDown || current.keyCode != KeyCode.Escape) return false;
            _placing = false;
            _adding = false;
            current.Use();
            Refresh();
            return true;
        }

        // While placing: the next click on the ground starts a new cave with its mouth there.
        private void PlaceMouth()
        {
            var current = Event.current;
            HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            if (Escaped() || current.type != EventType.MouseDown || current.button != 0 || current.alt) return;
            current.Use();
            if (Spot(current.mousePosition, 0f, out var hit)) NewCave(hit);
        }

        // While adding: a click where nothing else takes it builds a node on from the selected one there. A dotted line shows where.
        private void Adding()
        {
            var from = SelectedNode;
            if (from == null) return;
            var current = Event.current;
            HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            if (Escaped()) return;
            if (current.type == EventType.MouseMove) SceneView.RepaintAll();
            if (!Spot(current.mousePosition, from.Floor.y, out var spot)) return;
            var run = new Vector2(spot.x - from.Floor.x, spot.z - from.Floor.z).magnitude;
            var next = new Vector3(spot.x, from.Floor.y - run * Mathf.Tan(Mathf.Clamp(_descent, -60f, 89f) * Mathf.Deg2Rad), spot.z);
            if (current.type == EventType.Repaint)
            {
                Handles.color = SelectedColour;
                Handles.DrawDottedLine(from.Floor, next, 4f);
                Handles.DrawDottedLine(spot, next, 2f);
                Handles.DrawWireDisc(next, Vector3.up, from.Width * 0.5f);
            }
            if (current.type == EventType.MouseDown && current.button == 0 && !current.alt && !current.control && GUIUtility.hotControl == 0)
            {
                current.Use();
                AddNode(spot);
            }
        }

        private void DrawPreview(Camera camera)
        {
            if (_preview.Count == 0) return;
            if (_previewMaterial == null)
            {
                var source = GraphicsSettings.currentRenderPipeline != null ? GraphicsSettings.currentRenderPipeline.defaultMaterial : null;
                _previewMaterial = source != null ? new Material(source) : new Material(Shader.Find("Hidden/Internal-Colored"));
                _previewMaterial.hideFlags = HideFlags.HideAndDontSave;
                _previewMaterial.color = new Color(0.55f, 0.5f, 0.45f);
            }
            foreach (var mesh in _preview) Graphics.DrawMesh(mesh, Matrix4x4.identity, _previewMaterial, 0, camera);
        }

        private void DrawCave(Cave cave)
        {
            var previousTest = Handles.zTest;
            Handles.zTest = CompareFunction.Always;   // the nodes are under the ground: show them through it
            foreach (var passage in cave.Passages)
            {
                var line = new Vector3[passage.Sections.Count];
                for (var j = 0; j < line.Length; j++) line[j] = passage.Sections[j].Floor;
                Handles.color = NodeColour;
                Handles.DrawAAPolyLine(3f, line);
            }
            var deleting = Event.current.control;
            for (var i = 0; i < cave.Nodes.Count; i++)
            {
                var node = cave.Nodes[i];
                var mouth = cave.Entrances.Exists(entrance => entrance.Node == i);
                var selected = i == _state.Node;
                var colour = deleting ? Color.red : selected ? SelectedColour : mouth ? MouthColour : node.Chamber ? ChamberColour : NodeColour;
                if (node.Chamber && !selected)
                    using (new Handles.DrawingScope(ChamberColour, Matrix4x4.TRS(node.Floor + Vector3.up * (node.Size.y * 0.5f), Quaternion.Euler(0f, node.Yaw, 0f), Vector3.one)))
                        Handles.DrawWireCube(Vector3.zero, node.Size);
                Handles.color = colour;
                var size = HandleUtility.GetHandleSize(node.Floor) * NODE_SIZE;
                Handles.Label(node.Floor + Vector3.up * (size * 4f), mouth ? $"{i + 1} mouth" : $"{i + 1}");
                if (Handles.Button(node.Floor, Quaternion.identity, size, size * 1.4f, Handles.SphereHandleCap))
                {
                    if (deleting) RemoveNode(i);
                    else
                    {
                        _state.Node = i;
                        Sync();
                    }
                    GUIUtility.ExitGUI();
                }
                // A small dot halfway to the node it was built on from inserts a node there.
                if (node.Parent < 0 || deleting) continue;
                var middle = (node.Floor + cave.Nodes[node.Parent].Floor) * 0.5f;
                Handles.color = NodeColour;
                var small = HandleUtility.GetHandleSize(middle) * NODE_SIZE * 0.5f;
                if (Handles.Button(middle, Quaternion.identity, small, small * 1.4f, Handles.SphereHandleCap))
                {
                    Record("Insert node");
                    _state.Node = CaveGraph.Insert(cave, i);
                    Changed();
                    GUIUtility.ExitGUI();
                }
            }
            Handles.zTest = previousTest;
        }

        // The selected node: its floor moved by the arrows, its section a box across the way (tipped by its lean), and its
        // chamber, if it is one, a box turned by the ring.
        private void EditNode()
        {
            var node = SelectedNode;
            if (node == null) return;
            _box ??= new BoxBoundsHandle();
            var frame = Frame(Open, _state.Node);
            var tipped = frame * Quaternion.Euler(0f, 0f, -node.Lean);
            using (new Handles.DrawingScope(SelectedColour, Matrix4x4.TRS(node.Floor + frame * Vector3.up * (node.Height * 0.5f), tipped, Vector3.one)))
            {
                _box.axes = PrimitiveBoundsHandle.Axes.X | PrimitiveBoundsHandle.Axes.Y;
                _box.center = Vector3.zero;
                _box.size = new Vector3(node.Width, node.Height, 0f);
                EditorGUI.BeginChangeCheck();
                _box.DrawHandle();
                if (EditorGUI.EndChangeCheck())
                {
                    Record("Change section");
                    node.Width = Mathf.Clamp(_box.size.x, CaveDocument.MIN_PASSAGE_WIDTH, CaveDocument.MAX_SIZE);
                    node.Height = Mathf.Clamp(_box.size.y, CaveDocument.MIN_PASSAGE_HEIGHT, CaveDocument.MAX_SIZE);
                    Changed();
                }
            }
            if (node.Chamber)
            {
                var turn = Quaternion.Euler(0f, node.Yaw, 0f);
                var centre = node.Floor + Vector3.up * (node.Size.y * 0.5f);
                using (new Handles.DrawingScope(ChamberColour, Matrix4x4.TRS(centre, turn, Vector3.one)))
                {
                    _box.axes = PrimitiveBoundsHandle.Axes.All;
                    _box.center = Vector3.zero;
                    _box.size = node.Size;
                    EditorGUI.BeginChangeCheck();
                    _box.DrawHandle();
                    if (EditorGUI.EndChangeCheck())
                    {
                        Record("Resize chamber");
                        var bottom = centre + turn * (_box.center - new Vector3(0f, _box.size.y * 0.5f, 0f));
                        node.Size = Clamp(_box.size);
                        node.Floor = bottom;
                        Changed();
                    }
                }
                EditorGUI.BeginChangeCheck();
                Handles.color = ChamberColour;
                var turned = Handles.Disc(turn, node.Floor, Vector3.up, Mathf.Max(node.Size.x, node.Size.z) * 0.6f, false, 15f);
                if (EditorGUI.EndChangeCheck())
                {
                    Record("Turn chamber");
                    node.Yaw = Mathf.Repeat(turned.eulerAngles.y, 360f);
                    Changed();
                }
            }
            EditorGUI.BeginChangeCheck();
            var floor = Handles.PositionHandle(node.Floor, frame);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Move node");
                node.Floor = floor;
                Changed();
            }
        }

        private void DrawReport()
        {
            if (_report == null || Event.current.type != EventType.Repaint) return;
            Handles.color = UnreachableColour;
            foreach (var (name, place) in _report.Unreachable)
            {
                Handles.SphereHandleCap(0, place + Vector3.up, Quaternion.identity, 2f, EventType.Repaint);
                Handles.Label(place + Vector3.up * 3f, $"Can't reach {name}");
            }
        }

        // A node's frame: z along the way in through it (level), y up, x across to the right.
        private static Quaternion Frame(Cave cave, int index)
        {
            var node = cave.Nodes[index];
            var way = Vector3.zero;
            if (node.Parent >= 0) way = node.Floor - cave.Nodes[node.Parent].Floor;
            else
            {
                var children = CaveGraph.Children(cave, index);
                if (children.Count > 0) way = cave.Nodes[children[0]].Floor - node.Floor;
            }
            way.y = 0f;
            return way.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(way, Vector3.up) : Quaternion.identity;
        }
    }
}
