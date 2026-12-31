using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Editor.TreeStudio;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Bakes what grows into the exported tiles: each tile's scene gets a Plants object at its root, with one child per area (a
    /// sub-zone's fill, or a painted wilderness area) that holds the prefabs it places there (PlantDocument.Lay). Missing prefabs of
    /// the species the mixes pick are made first. Nothing is placed in water or on the wet foot of a shore,
    /// on a road or within an item's room of it, in a hole of the terrain (cave mouths), or on ground steeper than an item's
    /// MaxSlope. Plants are the last layer: apply them again after roads, water or the ground change. What the tiles hold is
    /// recorded (<see cref="APPLIED_PATH"/>), so only the tiles a change reaches are built again.
    /// Hand edits: before a tile is built again, what was deleted, moved, turned, scaled or added under an area's object in its
    /// scene is taken into that area (PlantArea.Removed and Placed), so it stays so. What each tile was given is kept beside the
    /// scenes (<see cref="BUILT_FOLDER"/>) to tell edits apart from what was built.
    /// </summary>
    internal static class TerrainTilePlantApply
    {
        internal const string OBJECT_NAME = "Plants";
        internal const string APPLIED_PATH = TerrainChunkExport.SCENE_FOLDER + "/Plants.applied.json";
        internal const string BUILT_FOLDER = TerrainChunkExport.SCENE_FOLDER + "/Plants";
        // Raise this with every change to how plants are laid out or stood on a tile: the next Apply then builds them all.
        internal const int BUILD = 4;

        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const int R = TerrainChunkExport.HEIGHTMAP_RESOLUTION;
        private const float SHORE_EDGE = 0.2f;        // shore map Edge (WaterShore) below which nothing is placed: under water, and the wet foot of a shore
        private const float MOST_ROAD_ROOM = 4.9f;    // the road map holds distances to a road up to RoadPaint's reach of 5 m
        private const int RECORD_EVERY = 16;          // tiles built between two writes of the record
        private const float VERGE = 2.5f;             // metres from a road's edge kept clear of bushes, logs and fallen trees (trees keep MOST_ROAD_ROOM)
        private const float SPAWN_CLEAR = 8f;         // metres kept clear round a spawn or resurrection point, at the least
        private const float CLEAR_FEATHER = 4f;       // metres past a point's clearing over which things thin back in
        private const float CAVE_CLEAR = 6f;          // metres from a terrain hole (a cave's mouth) kept clear of trees, bushes and logs
        private const float RIVER_BANK = 3f;          // metres past a river's half width that still take its flow
        private const float CAVE_CLEAR_ROCKS = 2f;    // the same for boulders, which may crowd a mouth
        private const float MOVED = 0.01f;            // metres, degrees / 50 and scale a thing may differ from what was built before it counts as moved
        private const int BUILT_MAGIC = 0x4C50414E, BUILT_FORMAT = 1;   // "NAPL"
        private static readonly Regex SPOT_NAME = new(@" @(-?\d+),(-?\d+)$"), PLACED_NAME = new(@" #(\d+)$"), HOLDER_NAME = new(@" \(area (\d+)\)$");

        internal sealed class Report
        {
            internal int Tiles, Placed;                        // tiles built; things placed on them
            internal int Edits;                                // hand edits taken into the document: save it
            internal int Made;                                 // species whose missing prefabs were made
            internal readonly List<string> Notes = new();      // one sentence per area, item or tile left out
            internal bool Stopped;                             // by the user, before all were done
            internal bool Declined;                            // Refresh only: the user kept unsaved scenes open, so nothing was built
        }

        [Serializable]
        private sealed class AppliedArea
        {
            public int ID;
            public string Hash;   // of the area, its preset and that preset's prefabs
            public Vector2Int[] Tiles;
        }

        [Serializable]
        private sealed class TileInput
        {
            public Vector2Int Tile;
            public string Hash;   // of what the tile's plants stand on: its terrain data (heights, holes, shore and road maps) and the points of interest near it
        }

        [Serializable]
        private sealed class Record
        {
            public int Build;
            public List<AppliedArea> Areas = new();
            public List<Vector2Int> Unfinished = new();   // tiles still to build, from a run that was stopped
            public List<TileInput> Inputs = new();        // as they were when each tile was last built
        }

        /// <summary>The IDs of the areas on the tiles and how many tiles a stopped run left; null when nothing is applied. Throws <see cref="InvalidDataException"/> when the record can't be read.</summary>
        internal static (HashSet<int> Areas, int Unfinished)? Applied()
        {
            var record = ReadRecord();
            if (record.Areas.Count == 0 && record.Unfinished.Count == 0) return null;
            return (new HashSet<int>(record.Areas.Select(area => area.ID)), record.Unfinished.Count);
        }

        /// <summary>
        /// Brings the exported tiles up to date with the document: the tiles that an area which was added, changed or removed reaches
        /// now or reached before are built again, with everything on them. Hand edits in their scenes are first taken into the
        /// document (<see cref="Report.Edits"/>), which the caller then saves; they don't count as changes to an area. With <paramref name="everything"/> every tile any area
        /// reaches is. Records progress as it goes, so a run that is stopped can be finished by the next one. Scenes that are not
        /// open are opened and closed again, and every changed scene is saved; the caller has already asked about unsaved scenes.
        /// Throws <see cref="InvalidOperationException"/> when the export manifest is missing, and <see cref="InvalidDataException"/>
        /// when the record can't be read.
        /// </summary>
        internal static Report Apply(PlantDocument document, ZoneLayout layout, bool everything = false) => Apply(document, layout, everything, null);

        // As Apply; `ask` (when given) is asked before the first tile is opened, and nothing is built when it answers false.
        private static Report Apply(PlantDocument document, ZoneLayout layout, bool everything, Func<bool> ask)
        {
            if (!File.Exists(TerrainChunkExport.MANIFEST_PATH)) throw new InvalidOperationException($"{TerrainChunkExport.MANIFEST_PATH} is missing: export the terrain first.");
            var report = new Report();
            MakeMissingPrefabs(document, layout, report);
            using var mixes = new Mixes(layout);
            var wanted = new List<AppliedArea>();
            foreach (var area in document.Areas)
            {
                // Its mix and the species picked for it, and the outlines of the sub-zones under it, which decide where it grows.
                var preset = mixes.Get(area);
                var text = AreaText(area) + "|" + mixes.Text(area);
                foreach (var subzone in PlantDocument.SubzonesUnder(area, layout))
                {
                    // A neighbouring sub-zone's fill decides whether this one blends into it at the edge.
                    var fill = document.Areas.Find(other => other.FillsSubzone == subzone.ID);
                    text += "|" + subzone.ID + ":" + JsonUtility.ToJson(new OutlineText { Outline = subzone.Outline }) + (fill != null && fill != area ? ":" + mixes.Text(fill) : "");
                }
                var reach = preset != null ? PlacementLayout.Reach(preset) : 0f;
                wanted.Add(new AppliedArea { ID = area.ID, Hash = Hash128.Compute(text).ToString(), Tiles = TilesOf(area.LayBounds(), reach) });
            }
            Bring(document, layout, mixes, wanted, ReadRecord(), everything, report, Clearings(report), null, ask, Rivers(report));
            return report;
        }

        // Saves the prefabs of every species a mix uses whose prefabs of a form it places are missing, as the Tree Studio's Save does.
        private static void MakeMissingPrefabs(PlantDocument document, ZoneLayout layout, Report report)
        {
            var missing = new List<StudioEntry>();
            using (var mixes = new WildMixes())
                foreach (var area in document.Areas)
                {
                    var preset = mixes.Get(area, layout);
                    if (preset == null) continue;
                    foreach (var item in preset.Items)
                        if (item.Species != null && !missing.Contains(item.Species) && PlacementPrefabs.Of(item.Species, item.Form).Count == 0) missing.Add(item.Species);
                }
            try
            {
                for (var i = 0; i < missing.Count; i++)
                {
                    EditorUtility.DisplayProgressBar("Making prefabs", missing[i].name, (float)i / missing.Count);
                    var folder = missing[i] switch
                    {
                        TreeSpecies tree => TreeBaker.Save(tree),
                        BushSpecies bush => TreeBaker.Save(bush),
                        RockSpecies rock => TreeBaker.Save(rock),
                        LogSpecies log => TreeBaker.Save(log),
                        WaterSpecies water => TreeBaker.Save(water),
                        _ => null
                    };
                    if (folder == null) report.Notes.Add($"{missing[i].name}: its prefabs could not be made (its shaders are missing), so none is placed. Open the Tree Studio to see why.");
                    else report.Made++;
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        /// <summary>Set by the Environment Editor's Wilderness tab: true while it holds changes not yet saved, so <see cref="Refresh"/> leaves the tiles alone.</summary>
        internal static Func<bool> Busy;

        /// <summary>Raised after <see cref="Refresh"/> saved the areas (hand edits taken in, fills following their sub-zones), so an open Wilderness tab reads them again.</summary>
        internal static event Action Refreshed;

        /// <summary>
        /// After roads, water, terrain, caves, zones or points of interest changed: when wilderness has been baked, builds again the
        /// tiles it no longer matches, as Bake would (only those whose ground, nearby points or areas changed). Asks about unsaved
        /// scenes first, when there is something to build. Returns a line for the caller's status, or null when nothing had to be built.
        /// </summary>
        internal static string Refresh()
        {
            try
            {
                if (Applied() == null) return null;
                if (Busy != null && Busy()) return "Wilderness was not rebuilt: the Wilderness tab has unsaved changes. Press Bake there.";
                var document = PlantStore.Open();
                var layout = ZoneLayoutStore.Open();
                var changed = document.Sync(layout);
                var report = Apply(document, layout, false, EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo);
                if (report.Declined) return "Wilderness was not rebuilt: press Bake in Environment Editor › Wilderness when ready.";
                if (changed || report.Edits > 0)
                {
                    PlantStore.Save(document);
                    Refreshed?.Invoke();
                }
                if (report.Tiles == 0) return null;
                return $"Wilderness rebuilt on {report.Tiles:N0} tiles." + (report.Stopped ? " Stopped before all were done: press Bake in the Wilderness tab to finish." : "");
            }
            catch (Exception e) when (e is InvalidOperationException || e is InvalidDataException || e is IOException || e is UnauthorizedAccessException)
            {
                return $"Wilderness was not rebuilt: {e.Message}";
            }
        }

        /// <summary>Takes every plant off the exported tiles. The areas are kept, and hand edits are first taken into them (<see cref="Report.Edits"/>).</summary>
        internal static Report Remove(PlantDocument document)
        {
            var report = new Report();
            using var mixes = new Mixes(null);
            Bring(document, null, mixes, new List<AppliedArea>(), ReadRecord(), true, report, new List<Clearing>(), new PlantDocument());
            return report;
        }

        // An area as text, without its hand edits: taking edits in from a tile must not count as a change that builds its other tiles.
        private static string AreaText(PlantArea area)
        {
            var (removed, placed, next) = (area.Removed, area.Placed, area.NextPlacedID);
            (area.Removed, area.Placed, area.NextPlacedID) = (new List<Vector2Int>(), new List<PlacedPlant>(), 0);
            try { return JsonUtility.ToJson(area); }
            finally { (area.Removed, area.Placed, area.NextPlacedID) = (removed, placed, next); }
        }

        // Turns what the tiles hold, which is `record`, into `wanted`: hand edits are taken into `document`, and `placing` (document when null) is placed.
        // Tiles whose ground or nearby points of interest changed since they were built are built again too.
        private static void Bring(PlantDocument document, ZoneLayout layout, Mixes mixes, List<AppliedArea> wanted, Record record, bool everything, Report report,
            List<Clearing> clearings, PlantDocument placing = null, Func<bool> ask = null, List<RiverAt> rivers = null)
        {
            everything |= record.Build != BUILD;
            var was = record.Areas.ToDictionary(area => area.ID);
            var open = new HashSet<Vector2Int>(record.Unfinished);
            var inputs = new Dictionary<Vector2Int, string>();
            foreach (var input in record.Inputs ?? new List<TileInput>()) inputs[input.Tile] = input.Hash;
            var now = new Dictionary<Vector2Int, string>();
            foreach (var area in wanted)
                foreach (var tile in area.Tiles)
                {
                    if (now.ContainsKey(tile)) continue;
                    now[tile] = InputHash(tile, clearings);
                    if (inputs.TryGetValue(tile, out var hash) && hash != now[tile]) open.Add(tile);
                }
            foreach (var area in wanted)
            {
                var old = was.TryGetValue(area.ID, out var found) ? found : null;
                if (!everything && old != null && old.Hash == area.Hash) continue;
                open.UnionWith(area.Tiles);
                if (old != null) open.UnionWith(old.Tiles);
            }
            var kept = new HashSet<int>(wanted.Select(area => area.ID));
            foreach (var old in record.Areas)
                if (everything || !kept.Contains(old.ID)) open.UnionWith(old.Tiles);

            // Recorded before the first tile changes, so a run that stops halfway can still be finished or removed.
            var tiles = open.OrderBy(tile => tile.y).ThenBy(tile => tile.x).ToList();
            if (tiles.Count > 0 && ask != null && !ask())
            {
                report.Declined = true;
                return;
            }
            record.Build = BUILD;
            record.Areas = wanted;
            record.Unfinished = tiles;
            // Tiles built from here on are recorded with what they stand on now; tiles no area reaches any more are forgotten.
            record.Inputs = now.Where(entry => !open.Contains(entry.Key) && inputs.ContainsKey(entry.Key))
                .Select(entry => new TileInput { Tile = entry.Key, Hash = entry.Value }).ToList();
            WriteRecord(record);
            var empty = new HashSet<(StudioEntry, int)>();
            try
            {
                for (var i = 0; i < tiles.Count; i++)
                {
                    var tile = tiles[i];
                    if (EditorUtility.DisplayCancelableProgressBar(report.Stopped ? "Stopping" : "Baking wilderness", $"World_{tile.x}_{tile.y}", (float)i / tiles.Count))
                        report.Stopped = true;
                    if (report.Stopped)
                    {
                        record.Unfinished = tiles.GetRange(i, tiles.Count - i);
                        WriteRecord(record);
                        return;
                    }
                    var note = Build(tile, document, placing ?? document, layout, mixes, empty, report, clearings, rivers ?? new List<RiverAt>());
                    if (note != null) report.Notes.Add(note);
                    if (now.TryGetValue(tile, out var built)) record.Inputs.Add(new TileInput { Tile = tile, Hash = built });
                    if ((i + 1) % RECORD_EVERY != 0) continue;
                    record.Unfinished = tiles.GetRange(i + 1, tiles.Count - i - 1);
                    WriteRecord(record);
                    EditorUtility.UnloadUnusedAssetsImmediate();
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            record.Unfinished = new List<Vector2Int>();
            WriteRecord(record);
            foreach (var (species, form) in empty)
                report.Notes.Add($"{species.name} ({PlacementPrefabs.Forms(species)[form]}): no prefabs are saved, so none were placed. Make them in the Gameplay Editor's Zones tab or save them in the Tree Studio.");
        }

        // One tile's scene: hand edits in it taken into `document`, then its Plants object built again from `placing`. Saves the scene.
        // Returns null, or why the tile was skipped.
        private static string Build(Vector2Int tile, PlantDocument document, PlantDocument placing, ZoneLayout layout, Mixes mixes, HashSet<(StudioEntry, int)> empty, Report report,
            List<Clearing> clearings, List<RiverAt> rivers)
        {
            int x = tile.x, z = tile.y;
            var scenePath = TerrainChunkExport.ScenePath(x, z);
            if (!File.Exists(scenePath)) return null;   // open sea, or not exported: nothing to place on
            var open = SceneManager.GetSceneByPath(scenePath);
            var wasOpen = open.IsValid() && open.isLoaded;
            var scene = wasOpen ? open : EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            try
            {
                Terrain terrain = null;
                GameObject old = null;
                foreach (var root in scene.GetRootGameObjects())
                {
                    if (root.name == TerrainChunkExport.TERRAIN_OBJECT_NAME && root.TryGetComponent<Terrain>(out var found)) terrain = found;
                    if (root.name == OBJECT_NAME) old = root;
                }
                if (terrain == null) return $"World_{x}_{z}: no Terrain object, skipped.";
                var ground = new Ground(terrain, clearings, rivers);
                if (old != null)
                {
                    report.Edits += TakeEdits(tile, old, document, ground, report.Notes);
                    UnityEngine.Object.DestroyImmediate(old);
                }

                var window = Rect.MinMaxRect((x - 0.5f) * CHUNK, (z - 0.5f) * CHUNK, (x + 0.5f) * CHUNK, (z + 0.5f) * CHUNK);
                var spots = new List<(PlantArea Area, PlacementLayout.Spot Spot)>();
                placing.Lay(window, layout, mixes.Get, spots, ground.Height, ground.Shore, ground.Water);
                var built = new List<Built>();
                var plants = new GameObject(OBJECT_NAME);
                SceneManager.MoveGameObjectToScene(plants, scene);
                var holders = new Dictionary<PlantArea, Transform>();
                Transform HolderOf(PlantArea area)
                {
                    if (holders.TryGetValue(area, out var holder)) return holder;
                    holder = new GameObject($"{area.Name} (area {area.ID})").transform;
                    holder.SetParent(plants.transform, false);
                    return holders[area] = holder;
                }
                foreach (var (area, spot) in spots)
                {
                    var item = mixes.Get(area).Items[spot.Item];
                    var prefabs = mixes.Prefabs(item.Species, item.Form);
                    if (prefabs.Count == 0)
                    {
                        empty.Add((item.Species, item.Form));
                        continue;
                    }
                    if (!ground.Allows(spot.Position, item)) continue;
                    var key = PlantArea.Spot(spot.Position);
                    var prefab = prefabs[spot.Variant % prefabs.Count];
                    var thing = (GameObject)PrefabUtility.InstantiatePrefab(prefab, HolderOf(area));
                    thing.name = $"{prefab.name} @{key.x},{key.y}";
                    if (item.Species is WaterSpecies plant)
                    {
                        // Floating at the surface, others on the bed; a submerged one too tall for the water is left out.
                        if (!PlacementPrefabs.StandWet(thing, plant, spot.Position, spot.Yaw, spot.Scale, ground.Height, ground.Water(spot.Position).Level))
                        {
                            UnityEngine.Object.DestroyImmediate(thing);
                            continue;
                        }
                    }
                    else PlacementPrefabs.Stand(thing, item.Species, item.Form, spot.Position, spot.Yaw, spot.Scale, ground.Height);
                    built.Add(new Built(area.ID, false, key.x, key.y, thing.transform));
                    report.Placed++;
                }
                foreach (var area in placing.Areas)
                    foreach (var placed in area.Placed)
                    {
                        if (placed.Tile != tile) continue;
                        var prefab = mixes.Prefab(placed.Prefab);
                        if (prefab == null)
                        {
                            report.Notes.Add($"{area.Name}: a thing placed by hand on World_{x}_{z} has lost its prefab, so it was left out.");
                            continue;
                        }
                        var thing = (GameObject)PrefabUtility.InstantiatePrefab(prefab, HolderOf(area));
                        thing.name = $"{prefab.name} #{placed.ID}";
                        var at = new Vector3(placed.Position.x, ground.Height(placed.Position.x, placed.Position.y) + placed.Lift, placed.Position.y);
                        thing.transform.SetPositionAndRotation(at, placed.Rotation.normalized);
                        thing.transform.localScale = placed.Scale;
                        built.Add(new Built(area.ID, true, placed.ID, 0, thing.transform));
                        report.Placed++;
                    }
                if (holders.Count == 0) UnityEngine.Object.DestroyImmediate(plants);
                report.Tiles++;
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                WriteBuilt(tile, built, placing);
                return null;
            }
            finally
            {
                if (!wasOpen) EditorSceneManager.CloseScene(scene, true);
            }
        }

        #region Hand edits

        // One thing a tile was given: a spot of an area (A, B = its key) or a thing placed by hand (A = its ID), and where it was put.
        private readonly struct Built
        {
            internal readonly int Area, A, B;
            internal readonly bool Placed;
            internal readonly Vector3 Position, Scale;
            internal readonly Quaternion Rotation;

            internal Built(int area, bool placed, int a, int b, Transform at) : this(area, placed, a, b, at.position, at.rotation, at.localScale) { }

            internal Built(int area, bool placed, int a, int b, Vector3 position, Quaternion rotation, Vector3 scale)
            {
                (Area, Placed, A, B) = (area, placed, a, b);
                (Position, Rotation, Scale) = (position, rotation, scale);
            }

            internal bool Moved(Transform now) =>
                (now.position - Position).sqrMagnitude > MOVED * MOVED || Quaternion.Angle(now.rotation, Rotation) > MOVED * 50f
                || (now.localScale - Scale).sqrMagnitude > MOVED * MOVED * Scale.sqrMagnitude;
        }

        // Takes into `document` what was changed by hand under the Plants object of a tile since it was built: things deleted or moved,
        // and prefabs added under an area's object. Only areas the tile was given by an Apply that kept a record of it count; one whose
        // object is missing, or that was told to forget its edits since, is left as it is. Returns how many edits were taken in.
        private static int TakeEdits(Vector2Int tile, GameObject plants, PlantDocument document, Ground ground, List<string> notes)
        {
            var built = ReadBuilt(tile, out var forgotten);
            var areas = document.Areas.ToDictionary(area => area.ID);
            var edits = 0;
            foreach (Transform holder in plants.transform)
            {
                var match = HOLDER_NAME.Match(holder.name);
                if (!match.Success || !int.TryParse(match.Groups[1].Value, out var id) || !areas.TryGetValue(id, out var area)) continue;
                if (!forgotten.TryGetValue(id, out var count) || count != area.Forgotten) continue;
                var spots = new Dictionary<Vector2Int, Transform>();
                var placed = new Dictionary<int, Transform>();
                var others = new List<Transform>();
                foreach (Transform thing in holder)
                {
                    var spot = SPOT_NAME.Match(thing.name);
                    var hand = PLACED_NAME.Match(thing.name);
                    if (spot.Success && int.TryParse(spot.Groups[1].Value, out var sx) && int.TryParse(spot.Groups[2].Value, out var sz) && spots.TryAdd(new Vector2Int(sx, sz), thing)) continue;
                    if (hand.Success && int.TryParse(hand.Groups[1].Value, out var pid) && placed.TryAdd(pid, thing)) continue;
                    others.Add(thing);
                }
                foreach (var was in built)
                {
                    if (was.Area != id) continue;
                    if (!was.Placed)
                    {
                        var key = new Vector2Int(was.A, was.B);
                        if (spots.Remove(key, out var thing))
                        {
                            if (!was.Moved(thing)) continue;
                            var kept = Keep(area, tile, thing, ground);
                            if (kept == null) notes.Add($"{area.Name}: {thing.name} on World_{tile.x}_{tile.y} has no prefab, so its move was not kept.");
                        }
                        if (area.Removed.Count < PlantDocument.MAX_HAND_EDITS) area.Removed.Add(key);
                        edits++;
                        continue;
                    }
                    var entry = area.Placed.Find(p => p.ID == was.A);
                    if (entry == null) continue;
                    if (!placed.Remove(was.A, out var moved))
                    {
                        area.Placed.Remove(entry);
                        edits++;
                    }
                    else if (was.Moved(moved))
                    {
                        Fill(entry, moved, ground);
                        edits++;
                    }
                }
                // Anything left was not built there: added or copied by hand, or dragged in from another area's object.
                others.AddRange(spots.Values);
                others.AddRange(placed.Values);
                foreach (var thing in others)
                {
                    if (Keep(area, tile, thing, ground) != null) edits++;
                    else notes.Add($"{area.Name}: {thing.name} on World_{tile.x}_{tile.y} is not a prefab, so it was not kept.");
                }
            }
            return edits;
        }

        // A thing in a tile scene kept as placed by hand in an area; null when it is not a prefab or the area holds too many.
        private static PlacedPlant Keep(PlantArea area, Vector2Int tile, Transform thing, Ground ground)
        {
            if (area.Placed.Count >= PlantDocument.MAX_HAND_EDITS || !PrefabUtility.IsAnyPrefabInstanceRoot(thing.gameObject)) return null;
            var prefab = PrefabUtility.GetCorrespondingObjectFromSource(thing.gameObject);
            var guid = prefab != null ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(prefab)) : "";
            if (string.IsNullOrEmpty(guid)) return null;
            var placed = new PlacedPlant { ID = area.NextPlacedID++, Prefab = guid, Tile = tile };
            Fill(placed, thing, ground);
            area.Placed.Add(placed);
            return placed;
        }

        private static void Fill(PlacedPlant placed, Transform thing, Ground ground)
        {
            var at = thing.position;
            placed.Position = new Vector2(at.x, at.z);
            placed.Lift = Mathf.Clamp(at.y - ground.Height(at.x, at.z), -PlantDocument.MAX_LIFT, PlantDocument.MAX_LIFT);
            placed.Rotation = thing.rotation;
            placed.Scale = Vector3.Max(thing.lossyScale, Vector3.one * 0.01f);
        }

        private static string BuiltPath(Vector2Int tile) => $"{BUILT_FOLDER}/World_{tile.x}_{tile.y}.plants";

        // What a tile was given, with each area's Forgotten count then; empty when the file is missing or can't be read.
        private static List<Built> ReadBuilt(Vector2Int tile, out Dictionary<int, int> forgotten)
        {
            var built = new List<Built>();
            forgotten = new Dictionary<int, int>();
            var path = BuiltPath(tile);
            if (!File.Exists(path)) return built;
            try
            {
                using var reader = new BinaryReader(File.OpenRead(path));
                if (reader.ReadInt32() != BUILT_MAGIC || reader.ReadInt32() != BUILT_FORMAT) return built;
                var areas = reader.ReadInt32();
                for (var i = 0; i < areas; i++)
                {
                    int id = reader.ReadInt32(), count = reader.ReadInt32(), things = reader.ReadInt32();
                    forgotten[id] = count;
                    for (var k = 0; k < things; k++)
                    {
                        var placed = reader.ReadBoolean();
                        int a = reader.ReadInt32(), b = reader.ReadInt32();
                        var position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        var rotation = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        var scale = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        built.Add(new Built(id, placed, a, b, position, rotation, scale));
                    }
                }
            }
            catch (EndOfStreamException)
            {
                built.Clear();
                forgotten.Clear();
            }
            return built;
        }

        private static void WriteBuilt(Vector2Int tile, List<Built> built, PlantDocument placing)
        {
            var path = BuiltPath(tile);
            if (built.Count == 0)
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            Directory.CreateDirectory(BUILT_FOLDER);
            var areas = placing.Areas.Where(area => built.Any(thing => thing.Area == area.ID)).ToList();
            using (var writer = new BinaryWriter(File.Create(path + ".tmp")))
            {
                writer.Write(BUILT_MAGIC);
                writer.Write(BUILT_FORMAT);
                writer.Write(areas.Count);
                foreach (var area in areas)
                {
                    var things = built.Where(thing => thing.Area == area.ID).ToList();
                    writer.Write(area.ID);
                    writer.Write(area.Forgotten);
                    writer.Write(things.Count);
                    foreach (var thing in things)
                    {
                        writer.Write(thing.Placed);
                        writer.Write(thing.A);
                        writer.Write(thing.B);
                        writer.Write(thing.Position.x); writer.Write(thing.Position.y); writer.Write(thing.Position.z);
                        writer.Write(thing.Rotation.x); writer.Write(thing.Rotation.y); writer.Write(thing.Rotation.z); writer.Write(thing.Rotation.w);
                        writer.Write(thing.Scale.x); writer.Write(thing.Scale.y); writer.Write(thing.Scale.z);
                    }
                }
            }
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
        }

        #endregion

        /// <summary>The ground of one open tile: its heights, and where nothing may be placed.</summary>
        private sealed class Ground
        {
            private readonly Terrain _terrain;
            private readonly TerrainData _data;
            private readonly Vector3 _origin;
            private readonly float[] _shore;    // R x R, four floats a sample (WaterShore: level, edge, exposure, soil), or null
            private readonly ushort[] _road;    // RoadPaint.SIDE x RoadPaint.SIDE, four half floats a texel, or null
            private readonly List<Clearing> _clearings;   // those that reach this tile
            private readonly float[] _hole;     // holes resolution squared: metres to the nearest hole, up to CAVE_CLEAR; null when the tile has none
            private readonly List<RiverAt> _rivers;   // the river cross-sections that reach this tile

            internal Ground(Terrain terrain, List<Clearing> clearings, List<RiverAt> rivers)
            {
                _terrain = terrain;
                _data = terrain.terrainData;
                _origin = terrain.transform.position;
                var tile = Rect.MinMaxRect(_origin.x, _origin.z, _origin.x + CHUNK, _origin.z + CHUNK);
                _clearings = clearings.FindAll(clearing => clearing.Reaches(tile));
                _hole = HoleDistances(_data);
                _rivers = rivers.FindAll(river => river.Reaches(tile));
                var shore = TerrainTileShore.Map(_data);
                if (shore != null) _shore = shore.GetPixelData<float>(0).ToArray();
                var road = TerrainTileShore.Find(_data, RoadPaint.ROAD_NAME);
                if (road != null) _road = road.GetPixelData<ushort>(0).ToArray();
            }

            /// <summary>The world Y of the ground at a world X and Z; past the tile's edge, that of its edge.</summary>
            internal float Height(float x, float z) => _terrain.SampleHeight(new Vector3(x, 0f, z)) + _origin.y;

            /// <summary>The shore's Edge at a world X and Z (WaterShore: 0 at the waterline, 1 where the shore ends); past the tile's edge,
            /// that of its edge; <see cref="WaterShore.NO_SHORE"/> where there is no shore map.</summary>
            internal float Shore(Vector2 place)
            {
                if (_shore == null) return WaterShore.NO_SHORE;
                float u = Mathf.Clamp01((place.x - _origin.x) / CHUNK), v = Mathf.Clamp01((place.y - _origin.z) / CHUNK);
                return _shore[(Mathf.RoundToInt(v * (R - 1)) * R + Mathf.RoundToInt(u * (R - 1))) * 4 + 1];
            }

            /// <summary>The water at a world X and Z: the shore map's Edge and surface, the depth over the ground, and the flow and its
            /// direction from the nearest river cross-section (none in lakes and marshes).</summary>
            internal PlacementLayout.WaterAt Water(Vector2 place)
            {
                if (_shore == null) return new PlacementLayout.WaterAt(WaterShore.NO_SHORE, 0f, 0f, 0f, Vector2.zero);
                float u = Mathf.Clamp01((place.x - _origin.x) / CHUNK), v = Mathf.Clamp01((place.y - _origin.z) / CHUNK);
                var sample = (Mathf.RoundToInt(v * (R - 1)) * R + Mathf.RoundToInt(u * (R - 1))) * 4;
                float level = _shore[sample], edge = _shore[sample + 1];
                if (edge >= WaterShore.NO_SHORE) return new PlacementLayout.WaterAt(edge, 0f, 0f, 0f, Vector2.zero);
                var depth = level - Height(place.x, place.y);
                float flow = 0f, nearest = float.MaxValue;
                var down = Vector2.zero;
                foreach (var river in _rivers)
                {
                    var distance = (place - river.Position).magnitude;
                    if (distance > river.HalfWidth + RIVER_BANK || distance >= nearest) continue;
                    nearest = distance;
                    // Slower towards the banks: a third of the middle's speed at the edge of the channel.
                    var across = Mathf.Clamp01(distance / Mathf.Max(river.HalfWidth, 0.5f));
                    flow = river.Speed * Mathf.Max(0.3f, 1f - across * across);
                    down = river.Down;
                }
                return new PlacementLayout.WaterAt(edge, level, depth, flow, down);
            }

            /// <summary>Whether the item may stand at a world X and Z (x, y) of this tile.</summary>
            internal bool Allows(Vector2 place, PresetItem item)
            {
                float u = Mathf.Clamp01((place.x - _origin.x) / CHUNK), v = Mathf.Clamp01((place.y - _origin.z) / CHUNK);
                var wet = item.Spot == PresetSpot.Water;   // the water pass already chose the place by the water: no slope or shore limit
                if (!wet && _data.GetSteepness(u, v) > item.MaxSlope) return false;
                var holes = _data.holesResolution;
                if (_data.IsHole(Mathf.Min((int)(u * holes), holes - 1), Mathf.Min((int)(v * holes), holes - 1))) return false;
                if (_shore != null && !wet)
                {
                    int i = Mathf.RoundToInt(u * (R - 1)), k = Mathf.RoundToInt(v * (R - 1));
                    if (_shore[(k * R + i) * 4 + 1] < SHORE_EDGE) return false;
                }
                var rock = item.Species is RockSpecies;
                var standing = item.Species is TreeSpecies && item.Form != (int)TreeForm.Fallen;
                if (_road != null)
                {
                    // A verge: trees stand as far back as the road map reaches, bushes, logs and fallen trees a little nearer.
                    const int SIDE = RoadPaint.SIDE;
                    int i = Mathf.RoundToInt(u * (SIDE - 1)), k = Mathf.RoundToInt(v * (SIDE - 1));
                    var verge = standing ? MOST_ROAD_ROOM : rock ? Mathf.Min(item.Room, MOST_ROAD_ROOM) : Mathf.Min(Mathf.Max(item.Room, VERGE), MOST_ROAD_ROOM);
                    if (Mathf.HalfToFloat(_road[(k * SIDE + i) * 4]) < verge) return false;
                }
                if (_hole != null)
                {
                    int i = Mathf.Min((int)(u * holes), holes - 1), k = Mathf.Min((int)(v * holes), holes - 1);
                    if (_hole[k * holes + i] < (rock ? CAVE_CLEAR_ROCKS : CAVE_CLEAR)) return false;
                }
                foreach (var clearing in _clearings)
                    if (!clearing.Allows(place)) return false;
                return true;
            }

            // Metres from every holes sample to the nearest hole, up to CAVE_CLEAR (city-block steps, so a little short on diagonals);
            // null when the tile has no hole.
            private static float[] HoleDistances(TerrainData data)
            {
                var n = data.holesResolution;
                var solid = data.GetHoles(0, 0, n, n);   // [z, x], true where the ground is solid
                var step = (float)CHUNK / n;
                var distance = new float[n * n];
                var queue = new Queue<int>();
                for (var k = 0; k < n; k++)
                    for (var i = 0; i < n; i++)
                    {
                        if (solid[k, i]) distance[k * n + i] = float.MaxValue;
                        else queue.Enqueue(k * n + i);
                    }
                if (queue.Count == 0) return null;
                while (queue.Count > 0)
                {
                    var at = queue.Dequeue();
                    var next = distance[at] + step;
                    if (next > CAVE_CLEAR) continue;
                    int ai = at % n, ak = at / n;
                    if (ai > 0 && distance[at - 1] > next) { distance[at - 1] = next; queue.Enqueue(at - 1); }
                    if (ai < n - 1 && distance[at + 1] > next) { distance[at + 1] = next; queue.Enqueue(at + 1); }
                    if (ak > 0 && distance[at - n] > next) { distance[at - n] = next; queue.Enqueue(at - n); }
                    if (ak < n - 1 && distance[at + n] > next) { distance[at + n] = next; queue.Enqueue(at + n); }
                }
                return distance;
            }
        }

        /// <summary>One cross-section of a worked-out river: where, how wide, how fast and which way it flows.</summary>
        private readonly struct RiverAt
        {
            internal readonly Vector2 Position, Down;
            internal readonly float HalfWidth, Speed;

            internal RiverAt(RiverPoint point, Vector2 down)
            {
                (Position, HalfWidth, Speed, Down) = (point.Position, point.HalfWidth, point.Speed, down);
            }

            internal bool Reaches(Rect tile)
            {
                var reach = HalfWidth + RIVER_BANK;
                return Position.x > tile.xMin - reach && Position.x < tile.xMax + reach && Position.y > tile.yMin - reach && Position.y < tile.yMax + reach;
            }
        }

        // Every cross-section of the applied rivers, with the way each flows; none, with a note, when the water can't be read.
        private static List<RiverAt> Rivers(Report report)
        {
            var rivers = new List<RiverAt>();
            try
            {
                var water = TerrainTileWaterApply.Applied();
                if (water == null) return rivers;
                foreach (var body in water.Bodies)
                {
                    if (body.Kind != WaterKind.River || body.Course.Count < 2) continue;
                    for (var i = 0; i < body.Course.Count; i++)
                    {
                        var from = body.Course[Mathf.Max(i - 1, 0)].Position;
                        var to = body.Course[Mathf.Min(i + 1, body.Course.Count - 1)].Position;
                        var down = to - from;
                        rivers.Add(new RiverAt(body.Course[i], down.sqrMagnitude > 1e-6f ? down.normalized : Vector2.zero));
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            {
                report.Notes.Add($"The water could not be read, so water plants treat every river as still: {e.Message}");
            }
            return rivers;
        }

        /// <summary>Ground kept clear round a point of interest: nothing within Radius, then things thinning back in over CLEAR_FEATHER metres.</summary>
        private readonly struct Clearing
        {
            internal readonly Vector2 Position;
            internal readonly float Radius;
            internal readonly string Text;   // for the tiles' input hashes

            internal Clearing(PointOfInterest point)
            {
                Position = point.Position;
                Radius = point.Kind == PoiKind.Marker ? point.Radius : Mathf.Max(point.Radius, SPAWN_CLEAR);
                Text = $"{point.Position.x:0.##},{point.Position.y:0.##},{Radius:0.##}";
            }

            internal bool Reaches(Rect tile)
            {
                var reach = Radius + CLEAR_FEATHER;
                return Position.x > tile.xMin - reach && Position.x < tile.xMax + reach && Position.y > tile.yMin - reach && Position.y < tile.yMax + reach;
            }

            internal bool Allows(Vector2 place)
            {
                var distance = (place - Position).magnitude - Radius;
                if (distance >= CLEAR_FEATHER) return true;
                if (distance < 0f) return false;
                // Thinning back in: decided by the place alone, so the same spot always gets the same answer.
                var key = PlantArea.Spot(place);
                var value = ((uint)(key.x * 73856093 ^ key.y * 19349663) * 2654435761u >> 8) / 16777216f;
                return value < distance / CLEAR_FEATHER;
            }
        }

        // The clearings of every point of interest with a radius (spawn and resurrection points always have one); none, with a note,
        // when the points can't be read.
        private static List<Clearing> Clearings(Report report)
        {
            var clearings = new List<Clearing>();
            try
            {
                foreach (var point in PoiStore.Open().Points)
                    if (point.Kind != PoiKind.Marker || point.Radius > 0f) clearings.Add(new Clearing(point));
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            {
                report.Notes.Add($"The points of interest could not be read, so no ground was kept clear round them: {e.Message}");
            }
            return clearings;
        }

        // What a tile's plants stand on, as a hash: the terrain data asset with its maps, and the clearings that reach it.
        private static string InputHash(Vector2Int tile, List<Clearing> clearings)
        {
            var text = AssetDatabase.GetAssetDependencyHash(TerrainChunkExport.DataPath(tile.x, tile.y)).ToString();
            var bounds = Rect.MinMaxRect((tile.x - 0.5f) * CHUNK, (tile.y - 0.5f) * CHUNK, (tile.x + 0.5f) * CHUNK, (tile.y + 0.5f) * CHUNK);
            foreach (var clearing in clearings)
                if (clearing.Reaches(bounds)) text += "|" + clearing.Text;
            return text;
        }

        /// <summary>The areas' mixes of one run, each made once, with the prefabs of their things.</summary>
        private sealed class Mixes : IDisposable
        {
            private readonly ZoneLayout _layout;
            private readonly WildMixes _mixes = new();
            private readonly Dictionary<(StudioEntry, int), List<GameObject>> _prefabs = new();
            private readonly Dictionary<string, GameObject> _byGuid = new();

            internal Mixes(ZoneLayout layout) => _layout = layout;

            /// <summary>The area's mix as a preset, or null when nothing grows there.</summary>
            internal PlacementPreset Get(PlantArea area) => _mixes.Get(area, _layout);

            /// <summary>The prefab of a GUID, or null when it is missing.</summary>
            internal GameObject Prefab(string guid)
            {
                if (_byGuid.TryGetValue(guid, out var prefab)) return prefab;
                return _byGuid[guid] = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
            }

            internal List<GameObject> Prefabs(StudioEntry species, int form)
            {
                if (_prefabs.TryGetValue((species, form), out var prefabs)) return prefabs;
                return _prefabs[(species, form)] = PlacementPrefabs.Of(species, form);
            }

            /// <summary>Text that changes when the area's mix, the species picked for it, or their prefabs do.</summary>
            internal string Text(PlantArea area)
            {
                var preset = Get(area);
                if (preset == null) return "";
                var text = EditorJsonUtility.ToJson(preset);
                foreach (var item in preset.Items)
                {
                    if (item.Species == null) continue;
                    text += "|" + item.Species.name;
                    // A water species' habit, depths, flow and trailing decide where it grows, and changing them doesn't mark the
                    // asset as changed, so they are read from the species itself every time.
                    if (item.Species is WaterSpecies water)
                        text += $":{water.Habit},{water.LeastDepth:0.###},{water.MostDepth:0.###},{water.MostFlow},{water.Trails}";
                    foreach (var prefab in Prefabs(item.Species, item.Form))
                        text += "," + AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(prefab));
                }
                return text;
            }

            public void Dispose() => _mixes.Dispose();
        }

        [Serializable]
        private sealed class OutlineText
        {
            public List<Vector2> Outline;
        }

        // The tiles whose ground a rectangle, grown by `reach`, lies over.
        private static Vector2Int[] TilesOf(Rect bounds, float reach)
        {
            int x0 = Mathf.FloorToInt((bounds.xMin - reach) / CHUNK + 0.5f), x1 = Mathf.FloorToInt((bounds.xMax + reach) / CHUNK + 0.5f);
            int z0 = Mathf.FloorToInt((bounds.yMin - reach) / CHUNK + 0.5f), z1 = Mathf.FloorToInt((bounds.yMax + reach) / CHUNK + 0.5f);
            var tiles = new List<Vector2Int>();
            for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++) tiles.Add(new Vector2Int(x, z));
            return tiles.ToArray();
        }

        private static Record ReadRecord()
        {
            if (!File.Exists(APPLIED_PATH)) return new Record();
            try
            {
                var record = JsonUtility.FromJson<Record>(File.ReadAllText(APPLIED_PATH));
                if (record?.Areas == null || record.Unfinished == null) throw new InvalidDataException($"{APPLIED_PATH} has an unknown format.");
                return record;
            }
            catch (ArgumentException e) { throw new InvalidDataException($"{APPLIED_PATH} could not be read: {e.Message}", e); }
        }

        private static void WriteRecord(Record record)
        {
            File.WriteAllText(APPLIED_PATH + ".tmp", JsonUtility.ToJson(record, true));
            if (File.Exists(APPLIED_PATH)) File.Replace(APPLIED_PATH + ".tmp", APPLIED_PATH, null);
            else File.Move(APPLIED_PATH + ".tmp", APPLIED_PATH);
        }
    }
}
