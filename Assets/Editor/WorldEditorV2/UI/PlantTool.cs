using System;
using System.Collections.Generic;
using System.IO;
using Game.Editor.TreeStudio;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// The Wilderness tab of the Environment Editor. Sub-zones fill themselves with what is set for them in the Gameplay Editor's
    /// Zones tab (one fill area each, kept in step by PlantDocument.Sync); outside the sub-zones, wilderness is painted with a brush,
    /// each painted area with its own amounts. Saved by region in WorldAuthoring/Plants (PlantStore) and baked into the tiles by Bake
    /// (TerrainTilePlantApply). The list shows the areas near the Scene view, or every area whose name holds the search text.
    /// </summary>
    internal sealed partial class PlantTool : LocalTerrainTool
    {
        private const int MAX_NOTES = 8;

        private PlantDocument _document;
        private ZoneLayout _layout;                // read only: the sub-zones and their mixes, as saved
        private WildMixes _mixes = new();          // the areas' mixes as presets, for the dots and facts; made again after every change
        private WaterGround _ground;
        private Func<bool> _busy;   // told to TerrainTilePlantApply.Busy while the tab is open
        private DateTime _groundStamp, _layoutStamp, _appliedStamp;
        private string _error, _status;
        private int _version, _savedVersion;
        private int _selected;
        private bool _running;
        private HashSet<int> _applied;             // the areas on the tiles; null when none
        private bool _showDots = true;

        internal override string Title => "Wilderness";
        internal override bool Dirty => _version != _savedVersion;

        private PlantArea Selected => _document?.Find(_selected);
        /// <summary>The selected area when it is painted (not a sub-zone's fill): the one the brush and the corner handles change.</summary>
        private PlantArea Painted => Selected is { FillsSubzone: 0 } area ? area : null;

        internal override void Enable()
        {
            TerrainCallbacks.heightmapChanged += OnHeightsChanged;
            Undo.undoRedoPerformed += OnUndo;
            _busy = () => Dirty;
            TerrainTilePlantApply.Busy = _busy;
            TerrainTilePlantApply.Refreshed += OnRefreshed;
            Reload();
        }

        // Another tool rebuilt the wilderness and saved the areas: read them again, unless this tab holds changes of its own.
        private void OnRefreshed()
        {
            if (!Dirty && !_running) Reload();
        }

        internal override void Disable()
        {
            TerrainCallbacks.heightmapChanged -= OnHeightsChanged;
            Undo.undoRedoPerformed -= OnUndo;
            if (TerrainTilePlantApply.Busy == _busy) TerrainTilePlantApply.Busy = null;
            TerrainTilePlantApply.Refreshed -= OnRefreshed;
            _document = null;
            _layout = null;
            _mixes.Dispose();
            _ground = null;
            ForgetScene();
        }

        internal override void Reload()
        {
            StopBrushing();
            try
            {
                _document = PlantStore.Open();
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
            _appliedStamp = default;
            RefreshApplied();
            _version = _savedVersion = 0;
            SyncFills();
            if (Selected == null) _selected = 0;
            ForgetScene();
            RaiseStateChanged();
            Sync(true);
            SceneView.RepaintAll();
        }

        // The zones are only read here: their saved outlines and mixes decide what grows. A layout that can't be read grows nothing.
        private void OpenLayout()
        {
            _layoutStamp = File.GetLastWriteTimeUtc(ZoneLayoutStore.PATH);
            _mixes.Dispose();
            _mixes = new WildMixes();
            try { _layout = ZoneLayoutStore.Open(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _layout = null;
                _status = $"The zones could not be read, so nothing grows: {e.Message}";
            }
            ForgetDots();
        }

        // One fill area for every sub-zone, with its name and outline: a change is unsaved until Save or Bake.
        private void SyncFills()
        {
            if (_document == null || !_document.Sync(_layout)) return;
            _version++;
            ForgetMixes();
            RaiseStateChanged();
        }

        private void ForgetMixes()
        {
            _mixes.Dispose();
            _mixes = new WildMixes();
        }

        internal override bool Save()
        {
            if (_document == null) return true;
            try
            {
                PlantStore.Save(_document);
                _savedVersion = _version;
                RaiseStateChanged();
                Sync(false);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                EditorUtility.DisplayDialog("Wilderness", $"The wilderness areas could not be saved: {e.Message}", "OK");
                return false;
            }
        }

        internal override void Focus()
        {
            if (File.GetLastWriteTimeUtc(ZoneLayoutStore.PATH) != _layoutStamp) OpenLayout();   // sub-zones or their mixes were saved in the Gameplay Editor
            SyncFills();
            var stamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
            if (stamp != _groundStamp)
            {
                _groundStamp = stamp;
                _ground = WaterGround.Open();
            }
            RefreshApplied();
            ForgetScene();
            Sync(true);
            SceneView.RepaintAll();
        }

        internal override void Update() { }

        internal override void Leave() => StopBrushing();

        private void Changed(bool details = true)
        {
            _version++;
            ForgetMixes();
            ForgetScene();
            RaiseStateChanged();
            Sync(details);
            SceneView.RepaintAll();
        }

        private void Select(int id)
        {
            _selected = id;
            ForgetDots();
            Sync(true);
            SceneView.RepaintAll();
        }

        // A new area from a brush stroke, on top of all others.
        private void Make(IReadOnlyList<Vector2> outline)
        {
            var area = _document.Add(outline);
            _selected = area.ID;
            Changed();
        }

        private void Delete(PlantArea area)
        {
            if (!EditorUtility.DisplayDialog("Wilderness", $"Delete {area.Name}? What it placed stays on the tiles until you bake.", "Delete", "Keep")) return;
            _document.Areas.Remove(area);
            _selected = 0;
            Changed();
        }

        // One step up (later in the list, so on top) or down.
        private void Move(PlantArea area, int by)
        {
            var at = _document.Areas.IndexOf(area);
            var to = Mathf.Clamp(at + by, 0, _document.Areas.Count - 1);
            if (to == at) return;
            _document.Areas.RemoveAt(at);
            _document.Areas.Insert(to, area);
            Changed();
        }

        // Drops the area's hand edits; its tiles are built again by the next Bake without taking in what their scenes hold.
        private void ForgetEdits(PlantArea area)
        {
            if (!EditorUtility.DisplayDialog("Wilderness", $"Forget every hand edit of {area.Name}? The next Bake builds its tiles as the area alone places them.", "Forget", "Cancel")) return;
            area.Removed.Clear();
            area.Placed.Clear();
            area.Forgotten++;
            Changed();
        }

        #region Baking

        // Saves first, with the sub-zone fills brought in step: what is put on the tiles is always what is in the files, the saved zones included.
        private void Apply(bool remove, bool everything = false)
        {
            StopBrushing();
            _error = _status = null;
            OpenLayout();
            if (_layout == null && !remove)
            {
                // Baking without the zones would take every plant off the tiles.
                _error = _status;
                _status = null;
                Sync(true);
                return;
            }
            SyncFills();
            if (!Save()) return;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            _running = true;
            try
            {
                var report = remove ? TerrainTilePlantApply.Remove(_document) : TerrainTilePlantApply.Apply(_document, _layout, everything);
                if (report.Edits > 0)
                {
                    _version++;   // hand edits were taken in from the tile scenes
                    Save();
                }
                _status = (report.Stopped ? "Stopped before all of it was done: the rest waits for the next time.\n" : "")
                    + (remove ? $"Wilderness removed from {report.Tiles:N0} tiles."
                        : report.Tiles == 0 ? "The tiles already hold these areas and mixes: nothing had to be built."
                        : $"Built {report.Tiles:N0} tiles, with {report.Placed:N0} things on them.")
                    + (report.Made > 0 ? $"\nMade the missing prefabs of {report.Made:N0} species." : "")
                    + (report.Edits > 0 ? $"\nKept {report.Edits:N0} hand edits from the tile scenes." : "")
                    + (report.Notes.Count > 0 ? "\n" + string.Join("\n", report.Notes.GetRange(0, Mathf.Min(report.Notes.Count, MAX_NOTES))) : "")
                    + (report.Notes.Count > MAX_NOTES ? $"\nAnd {report.Notes.Count - MAX_NOTES:N0} more." : "");
            }
            catch (Exception e) when (e is InvalidOperationException || e is InvalidDataException || e is IOException) { _error = e.Message; }
            finally { _running = false; }
            _appliedStamp = default;
            RefreshApplied();
            Sync(true);
            SceneView.RepaintAll();
        }

        private void RefreshApplied()
        {
            var recorded = File.GetLastWriteTimeUtc(TerrainTilePlantApply.APPLIED_PATH);
            if (recorded == _appliedStamp) return;
            _appliedStamp = recorded;
            try { _applied = TerrainTilePlantApply.Applied()?.Areas; }
            catch (InvalidDataException e)
            {
                _applied = null;
                _error = e.Message;
            }
        }

        #endregion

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
