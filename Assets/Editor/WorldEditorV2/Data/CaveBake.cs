using System;
using System.Collections.Generic;
using System.IO;
using Game.Client.Rendering;
using Game.Shared;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Bakes a cave into a scene of its own: the shell's meshes, written as assets, with a collider each, drawn by the cliff shader
    /// in the local rock; the stream cut into the floor and its water; the paths worn into the floor's paint; the mouth cut into the
    /// land, with holes in the terrain and the path and stream handed to the land's roads and rivers, and a NavMesh link down
    /// each mouth too steep to walk. Then it checks with Unity's NavMesh, over the shell and the terrain round it, that a player
    /// can walk from the land outside the mouths to every node, and lists the nodes they cannot reach.
    /// </summary>
    internal static class CaveBake
    {
        internal const string SCENE_FOLDER = "Assets/Scenes/caves";
        internal const string MESH_FOLDER = "Assets/Generated/Caves";
        internal const float CELL = 1.5f;               // metres between the grid's samples: the size of the shell's triangles
        internal const float PIECE = 64f;               // metres along a side of one piece of the shell; four to a terrain tile
        internal const float DAYLIGHT_FULL = 4f;        // metres in from the mouth where daylight starts to fade
        internal const float DAYLIGHT_GONE = 30f;       // metres in from the mouth where it has gone
        private const float MOUTH_INSET = 6f;           // metres in from the mouth where the walk is checked from
        private const float SAMPLE_REACH = 4f;          // metres round a place that the NavMesh is looked for
        private const float AROUND = 30f;               // metres round the cave that the walk's NavMesh covers, terrain and all
        private const float DROP_WIDTH = 2f;            // metres across a drop's NavMesh link
        private const string WATER_NAME = "Water";
        private const string COVER_NAME = "Cover";      // the cover volume: dirt, gravel, mud and wetness on the floors
        private const string DEBRIS_NAME = "Debris";    // the loose rocks
        private const float HOLE_DEPTH = 0.3f;          // metres under the ground the cave's air must reach for the terrain to be cut
        private static readonly Vector2[] HOLE_SPOTS = { new(0.5f, 0.5f), new(0f, 0f), new(1f, 0f), new(0f, 1f), new(1f, 1f) };   // where a cell over a hole is looked at
        private const float HOLE_STEP = 0.5f;           // metres between the heights a cell is looked at
        private const float COLLAR_SLACK = 3f;          // metres past a collar's edge its skin is kept, under the land, so its edge never shows;
                                                        // past that, the skirt still closes any cut cell, however far up a face it reaches
        private static readonly Vector2[] THROUGH_SPOTS =                                                                    // the columns a cell at a walked-in mouth is looked down
        {
            new(0.5f, 0.5f), new(0f, 0f), new(0.5f, 0f), new(1f, 0f), new(0f, 0.5f), new(1f, 0.5f), new(0f, 1f), new(0.5f, 1f), new(1f, 1f),
            new(0.25f, 0.25f), new(0.75f, 0.25f), new(0.25f, 0.75f), new(0.75f, 0.75f)
        };
        private const float THROUGH_REACH = 1f;         // metres: at a walked-in mouth a cell is cut where the land comes this near the cave's air;
                                                        // the collar (CaveMouth.Collar) covers the cut's edge, so a wide cut never shows
        private const float HOLE_RIM_PAINT = 1f;        // metres under the land a hole's rim is painted as the land, down to a level line
        private const float WATER_OURS = 1.5f;          // metres from the water's edge within which the shell is the cave's own, however cut

        /// <summary>What a bake did and found.</summary>
        internal sealed class Report
        {
            internal int Triangles;
            internal int Pieces;
            internal int Shallow;
            internal double Seconds;
            /// <summary>Why the cave could not be baked; null when it was.</summary>
            internal string Failure;
            /// <summary>Metres of stream, the lake's radius and metres of worn path; 0 for none.</summary>
            internal float Stream, Lake, Paths;
            /// <summary>Terrain cells the mouth cut.</summary>
            internal int Holes;
            /// <summary>What the bake could not do as asked, one sentence each, though the cave was baked.</summary>
            internal readonly List<string> Notes = new();
            /// <summary>The nodes a player cannot walk to from the land outside the mouths, by name and place. A warning: the cave is baked.</summary>
            internal readonly List<(string Name, Vector3 Place)> Unreachable = new();
            internal bool Passed => Failure == null;
        }

        internal static string ScenePath(Cave cave) => $"{SCENE_FOLDER}/{cave.SceneName}.unity";

        /// <summary>
        /// Takes a cave's bake away: its scene and everything in it, its meshes and water, the holes it cut in the terrain, and the
        /// road and river it gave the land while they are still as it made them. Throws <see cref="InvalidOperationException"/>
        /// before removing anything when its scene is open and cannot be closed. Returns what it did, one sentence each.
        /// </summary>
        internal static List<string> Remove(Cave cave)
        {
            var path = ScenePath(cave);
            var scene = SceneManager.GetSceneByPath(path);
            if (scene.IsValid() && scene.isLoaded && !EditorSceneManager.CloseScene(scene, true))
                throw new InvalidOperationException($"The scene {path} is open and cannot be closed.");
            var notes = new List<string>();
            if (AssetDatabase.DeleteAsset(path)) notes.Add($"Deleted the scene {path}.");
            if (AssetDatabase.DeleteAsset($"{MESH_FOLDER}/{cave.SceneName}")) notes.Add("Deleted its meshes and water.");
            CaveHoles.Remove(cave.ID);
            notes.AddRange(CaveGround.Remove(cave));
            notes.AddRange(CaveHandoff.Remove(cave));
            return notes;
        }

        /// <summary>
        /// Builds the cave from its nodes, bakes it, saves its scene, leaves the scene open in the Editor and checks the walk from
        /// its mouths.
        /// </summary>
        internal static Report Bake(Cave cave)
        {
            var report = new Report();
            var started = EditorApplication.timeSinceStartup;
            try
            {
                EditorUtility.DisplayProgressBar("Bake cave", "Sampling the shape", 0.1f);
                if (CaveGround.Stale(cave.ID))
                {
                    // Baked when the mouth still held heights round the way: the land is given back first, so the cave is built on
                    // the land the terrain will keep, not on the old heights (its skin would stand over the land, in slabs).
                    report.Notes.AddRange(CaveGround.Remove(cave));
                    if (CaveGround.Stale(cave.ID))
                    {
                        report.Failure = "The land at the mouth could not be given back first, because the open scenes were not saved.";
                        return report;
                    }
                }
                var before = CaveGround.Before(cave.ID, WaterGround.Open());   // the land as it was before this cave shaped it
                report.Notes.AddRange(CaveGraph.Build(cave, before));
                if (cave.Entrances.Count == 0)
                {
                    report.Failure = "The cave has no mouth: neither its first node nor any end node lies at the ground.";
                    return report;
                }
                var mouths = CaveMouths.Find(cave, before);
                var first = mouths?.First;
                if (mouths == null) report.Notes.Add("No ground is exported at the mouths, so they are not cut into the land.");
                else if (cave.Stream && cave.StreamFrom == -1 && CaveHandoff.RiverAt(first))
                {
                    cave.StreamFrom = CaveDocument.MOUTH;
                    report.Notes.Add("A river on the land ends at the first mouth, so the stream now rises there.");
                }
                var land = mouths != null ? CaveGround.Predicted(mouths, before) : before;   // the land as the bake leaves it, under the detail
                var field = CaveField.Build(cave, CELL, land, mouths);
                report.Shallow = field.Shallow;
                EditorUtility.DisplayProgressBar("Bake cave", "Laying the stream and the paths", 0.25f);
                var insides = new List<Vector3>();   // on the cave's own floor just inside each mouth, where the paths and the stream start
                var drops = new List<(Vector3 Top, Vector3 Foot)>();
                if (mouths != null)
                    foreach (var mouth in mouths.All)
                    {
                        insides.Add(mouth.Inside);
                        if (!mouth.Drops) continue;
                        drops.Add((mouth.Outdoors(land), mouth.Inside));
                        report.Notes.Add($"The way down from the mouth at node {mouth.Node + 1} is too steep to walk, so a NavMesh link leads down it from the land outside.");
                    }
                else
                    foreach (var entrance in cave.Entrances) insides.Add(entrance.Mouth.Floor - entrance.Outward * MOUTH_INSET);
                var floor = CaveFloor.Build(field, p => !field.Ours(p));   // the land is not the cave's floor
                var water = CaveWater.Plan(cave, floor, first, out var problem);
                if (water != null)
                {
                    water.Settle(field, (uint)cave.Seed * 3266489917u + 29u);   // levels from the floor the shell really has
                    water.Carve(field);   // water cuts the rock; paths never do
                    foreach (var stream in new List<CaveWater>(water.Tributaries) { water })
                        for (var i = 1; i < stream.Course.Count; i++) report.Stream += (stream.Course[i] - stream.Course[i - 1]).magnitude;
                    report.Lake = water.LakeRadius;
                    report.Notes.AddRange(water.Notes);
                }
                else if (problem != null) report.Notes.Add($"{problem} The cave has no stream.");
                var roadWidth = CaveHandoff.MeetRoads(cave, mouths, report.Notes);   // roads drawn up to the mouths end at them; the path takes their width
                var paths = CavePaths.Plan(cave, floor, water, insides[0], roadWidth);
                if (paths != null) report.Paths = paths.Points.Count * CELL;
                else if (cave.Paths) report.Notes.Add("No path could be laid from the first mouth.");
                var skirt = new HashSet<Vector2Int>();
                if (mouths != null)
                {
                    // The land first: the holes the cave's air cuts in it, and the samples kept free of cliff meshes round them,
                    // go with the tiles as they are written again, with the hold on the detail over the mouths.
                    EditorUtility.DisplayProgressBar("Bake cave", "Shaping the land at the mouths", 0.35f);
                    var holes = Holes(field, land, mouths);
                    field.Recollar(land, mouths, holes);   // each hole's collar reaches past the cut's edge, measured from the cut itself
                    CaveHoles.Write(cave.ID, holes, Bare(holes, mouths), Openings(mouths));
                    report.Holes = holes.Count;
                    if (!CaveGround.Write(cave, mouths, report.Notes))
                    {
                        report.Failure = "The land at the mouths could not be shaped, because the open scenes were not saved. Save them, then bake again.";
                        return report;
                    }
                    foreach (var cell in holes)
                        for (var dz = -(int)CaveMouth.SKIRT; dz <= (int)CaveMouth.SKIRT; dz++)
                            for (var dx = -(int)CaveMouth.SKIRT; dx <= (int)CaveMouth.SKIRT; dx++)
                                skirt.Add(cell + new Vector2Int(dx, dz));
                }
                EditorUtility.DisplayProgressBar("Bake cave", "Building the shell", 0.5f);
                bool Keep(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
                {
                    var middle = (a + b + c + d) * 0.25f;
                    if (field.Ours(middle)) return true;                                                    // the cave's walls, roofs and floors
                    if (!land(middle.x, middle.z, out _)) return false;                                       // the land's own skin: the terrain is there
                    var mouth = mouths?.At(middle.x, middle.z);
                    if (mouth != null && (mouth.InGround ? mouth.Collar > 0f : mouth.Air(middle) < mouth.Collar + COLLAR_SLACK)) return true;
                                                                     // the collar round an opening: all of it round a hole in gentle ground,
                                                                     // where it lies under the land past its edge
                    return skirt.Contains(new Vector2Int(Mathf.FloorToInt(middle.x), Mathf.FloorToInt(middle.z)));   // the skirt under the holes' edges
                }
                // The land's skin over the cuts and round them is painted like the land, as a cliff shell is; the cave's own
                // surfaces as the cave.
                // Round a hole the land's paint runs on over the collar's roll into the rim, down to HOLE_RIM_PAINT under the land, so
                // the line between grass and rock is level, not the ragged edge of where the cave's own air takes over.
                bool OnCollar(Vector3 place) => mouths?.At(place.x, place.z) is { InGround: true, Collar: > 0f } && land(place.x, place.z, out var ground)
                    && place.y > ground - HOLE_RIM_PAINT;
                Vector2 PaintAt(Vector3 place, Vector3 normal) => (field.Ours(place) && !OnCollar(place)) || (water != null && water.Distance(place) < WATER_OURS)
                    ? Paint(place, normal, Daylight(cave, mouths, place), paths) : new Vector2(1f, 0f);
                // Round the water the shell is made finer and laid on the channel and the lake's edge, cut into the rock.
                var pieces = water != null
                    ? CaveMesher.Build(field, PIECE, PaintAt, cave.SceneName, Keep, water.Levels, place => water.Shape(place, field.Sample(place)))
                    : CaveMesher.Build(field, PIECE, PaintAt, cave.SceneName, Keep);
                EditorUtility.DisplayProgressBar("Bake cave", "Laying the ground and the loose rock", 0.65f);
                var cover = CaveCover.Volume(cave, field, floor, water, paths, COVER_NAME);
                var debris = CaveCover.Debris(cave, field, floor, water, paths, PaintAt, DEBRIS_NAME);
                var coverOrigin = new Vector4(field.Origin.x, field.Origin.y, field.Origin.z, 1f / CaveCover.CELL);
                var coverSize = new Vector4(1f / cover.width, 1f / cover.height, 1f / cover.depth, 1f);
                EditorUtility.DisplayProgressBar("Bake cave", "Writing the scene", 0.7f);
                WriteScene(cave, pieces, water, drops, cover, coverOrigin, coverSize, debris);
                if (debris != null) report.Triangles += (int)(debris.GetIndexCount(0) / 3);
                foreach (var piece in pieces) report.Triangles += (int)(piece.Mesh.GetIndexCount(0) / 3);
                report.Pieces = pieces.Count;
                if (first != null) report.Notes.AddRange(CaveHandoff.Join(cave, first, paths != null, water != null && cave.StreamTo == CaveDocument.MOUTH));
                EditorUtility.DisplayProgressBar("Bake cave", "Checking the walk from the mouths", 0.9f);
                CheckWalk(cave, mouths, land, insides, drops, report);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            report.Seconds = EditorApplication.timeSinceStartup - started;
            return report;
        }

        // Where daylight comes in nearest a place: the face of the nearest mouth, or the nearest way out's mouth with no ground.
        private static Vector3 Daylight(Cave cave, CaveMouths mouths, Vector3 place)
        {
            if (mouths != null) return mouths.Nearest(place).Face;
            var best = cave.Entrances[0].Mouth.Floor;
            foreach (var entrance in cave.Entrances)
                if ((entrance.Mouth.Floor - place).sqrMagnitude < (best - place).sqrMagnitude) best = entrance.Mouth.Floor;
            return best;
        }

        // The shell's first texture coordinate: x = how much daylight reaches (1 at the mouth, 0 deep in), y = 1 + how worn the
        // floor is by feet. The shader tells a cave shell from a cliff shell by y >= 1.
        private static Vector2 Paint(Vector3 place, Vector3 normal, Vector3 mouth, CavePaths paths)
        {
            var t = Mathf.Clamp01(((place - mouth).magnitude - DAYLIGHT_FULL) / (DAYLIGHT_GONE - DAYLIGHT_FULL));
            return new Vector2(1f - t * t * (3f - 2f * t), 1f + (paths != null ? paths.Worn(place, normal) : 0f));
        }

        // Replaces the shell in the cave's scene, with the drops' NavMesh links, opening or making the scene first, and saves it.
        private static void WriteScene(Cave cave, List<CaveMesher.Piece> pieces, CaveWater water, List<(Vector3 Top, Vector3 Foot)> drops,
            Texture3D cover, Vector4 coverOrigin, Vector4 coverSize, Mesh debris)
        {
            Directory.CreateDirectory(SCENE_FOLDER);
            var meshFolder = $"{MESH_FOLDER}/{cave.SceneName}";
            Directory.CreateDirectory(meshFolder);
            AssetDatabase.Refresh();

            var path = ScenePath(cave);
            var scene = SceneManager.GetSceneByPath(path);
            if (!scene.IsValid() || !scene.isLoaded)
                scene = File.Exists(path) ? EditorSceneManager.OpenScene(path, OpenSceneMode.Additive) : EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);

            GameObject root = null;
            foreach (var candidate in scene.GetRootGameObjects())
                if (candidate.name == cave.SceneName) root = candidate;
            if (root == null)
            {
                root = new GameObject(cave.SceneName);
                SceneManager.MoveGameObjectToScene(root, scene);
            }
            for (var i = root.transform.childCount - 1; i >= 0; i--) Object.DestroyImmediate(root.transform.GetChild(i).gameObject);

            foreach (var guid in AssetDatabase.FindAssets("t:Mesh", new[] { meshFolder })) AssetDatabase.DeleteAsset(AssetDatabase.GUIDToAssetPath(guid));
            AssetDatabase.DeleteAsset($"{meshFolder}/{WATER_NAME}.asset");
            AssetDatabase.DeleteAsset($"{meshFolder}/{COVER_NAME}.asset");
            AssetDatabase.CreateAsset(cover, $"{meshFolder}/{COVER_NAME}.asset");
            var material = AssetDatabase.LoadAssetAtPath<Material>(TerrainChunkExport.CLIFF_MATERIAL_PATH) ?? GraphicsSettings.currentRenderPipeline.defaultMaterial;
            var layer = GroundLayer();
            foreach (var piece in pieces)
            {
                AssetDatabase.CreateAsset(piece.Mesh, $"{meshFolder}/{piece.Mesh.name}.asset");
                var child = new GameObject(piece.Mesh.name) { layer = layer };
                child.transform.SetParent(root.transform, false);
                child.AddComponent<MeshFilter>().sharedMesh = piece.Mesh;
                var renderer = child.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = ShadowCastingMode.TwoSided;   // the shell is one-sided: the sun must not shine through the hill
                child.AddComponent<MeshCollider>().sharedMesh = piece.Mesh;
                child.AddComponent<CaveShellPaint>().SetCover(cover, coverOrigin, coverSize);
            }
            if (debris != null)
            {
                // Drawn as the shell is, without a collider: the rocks are small, and lie mostly at the foot of the walls.
                AssetDatabase.CreateAsset(debris, $"{meshFolder}/{DEBRIS_NAME}.asset");
                var child = new GameObject(DEBRIS_NAME) { layer = layer };
                child.transform.SetParent(root.transform, false);
                child.AddComponent<MeshFilter>().sharedMesh = debris;
                var renderer = child.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                child.AddComponent<CaveShellPaint>().SetCover(cover, coverOrigin, coverSize);
            }
            if (water != null)
            {
                WriteWater(root, water, WATER_NAME, meshFolder, layer);
                for (var i = 0; i < water.Tributaries.Count; i++) WriteWater(root, water.Tributaries[i], $"{WATER_NAME} {i + 2}", meshFolder, layer);
            }
            for (var i = 0; i < drops.Count; i++)
            {
                var child = new GameObject($"Drop link {i + 1}");
                child.transform.SetParent(root.transform, false);
                var link = child.AddComponent<NavMeshLink>();
                link.agentTypeID = NavMesh.GetSettingsByID(0).agentTypeID;
                link.startPoint = child.transform.InverseTransformPoint(drops[i].Top);
                link.endPoint = child.transform.InverseTransformPoint(drops[i].Foot);
                link.width = DROP_WIDTH;
                link.bidirectional = false;
            }
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene, path)) throw new IOException($"The scene {path} could not be saved.");
        }

        // The stream and lake, drawn by the water shader like a tile's: one mesh, with its depth map in a variant of the base water
        // material, all in one asset.
        private static void WriteWater(GameObject root, CaveWater water, string name, string meshFolder, int layer)
        {
            var baseMaterial = AssetDatabase.LoadAssetAtPath<Material>(TerrainTileWaterApply.BASE_MATERIAL_PATH);
            var (mesh, depth) = water.Surface(name);
            if (baseMaterial == null || mesh == null) return;
            var material = new Material(baseMaterial) { name = name, parent = baseMaterial };
            material.RevertAllPropertyOverrides();
            material.SetTexture("_DepthMap", depth);
            var path = $"{meshFolder}/{name}.asset";
            AssetDatabase.CreateAsset(mesh, path);
            AssetDatabase.AddObjectToAsset(depth, path);
            AssetDatabase.AddObjectToAsset(material, path);
            var child = new GameObject(name) { layer = layer };
            child.transform.SetParent(root.transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = child.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            renderer.lightProbeUsage = LightProbeUsage.Off;
        }

        // The terrain cells, 1 m each, the cave's own air comes up through. Over a hole: where it reaches HOLE_DEPTH under the land
        // at a cell's middle or corners, grown by a cell and with every cell it encloses filled in, so it is one opening with its
        // stepped edge over the land's skin. At a walked-in mouth: where it comes through the land, up a steep face too (the five
        // columns looked down already reach the cell's edges), filled but not grown.
        private static List<Vector2Int> Holes(CaveField field, GroundAt land, CaveMouths mouths)
        {
            var cells = new HashSet<Vector2Int>();
            foreach (var shape in mouths.All)
            {
                var region = shape.Region;
                int x0 = Mathf.FloorToInt(region.xMin), z0 = Mathf.FloorToInt(region.yMin);
                int width = Mathf.CeilToInt(region.xMax) - x0, depth = Mathf.CeilToInt(region.yMax) - z0;
                if (width <= 0 || depth <= 0) continue;
                var cut = new bool[width, depth];
                for (var z = 0; z < depth; z++)
                    for (var x = 0; x < width; x++)
                        cut[x, z] = shape.InGround ? Opened(field, land, x0 + x, z0 + z) : Through(field, land, x0 + x, z0 + z);
                if (shape.InGround) cut = Filled(Grown(cut));
                else
                {
                    // Through a face a cell grown is a strip metres down it, and a cell the cut encloses in plan may lie far up the
                    // face over the opening: only those reaching down into the opening are filled in.
                    var filled = Filled(cut);
                    var top = shape.OpeningTop;
                    for (var z = 0; z < depth; z++)
                        for (var x = 0; x < width; x++)
                            if (filled[x, z] && !cut[x, z] && Lowest(land, x0 + x, z0 + z) <= top) cut[x, z] = true;
                }
                for (var z = 0; z < depth; z++)
                    for (var x = 0; x < width; x++)
                        if (cut[x, z]) cells.Add(new Vector2Int(x0 + x, z0 + z));
            }
            return new List<Vector2Int>(cells);
        }

        // Over a hole: whether the cave's own air comes up to the ground at the cell's middle or any of its corners. The field opens
        // the ground over a hole upright to the way's full width (CaveField), so this is the opening exactly.
        private static bool Opened(CaveField field, GroundAt land, int x, int z)
        {
            foreach (var spot in HOLE_SPOTS)
            {
                var px = x + spot.x;
                var pz = z + spot.y;
                if (land(px, pz, out var height) && field.OpenAt(new Vector3(px, height - HOLE_DEPTH, pz)) < 0f) return true;
            }
            return false;
        }

        // At a walked-in mouth: whether the cave's air comes through the land in the cell. On a steep face a cell of terrain spans
        // metres of height, so thirteen columns through it (corners, edge middles and inner points) are looked down, from the
        // land's surface there to under the cell's lowest corner: the cell is cut where the land, or anything under it, comes within
        // THROUGH_REACH of the cave's air in any of them. The surface itself is looked at too, so land that grazes the rim is cut.
        private static bool Through(CaveField field, GroundAt land, int x, int z)
        {
            if (!land(x, z, out var a) || !land(x + 1, z, out var b) || !land(x, z + 1, out var c) || !land(x + 1, z + 1, out var d)) return false;
            float low = Mathf.Min(Mathf.Min(a, b), Mathf.Min(c, d)) - HOLE_DEPTH, high = Mathf.Max(Mathf.Max(a, b), Mathf.Max(c, d));
            foreach (var spot in THROUGH_SPOTS)
            {
                float px = x + spot.x, pz = z + spot.y;
                if (!land(px, pz, out var surface)) continue;
                var top = Mathf.Min(high, surface);
                for (var y = low; y < top; y += HOLE_STEP)
                    if (field.OpenAt(new Vector3(px, y, pz)) < THROUGH_REACH) return true;
                if (field.OpenAt(new Vector3(px, top, pz)) < THROUGH_REACH) return true;
            }
            return false;
        }

        // The cells one cell round any cut cell too, so the terrain's stepped edge lies over the flat land's skin round the opening.
        private static bool[,] Grown(bool[,] cut)
        {
            int width = cut.GetLength(0), depth = cut.GetLength(1);
            var grown = new bool[width, depth];
            for (var z = 0; z < depth; z++)
                for (var x = 0; x < width; x++)
                {
                    if (!cut[x, z]) continue;
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                            if (x + dx >= 0 && z + dz >= 0 && x + dx < width && z + dz < depth) grown[x + dx, z + dz] = true;
                }
            return grown;
        }

        // The lowest corner of a terrain cell.
        private static float Lowest(GroundAt land, int x, int z)
        {
            var lowest = float.MaxValue;
            for (var dz = 0; dz <= 1; dz++)
                for (var dx = 0; dx <= 1; dx++)
                    if (land(x + dx, z + dz, out var height)) lowest = Mathf.Min(lowest, height);
            return lowest;
        }

        // Any cells the cut encloses are cut too, so no island of terrain is left in an opening.
        private static bool[,] Filled(bool[,] cut)
        {
            int width = cut.GetLength(0), depth = cut.GetLength(1);
            var outside = new bool[width, depth];
            var queue = new Queue<Vector2Int>();
            void Reach(int x, int z)
            {
                if (x < 0 || z < 0 || x >= width || z >= depth || cut[x, z] || outside[x, z]) return;
                outside[x, z] = true;
                queue.Enqueue(new Vector2Int(x, z));
            }
            for (var x = 0; x < width; x++)
            {
                Reach(x, 0);
                Reach(x, depth - 1);
            }
            for (var z = 0; z < depth; z++)
            {
                Reach(0, z);
                Reach(width - 1, z);
            }
            while (queue.Count > 0)
            {
                var cell = queue.Dequeue();
                Reach(cell.x + 1, cell.y);
                Reach(cell.x - 1, cell.y);
                Reach(cell.x, cell.y + 1);
                Reach(cell.x, cell.y - 1);
            }
            var filled = new bool[width, depth];
            for (var z = 0; z < depth; z++)
                for (var x = 0; x < width; x++) filled[x, z] = !outside[x, z];
            return filled;
        }

        // The terrain samples where no cliff mesh is built: the corners of the cells cut over holes. At a mouth walked in through a
        // face the cliff mesh stays, and leaves out only the mouth's own opening (Openings): on a steep face one cell of the
        // terrain's plan is a strip metres tall, so keeping cliffs off cells would strip the face above the opening.
        private static List<Vector2Int> Bare(List<Vector2Int> holes, CaveMouths mouths)
        {
            var samples = new HashSet<Vector2Int>();
            foreach (var cell in holes)
            {
                var mouth = mouths.At(cell.x + 0.5f, cell.y + 0.5f);
                if (mouth == null || !mouth.InGround) continue;
                for (var dz = 0; dz <= 1; dz++)
                    for (var dx = 0; dx <= 1; dx++)
                        samples.Add(cell + new Vector2Int(dx, dz));
            }
            return new List<Vector2Int>(samples);
        }

        // The open air of every mouth walked in through a face, for the cliff meshes to leave out.
        private static List<(CavePassage Passage, float Collar)> Openings(CaveMouths mouths)
        {
            var openings = new List<(CavePassage, float)>();
            foreach (var mouth in mouths.All)
                if (mouth.Opening != null) openings.Add((mouth.Opening, mouth.Collar));
            return openings;
        }

        // The layer the terrain is exported on, so the player's ground checks find the cave floor.
        private static int GroundLayer()
        {
            var guids = AssetDatabase.FindAssets("t:GameConfiguration");
            var configuration = guids.Length > 0 ? AssetDatabase.LoadAssetAtPath<GameConfiguration>(AssetDatabase.GUIDToAssetPath(guids[0])) : null;
            var name = configuration != null && !string.IsNullOrWhiteSpace(configuration.GroundDetectionMaskName) ? configuration.GroundDetectionMaskName : TerrainChunkExport.TERRAIN_OBJECT_NAME;
            var layer = LayerMask.NameToLayer(name);
            return layer >= 0 ? layer : 0;
        }

        // Builds one NavMesh, with the game's own agent (the server's), over everything with a collider round the cave: its shell and
        // the terrain tiles open in the Editor, as the server builds its NavMesh from the chunks' colliders. Adds the drops' links,
        // then looks for a whole path from the land outside any mouth to every node: one place on the floor of each passage node and
        // nine across each chamber's floor (its middle may be under the stream's lake). Nodes in a drop, with no floor to stand on,
        // are left out. What cannot be reached is listed; the cave is baked all the same.
        private static void CheckWalk(Cave cave, CaveMouths mouths, GroundAt land, List<Vector3> insides, List<(Vector3 Top, Vector3 Foot)> drops, Report report)
        {
            var settings = NavMesh.GetSettingsByID(0);
            if (settings.agentTypeID < 0)
            {
                report.Notes.Add("The project has no NavMesh agent type, so the walk was not checked.");
                return;
            }
            var bounds = cave.Extent();
            bounds.Expand(Vector3.one * (2f * AROUND));
            var sources = new List<NavMeshBuildSource>();
            NavMeshBuilder.CollectSources(bounds, ~0, NavMeshCollectGeometry.PhysicsColliders, 0, new List<NavMeshBuildMarkup>(), sources);
            var terrain = sources.Exists(source => source.shape == NavMeshBuildSourceShape.Terrain);
            var data = NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);
            if (data == null)
            {
                report.Notes.Add("Unity could not build a NavMesh round the cave, so the walk was not checked.");
                return;
            }
            var instance = NavMesh.AddNavMeshData(data);
            var links = new List<NavMeshLinkInstance>();
            try
            {
                foreach (var (top, foot) in drops)
                    links.Add(NavMesh.AddLink(new NavMeshLinkData
                    {
                        startPosition = top, endPosition = foot, width = DROP_WIDTH, bidirectional = false, costModifier = -1f, area = 0,
                        agentTypeID = settings.agentTypeID,
                    }));
                var starts = new List<Vector3>();
                if (terrain && mouths != null)
                    foreach (var mouth in mouths.All) starts.Add(mouth.Outdoors(land));
                else
                {
                    starts.AddRange(insides);
                    report.Notes.Add("The terrain round the mouths is not open in the Editor, so the walk was checked from just inside them. Open the tiles round the cave to check it from the land.");
                }
                var filter = new NavMeshQueryFilter { agentTypeID = settings.agentTypeID, areaMask = NavMesh.AllAreas };
                var froms = new List<Vector3>();
                foreach (var start in starts)
                    if (NavMesh.SamplePosition(start + Vector3.up, out var hit, SAMPLE_REACH, filter)) froms.Add(hit.position);
                if (froms.Count == 0)
                {
                    report.Notes.Add("There is no walkable ground at the mouths, so the walk was not checked.");
                    return;
                }
                var path = new NavMeshPath();
                bool Reached(Vector3 floor)
                {
                    if (!NavMesh.SamplePosition(floor + Vector3.up, out var to, SAMPLE_REACH, filter)) return false;
                    foreach (var from in froms)
                        if (NavMesh.CalculatePath(from, to.position, filter, path) && path.status == NavMeshPathStatus.PathComplete) return true;
                    return false;
                }
                var mouthNodes = new HashSet<int>();
                foreach (var entrance in cave.Entrances) mouthNodes.Add(entrance.Node);
                var slope = Mathf.Tan(Mathf.Clamp(settings.agentSlope, 1f, 89f) * Mathf.Deg2Rad);
                for (var i = 0; i < cave.Nodes.Count; i++)
                {
                    if (mouthNodes.Contains(i)) continue;
                    var chamber = cave.Chambers.Find(candidate => candidate.Node == i);
                    if (chamber != null)
                    {
                        var reached = false;
                        for (var dz = -1; dz <= 1 && !reached; dz++)
                            for (var dx = -1; dx <= 1 && !reached; dx++)
                                reached = Reached(chamber.Floor + chamber.Turn * new Vector3(dx * chamber.Size.x * 0.3f, 0f, dz * chamber.Size.z * 0.3f));
                        if (!reached) report.Unreachable.Add(($"node {i + 1} (a chamber)", chamber.Floor));
                        continue;
                    }
                    if (OnDrop(cave, i, slope)) continue;
                    if (!Reached(cave.Nodes[i].Floor)) report.Unreachable.Add(($"node {i + 1}", cave.Nodes[i].Floor));
                }
            }
            finally
            {
                foreach (var link in links) NavMesh.RemoveLink(link);
                NavMesh.RemoveNavMeshData(instance);
                Object.DestroyImmediate(data);
            }
        }

        // Whether a node lies in a drop: every way from it, to the node it was built on from and to those built on from it, is
        // steeper than the agent walks, so it has no floor to stand on.
        private static bool OnDrop(Cave cave, int node, float slope)
        {
            var here = cave.Nodes[node].Floor;
            bool Steep(int other)
            {
                var there = cave.Nodes[other].Floor;
                return Mathf.Abs(there.y - here.y) > slope * new Vector2(there.x - here.x, there.z - here.z).magnitude;
            }
            var any = false;
            var parent = cave.Nodes[node].Parent;
            if (parent >= 0)
            {
                any = true;
                if (!Steep(parent)) return false;
            }
            foreach (var child in CaveGraph.Children(cave, node))
            {
                any = true;
                if (!Steep(child)) return false;
            }
            return any;
        }
    }
}
