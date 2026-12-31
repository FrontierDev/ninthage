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
    /// The Wilderness tab of the Environment Editor: wilderness painted with a brush on the exported terrain. What grows there is set
    /// per sub-zone in the Gameplay Editor's Zones tab (LayoutSubzone.Wilderness); each spot takes the mix of the sub-zone it lies in.
    /// Saved by region in WorldAuthoring/Plants (PlantStore) and baked into the tiles by Bake (TerrainTilePlantApply). The list shows
    /// the areas near the Scene view, or every area whose name holds the search text.
    /// </summary>
    internal sealed partial class PlantTool : LocalTerrainTool
    {
        private const int SAMPLES_A_SIDE = 8;      // places looked at across an area's bounds, for its biomes and sub-zones
        private const int MAX_NOTES = 8;

        private PlantDocument _document;
        private ZoneLayout _layout;                // read only: the sub-zones and their mixes, as saved
        private WildMixes _mixes = new();          // the layout's mixes as presets, for the dots and facts
        private WaterGround _ground;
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

        #region Biomes and sub-zones

        // Places spread over an area's bounds that lie inside it, never none: its first corner when none of the grid does.
        private static List<Vector2> Samples(PlantArea area)
        {
            var bounds = area.Bounds();
            var samples = new List<Vector2>();
            for (var k = 0; k < SAMPLES_A_SIDE; k++)
                for (var i = 0; i < SAMPLES_A_SIDE; i++)
                {
                    var place = new Vector2(bounds.xMin + (i + 0.5f) * bounds.width / SAMPLES_A_SIDE, bounds.yMin + (k + 0.5f) * bounds.height / SAMPLES_A_SIDE);
                    if (area.Contains(place)) samples.Add(place);
                }
            if (samples.Count == 0) samples.Add(area.Outline[0]);
            return samples;
        }

        /// <summary>The biomes of the World Editor's environmental data under an area, the most common first; empty when that data can't be read.</summary>
        private static List<string> BiomesOf(PlantArea area)
        {
            var fields = WaterWind.Fields(out _);
            if (fields == null) return new List<string>();
            var counts = new Dictionary<string, int>();
            foreach (var place in Samples(area))
            {
                var name = fields.BiomeName(fields.SampleAt(place.x, place.y).BiomeID);
                counts[name] = counts.TryGetValue(name, out var count) ? count + 1 : 1;
            }
            var names = new List<string>(counts.Keys);
            names.Sort((a, b) => counts[a] != counts[b] ? counts[b].CompareTo(counts[a]) : string.CompareOrdinal(a, b));
            return names;
        }

        /// <summary>
        /// The sub-zones on top under an area's sample places, with the share of places each covers, the most first. A null sub-zone
        /// stands for the places in none.
        /// </summary>
        private List<(LayoutZone Zone, LayoutSubzone Subzone, float Share)> SubzonesOf(PlantArea area)
        {
            var counts = new Dictionary<LayoutSubzone, (LayoutZone Zone, int Count)>();
            var samples = Samples(area);
            var none = 0;
            foreach (var place in samples)
            {
                LayoutZone zone = null;
                var subzone = _layout?.Locate(place, out zone);
                if (subzone == null)
                {
                    none++;
                    continue;
                }
                counts[subzone] = (zone, counts.TryGetValue(subzone, out var was) ? was.Count + 1 : 1);
            }
            var found = new List<(LayoutZone Zone, LayoutSubzone Subzone, float Share)>();
            foreach (var (subzone, (zone, count)) in counts) found.Add((zone, subzone, (float)count / samples.Count));
            if (none > 0) found.Add((null, null, (float)none / samples.Count));
            found.Sort((a, b) => b.Share.CompareTo(a.Share));
            return found;
        }

        #endregion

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

        // Saves first: what is put on the tiles is always what is in the files, the saved zones included.
        private void Apply(bool remove, bool everything = false)
        {
            StopBrushing();
            if (Dirty && !Save()) return;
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
