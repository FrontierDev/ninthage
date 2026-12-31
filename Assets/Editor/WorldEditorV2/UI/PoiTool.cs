using System;
using System.Collections.Generic;
using System.IO;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// The POI tab of the Gameplay Editor: points of interest (markers, spawn points, resurrection points) placed on the exported
    /// terrain. Saved by region in WorldAuthoring/POIs (PoiStore). The list shows the points near the Scene view, or every point
    /// whose name holds the search text.
    /// </summary>
    internal sealed partial class PoiTool : LocalTerrainTool
    {
        private const float NEAR = 1500f;        // listed and drawn within this of the view's pivot
        private const float LOOK_STEP = 150f;

        private PoiDocument _document;
        private ZoneLayout _layout;              // read only: which zone a point lies in
        private WaterGround _ground;
        private DateTime _groundStamp, _layoutStamp;
        private string _error;
        private int _version, _savedVersion;
        private int _selected;
        private bool _placing;
        private PoiKind _newKind = PoiKind.Marker;
        private readonly List<PointOfInterest> _near = new();
        private Vector2 _pivot;
        private bool _look = true;

        internal override string Title => "POI";
        internal override bool Dirty => _version != _savedVersion;

        private PointOfInterest Selected => _document?.Find(_selected);

        internal override void Enable()
        {
            TerrainCallbacks.heightmapChanged += OnHeightsChanged;
            Undo.undoRedoPerformed += OnUndo;
            Reload();
        }

        internal override void Disable()
        {
            TerrainCallbacks.heightmapChanged -= OnHeightsChanged;
            Undo.undoRedoPerformed -= OnUndo;
            _document = null;
            _layout = null;
            _ground = null;
            _near.Clear();
        }

        internal override void Reload()
        {
            _placing = false;
            try
            {
                _document = PoiStore.Open();
                _error = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _document = null;
                _error = e.Message;
            }
            OpenLayout();
            _ground = WaterGround.Open();
            _groundStamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
            _version = _savedVersion = 0;
            if (Selected == null) _selected = 0;
            _look = true;
            RaiseStateChanged();
            Sync(true);
            SceneView.RepaintAll();
        }

        // The zones are only read here, to say which zone a point lies in. A layout that can't be read leaves that out.
        private void OpenLayout()
        {
            _layoutStamp = File.GetLastWriteTimeUtc(ZoneLayoutStore.PATH);
            try { _layout = ZoneLayoutStore.Open(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { _layout = null; }
        }

        internal override bool Save()
        {
            if (_document == null) return true;
            try
            {
                PoiStore.Save(_document);
                _savedVersion = _version;
                RaiseStateChanged();
                EditorApplication.delayCall -= RefreshWilderness;
                EditorApplication.delayCall += RefreshWilderness;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                EditorUtility.DisplayDialog("Points of interest", $"The points could not be saved: {e.Message}", "OK");
                return false;
            }
        }

        // Saved points of interest change where wilderness grows or is kept clear: rebuild what no longer matches once the editor is free.
        private static void RefreshWilderness()
        {
            var line = TerrainTilePlantApply.Refresh();
            if (line != null) Debug.Log(line);
        }

        internal override void Focus()
        {
            var changed = false;
            if (File.GetLastWriteTimeUtc(ZoneLayoutStore.PATH) != _layoutStamp)
            {
                OpenLayout();
                changed = true;
            }
            var stamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
            if (stamp != _groundStamp)
            {
                _groundStamp = stamp;
                _ground = WaterGround.Open();
                changed = true;
            }
            if (!changed) return;
            Sync(true);
            SceneView.RepaintAll();
        }

        internal override void Update() { }

        internal override void Leave() => StopPlacing();

        private void Changed(bool details = true)
        {
            _version++;
            _look = true;
            RaiseStateChanged();
            Sync(details);
            SceneView.RepaintAll();
        }

        private void Select(int id)
        {
            StopPlacing();
            _selected = id;
            Sync(true);
            SceneView.RepaintAll();
        }

        private void StartPlacing()
        {
            if (_document == null) return;
            _placing = true;
            Sync(true);
            SceneView.RepaintAll();
        }

        private void StopPlacing()
        {
            if (!_placing) return;
            _placing = false;
            Sync(true);
            SceneView.RepaintAll();
        }

        private void Place(Vector2 position)
        {
            var point = _document.Add(_newKind, position);
            _placing = false;
            _selected = point.ID;
            Changed();
        }

        private void Delete(PointOfInterest point)
        {
            if (!EditorUtility.DisplayDialog("Points of interest", $"Delete {point.Name}?", "Delete", "Keep")) return;
            _document.Points.Remove(point);
            _selected = 0;
            Changed();
        }

        // The points within NEAR of the view's pivot, nearest first.
        private void FindNear(Vector2 pivot)
        {
            _pivot = pivot;
            _look = false;
            _near.Clear();
            if (_document == null) return;
            foreach (var point in _document.Points)
                if (Mathf.Abs(point.Position.x - pivot.x) <= NEAR && Mathf.Abs(point.Position.y - pivot.y) <= NEAR) _near.Add(point);
            _near.Sort((a, b) => (a.Position - pivot).sqrMagnitude.CompareTo((b.Position - pivot).sqrMagnitude));
        }

        private string ZoneOf(PointOfInterest point)
        {
            if (_layout == null) return "Zones could not be read";
            var subzone = _layout.Locate(point.Position, out var zone);
            return subzone == null ? "None" : $"{zone.Name} › {subzone.Name}";
        }

        private static Color KindColour(PoiKind kind) => kind switch
        {
            PoiKind.SpawnPoint => new Color(1f, 0.45f, 0.25f),
            PoiKind.ResurrectionPoint => new Color(0.45f, 0.8f, 1f),
            PoiKind.StartingPoint => new Color(0.4f, 0.9f, 0.45f),
            _ => new Color(1f, 0.85f, 0.2f)
        };

        private void Frame(PointOfInterest point)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return;
            var place = LocalTerrainScene.Place(_ground, point.Position, view.pivot.y, point.Lift);
            var size = Mathf.Max(point.Radius * 2f, 24f);
            view.Frame(new Bounds(place, new Vector3(size, size, size)), false);
        }

        private void OnHeightsChanged(Terrain terrain, RectInt region, bool synced)
        {
            if (!synced) return;
            _ground?.Forget(terrain);
            SceneView.RepaintAll();
        }

        private void OnUndo()
        {
            _ground?.Forget();
            SceneView.RepaintAll();
        }
    }
}
