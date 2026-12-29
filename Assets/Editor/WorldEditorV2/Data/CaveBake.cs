using System;
using System.Collections.Generic;
using System.IO;
using Game.Client.Rendering;
using Game.Shared;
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
    /// land, with holes in the terrain and the path and stream handed to the land's roads and rivers. Then it checks with Unity's
    /// NavMesh that a player can walk from outside the mouth to every chamber and every section of every passage; a cave that
    /// fails that is reported as failed, with the places that cannot be reached.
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
        private const string WATER_NAME = "Water";
        private const float HOLE_DEPTH = 0.3f;          // metres under the ground the cave's air must reach for the terrain to be cut
        private const float HOLE_OVER = 0.5f;           // metres over the land, under the portal, that the cave's air is looked for
        private static readonly Vector2[] MIDDLE_SPOT = { new(0.5f, 0.5f) };
        private static readonly Vector2[] SHAFT_SPOTS = { new(0.5f, 0.5f), new(0f, 0f), new(1f, 0f), new(0f, 1f), new(1f, 1f) };   // where a cell is looked at over a shaft
        private const float SHAFT_HOLE_REACH = 1.5f;    // metres round a shaft's hole that the terrain is cut too: a cell of the field
        private const float HOLE_STEP = 0.5f;           // metres between the heights a cell is looked at
        private const float PORTAL_SLACK = 0.25f;       // metres by which the portal's rock may lie under the land's skin and still be the portal
        private const float CHANNEL_TOP = 1.9f;         // metres over the floor beside the stream that the channel's finer shell reaches
        private const float TUCK = 0.04f;               // metres the finer shell lies inside the rock where the coarse one also is
        private const float COARSE_GAP = 1.1f;          // metres inside the finer shell's edge that the coarse shell is left out: a little over
                                                        // the reach of one of its quads from its middle, so the two always overlap

        /// <summary>What a bake did and found.</summary>
        internal sealed class Report
        {
            internal int Triangles;
            internal int Pieces;
            internal int Shallow;
            internal double Seconds;
            internal string Failure;
            /// <summary>Metres of stream, the lake's radius and metres of worn path; 0 for none.</summary>
            internal float Stream, Lake, Paths;
            /// <summary>Terrain cells the mouth cut.</summary>
            internal int Holes;
            /// <summary>What the bake could not do as asked, one sentence each, though the cave was baked.</summary>
            internal readonly List<string> Notes = new();
            /// <summary>The chambers and passage sections a player cannot reach from the mouth, by name and place.</summary>
            internal readonly List<(string Name, Vector3 Place)> Unreachable = new();
            internal bool Passed => Failure == null && Unreachable.Count == 0;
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

        /// <summary>Bakes the cave, saves its scene, leaves the scene open in the Editor and checks the walk from the mouth.</summary>
        internal static Report Bake(Cave cave)
        {
            var report = new Report();
            var started = EditorApplication.timeSinceStartup;
            if (!cave.Mouth(out var mouth, out var outward))
            {
                report.Failure = "The cave has no entrance.";
                return report;
            }
            try
            {
                EditorUtility.DisplayProgressBar("Bake cave", "Sampling the shape", 0.1f);
                var before = CaveGround.Before(cave.ID, WaterGround.Open());   // the land as it was before this cave shaped it
                report.Notes.AddRange(CaveBury.Bury(cave, before));   // never out of the land again, away from the mouth
                var shape = CaveMouth.Find(cave, before);
                if (shape == null) report.Notes.Add("No ground is exported at the mouth, so it is not cut into the land.");
                else if (cave.Stream && cave.StreamFrom == -1 && CaveHandoff.RiverAt(shape))
                {
                    cave.StreamFrom = CaveDocument.MOUTH;
                    report.Notes.Add("A river on the land ends at the mouth, so the stream now rises there.");
                }
                var land = shape != null ? CaveGround.Predicted(shape, before) : before;   // the land as the bake leaves it, under the detail
                var field = CaveField.Build(cave, CELL, land, shape);
                report.Shallow = field.Shallow;
                EditorUtility.DisplayProgressBar("Bake cave", "Laying the stream and the paths", 0.25f);
                var start = shape != null ? shape.Inside : mouth.Floor - outward * MOUTH_INSET;
                if (shape != null && shape.InGround)
                    report.Notes.Add($"The entrance goes down at {cave.MouthAngle:0} degrees, too steep to walk, so the walk is checked from its foot.");
                var floor = CaveFloor.Build(field, p => !field.Ours(p));   // the land and the portal are not the cave's floor
                var water = CaveWater.Plan(cave, floor, shape, out var problem);
                if (water != null)
                {
                    water.Carve(field);   // water cuts the rock; paths never do
                    for (var i = 1; i < water.Course.Count; i++) report.Stream += (water.Course[i] - water.Course[i - 1]).magnitude;
                    report.Lake = water.LakeRadius;
                }
                else if (problem != null) report.Notes.Add($"{problem} The cave has no stream.");
                var paths = CavePaths.Plan(cave, floor, water, start);
                if (paths != null) report.Paths = paths.Points.Count * CELL;
                else if (cave.Paths) report.Notes.Add("No path could be laid from the mouth.");
                var skirt = new HashSet<Vector2Int>();
                if (shape != null)
                {
                    // The land first: the holes the cave's air cuts in it and the samples the portal covers go with the tiles
                    // as they are written again with the export's detail over the approach and the crag.
                    EditorUtility.DisplayProgressBar("Bake cave", "Shaping the land at the mouth", 0.35f);
                    var holes = Holes(field, land, shape);
                    CaveHoles.Write(cave.ID, holes, Bare(shape, land));
                    report.Holes = holes.Count;
                    if (!CaveGround.Write(cave, shape, report.Notes))
                    {
                        report.Failure = "The land at the mouth could not be shaped, because the open scenes were not saved. Save them, then bake again.";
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
                    if (water != null && water.Near(middle, out var aside, out var level) && aside < CaveWater.BAND - COARSE_GAP && middle.y < level + CHANNEL_TOP - COARSE_GAP)
                        return false;   // the channel's finer shell is here
                    if (field.Ours(middle)) return true;                                                  // the cave's walls, roofs and floors
                    if (shape == null || !land(middle.x, middle.z, out var height)) return false;           // the land's own skin: the terrain is there
                    if (-shape.Portal(middle) >= height - CaveMouth.SKIN - middle.y - PORTAL_SLACK) return true;   // the portal's rock
                    return skirt.Contains(new Vector2Int(Mathf.FloorToInt(middle.x), Mathf.FloorToInt(middle.z)));   // the skirt under the holes' edges
                }
                // The portal and the skirt are painted like the land, as a cliff shell is; the cave's own surfaces as the cave.
                Vector2 PaintAt(Vector3 place, Vector3 normal) => field.Ours(place) ? Paint(place, normal, shape != null ? shape.Face : mouth.Floor, paths) : new Vector2(1f, 0f);
                var pieces = CaveMesher.Build(field, PIECE, PaintAt, cave.SceneName, Keep);
                if (water != null) pieces.AddRange(Channel(cave, field, water, PaintAt, shape));
                EditorUtility.DisplayProgressBar("Bake cave", "Writing the scene", 0.7f);
                var root = WriteScene(cave, pieces, water);
                foreach (var piece in pieces) report.Triangles += (int)(piece.Mesh.GetIndexCount(0) / 3);
                report.Pieces = pieces.Count;
                if (shape != null) report.Notes.AddRange(CaveHandoff.Join(cave, shape, paths != null, water != null && cave.StreamTo == CaveDocument.MOUTH));
                EditorUtility.DisplayProgressBar("Bake cave", "Checking the walk from the mouth", 0.9f);
                CheckWalk(cave, root, start, start, report);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            report.Seconds = EditorApplication.timeSinceStartup - started;
            return report;
        }

        // The shell's first texture coordinate: x = how much daylight reaches (1 at the mouth, 0 deep in), y = 1 + how worn the
        // floor is by feet. The shader tells a cave shell from a cliff shell by y >= 1.
        private static Vector2 Paint(Vector3 place, Vector3 normal, Vector3 mouth, CavePaths paths)
        {
            var t = Mathf.Clamp01(((place - mouth).magnitude - DAYLIGHT_FULL) / (DAYLIGHT_GONE - DAYLIGHT_FULL));
            return new Vector2(1f - t * t * (3f - 2f * t), 1f + (paths != null ? paths.Worn(place, normal) : 0f));
        }

        // The stream's channel, meshed from the finer grid within BAND of its course and up to CHANNEL_TOP over the floor beside it.
        // The coarse shell leaves out COARSE_GAP less than that, so the two overlap. The finer shell is tucked TUCK into the rock
        // everywhere but in the channel itself, so where both are, the coarse one is the one seen and no seam shows.
        private static List<CaveMesher.Piece> Channel(Cave cave, CaveField coarse, CaveWater water, Func<Vector3, Vector3, Vector2> paint, CaveMouth mouth)
        {
            var fine = water.Channel(coarse, (uint)cave.Seed * 3266489917u + 29u);
            bool Keep(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                var middle = (a + b + c + d) * 0.25f;
                return water.Near(middle, out var aside, out var level) && aside < CaveWater.BAND && middle.y < level + CHANNEL_TOP
                    && (mouth == null || !mouth.InFront(middle));   // out in front of the portal, the river on the land takes over
            }
            Vector3 Tuck(Vector3 place)
            {
                if (!water.Near(place, out var aside, out var level)) return place;
                var overlap = Mathf.Max(Mathf.Clamp01((aside - CaveWater.OPEN) / 0.3f), Mathf.Clamp01((place.y - (level + 0.1f)) / 0.3f));
                if (overlap <= 0f) return place;
                var e = fine.Cell * 0.5f;
                var rock = new Vector3(fine.Sample(place + Vector3.right * e) - fine.Sample(place - Vector3.right * e),
                    fine.Sample(place + Vector3.up * e) - fine.Sample(place - Vector3.up * e),
                    fine.Sample(place + Vector3.forward * e) - fine.Sample(place - Vector3.forward * e));
                return rock.sqrMagnitude > 1e-8f ? place + rock.normalized * (TUCK * overlap) : place;
            }
            return CaveMesher.Build(fine, PIECE, paint, $"{cave.SceneName}_Channel", Keep, Tuck);
        }

        // Replaces the shell in the cave's scene, opening or making the scene first, and saves it. Returns the scene's root.
        private static GameObject WriteScene(Cave cave, List<CaveMesher.Piece> pieces, CaveWater water)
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
                child.AddComponent<CaveShellPaint>();
            }
            if (water != null) WriteWater(root, water, meshFolder, layer);
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene, path)) throw new IOException($"The scene {path} could not be saved.");
            return root;
        }

        // The stream and lake, drawn by the water shader like a tile's: one mesh, with its depth map in a variant of the base water
        // material, all in one asset.
        private static void WriteWater(GameObject root, CaveWater water, string meshFolder, int layer)
        {
            var baseMaterial = AssetDatabase.LoadAssetAtPath<Material>(TerrainTileWaterApply.BASE_MATERIAL_PATH);
            var (mesh, depth) = water.Surface(WATER_NAME);
            if (baseMaterial == null || mesh == null) return;
            var material = new Material(baseMaterial) { name = WATER_NAME, parent = baseMaterial };
            material.RevertAllPropertyOverrides();
            material.SetTexture("_DepthMap", depth);
            var path = $"{meshFolder}/{WATER_NAME}.asset";
            AssetDatabase.CreateAsset(mesh, path);
            AssetDatabase.AddObjectToAsset(depth, path);
            AssetDatabase.AddObjectToAsset(material, path);
            var child = new GameObject(WATER_NAME) { layer = layer };
            child.transform.SetParent(root.transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = child.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            renderer.lightProbeUsage = LightProbeUsage.Off;
        }

        // The terrain cells, 1 m each, the cave's own air comes up through: where it reaches HOLE_DEPTH under the land anywhere in
        // the cell's height, or, under the portal, where it passes through the portal's rock over the land (the floor through the
        // opening, and the land's step behind the face across it).
        private static List<Vector2Int> Holes(CaveField field, GroundAt land, CaveMouth shape)
        {
            var cells = new List<Vector2Int>();
            var region = shape.Region;
            for (var z = Mathf.FloorToInt(region.yMin); z < Mathf.CeilToInt(region.yMax); z++)
                for (var x = Mathf.FloorToInt(region.xMin); x < Mathf.CeilToInt(region.xMax); x++)
                {
                    if (!land(x, z, out var a) || !land(x + 1, z, out var b) || !land(x, z + 1, out var c) || !land(x + 1, z + 1, out var d)) continue;
                    land(x + 0.5f, z + 0.5f, out var middle);
                    var under = shape.UnderPortal(x + 0.5f, z + 0.5f);
                    float low = Mathf.Min(Mathf.Min(a, b), Mathf.Min(c, d)) - HOLE_DEPTH, high = Mathf.Max(Mathf.Max(a, b), Mathf.Max(c, d));
                    high += under ? HOLE_OVER : -HOLE_DEPTH;
                    // Over a shaft the cell goes if the air comes within SHAFT_HOLE_REACH of any part of it, its corners too: the
                    // terrain's stepped edge then lies over the flat of the land's skin, past where the skin rounds over into the
                    // shaft, and never reaches out over the drop.
                    var spots = shape.InGround ? SHAFT_SPOTS : MIDDLE_SPOT;
                    var reach = shape.InGround ? SHAFT_HOLE_REACH : 0f;
                    var cut = false;
                    for (var y = low; y <= high && !cut; y += HOLE_STEP)
                        foreach (var spot in spots)
                        {
                            var place = new Vector3(x + spot.x, y, z + spot.y);
                            if (field.OpenAt(place) >= reach || (y > middle - HOLE_DEPTH && !(under && shape.Portal(place) < 0f))) continue;
                            cut = true;
                            break;
                        }
                    if (cut) cells.Add(new Vector2Int(x, z));
                }
            return cells;
        }

        // The terrain samples the portal hides, where no cliff mesh is built: under it, and no higher than its top.
        private static List<Vector2Int> Bare(CaveMouth shape, GroundAt land)
        {
            var samples = new List<Vector2Int>();
            var region = shape.Region;
            for (var z = Mathf.FloorToInt(region.yMin); z <= Mathf.CeilToInt(region.yMax); z++)
                for (var x = Mathf.FloorToInt(region.xMin); x <= Mathf.CeilToInt(region.xMax); x++)
                    if (shape.UnderPortal(x, z) && land(x, z, out var height) && height <= shape.PortalTop + 0.5f)
                        samples.Add(new Vector2Int(x, z));
            return samples;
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

        // Builds a NavMesh over the shell's colliders with the game's own agent (the server's), and looks for a whole path from
        // just inside the mouth to the floor of every chamber and every passage section.
        private static void CheckWalk(Cave cave, GameObject root, Vector3 start, Vector3 inside, Report report)
        {
            var sources = new List<NavMeshBuildSource>();
            NavMeshBuilder.CollectSources(root.transform, ~0, NavMeshCollectGeometry.PhysicsColliders, 0, new List<NavMeshBuildMarkup>(), sources);
            var settings = NavMesh.GetSettingsByID(0);
            if (settings.agentTypeID < 0)
            {
                report.Failure = "The project has no NavMesh agent type, so the walk could not be checked.";
                return;
            }
            var data = NavMeshBuilder.BuildNavMeshData(settings, sources, cave.Extent(), Vector3.zero, Quaternion.identity);
            if (data == null)
            {
                report.Failure = "Unity could not build a NavMesh over the shell.";
                return;
            }
            var instance = NavMesh.AddNavMeshData(data);
            try
            {
                var filter = new NavMeshQueryFilter { agentTypeID = settings.agentTypeID, areaMask = NavMesh.AllAreas };
                if (!NavMesh.SamplePosition(start + Vector3.up, out var from, SAMPLE_REACH, filter))
                {
                    if (!NavMesh.SamplePosition(inside + Vector3.up, out from, SAMPLE_REACH, filter))
                    {
                        report.Failure = "There is no walkable floor at the mouth.";
                        return;
                    }
                    report.Notes.Add("The ground just outside the mouth is too steep to stand on, so the walk was checked from just inside.");
                }
                var path = new NavMeshPath();
                void Check(string name, Vector3 floor)
                {
                    if (NavMesh.SamplePosition(floor + Vector3.up, out var to, SAMPLE_REACH, filter)
                        && NavMesh.CalculatePath(from.position, to.position, filter, path) && path.status == NavMeshPathStatus.PathComplete) return;
                    report.Unreachable.Add((name, floor));
                }
                for (var i = 0; i < cave.Chambers.Count; i++) Check($"Chamber {i + 1}", cave.Chambers[i].Floor);
                for (var i = 0; i < cave.Passages.Count; i++)
                {
                    var sections = cave.Passages[i].Sections;
                    for (var j = 0; j < sections.Count; j++)
                    {
                        var floor = sections[j].Floor;
                        if (cave.Chambers.Exists(chamber => CaveShape.Chamber(chamber, floor + Vector3.up) < 0f)) continue;   // in a chamber's open air: the chamber is checked
                        Check($"Passage {i + 1}, section {j + 1}", floor);
                    }
                }
            }
            finally
            {
                NavMesh.RemoveNavMeshData(instance);
                Object.DestroyImmediate(data);
            }
        }
    }
}
