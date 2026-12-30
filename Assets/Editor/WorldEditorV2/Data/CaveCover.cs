using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// What lies on a cave's floors. The ground: dirt, gravel and mud in a cover volume the cliff shader reads, which draws them in
    /// the local biome's own road materials (dirt, gravel and mud slots), with how wet each place is. The debris: loose rocks, low
    /// polygon like the talus, drawn by the cliff shader as part of the cave's shell.
    /// </summary>
    internal static class CaveCover
    {
        /// <summary>Metres between the cover volume's texels.</summary>
        internal const float CELL = 2f;

        // The ground, in Auto.
        private const float PATCH_DIRT = 0.55f;           // the most dirt in the patches on a smooth floor
        private const float PATCH_SIZE = 7f;               // metres across a patch
        private const float GRAVEL_FULL = 1.2f;            // metres from the water's edge where the banks are all gravel
        private const float GRAVEL_REACH = 4f;             // and where the gravel gives out
        private const float MUD_FROM = 0.3f, MUD_FULL = 0.8f;   // wetness where mud starts by the water, and where it is thickest
        private const float MUD_REACH = 7f;                // metres from the water mud reaches in the wettest cave
        private const float CHOSEN = 0.95f;                // how much of a chosen ground covers the floor
        // Wetness, 0 dry, 1 soaked: the shader darkens and glosses by it.
        private const float WET_WALLS = 0.6f;              // share of the cave's wetness every surface has
        private const float WET_EDGE = 0.5f, WET_REACH = 4f;    // metres from the water: soaked up to the first, damp by the second
        private const float NODE_REACH = 40f;              // a node's ground setting reaches this far

        // The debris.
        private const float DEBRIS_BASE = 0.06f;           // rocks per candidate on open floor at full debris
        private const float DEBRIS_WALL = 0.5f;            // more at the foot of a wall
        private const float DEBRIS_ROUGH = 1.8f;           // times as many in a rough chamber
        private const float WALL_NEAR = 1.2f, WALL_FAR = 2.4f;   // metres from the probe to the nearest rock: at a wall's foot, and clear of it
        private const float WALL_PROBE = 2.5f;             // metres above the floor the wall is looked for: past WALL_FAR, so the floor itself is not taken for a wall
        private const int CANDIDATES = 3;                  // tries per floor point
        private const float SIZE_MIN = 0.15f, SIZE_MAX = 0.5f, SIZE_WALL = 0.7f;   // metres across; at a wall up to SIZE_MAX + SIZE_WALL
        private const float SIZE_BIAS = 2.2f;              // higher = more small rocks
        private const float SMALL = 0.35f;                 // rocks smaller than this are octahedra
        private const float BURIED_SHARE = 0.35f;
        private const float FLATTEN_MIN = 0.5f, FLATTEN_MAX = 0.85f;
        private const float RADIUS_JITTER = 0.6f;
        private const float MAX_TILT_DEGREES = 25f;
        private const float WORN_CLEAR = 0.15f;            // no debris where the floor is this worn: the paths
        private const float WATER_CLEAR = 1.2f;            // nor this near the water
        private const int MAX_ROCKS = 4000;

        private static readonly Vector3[] ICOSAHEDRON = BuildIcosahedron();
        private static readonly int[] ICOSAHEDRON_FACES =
        {
            0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
            3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1
        };
        private static readonly Vector3[] OCTAHEDRON =
        {
            new(1f, 0f, 0f), new(-1f, 0f, 0f), new(0f, 1f, 0f), new(0f, -1f, 0f), new(0f, 0f, 1f), new(0f, 0f, -1f)
        };
        private static readonly int[] OCTAHEDRON_FACES = { 2, 4, 0, 2, 0, 5, 2, 5, 1, 2, 1, 4, 3, 0, 4, 3, 5, 0, 3, 1, 5, 3, 4, 1 };

        /// <summary>
        /// The cover volume over the field: RGBA8, R dirt, G gravel, B mud, A wetness, CELL metres a texel, its first texel's
        /// middle at the field's origin. The shader lays the ground only on floors (faces turned up), so the walls take only
        /// the wetness.
        /// </summary>
        internal static Texture3D Volume(Cave cave, CaveField field, CaveFloor floor, CaveWater water, CavePaths paths, string name)
        {
            var size = Size(field);
            var cells = new Color[size.x * size.y * size.z];
            var walls = Mathf.Clamp01(cave.Wetness) * WET_WALLS;
            for (var i = 0; i < cells.Length; i++) cells[i] = new Color(0f, 0f, 0f, walls);
            foreach (var place in floor.Points)
            {
                var here = Ground(cave, place, water, paths);
                // Into the eight texels round the place, so the shader's filtering gives back about what was written there.
                var grid = (place - field.Origin) / CELL;
                int x0 = Mathf.FloorToInt(grid.x), y0 = Mathf.FloorToInt(grid.y), z0 = Mathf.FloorToInt(grid.z);
                for (var dz = 0; dz <= 1; dz++)
                    for (var dy = 0; dy <= 1; dy++)
                        for (var dx = 0; dx <= 1; dx++)
                        {
                            int x = x0 + dx, y = y0 + dy, z = z0 + dz;
                            if (x < 0 || y < 0 || z < 0 || x >= size.x || y >= size.y || z >= size.z) continue;
                            var at = (z * size.y + y) * size.x + x;
                            var old = cells[at];
                            cells[at] = new Color(Mathf.Max(old.r, here.r), Mathf.Max(old.g, here.g), Mathf.Max(old.b, here.b), Mathf.Max(old.a, here.a));
                        }
            }
            var volume = new Texture3D(size.x, size.y, size.z, TextureFormat.RGBA32, false)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            volume.SetPixels(cells);
            volume.Apply(false, true);
            return volume;
        }

        /// <summary>The cover volume's texel counts.</summary>
        internal static Vector3Int Size(CaveField field) => new(
            Mathf.CeilToInt((field.X - 1) * field.Cell / CELL) + 1,
            Mathf.CeilToInt((field.Y - 1) * field.Cell / CELL) + 1,
            Mathf.CeilToInt((field.Z - 1) * field.Cell / CELL) + 1);

        // The ground at a floor place: dirt, gravel, mud (together at most 1) and wetness.
        private static Color Ground(Cave cave, Vector3 place, CaveWater water, CavePaths paths)
        {
            var node = Nearest(cave, place);
            var choice = node?.Cover ?? CaveFloorCover.Auto;
            var toWater = water != null ? water.Distance(place) : float.MaxValue;
            var wetness = Mathf.Clamp01(cave.Wetness);
            var wet = Mathf.Max(wetness * WET_WALLS, 1f - Smooth(WET_EDGE, WET_REACH, toWater));
            float dirt = 0f, gravel = 0f, mud = 0f;
            switch (choice)
            {
                case CaveFloorCover.Rock:
                    break;
                case CaveFloorCover.Dirt:
                    dirt = CHOSEN;
                    break;
                case CaveFloorCover.Gravel:
                    gravel = CHOSEN;
                    break;
                case CaveFloorCover.Mud:
                    mud = CHOSEN;
                    break;
                default:
                    // Worn earth along the paths; patches of dirt on a smooth floor, none in the broken rock of a rough one.
                    dirt = paths != null ? paths.Worn(place, Vector3.up) : 0f;
                    if (Finish(cave, place) == CaveFloorFinish.Smooth)
                        dirt = Mathf.Max(dirt, PATCH_DIRT * Smooth(0.45f, 0.75f, Noise(place.x / PATCH_SIZE, place.z / PATCH_SIZE, 401u)));
                    // Gravel on the banks; in a wet cave mud beyond it, and over it where the cave is wettest.
                    gravel = 1f - Smooth(GRAVEL_FULL, GRAVEL_REACH, toWater);
                    var muddy = Smooth(MUD_FROM, MUD_FULL, wetness);
                    mud = muddy * (1f - Smooth(GRAVEL_FULL, Mathf.Lerp(GRAVEL_REACH, MUD_REACH, muddy), toWater)) * (0.6f + 0.4f * Noise(place.x / 5f, place.z / 5f, 409u));
                    gravel *= 1f - 0.7f * mud;
                    break;
            }
            var total = dirt + gravel + mud;
            if (total > 1f)
            {
                dirt /= total;
                gravel /= total;
                mud /= total;
            }
            return new Color(dirt, gravel, mud, Mathf.Max(wet, mud * 0.8f));
        }

        /// <summary>
        /// The loose rocks on the floors, as one mesh for the cliff shader: flat faces, and the shell's first texture coordinate
        /// from <paramref name="paint"/> so the shader draws them as cave rock, with the daylight the shell has there. Null when
        /// there are none.
        /// </summary>
        internal static Mesh Debris(Cave cave, CaveField field, CaveFloor floor, CaveWater water, CavePaths paths,
            Func<Vector3, Vector3, Vector2> paint, string name)
        {
            var amount = Mathf.Clamp01(cave.Debris);
            if (amount <= 0f) return null;
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var rocks = 0;
            var spread = field.Cell * 0.5f;
            for (var p = 0; p < floor.Points.Count && rocks < MAX_ROCKS; p++)
            {
                var point = floor.Points[p];
                if (paths != null && paths.Worn(point, Vector3.up) > WORN_CLEAR) continue;
                if (water != null && water.Distance(point) < WATER_CLEAR) continue;
                var wall = 1f - Smooth(WALL_NEAR, WALL_FAR, -field.Sample(point + Vector3.up * WALL_PROBE));
                var density = amount * (DEBRIS_BASE + DEBRIS_WALL * wall) * (Finish(cave, point) == CaveFloorFinish.Rough ? DEBRIS_ROUGH : 1f);
                for (var c = 0; c < CANDIDATES && rocks < MAX_ROCKS; c++)
                {
                    var seed = Hash((uint)p * 0x9E3779B1u ^ Hash((uint)c + 0x7F4A7C15u) ^ (uint)cave.Seed);
                    if (Random01(seed, 3) >= density) continue;
                    var place = point + new Vector3((Random01(seed, 1) - 0.5f) * 2f * spread, 0f, (Random01(seed, 2) - 0.5f) * 2f * spread);
                    if (!Settle(field, ref place, out var normal) || !field.Ours(place)) continue;   // not on the land outside

                    var size = Mathf.Lerp(SIZE_MIN, SIZE_MAX + SIZE_WALL * wall, Mathf.Pow(Random01(seed, 4), SIZE_BIAS));
                    var stretch = new Vector3(Mathf.Lerp(0.8f, 1.25f, Random01(seed, 5)), Mathf.Lerp(FLATTEN_MIN, FLATTEN_MAX, Random01(seed, 6)),
                        Mathf.Lerp(0.8f, 1.25f, Random01(seed, 7)));
                    var scale = 0.5f * size * stretch;
                    var centre = place + normal * (scale.y * (1f - 2f * BURIED_SHARE));
                    var rotation = Quaternion.FromToRotation(Vector3.up, normal)
                        * Quaternion.AngleAxis(Random01(seed, 10) * MAX_TILT_DEGREES, Quaternion.Euler(0f, Random01(seed, 9) * 360f, 0f) * Vector3.right)
                        * Quaternion.Euler(0f, Random01(seed, 8) * 360f, 0f);
                    var small = size < SMALL;
                    var shape = small ? OCTAHEDRON : ICOSAHEDRON;
                    var faces = small ? OCTAHEDRON_FACES : ICOSAHEDRON_FACES;
                    var corners = new Vector3[shape.Length];
                    for (var i = 0; i < corners.Length; i++)
                    {
                        var v = shape[i] * (1f + (Random01(seed, 20u + (uint)i) - 0.5f) * RADIUS_JITTER);
                        if (v.y < -0.3f) v.y = Mathf.Lerp(v.y, -0.3f, 0.8f);   // a flat underside, sitting on the floor
                        corners[i] = rotation * Vector3.Scale(v, scale) + centre;
                    }
                    var uv = paint(place, normal);
                    uv.y = 1f;   // a cave surface, not worn
                    for (var f = 0; f < faces.Length; f++)
                    {
                        vertices.Add(corners[faces[f]]);
                        uvs.Add(uv);
                    }
                    rocks++;
                }
            }
            if (rocks == 0) return null;
            var triangles = new int[vertices.Count];
            for (var i = 0; i < triangles.Length; i++) triangles[i] = i;
            var mesh = new Mesh { name = name, indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // Moves a place on the floor's level down or up onto the floor, within a cell, and gives the floor's normal there. False
        // where there is no floor (the place is over a drop or inside the rock).
        private static bool Settle(CaveField field, ref Vector3 place, out Vector3 normal)
        {
            normal = Vector3.up;
            var top = place + Vector3.up * field.Cell;
            var bottom = place - Vector3.up * field.Cell;
            float above = field.Sample(top), below = field.Sample(bottom);
            if (above >= 0f || below < 0f) return false;   // air over rock is what a floor is
            for (var i = 0; i < 8; i++)
            {
                var middle = (top + bottom) * 0.5f;
                if (field.Sample(middle) < 0f) top = middle;
                else bottom = middle;
            }
            place = (top + bottom) * 0.5f;
            const float h = 0.5f;
            var gradient = new Vector3(
                field.Sample(place + new Vector3(h, 0f, 0f)) - field.Sample(place - new Vector3(h, 0f, 0f)),
                field.Sample(place + new Vector3(0f, h, 0f)) - field.Sample(place - new Vector3(0f, h, 0f)),
                field.Sample(place + new Vector3(0f, 0f, h)) - field.Sample(place - new Vector3(0f, 0f, h)));
            // Rock is above 0, so the field rises into the floor: its outward normal is the way it falls.
            normal = gradient.sqrMagnitude > 1e-8f ? (-gradient).normalized : Vector3.up;
            return normal.y > 0.6f;
        }

        // The node nearest a place, within NODE_REACH; chambers count from their wall, not their middle.
        private static CaveNode Nearest(Cave cave, Vector3 place)
        {
            CaveNode best = null;
            var bestDistance = NODE_REACH;
            foreach (var node in cave.Nodes)
            {
                var distance = (node.Floor - place).magnitude;
                if (node.Chamber) distance = Mathf.Max(0f, distance - 0.5f * Mathf.Min(node.Size.x, node.Size.z));
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = node;
            }
            return best;
        }

        // The finish of the chamber a place lies in, or Smooth outside every chamber.
        private static CaveFloorFinish Finish(Cave cave, Vector3 place)
        {
            foreach (var chamber in cave.Chambers)
            {
                var local = Quaternion.Inverse(chamber.Turn) * (place - chamber.Floor);
                if (Mathf.Abs(local.x) <= chamber.Size.x * 0.5f && Mathf.Abs(local.z) <= chamber.Size.z * 0.5f
                    && local.y > -2f && local.y < chamber.Size.y) return chamber.Finish;
            }
            return CaveFloorFinish.Smooth;
        }

        private static float Smooth(float from, float to, float value)
        {
            var t = Mathf.Clamp01((value - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        // Smooth value noise, 0..1.
        private static float Noise(float x, float z, uint salt)
        {
            int ix = Mathf.FloorToInt(x), iz = Mathf.FloorToInt(z);
            float fx = x - ix, fz = z - iz;
            fx = fx * fx * (3f - 2f * fx);
            fz = fz * fz * (3f - 2f * fz);
            float Corner(int cx, int cz) => Random01(Hash((uint)cx * 0x8DA6B343u ^ (uint)cz * 0xD8163841u), salt);
            return Mathf.Lerp(Mathf.Lerp(Corner(ix, iz), Corner(ix + 1, iz), fx), Mathf.Lerp(Corner(ix, iz + 1), Corner(ix + 1, iz + 1), fx), fz);
        }

        private static Vector3[] BuildIcosahedron()
        {
            var g = (1f + Mathf.Sqrt(5f)) * 0.5f;
            var corners = new[]
            {
                new Vector3(-1, g, 0), new Vector3(1, g, 0), new Vector3(-1, -g, 0), new Vector3(1, -g, 0),
                new Vector3(0, -1, g), new Vector3(0, 1, g), new Vector3(0, -1, -g), new Vector3(0, 1, -g),
                new Vector3(g, 0, -1), new Vector3(g, 0, 1), new Vector3(-g, 0, -1), new Vector3(-g, 0, 1)
            };
            for (var i = 0; i < corners.Length; i++) corners[i] = corners[i].normalized;
            return corners;
        }

        private static uint Hash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return x;
        }

        private static float Random01(uint seed, uint salt) => (Hash(seed + salt * 0x9E3779B9u) >> 8) * (1f / 16777216f);
    }
}
