using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// What placement needs to know of the library: the forms each kind of entry comes in, the saved prefabs of one form, the room
    /// and slope a new preset item starts with, and how a placed one stands on the ground. Flowers are not placed yet.
    /// </summary>
    internal static class PlacementPrefabs
    {
        private static readonly string[] TREE_FORMS = { "Grown", "Sapling", "Dead", "Fallen" };   // by TreeForm
        private static readonly string[] BUSH_FORMS = { "Bush" };
        private static readonly string[] ROCK_FORMS = { "Small", "Medium", "Large" };              // by RockSize
        private static readonly string[] LOG_FORMS = { "Broken", "Hollow", "Sawn", "Stump", "Pile" }; // by LogForm
        private static readonly string[] WATER_FORMS = { "Patches" };
        private const float SUBMERGED_TOP = 0.85f;   // a submerged plant's top stays below this share of the depth
        private const float SUBMERGED_LEAST = 0.5f;
        private const float WATER_SWAY = 0.15f;      // metres TreeBaker pads a water plant's bounds by on every side, for sway  // the least share of its drawn scale a submerged plant is shrunk to before it is left out
        private const float ROCK_FOLLOW = 0.7f;   // how far a boulder turns with the slope under it (1 = flat on it)
        private const float ROCK_BED = 0.12f;     // the share of a boulder's height sunk into the ground
        private const float TREE_LEAN = 0.1f;     // degrees a standing tree leans downhill for every degree of slope
        private const float TREE_LEAN_MOST = 4f;  // degrees
        private const float LOG_BESIDE = 0.5f;   // metres either side of a lying log, for the slope across it

        /// <summary>The forms an entry comes in; none for an entry that is not placed (flowers).</summary>
        internal static IReadOnlyList<string> Forms(StudioEntry species) => species switch
        {
            TreeSpecies => TREE_FORMS,
            BushSpecies => BUSH_FORMS,
            RockSpecies => ROCK_FORMS,
            LogSpecies => LOG_FORMS,
            WaterSpecies => WATER_FORMS,
            _ => Array.Empty<string>()
        };

        /// <summary>Whether entries of this kind can be placed.</summary>
        internal static bool Placeable(StudioEntry species) => Forms(species).Count > 0;

        /// <summary>The name of a kind's entries in the presets' lists, such as "Trees".</summary>
        internal static string KindName(StudioEntry species) => species switch
        {
            TreeSpecies => "Trees",
            BushSpecies => "Bushes",
            RockSpecies => "Boulders",
            LogSpecies => "Logs",
            WaterSpecies => "Water herbs",
            _ => "Other"
        };

        /// <summary>
        /// The saved prefabs of one form of an entry, in the order of their number; empty when none are saved. Read from the folder
        /// TreeBaker saves them in, by their names: tree_{name}_{n}, tree_{name}_{form}_{n}, bush_{name}_{n}, rock_{name}_{size}_{n}, log_{name}_{form}_{n},
        /// water_{name}_{n}.
        /// </summary>
        internal static List<GameObject> Of(StudioEntry species, int form)
        {
            var found = new List<(int Number, GameObject Prefab)>();
            if (species == null || form < 0 || form >= Forms(species).Count) return new List<GameObject>();
            var folder = species switch
            {
                TreeSpecies => $"{TreeBaker.FOLDER}/{species.name}",
                BushSpecies => $"{TreeBaker.BUSH_FOLDER}/{species.name}",
                RockSpecies => $"{TreeBaker.ROCK_FOLDER}/{species.name}",
                WaterSpecies => $"{TreeBaker.WATER_FOLDER}/{species.name}",
                _ => $"{TreeBaker.LOG_FOLDER}/{species.name}"
            };
            if (!AssetDatabase.IsValidFolder(folder)) return new List<GameObject>();
            var pattern = new Regex($"^{Regex.Escape(Prefix(species, form))}_(\\d+)$");
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { folder }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetDirectoryName(path)?.Replace('\\', '/') != folder) continue;
                var match = pattern.Match(Path.GetFileNameWithoutExtension(path));
                if (!match.Success) continue;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab != null) found.Add((int.Parse(match.Groups[1].Value), prefab));
            }
            found.Sort((a, b) => a.Number.CompareTo(b.Number));
            return found.ConvertAll(entry => entry.Prefab);
        }

        private static string Prefix(StudioEntry species, int form) => species switch
        {
            TreeSpecies => form == (int)TreeForm.Grown ? $"tree_{species.name}" : $"tree_{species.name}_{TREE_FORMS[form].ToLowerInvariant()}",
            BushSpecies => $"bush_{species.name}",
            RockSpecies => $"rock_{species.name}_{ROCK_FORMS[form].ToLowerInvariant()}",
            WaterSpecies => $"water_{species.name}",
            _ => $"log_{species.name}_{LOG_FORMS[form].ToLowerInvariant()}"
        };

        /// <summary>Whether one of these lies along the ground (fallen trees, and logs other than stumps) rather than standing.</summary>
        internal static bool Lies(StudioEntry species, int form) =>
            species is TreeSpecies && form == (int)TreeForm.Fallen || species is LogSpecies && form != (int)LogForm.Stump;

        /// <summary>A new preset item for one form of an entry, with a room and slope that suit what it is.</summary>
        internal static PresetItem NewItem(StudioEntry species, int form, PresetSpot spot, float perHectare)
        {
            var item = new PresetItem { Species = species, Form = form, Spot = spot, PerHectare = perHectare };
            var prefabs = Of(species, form);
            // Half the width the prefab covers on the ground, or a guess by kind while none is saved.
            var half = prefabs.Count > 0 ? HalfWidth(prefabs[0]) : species is TreeSpecies ? 6f : species is RockSpecies ? 1.5f : 2f;
            (item.Room, item.MaxSlope) = species switch
            {
                TreeSpecies when form == (int)TreeForm.Fallen => (half * 0.5f, 25f),
                TreeSpecies when form == (int)TreeForm.Sapling => (half * 0.6f, 35f),
                TreeSpecies => (half * 0.45f, 32f),
                BushSpecies => (half * 0.7f, 40f),
                RockSpecies => (half, 50f),
                WaterSpecies => (half * 0.6f, 90f),   // the water pass decides where they grow, not the slope
                _ when form == (int)LogForm.Stump => (half, 35f),
                _ => (half * 0.6f, 25f)
            };
            item.Room = Mathf.Clamp(item.Room, PresetItem.LEAST_ROOM, PresetItem.MOST_ROOM);
            return item;
        }

        // Half the larger side of what a prefab's renderers cover seen from above.
        private static float HalfWidth(GameObject prefab)
        {
            var renderers = prefab.GetComponentsInChildren<MeshFilter>(true);
            if (renderers.Length == 0) return 1f;
            var bounds = new Bounds(prefab.transform.position, Vector3.zero);
            foreach (var filter in renderers)
                if (filter.sharedMesh != null)
                {
                    var box = filter.sharedMesh.bounds;
                    var matrix = prefab.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                    bounds.Encapsulate(matrix.MultiplyPoint3x4(box.min));
                    bounds.Encapsulate(matrix.MultiplyPoint3x4(box.max));
                }
            return Mathf.Max(0.5f, Mathf.Max(bounds.extents.x, bounds.extents.z));
        }

        /// <summary>
        /// Stands a placed copy of one form of an entry on the ground at a world X and Z (x, y), turned by <paramref name="yaw"/>
        /// degrees and scaled. Trees stay upright with their roots laid along the ground, fallen trees and logs lie along it, bushes
        /// lean with it by their species' Lean, boulders and stumps stay upright. <paramref name="ground"/> gives the world Y of the
        /// ground at a world X and Z.
        /// </summary>
        internal static void Stand(GameObject thing, StudioEntry species, int form, Vector2 place, float yaw, float scale, Func<float, float, float> ground)
        {
            var at = new Vector3(place.x, ground(place.x, place.y), place.y);
            var turn = Quaternion.Euler(0f, yaw, 0f);
            thing.transform.SetPositionAndRotation(at, turn);
            thing.transform.localScale = Vector3.one * scale;
            Vector3 right = turn * Vector3.right, forward = turn * Vector3.forward;
            switch (species)
            {
                case TreeSpecies:
                {
                    if (form != (int)TreeForm.Fallen)
                    {
                        // A standing tree leans a little downhill on a slope.
                        var under = Normal(at, right, forward, 3f, 3f, 3f, ground);
                        var downhill = new Vector3(under.x, 0f, under.z);
                        if (downhill.sqrMagnitude > 1e-6f)
                        {
                            var lean = Mathf.Min(Vector3.Angle(Vector3.up, under) * TREE_LEAN, TREE_LEAN_MOST);
                            thing.transform.rotation = Quaternion.AngleAxis(lean, Vector3.Cross(Vector3.up, downhill.normalized)) * turn;
                        }
                    }
                    var length = TreeBaker.LyingLength(thing) * scale;
                    var reach = Mathf.Max(1f, length > 0f ? length : 3f * scale);
                    TreeBaker.LayRoots(thing, Normal(at, right, forward, length > 0f ? length : reach, length > 0f ? 0f : reach, Mathf.Min(reach, 3f), ground));
                    break;
                }
                case BushSpecies bush:
                {
                    var reach = 1.5f * scale;
                    var tilt = Quaternion.FromToRotation(Vector3.up, Normal(at, right, forward, reach, reach, reach, ground));
                    thing.transform.rotation = Quaternion.Slerp(Quaternion.identity, tilt, bush.Lean) * turn;
                    break;
                }
                case RockSpecies:
                {
                    // Bedded: turned most of the way with the slope, sunk by a share of its height and by what its downhill side
                    // would otherwise stand above the ground.
                    var box = LocalBox(thing);
                    var reach = Mathf.Max(0.5f, Mathf.Max(box.extents.x, box.extents.z) * scale);
                    var under = Normal(at, right, forward, reach, reach, reach, ground);
                    var tilt = Quaternion.FromToRotation(Vector3.up, under);
                    thing.transform.rotation = Quaternion.Slerp(Quaternion.identity, tilt, ROCK_FOLLOW) * turn;
                    var left = Vector3.Angle(Vector3.up, under) * (1f - ROCK_FOLLOW) * Mathf.Deg2Rad;
                    var sink = ROCK_BED * box.size.y * scale + Mathf.Tan(left) * reach;
                    thing.transform.position = at - Vector3.up * sink;
                    break;
                }
                case LogSpecies when form != (int)LogForm.Stump:
                {
                    var half = HalfLength(thing) * scale * 0.8f;
                    thing.transform.rotation = Quaternion.FromToRotation(Vector3.up, Normal(at, right, forward, half, half, LOG_BESIDE, ground)) * turn;
                    break;
                }
            }
        }

        // The way up from the ground at a place, from the heights this far before and behind it along `right`, and either side along `forward`.
        /// <summary>
        /// Stands a water plant: a floating one upright at the water surface (<paramref name="level"/>, world Y), any other on the bed
        /// or bank, tilted <see cref="WaterSpecies.LEAN"/> of the way with the ground. A submerged one is shrunk so its top stays under
        /// SUBMERGED_TOP of the depth; false when that would take it under SUBMERGED_LEAST of its drawn scale, and the caller removes it.
        /// </summary>
        internal static bool StandWet(GameObject thing, WaterSpecies species, Vector2 place, float yaw, float scale, Func<float, float, float> ground, float level)
        {
            var turn = Quaternion.Euler(0f, yaw, 0f);
            var bed = ground(place.x, place.y);
            if (species.Habit == WaterHabit.Floating)
            {
                thing.transform.SetPositionAndRotation(new Vector3(place.x, level, place.y), turn);
                thing.transform.localScale = Vector3.one * scale;
                return true;
            }
            var box = LocalBox(thing);
            var top = box.max.y - WATER_SWAY;   // its height over the bed, without the padding for sway
            if (species.Habit == WaterHabit.Submerged && top > 0f && top * scale > SUBMERGED_TOP * (level - bed))
            {
                var fits = SUBMERGED_TOP * (level - bed) / top;
                if (fits < scale * SUBMERGED_LEAST) return false;
                scale = fits;
            }
            var at = new Vector3(place.x, bed, place.y);
            thing.transform.SetPositionAndRotation(at, turn);
            thing.transform.localScale = Vector3.one * scale;
            var reach = Mathf.Max(0.5f, Mathf.Max(box.extents.x, box.extents.z) * scale);
            var tilt = Quaternion.FromToRotation(Vector3.up, Normal(at, turn * Vector3.right, turn * Vector3.forward, reach, reach, reach, ground));
            thing.transform.rotation = Quaternion.Slerp(Quaternion.identity, tilt, WaterSpecies.LEAN) * turn;
            return true;
        }

        // The bounds of a thing's meshes in its own space, unscaled.
        private static Bounds LocalBox(GameObject thing)
        {
            var box = new Bounds();
            var any = false;
            foreach (var filter in thing.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) continue;
                var mesh = filter.sharedMesh.bounds;
                var matrix = thing.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                for (var c = 0; c < 8; c++)
                {
                    var corner = matrix.MultiplyPoint3x4(new Vector3((c & 1) == 0 ? mesh.min.x : mesh.max.x, (c & 2) == 0 ? mesh.min.y : mesh.max.y, (c & 4) == 0 ? mesh.min.z : mesh.max.z));
                    if (!any) box = new Bounds(corner, Vector3.zero);
                    else box.Encapsulate(corner);
                    any = true;
                }
            }
            return any ? box : new Bounds(Vector3.up * 0.5f, Vector3.one);
        }

        private static Vector3 Normal(Vector3 at, Vector3 right, Vector3 forward, float ahead, float behind, float beside, Func<float, float, float> ground)
        {
            Vector3 On(Vector3 p) => new(p.x, ground(p.x, p.z), p.z);
            var along = On(at + right * ahead) - On(at - right * behind);
            var across = On(at + forward * beside) - On(at - forward * beside);
            var normal = Vector3.Cross(across, along).normalized;
            return normal.y > 0.05f ? normal : Vector3.up;
        }

        // Half the length of a lying log along its own X, before scale.
        private static float HalfLength(GameObject log)
        {
            var half = 0.5f;
            foreach (var filter in log.GetComponentsInChildren<MeshFilter>(true))
                if (filter.sharedMesh != null) half = Mathf.Max(half, filter.sharedMesh.bounds.extents.x);
            return half;
        }
    }
}
