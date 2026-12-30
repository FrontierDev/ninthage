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
    /// The Plants tab of the Environment Editor: areas drawn as outlines on the exported terrain, each filled with the trees, bushes,
    /// boulders and logs of a placement preset from the Tree Studio, or cleared of them. Saved by region in WorldAuthoring/Plants
    /// (PlantStore) and put on the tiles by Apply (TerrainTilePlantApply). The list shows the areas near the Scene view, or every
    /// area whose name holds the search text.
    /// </summary>
    internal sealed partial class PlantTool : LocalTerrainTool
    {
        private const float SUBZONE_NEAR = 500f;   // metres round an area within which a sub-zone is offered for it
        private const int SAMPLES_A_SIDE = 8;      // places looked at across an area's bounds, for its biomes and sub-zones
        private const int MAX_NOTES = 8;

        private PlantDocument _document;
        private ZoneLayout _layout;                // read only: the sub-zones areas are filed under
        private WaterGround _ground;
        private DateTime _groundStamp, _layoutStamp, _appliedStamp;
        private string _error, _status;
        private int _version, _savedVersion;
        private int _selected;
        private bool _drawing, _running;
        private PlantAreaMode _drawMode;
        private readonly List<Vector2> _draft = new();
        private readonly List<(string Guid, PlacementPreset Preset)> _presets = new();
        private HashSet<int> _applied;             // the areas on the tiles; null when none
        private bool _showDots = true;

        internal override string Title => "Plants";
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
            _ground = null;
            ForgetScene();
        }

        internal override void Reload()
        {
            _drawing = false;
            _draft.Clear();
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
            FindPresets();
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

        // The zones are only read here, to file areas under sub-zones. A layout that can't be read leaves that out.
        private void OpenLayout()
        {
            _layoutStamp = File.GetLastWriteTimeUtc(ZoneLayoutStore.PATH);
            try { _layout = ZoneLayoutStore.Open(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { _layout = null; }
        }

        // Every placement preset of the Tree Studio, by name.
        private void FindPresets()
        {
            _presets.Clear();
            foreach (var guid in AssetDatabase.FindAssets($"t:{nameof(PlacementPreset)}"))
            {
                var preset = AssetDatabase.LoadAssetAtPath<PlacementPreset>(AssetDatabase.GUIDToAssetPath(guid));
                if (preset != null) _presets.Add((guid, preset));
            }
            _presets.Sort((a, b) => string.CompareOrdinal(a.Preset.name, b.Preset.name));
        }

        private PlacementPreset PresetOf(string guid)
        {
            foreach (var (id, preset) in _presets)
                if (id == guid) return preset.Problem() == null ? preset : null;
            return null;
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
                EditorUtility.DisplayDialog("Plants", $"The plant areas could not be saved: {e.Message}", "OK");
                return false;
            }
        }

        internal override void Focus()
        {
            if (File.GetLastWriteTimeUtc(ZoneLayoutStore.PATH) != _layoutStamp) OpenLayout();
            var stamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
            if (stamp != _groundStamp)
            {
                _groundStamp = stamp;
                _ground = WaterGround.Open();
            }
            FindPresets();   // presets may have been made, renamed or changed in the Tree Studio
            RefreshApplied();
            ForgetScene();
            Sync(true);
            SceneView.RepaintAll();
        }

        internal override void Update() { }

        internal override void Leave()
        {
            StopDrawing(false);
            StopBrushing();
        }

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

        private void StartDrawing(PlantAreaMode mode)
        {
            if (_document == null) return;
            StopBrushing();
            _drawing = true;
            _drawMode = mode;
            _draft.Clear();
            Sync(true);
            SceneView.RepaintAll();
        }

        // Finishing makes an area of the draft when it has enough corners; it is filed under the sub-zone that covers most of it,
        // and a Fill area gets the preset suggested first there.
        private void StopDrawing(bool keep)
        {
            if (!_drawing) return;
            _drawing = false;
            if (keep && _draft.Count >= PlantDocument.MIN_POINTS) Make(_drawMode, _draft);
            _draft.Clear();
            Sync(true);
            SceneView.RepaintAll();
        }

        private void Make(PlantAreaMode mode, IReadOnlyList<Vector2> outline)
        {
            var area = _document.Add(mode, outline);
            var bounds = area.Bounds();
            if (bounds.width > PlantDocument.MAX_SPAN || bounds.height > PlantDocument.MAX_SPAN)
            {
                _document.Areas.Remove(area);
                _status = $"An area can be at most {PlantDocument.MAX_SPAN:0} m across; draw it as two.";
                return;
            }
            var subzones = SubzonesNear(area);
            if (subzones.Count > 0 && subzones[0].Covered > 0) area.SubzoneID = subzones[0].Subzone.ID;
            if (mode == PlantAreaMode.Fill)
            {
                var suggested = Suggested(area);
                if (suggested.Count > 0) area.Preset = suggested[0];
                else if (_presets.Count > 0) area.Preset = _presets[0].Guid;
            }
            _selected = area.ID;
            Changed();
        }

        private void Delete(PlantArea area)
        {
            if (!EditorUtility.DisplayDialog("Plants", $"Delete {area.Name}? What it placed stays on the tiles until you apply.", "Delete", "Keep")) return;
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

        #region Biomes, sub-zones and presets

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
        /// The GUIDs of the presets that belong where an area is: those with one of its biomes, or with the zone of its sub-zone, in
        /// their Homes. The best first: most of its biomes, then its zone, then by name.
        /// </summary>
        private List<string> Suggested(PlantArea area)
        {
            var biomes = BiomesOf(area);
            string zone = null;
            if (_layout != null && area.SubzoneID != 0 && _layout.FindSubzone(area.SubzoneID, out var found) != null) zone = found.Name;
            var scored = new List<(string Guid, string Name, int Score)>();
            foreach (var (guid, preset) in _presets)
            {
                var score = 0;
                foreach (var biome in biomes)
                    if (preset.Homes.Biomes.Contains(biome)) score += 2;
                if (zone != null && preset.Homes.Zones.Contains(zone)) score += 1;
                if (score > 0) scored.Add((guid, preset.name, score));
            }
            scored.Sort((a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : string.CompareOrdinal(a.Name, b.Name));
            return scored.ConvertAll(entry => entry.Guid);
        }

        /// <summary>
        /// The sub-zones an area can be filed under: those whose outline comes within <see cref="SUBZONE_NEAR"/> of its bounds. The best
        /// first: most of the area's sample places inside it (Covered), then the nearest middle.
        /// </summary>
        private List<(LayoutZone Zone, LayoutSubzone Subzone, int Covered)> SubzonesNear(PlantArea area)
        {
            var near = new List<(LayoutZone Zone, LayoutSubzone Subzone, int Covered)>();
            if (_layout == null) return near;
            var bounds = area.Bounds();
            var grown = Rect.MinMaxRect(bounds.xMin - SUBZONE_NEAR, bounds.yMin - SUBZONE_NEAR, bounds.xMax + SUBZONE_NEAR, bounds.yMax + SUBZONE_NEAR);
            var samples = Samples(area);
            foreach (var zone in _layout.Zones)
                foreach (var subzone in zone.Subzones)
                {
                    if (subzone.Outline.Count < ZoneLayout.MIN_POINTS || !subzone.Bounds().Overlaps(grown)) continue;
                    var covered = 0;
                    foreach (var place in samples)
                        if (_layout.Locate(place, out _) == subzone) covered++;
                    near.Add((zone, subzone, covered));
                }
            var middle = bounds.center;
            near.Sort((a, b) => a.Covered != b.Covered ? b.Covered.CompareTo(a.Covered)
                : (a.Subzone.Bounds().center - middle).sqrMagnitude.CompareTo((b.Subzone.Bounds().center - middle).sqrMagnitude));
            return near;
        }

        private string SubzoneName(int id)
        {
            if (id == 0) return "None";
            if (_layout == null) return $"Sub-zone {id} (zones could not be read)";
            var subzone = _layout.FindSubzone(id, out var zone);
            return subzone == null ? $"Sub-zone {id} (gone)" : $"{zone.Name} › {subzone.Name}";
        }

        #endregion

        // Drops the area's hand edits; its tiles are built again by the next Apply without taking in what their scenes hold.
        private void ForgetEdits(PlantArea area)
        {
            if (!EditorUtility.DisplayDialog("Plants", $"Forget every hand edit of {area.Name}? The next Apply builds its tiles as the area alone places them.", "Forget", "Cancel")) return;
            area.Removed.Clear();
            area.Placed.Clear();
            area.Forgotten++;
            Changed();
        }

        #region Applying

        // Saves first: what is put on the tiles is always what is in the files.
        private void Apply(bool remove, bool everything = false)
        {
            StopDrawing(false);
            StopBrushing();
            if (Dirty && !Save()) return;
            _error = _status = null;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            _running = true;
            try
            {
                var report = remove ? TerrainTilePlantApply.Remove(_document) : TerrainTilePlantApply.Apply(_document, everything);
                if (report.Edits > 0)
                {
                    _version++;   // hand edits were taken in from the tile scenes
                    Save();
                }
                _status = (report.Stopped ? "Stopped before all of it was done: the rest waits for the next time.\n" : "")
                    + (remove ? $"Plants removed from {report.Tiles:N0} tiles."
                        : report.Tiles == 0 ? "The tiles already hold these areas: nothing had to be built."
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
