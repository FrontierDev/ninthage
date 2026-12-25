using System;
using System.Collections.Generic;
using System.IO;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>Creates and edits water bodies in the Scene view. Edits the saved lakes file only; touches no scene.</summary>
    internal sealed class WaterEditorWindow : EditorWindow
    {
        private const float HANDLE_SIZE = 0.07f;
        private const float START_HALF_SIZE = 32f;
        private static readonly Color OutlineColour = new(0.25f, 0.8f, 1f, 1f);
        private static readonly Color DimColour = new(0.25f, 0.8f, 1f, 0.45f);
        private static readonly Color FillColour = new(0.2f, 0.55f, 0.9f, 0.3f);

        private WaterDocument _document;
        private int _savedVersion;
        private int _selected;   // ID of the selected body, 0 = none
        private string _error, _status;
        private Vector2 _scroll;

        private bool Dirty => _document != null && _document.Version != _savedVersion;

        [MenuItem("Tools/Water Editor")]
        private static void OpenWindow() => GetWindow<WaterEditorWindow>("Water Editor");

        private void OnEnable()
        {
            saveChangesMessage = "The water bodies have unsaved changes. Save them?";
            SceneView.duringSceneGui += OnSceneGui;
            Reload();
        }

        private void OnDisable() => SceneView.duringSceneGui -= OnSceneGui;

        public override void SaveChanges()
        {
            Save();
            base.SaveChanges();
        }

        private void Reload()
        {
            _error = _status = null;
            try { _document = WaterStore.Open(); }
            catch (InvalidDataException e)
            {
                _document = null;
                _error = e.Message;
            }
            _savedVersion = _document?.Version ?? 0;
            _selected = _document != null && _document.Bodies.Count > 0 ? _document.Bodies[0].ID : 0;
            hasUnsavedChanges = false;
            SceneView.RepaintAll();
        }

        private void Save()
        {
            if (_document == null) return;
            try
            {
                WaterStore.Save(_document);
                _savedVersion = _document.Version;
                hasUnsavedChanges = false;
                _error = null;
                _status = "Saved.";
            }
            catch (Exception e) when (e is InvalidDataException || e is IOException)
            {
                _error = e.Message;
            }
        }

        private void Changed()
        {
            _document.Touch();
            hasUnsavedChanges = true;
            Repaint();
            SceneView.RepaintAll();
        }

        private void OnGUI()
        {
            if (_document == null)
            {
                EditorGUILayout.HelpBox(_error ?? "No water data loaded.", MessageType.Error);
                if (GUILayout.Button("Reload")) Reload();
                if (GUILayout.Button("Start empty (replaces the file on the next Save)"))
                {
                    _document = new WaterDocument();
                    _savedVersion = -1;
                    _error = null;
                    hasUnsavedChanges = true;
                }
                return;
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                using (new EditorGUI.DisabledScope(!Dirty))
                    if (GUILayout.Button("Save", EditorStyles.toolbarButton, GUILayout.Width(50))) Save();
                if (GUILayout.Button("Reload", EditorStyles.toolbarButton, GUILayout.Width(55))
                    && (!Dirty || EditorUtility.DisplayDialog("Water Editor", "Discard the unsaved changes?", "Discard", "Keep")))
                    Reload();
                GUILayout.FlexibleSpace();
                GUILayout.Label(Dirty ? "Unsaved" : "Saved", EditorStyles.miniLabel);
            }
            if (!string.IsNullOrEmpty(_error)) EditorGUILayout.HelpBox(_error, MessageType.Error);
            else if (!string.IsNullOrEmpty(_status)) EditorGUILayout.HelpBox(_status, MessageType.None);

            if (GUILayout.Button("New lake at the Scene view centre")) NewLake();
            using (new EditorGUI.DisabledScope(Dirty || _document.Bodies.Count == 0 && !Directory.Exists(TerrainTileWaterApply.FOLDER)))
                if (GUILayout.Button(Dirty ? "Apply water to exported tiles (Save first)" : "Apply water to exported tiles")) ApplyAll();

            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.MaxHeight(180));
            foreach (var body in _document.Bodies)
                if (GUILayout.Toggle(body.ID == _selected, $"{(body.Name.Length > 0 ? body.Name : "(unnamed)")}   y {body.Level:0.##}", EditorStyles.miniButton) && body.ID != _selected)
                {
                    _selected = body.ID;
                    SceneView.RepaintAll();
                }
            EditorGUILayout.EndScrollView();

            var selected = _document.Find(_selected);
            if (selected != null) DrawSelected(selected);
            else EditorGUILayout.HelpBox("No lake selected. Create one, or pick one from the list or click its centre dot in the Scene view.", MessageType.Info);
        }

        // Builds every touched tile's water from the saved bodies. Each tile scene is opened, changed, saved and closed in turn.
        private void ApplyAll()
        {
            _error = null;
            var bodies = new List<WaterBody>();
            var skippedBodies = new List<string>();
            foreach (var body in _document.Bodies)
                if (WaterGeometry.IsSimple(body.Outline)) bodies.Add(body);
                else skippedBodies.Add(body.Name.Length > 0 ? body.Name : $"#{body.ID}");

            var tiles = TerrainTileWaterApply.Tiles(_document);
            var notes = new List<string>();
            var done = 0;
            try
            {
                for (var i = 0; i < tiles.Count; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Applying water", $"World_{tiles[i].x}_{tiles[i].y}", (float)i / tiles.Count)) break;
                    var note = TerrainTileWaterApply.Apply(tiles[i].x, tiles[i].y, bodies);
                    if (note != null) notes.Add(note);
                    done++;
                }
            }
            catch (InvalidOperationException e) { _error = e.Message; }
            finally
            {
                EditorUtility.ClearProgressBar();
                AssetDatabase.SaveAssets();
            }
            _status = $"Checked {done:N0} of {tiles.Count:N0} tiles; {notes.Count:N0} skipped."
                + (skippedBodies.Count > 0 ? $" Lakes not built because the outline crosses itself: {string.Join(", ", skippedBodies)}." : "")
                + (notes.Count > 0 ? "\n" + string.Join("\n", notes) : "");
            SceneView.RepaintAll();
        }

        private void NewLake()
        {
            var spot = SceneCentreOnTerrain();
            var body = _document.AddLake($"Lake {_document.NextID}", new Vector2(spot.x, spot.z), Mathf.Round(spot.y * 100f) / 100f, START_HALF_SIZE);
            if (body == null)
            {
                _error = $"A world holds at most {WaterDocument.MAX_BODIES} water bodies.";
                return;
            }
            _selected = body.ID;
            Changed();
        }

        /// <summary>The terrain point under the Scene view centre; the pivot when no terrain collider is there (tiles not open).</summary>
        private static Vector3 SceneCentreOnTerrain()
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return Vector3.zero;
            var eye = view.camera.transform;
            return Physics.Raycast(eye.position, eye.forward, out var hit, 20000f) ? hit.point : view.pivot;
        }

        private void DrawSelected(WaterBody body)
        {
            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            var name = EditorGUILayout.TextField("Name", body.Name);
            var level = EditorGUILayout.FloatField("Level (world Y)", body.Level);
            if (EditorGUI.EndChangeCheck())
            {
                body.Name = WaterDocument.CleanName(name);
                body.Level = level;
                Changed();
            }
            var centre = body.Centre();
            EditorGUI.BeginChangeCheck();
            var x = EditorGUILayout.FloatField("Position X", centre.x);
            var z = EditorGUILayout.FloatField("Position Z", centre.y);
            if (EditorGUI.EndChangeCheck())
            {
                var delta = new Vector2(x - centre.x, z - centre.y);
                for (var i = 0; i < body.Outline.Count; i++) body.Outline[i] += delta;
                Changed();
            }
            EditorGUILayout.LabelField("Vertices", body.Outline.Count.ToString());
            if (!WaterGeometry.IsSimple(body.Outline))
                EditorGUILayout.HelpBox("The outline crosses itself or has repeated points. It is drawn red and will not be built.", MessageType.Warning);

            body.ChunkRange(out var x0, out var z0, out var x1, out var z1);
            var count = (x1 - x0 + 1) * (z1 - z0 + 1);
            var open = 0;
            foreach (var tile in TerrainTileScenes.Loaded())
                if (tile.X >= x0 && tile.X <= x1 && tile.Y >= z0 && tile.Y <= z1) open++;
            EditorGUILayout.LabelField("Tiles", $"{count:N0} touched (World_{x0}_{z0} to World_{x1}_{z1}), {open:N0} open");

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Frame")) Frame(body);
                if (GUILayout.Button("Open tiles")) OpenTiles(x0, z0, x1, z1);
                if (GUILayout.Button("Delete lake") && EditorUtility.DisplayDialog("Delete lake", $"Delete \"{body.Name}\"?", "Delete", "Cancel"))
                {
                    _document.Remove(body.ID);
                    _selected = _document.Bodies.Count > 0 ? _document.Bodies[0].ID : 0;
                    Changed();
                }
            }
            EditorGUILayout.HelpBox("Scene view: drag a white cube to move a vertex in X/Z. Click a blue dot on an edge to add a vertex. "
                + "Ctrl-click a vertex (it turns red) to delete it. Drag the yellow cube to move the lake in X/Z, the arrow to move it in Y.", MessageType.None);
        }

        private void OpenTiles(int x0, int z0, int x1, int z1)
        {
            _error = null;
            try
            {
                var opened = TerrainTileScenes.Load(x0, z0, x1 - x0 + 1, z1 - z0 + 1, out var missing);
                _status = $"Opened {opened:N0} tile scenes; {missing:N0} of the touched tiles have no exported scene.";
            }
            catch (InvalidOperationException e) { _error = e.Message; }
        }

        private static void Frame(WaterBody body)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return;
            var bounds = body.Bounds();
            var centre = new Vector3(bounds.center.x, body.Level, bounds.center.y);
            view.Frame(new Bounds(centre, new Vector3(Mathf.Max(bounds.width, 8f), 8f, Mathf.Max(bounds.height, 8f))), false);
        }

        private void OnSceneGui(SceneView view)
        {
            if (_document == null) return;
            var previousTest = Handles.zTest;
            Handles.zTest = CompareFunction.Always;
            foreach (var body in _document.Bodies) DrawBody(body, body.ID == _selected);
            var selected = _document.Find(_selected);
            if (selected != null) EditBody(selected);
            Handles.zTest = previousTest;
        }

        private void DrawBody(WaterBody body, bool selected)
        {
            var simple = WaterGeometry.IsSimple(body.Outline);
            var points = new Vector3[body.Outline.Count + 1];
            for (var i = 0; i <= body.Outline.Count; i++)
            {
                var point = body.Outline[i % body.Outline.Count];
                points[i] = new Vector3(point.x, body.Level, point.y);
            }
            Handles.color = !simple ? Color.red : selected ? OutlineColour : DimColour;
            Handles.DrawAAPolyLine(selected ? 4f : 2f, points);
            var centre = body.Centre();
            var centre3 = new Vector3(centre.x, body.Level, centre.y);
            Handles.Label(centre3 + Vector3.up * HandleUtility.GetHandleSize(centre3) * 0.3f, $"{body.Name}  y {body.Level:0.##}");

            if (!selected)
            {
                var size = HandleUtility.GetHandleSize(centre3) * HANDLE_SIZE;
                if (Handles.Button(centre3, Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap))
                {
                    _selected = body.ID;
                    Repaint();
                }
                return;
            }

            if (Event.current.type != EventType.Repaint) return;
            var triangles = simple ? WaterGeometry.Triangulate(body.Outline) : null;
            if (triangles != null)
            {
                Handles.color = FillColour;
                var corners = new Vector3[3];
                for (var i = 0; i < triangles.Count; i += 3)
                {
                    for (var k = 0; k < 3; k++)
                    {
                        var point = body.Outline[triangles[i + k]];
                        corners[k] = new Vector3(point.x, body.Level, point.y);
                    }
                    Handles.DrawAAConvexPolygon(corners);
                }
            }

            // Where the lake will be split: the 256 m tile edges it crosses.
            body.ChunkRange(out var x0, out var z0, out var x1, out var z1);
            const float C = TerrainChunkExport.CHUNK_METRES;
            Handles.color = new Color(1f, 1f, 1f, 0.35f);
            for (var cx = x0; cx <= x1 + 1; cx++)
                Handles.DrawDottedLine(new Vector3((cx - 0.5f) * C, body.Level, (z0 - 0.5f) * C), new Vector3((cx - 0.5f) * C, body.Level, (z1 + 0.5f) * C), 4f);
            for (var cz = z0; cz <= z1 + 1; cz++)
                Handles.DrawDottedLine(new Vector3((x0 - 0.5f) * C, body.Level, (cz - 0.5f) * C), new Vector3((x1 + 0.5f) * C, body.Level, (cz - 0.5f) * C), 4f);
        }

        private void EditBody(WaterBody body)
        {
            var outline = body.Outline;
            var changed = false;
            var deleting = Event.current.control;

            for (var i = 0; i < outline.Count; i++)
            {
                var position = new Vector3(outline[i].x, body.Level, outline[i].y);
                var size = HandleUtility.GetHandleSize(position) * HANDLE_SIZE;
                if (deleting)
                {
                    Handles.color = Color.red;
                    if (Handles.Button(position, Quaternion.identity, size, size * 1.5f, Handles.SphereHandleCap) && outline.Count > WaterDocument.MIN_VERTICES)
                    {
                        outline.RemoveAt(i);
                        Changed();
                        return;
                    }
                    continue;
                }
                Handles.color = Color.white;
                EditorGUI.BeginChangeCheck();
                var moved = Handles.Slider2D(position, Vector3.up, Vector3.right, Vector3.forward, size, Handles.CubeHandleCap, Vector2.zero);
                if (EditorGUI.EndChangeCheck())
                {
                    outline[i] = new Vector2(moved.x, moved.z);
                    changed = true;
                }
            }

            if (!deleting && outline.Count < WaterDocument.MAX_VERTICES)
                for (var i = 0; i < outline.Count; i++)
                {
                    var a = outline[i];
                    var b = outline[(i + 1) % outline.Count];
                    var middle = new Vector3((a.x + b.x) * 0.5f, body.Level, (a.y + b.y) * 0.5f);
                    var size = HandleUtility.GetHandleSize(middle) * HANDLE_SIZE;
                    Handles.color = OutlineColour;
                    if (Handles.Button(middle, Quaternion.identity, size * 0.6f, size * 0.9f, Handles.SphereHandleCap))
                    {
                        outline.Insert(i + 1, new Vector2(middle.x, middle.z));
                        Changed();
                        return;
                    }
                }

            var centre = body.Centre();
            var centre3 = new Vector3(centre.x, body.Level, centre.y);
            var grip = HandleUtility.GetHandleSize(centre3);
            Handles.color = Color.yellow;
            EditorGUI.BeginChangeCheck();
            var shifted = Handles.Slider2D(centre3, Vector3.up, Vector3.right, Vector3.forward, grip * HANDLE_SIZE * 1.6f, Handles.CubeHandleCap, Vector2.zero);
            if (EditorGUI.EndChangeCheck())
            {
                var delta = new Vector2(shifted.x - centre3.x, shifted.z - centre3.z);
                for (var i = 0; i < outline.Count; i++) outline[i] += delta;
                changed = true;
            }
            EditorGUI.BeginChangeCheck();
            var raised = Handles.Slider(centre3, Vector3.up, grip * 0.8f, Handles.ArrowHandleCap, 0f);
            if (EditorGUI.EndChangeCheck())
            {
                body.Level = Mathf.Round(raised.y * 100f) / 100f;
                changed = true;
            }
            if (changed) Changed();
        }
    }
}
