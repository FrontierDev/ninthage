using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// The Cave Studio in the Scene view: chambers and passage sections drawn as boxes, picked by the dots in them, resized by their
    /// faces, moved by the arrows and turned by the ring; and a rough shell of the open cave, rebuilt a moment after each change.
    /// </summary>
    internal sealed partial class CaveStudioWindow
    {
        private const float PREVIEW_CELL = 3f;        // metres between the samples of the rough shell
        private const double PREVIEW_DELAY = 0.4;     // seconds after the last change before the rough shell is built again

        private static readonly Color ChamberColour = new(0.55f, 0.85f, 1f, 0.9f);
        private static readonly Color PassageColour = new(0.6f, 1f, 0.7f, 0.9f);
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
            _ground ??= WaterGround.Open();
            var before = CaveGround.Before(Open.ID, _ground);
            var mouth = CaveMouth.Find(Open, before);   // so a shaft's hole shows, and the portal's rock
            var field = CaveField.Build(Open, PREVIEW_CELL, mouth != null ? CaveGround.Predicted(mouth, before) : before, mouth);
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
            if (_placing) PlaceMouth(view);
            var cave = Open;
            if (cave == null) return;
            if (Event.current.type == EventType.Repaint) DrawPreview(view.camera);
            DrawCave(cave);
            EditChamber();
            EditSection();
            DrawReport();
        }

        // While placing: the next click on the ground lays out a new cave with its mouth there, heading the way the view looks.
        private void PlaceMouth(SceneView view)
        {
            var current = Event.current;
            HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            if (current.type == EventType.KeyDown && current.keyCode == KeyCode.Escape)
            {
                _placing = false;
                current.Use();
                Refresh();
                return;
            }
            if (current.type != EventType.MouseDown || current.button != 0 || current.alt) return;
            var ray = HandleUtility.GUIPointToWorldRay(current.mousePosition);
            _ground ??= WaterGround.Open();
            var hit = Vector3.zero;
            var found = _ground != null && _ground.Look(ray, out hit);
            if (!found && Physics.Raycast(ray, out var physicsHit, 10000f))
            {
                hit = physicsHit.point;
                found = true;
            }
            current.Use();
            if (!found) return;
            var forward = view.camera.transform.forward;
            Place(hit, Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg);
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
            for (var i = 0; i < cave.Chambers.Count; i++)
            {
                var chamber = cave.Chambers[i];
                var colour = i == _state.Chamber ? SelectedColour : ChamberColour;
                using (new Handles.DrawingScope(colour, Matrix4x4.TRS(chamber.Centre, chamber.Turn, Vector3.one))) Handles.DrawWireCube(Vector3.zero, chamber.Size);
                Handles.color = colour;
                var size = HandleUtility.GetHandleSize(chamber.Centre) * 0.1f;
                if (Handles.Button(chamber.Centre, Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap))
                {
                    Deselect();
                    _state.Chamber = i;
                    Sync();
                }
            }
            for (var i = 0; i < cave.Passages.Count; i++)
            {
                var sections = cave.Passages[i].Sections;
                var line = new Vector3[sections.Count];
                for (var j = 0; j < sections.Count; j++) line[j] = sections[j].Floor;
                Handles.color = i == _state.Passage ? SelectedColour : PassageColour;
                Handles.DrawAAPolyLine(3f, line);
                for (var j = 0; j < sections.Count; j++)
                {
                    var section = sections[j];
                    var selected = i == _state.Passage && j == _state.Section;
                    var colour = selected ? SelectedColour : PassageColour;
                    using (new Handles.DrawingScope(colour, Matrix4x4.TRS(section.Floor, Across(sections, j), Vector3.one)))
                        Handles.DrawWireCube(new Vector3(0f, section.Height * 0.5f, 0f), new Vector3(section.Width, section.Height, 0f));
                    Handles.color = colour;
                    var size = HandleUtility.GetHandleSize(section.Floor) * 0.07f;
                    if (Handles.Button(section.Floor, Quaternion.identity, size, size * 1.5f, Handles.DotHandleCap))
                    {
                        Deselect();
                        _state.Passage = i;
                        _state.Section = j;
                        Sync();
                    }
                }
            }
            if (cave.Mouth(out var mouth, out _))
            {
                Handles.color = SelectedColour;
                Handles.Label(mouth.Floor + Vector3.up * (mouth.Height + 1f), "Mouth");
            }
        }

        private void EditChamber()
        {
            var chamber = SelectedChamber;
            if (chamber == null) return;
            _box ??= new BoxBoundsHandle();
            using (new Handles.DrawingScope(SelectedColour, Matrix4x4.TRS(chamber.Centre, chamber.Turn, Vector3.one)))
            {
                _box.axes = PrimitiveBoundsHandle.Axes.All;
                _box.center = Vector3.zero;
                _box.size = chamber.Size;
                EditorGUI.BeginChangeCheck();
                _box.DrawHandle();
                if (EditorGUI.EndChangeCheck())
                {
                    Record("Resize chamber");
                    var bottom = chamber.Centre + chamber.Turn * (_box.center - new Vector3(0f, _box.size.y * 0.5f, 0f));
                    chamber.Size = Clamp(_box.size);
                    chamber.Floor = bottom;
                    Changed();
                }
            }
            EditorGUI.BeginChangeCheck();
            var floor = Handles.PositionHandle(chamber.Floor, chamber.Turn);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Move chamber");
                chamber.Floor = floor;
                Changed();
            }
            EditorGUI.BeginChangeCheck();
            Handles.color = SelectedColour;
            var turn = Handles.Disc(chamber.Turn, chamber.Floor, Vector3.up, Mathf.Max(chamber.Size.x, chamber.Size.z) * 0.6f, false, 15f);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Turn chamber");
                chamber.Yaw = Mathf.Repeat(turn.eulerAngles.y, 360f);
                Changed();
            }
        }

        private void EditSection()
        {
            var section = SelectedSection;
            if (section == null) return;
            var across = Across(SelectedPassage.Sections, _state.Section);
            _box ??= new BoxBoundsHandle();
            using (new Handles.DrawingScope(SelectedColour, Matrix4x4.TRS(section.Floor, across, Vector3.one)))
            {
                _box.axes = PrimitiveBoundsHandle.Axes.X | PrimitiveBoundsHandle.Axes.Y;
                _box.center = new Vector3(0f, section.Height * 0.5f, 0f);
                _box.size = new Vector3(section.Width, section.Height, 0f);
                EditorGUI.BeginChangeCheck();
                _box.DrawHandle();
                if (EditorGUI.EndChangeCheck())
                {
                    Record("Resize section");
                    var bottom = section.Floor + across * (_box.center - new Vector3(0f, _box.size.y * 0.5f, 0f));
                    section.Width = Mathf.Clamp(_box.size.x, CaveDocument.MIN_PASSAGE_WIDTH, CaveDocument.MAX_SIZE);
                    section.Height = Mathf.Clamp(_box.size.y, CaveDocument.MIN_PASSAGE_HEIGHT, CaveDocument.MAX_SIZE);
                    section.Floor = bottom;
                    Changed();
                }
            }
            EditorGUI.BeginChangeCheck();
            var floor = Handles.PositionHandle(section.Floor, across);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Move section");
                section.Floor = floor;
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

        // A section's frame: z along the passage (level), y up, x across.
        private static Quaternion Across(List<CaveSection> sections, int index)
        {
            var before = sections[Mathf.Max(index - 1, 0)].Floor;
            var after = sections[Mathf.Min(index + 1, sections.Count - 1)].Floor;
            var way = after - before;
            way.y = 0f;
            return way.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(way, Vector3.up) : Quaternion.identity;
        }
    }
}
