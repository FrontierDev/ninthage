using System;
using System.Collections.Generic;
using System.IO;
using Game.Editor.WorldEditorV2.Data;
using Game.Shared.Utility;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// The Zones tab of the Gameplay Editor: zones, each made of sub-zones drawn as outlines on the exported terrain, with every
    /// sub-zone's level range, music and environment profile. Saved in WorldAuthoring/Zones/layout.json (ZoneLayoutStore).
    /// </summary>
    internal sealed partial class ZoneTool : LocalTerrainTool
    {
        private ZoneLayout _layout;
        private WaterGround _ground;
        private DateTime _groundStamp;
        private string _error;
        private int _version, _savedVersion;
        private int _zoneID, _subzoneID;    // the selection; sub-zone 0 is the zone itself
        private bool _drawing;              // clicks in the Scene view add corners to the draft outline
        private int _redrawID;              // the sub-zone whose outline the draft replaces; 0 makes a new sub-zone
        private readonly List<Vector2> _draft = new();
        private bool _showFill = true, _showBorders = true, _showLabels = true;

        internal override string Title => "Zones";
        internal override bool Dirty => _version != _savedVersion;

        private LayoutZone SelectedZone => _layout?.Find(_zoneID);
        private LayoutSubzone SelectedSubzone => _subzoneID == 0 || _layout == null ? null : _layout.FindSubzone(_subzoneID, out _);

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
            _layout = null;
            _ground = null;
            ForgetScene();
        }

        internal override void Reload()
        {
            _drawing = false;
            _draft.Clear();
            try
            {
                _layout = ZoneLayoutStore.Open();
                _error = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _layout = null;
                _error = e.Message;
            }
            _ground = WaterGround.Open();
            _groundStamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
            _version = _savedVersion = 0;
            if (SelectedZone == null) _zoneID = _subzoneID = 0;
            else if (SelectedSubzone == null) _subzoneID = 0;
            ForgetScene();
            RaiseStateChanged();
            Sync(true);
            SceneView.RepaintAll();
        }

        internal override bool Save()
        {
            if (_layout == null) return true;
            try
            {
                ZoneLayoutStore.Save(_layout);
                _savedVersion = _version;
                RaiseStateChanged();
                EditorApplication.delayCall -= RefreshWilderness;
                EditorApplication.delayCall += RefreshWilderness;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                EditorUtility.DisplayDialog("Zones", $"The zones could not be saved: {e.Message}", "OK");
                return false;
            }
        }

        // Saved zones change where wilderness grows or is kept clear: rebuild what no longer matches once the editor is free.
        private static void RefreshWilderness()
        {
            var line = TerrainTilePlantApply.Refresh();
            if (line != null) Debug.Log(line);
        }

        internal override void Focus()
        {
            var stamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
            if (stamp == _groundStamp) return;
            _groundStamp = stamp;
            _ground = WaterGround.Open();
            ForgetScene();
            Sync(false);
            SceneView.RepaintAll();
        }

        internal override void Update() { }

        internal override void Leave() => StopDrawing(false);

        // Something in the layout changed. Rebuilding the panel's details would drop the field being typed in, so a field that
        // changed its own value passes false.
        private void Changed(bool details = true)
        {
            _version++;
            ForgetScene();
            RaiseStateChanged();
            Sync(details);
            SceneView.RepaintAll();
        }

        private void Select(int zoneID, int subzoneID)
        {
            if (_drawing) StopDrawing(false);
            _zoneID = zoneID;
            _subzoneID = subzoneID;
            Sync(true);
            SceneView.RepaintAll();
        }

        private void AddZone()
        {
            if (_layout == null) return;
            var zone = _layout.AddZone($"Zone {_layout.NextZoneID}");
            if (zone == null)
            {
                EditorUtility.DisplayDialog("Zones", $"The world already has {ZoneLayout.MAX_ZONES} zones.", "OK");
                return;
            }
            Select(zone.ID, 0);
            Changed();
        }

        private void DeleteZone(LayoutZone zone)
        {
            if (!EditorUtility.DisplayDialog("Zones", $"Delete {zone.Name} and its {zone.Subzones.Count} sub-zones?", "Delete", "Keep")) return;
            _layout.Zones.Remove(zone);
            Select(0, 0);
            Changed();
        }

        private void DeleteSubzone(LayoutZone zone, LayoutSubzone subzone)
        {
            if (!EditorUtility.DisplayDialog("Zones", $"Delete the sub-zone {subzone.Name}?", "Delete", "Keep")) return;
            zone.Subzones.Remove(subzone);
            Select(zone.ID, 0);
            Changed();
        }

        // Starts a draft outline: for a new sub-zone of the selected zone, or to replace the selected sub-zone's outline.
        private void StartDrawing(bool redraw)
        {
            if (SelectedZone is not { } zone) return;
            if (!redraw && zone.Subzones.Count >= ZoneLayout.MAX_SUBZONES)
            {
                EditorUtility.DisplayDialog("Zones", $"{zone.Name} already has {ZoneLayout.MAX_SUBZONES} sub-zones.", "OK");
                return;
            }
            _redrawID = redraw ? _subzoneID : 0;
            _draft.Clear();
            _drawing = true;
            Sync(true);
            SceneView.RepaintAll();
        }

        // Ends the draft. Keeping it makes the sub-zone or replaces the outline; a draft with too few corners is dropped.
        private void StopDrawing(bool keep)
        {
            if (!_drawing) return;
            _drawing = false;
            if (keep && _draft.Count >= ZoneLayout.MIN_POINTS && SelectedZone is { } zone)
            {
                if (_redrawID != 0 && _layout.FindSubzone(_redrawID, out _) is { } redrawn)
                {
                    redrawn.Outline = new List<Vector2>(_draft);
                    _subzoneID = redrawn.ID;
                }
                else if (_layout.AddSubzone(zone, $"Sub-zone {_layout.NextSubzoneID}", _draft) is { } added)
                    _subzoneID = added.ID;
                _draft.Clear();
                Changed();
                return;
            }
            _draft.Clear();
            Sync(true);
            SceneView.RepaintAll();
        }

        private static int Level(int value) => Mathf.Clamp(value, ExperienceCalculator.MIN_LEVEL, ExperienceCalculator.MAX_LEVEL);

        private static int Profile(int value) => Mathf.Clamp(value, 0, ZoneLayout.MAX_PROFILE_ID);

        private static string Clip(string name) => name.Length > ZoneLayout.MAX_NAME_LENGTH ? name.Substring(0, ZoneLayout.MAX_NAME_LENGTH) : name;

        private static Color ZoneColour(int zoneID) => Color.HSVToRGB(Mathf.Repeat(zoneID * 0.61803398f, 1f), 0.65f, 0.95f);

        private static Color SubzoneColour(int zoneID, int subzoneID)
            => Color.HSVToRGB(Mathf.Repeat(zoneID * 0.61803398f, 1f), 0.35f + 0.5f * Mathf.Repeat(subzoneID * 0.38196601f, 1f), 0.95f);

        private static string Levels(LayoutSubzone subzone)
            => subzone.MinLevel == subzone.MaxLevel ? $"Lv {subzone.MinLevel}" : $"Lv {subzone.MinLevel}–{subzone.MaxLevel}";

        private static string Area(float squareMetres) => squareMetres >= 100000f ? $"{squareMetres / 1000000f:0.00} km²" : $"{squareMetres:0} m²";

        private void Frame(Rect bounds)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null || bounds.width <= 0f && bounds.height <= 0f && bounds.position == Vector2.zero) return;
            var centre = LocalTerrainScene.Place(_ground, bounds.center, view.pivot.y);
            view.Frame(new Bounds(centre, new Vector3(Mathf.Max(bounds.width, 64f), 64f, Mathf.Max(bounds.height, 64f))), false);
        }

        private void OnHeightsChanged(Terrain terrain, RectInt region, bool synced)
        {
            if (!synced) return;
            _ground?.Forget(terrain);
            ForgetScene();
            SceneView.RepaintAll();
        }

        private void OnUndo()
        {
            _ground?.Forget();
            ForgetScene();
            SceneView.RepaintAll();
        }
    }
}
