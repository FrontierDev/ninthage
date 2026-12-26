using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The rock beside a road where it was cut into a hillside. Beside a paved road it was hewn: one face that follows the road, as
    /// high as the hillside was cut, with a narrow bench across it where it is very high. It was split off piece by piece, so it is a
    /// little uneven. Where the cut grows shallow the face sinks back into the hillside, so it has no open ends.
    /// An old road's faces are rougher: edges have broken off and pieces have fallen out. RoadGrade keeps the ground behind them
    /// (<see cref="RoadGrade.HEWN_SLOPE"/>), and where a cut is too shallow the ground covers them. Beside other roads nobody
    /// dressed the rock: where RoadGrade has it stand out of the bank (<see cref="RoadGrade.Rock"/>), broken ends of its tilted beds
    /// stick out of the ground. The pieces are drawn like the road's stones (Ninth Age/Road Stone), in the local rock. The same roads
    /// and ground always give the same pieces.
    /// </summary>
    internal static class RoadCutting
    {
        internal const int SECTIONS = 4;                // draw sections along a tile's side
        internal const float CULL_METRES = 500f;        // beyond this the ground behind the faces is all there is

        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const float TIER = 4.4f;                // metres of height from one bench to the next
        private const int MAX_TIERS = 5;
        private const float BENCH_WANDER = 2.6f;        // metres by which the height of a bench changes along the road, following the beds of the rock
        private const float BENCH = 0.55f;              // its width at most; in places there is none
        private const float MIN_COLUMN = 1.6f, MAX_COLUMN = 5f;           // metres along the road that were split off at a time
        private const float MIN_PIECE = 1.1f;           // metres of height of the lowest piece of a column
        private const float MIN_HEIGHT = 0.5f;          // no face where the cut is shallower than this
        private const float LEAN = 0.35f;               // metres along the road that a joint leans for each metre up, at most
        private const float SLANT = 0.22f;              // the same for the split across a column
        private const float PROUD = 0.16f;              // metres by which one piece stands out from another, on a road in good repair
        private const float BATTER = 0.17f;             // metres a face leans back for each metre up
        private const float RECEDE = 0.7f, RECEDE_HEIGHT = 2.5f;          // metres a face sinks into the hillside where the cut ends, and height of the cut from which it no longer does
        private const float UNEVEN = 0.7f;              // metres by which the face as a whole stands out in some places and lies back in others
        private const float FACET = 0.24f;              // metres the middle of a piece stands out or lies back, so that it is not one flat plane
        private const float CREST_RISE = 0.8f;          // metres at most by which the top of a face rises towards the ground behind it
        private const float RIM = 0.03f;                // width and depth of a piece's broken edge
        private const float HEWN = 2f;                  // added to a stone's own number to tell the shader that masons dressed it (NA_STONE_HEWN)
        private const float BURIED = 0.6f;              // metres the lowest pieces reach below the ground
        private const float DEEPEST = 3.6f;             // metres a piece reaches back at most, to end inside the ground
        private const float MIN_CRAG = 0.6f, MAX_CRAG = 2.6f;             // metres along the road of a piece of undressed rock,
        private const float LOW_CRAG = 0.45f, HIGH_CRAG = 1.7f;           // and of its height
        private const float CRAG_SHARE = 0.62f;         // more of the rock stands out of the ground the higher this is (0..1)
        private const float CRAG_PROUD = 0.65f;         // metres it stands out of the ground at most
        private const float DIP = 0.28f;                // slope of the rock's beds along the road, at most
        private const float MASS = 9f;                  // metres of rock along the road that are one piece of the material

        /// <summary>
        /// The faces of tile (<paramref name="chunkX"/>, <paramref name="chunkZ"/>), SECTIONS x SECTIONS parts (null where there is
        /// nothing), or null when it has none. <paramref name="originY"/> is the Terrain object's world Y; <paramref name="ground"/>
        /// gives the world Y of the graded ground at a world X, Z. None are built where <paramref name="bridges"/> (may be null) carry a road.
        /// </summary>
        internal static RoadStones.Part[] Build(IReadOnlyList<Road> roads, int chunkX, int chunkZ, float originY, Func<float, float, float> ground, IReadOnlyList<RoadBridge> bridges = null)
        {
            var min = new Vector2((chunkX - 0.5f) * CHUNK, (chunkZ - 0.5f) * CHUNK);
            RoadStones.Part[] parts = null;
            foreach (var road in roads)
            {
                if (road.Course == null || road.Course.Count < 2) continue;
                var reach = RoadGrade.Reach(road);
                var box = road.Bounds();
                if (box.xMax + reach < min.x || box.xMin - reach > min.x + CHUNK || box.yMax + reach < min.y || box.yMin - reach > min.y + CHUNK) continue;
                var section = new TerrainTileRoadMesh.Section(road);
                var hewn = RoadPaint.IsPaved(road);
                foreach (var side in new[] { -1, 1 })
                {
                    var face = hewn ? new Face(road, section, side, ground, bridges) : null;
                    // Every tier has joints of its own.
                    for (var tier = 0; tier < (hewn ? MAX_TIERS : 1); tier++)
                    {
                        var s = 0f;
                        for (var k = tier; s < section.Length; k += MAX_TIERS)
                        {
                            var length = Mathf.Lerp(hewn ? MIN_COLUMN : MIN_CRAG, hewn ? MAX_COLUMN : MAX_CRAG, Hash(k, side, (uint)road.Seed + 299u));
                            float s0 = s, s1 = Mathf.Min(s + length, section.Length), mid = 0.5f * (s0 + s1);
                            s += length;
                            if (s1 - s0 < 0.4f || RoadCrossings.On(bridges, road.ID, mid)) continue;
                            // Each column belongs to the tile its middle is in.
                            var middle = section.Place(mid, side * Line(road, section, mid));
                            if (middle.x < min.x || middle.x >= min.x + CHUNK || middle.y < min.y || middle.y >= min.y + CHUNK) continue;
                            var at = Mathf.Min(SECTIONS - 1, (int)((middle.y - min.y) * SECTIONS / CHUNK)) * SECTIONS + Mathf.Min(SECTIONS - 1, (int)((middle.x - min.x) * SECTIONS / CHUNK));
                            var part = parts?[at] ?? new RoadStones.Part();
                            if (!(hewn ? Column(part, face, tier, s0, s1, k, min, originY) : Crags(part, road, section, side, s0, s1, k, min, originY, ground))) continue;
                            parts ??= new RoadStones.Part[SECTIONS * SECTIONS];
                            parts[at] = part;
                        }
                    }
                }
            }
            return parts;
        }

        /// <summary>
        /// Where the hewn slopes of paved roads are on a square field of finished ground (world metres, 1 m apart, row = Z, its first
        /// sample at world <paramref name="originX"/>, <paramref name="originZ"/>), or null when there are none. Cliff meshes are to be
        /// left out there: the hewn faces stand in their place.
        /// </summary>
        internal static bool[] Hewn(IReadOnlyList<Road> roads, float[] field, int side, int originX, int originZ)
        {
            const float STEEP = 1.2f;    // rise in a metre away from the road
            const int GROW = 2;          // metres round the slope that are left clear as well
            bool[] hewn = null;
            foreach (var road in roads)
            {
                var course = road.Course;
                if (course == null || course.Count < 2 || !RoadPaint.IsPaved(road)) continue;
                var reach = RoadGrade.Reach(road);
                for (var i = 0; i < course.Count; i++)
                {
                    var p = course[i].Position;
                    if (p.x + reach < originX || p.x - reach > originX + side - 1 || p.y + reach < originZ || p.y - reach > originZ + side - 1) continue;
                    var run = course[Mathf.Min(i + 1, course.Count - 1)].Position - course[Mathf.Max(i - 1, 0)].Position;
                    var left = new Vector2(-run.y, run.x).normalized;
                    foreach (var way in new[] { left, -left })
                    {
                        var climbing = false;
                        var from = course[i].HalfWidth + RoadGrade.Shoulder(road) + RoadGrade.DITCH_WIDTH;
                        for (var d = from; d < reach; d += 0.5f)
                        {
                            var at = p + way * d;
                            int x = Mathf.RoundToInt(at.x - originX), z = Mathf.RoundToInt(at.y - originZ);
                            if (x < 1 || z < 1 || x > side - 2 || z > side - 2) continue;
                            var s = z * side + x;
                            var rise = 0.5f * ((field[s + 1] - field[s - 1]) * way.x + (field[s + side] - field[s - side]) * way.y);
                            if (rise < STEEP)
                            {
                                if (climbing || d > from + 4f) break;
                                continue;
                            }
                            climbing = true;
                            hewn ??= new bool[side * side];
                            for (var b = Mathf.Max(0, z - GROW); b <= Mathf.Min(side - 1, z + GROW); b++)
                                for (var a = Mathf.Max(0, x - GROW); a <= Mathf.Min(side - 1, x + GROW); a++) hewn[b * side + a] = true;
                        }
                    }
                }
            }
            return hewn;
        }

        // Metres from the centre line to the foot of the faces: beyond the verge and the ditch, which a path does not have.
        private static float Line(Road road, TerrainTileRoadMesh.Section section, float s)
            => section.Half(s) + RoadGrade.Shoulder(road) + (road.Kind == RoadKind.DirtPath ? 0f : RoadGrade.DITCH_WIDTH);

        // The hewn face along one side of a road: how high it goes and how far back it lies at any place along the road.
        private sealed class Face
        {
            private const float SPACING = 0.5f;     // metres along the road between the places where the cut is measured
            private const int NARROW = 3, EVEN = 5; // places to either side over which its height is held down to the lowest, and then evened out

            internal readonly Road Road;
            internal readonly TerrainTileRoadMesh.Section Section;
            internal readonly int Side;
            private readonly Func<float, float, float> _ground;
            private readonly IReadOnlyList<RoadBridge> _bridges;
            private readonly uint _seed;
            private readonly Dictionary<int, float> _measured = new(), _heights = new();

            internal Face(Road road, TerrainTileRoadMesh.Section section, int side, Func<float, float, float> ground, IReadOnlyList<RoadBridge> bridges)
            {
                (Road, Section, Side, _ground, _bridges) = (road, section, side, ground, bridges);
                _seed = (uint)road.Seed + 340u + (side > 0 ? 100u : 0u);
            }

            /// <summary>The world Y of the ground, w metres behind the foot of the face.</summary>
            internal float Ground(float s, float w)
            {
                var p = Section.Place(s, Side * (Line(Road, Section, s) + w));
                return _ground(p.x, p.y);
            }

            /// <summary>The world Y of the verge, from which all heights of the face are counted.</summary>
            internal float Base(float s) => Ground(s, -RoadGrade.DITCH_WIDTH - 0.5f * RoadGrade.Shoulder(Road));

            /// <summary>How high the hillside was cut here, in metres. It changes gradually along the road, and is 0 where there is no face.</summary>
            internal float Height(float s)
            {
                var at = s / SPACING;
                var i = Mathf.FloorToInt(at);
                return Mathf.Lerp(Even(i), Even(i + 1), at - i);
            }

            private float Even(int i)
            {
                if (_heights.TryGetValue(i, out var height)) return height;
                for (var a = -EVEN; a <= EVEN; a++)
                {
                    var lowest = float.MaxValue;
                    for (var b = -NARROW; b <= NARROW; b++) lowest = Mathf.Min(lowest, Measured(i + a + b));
                    height += lowest / (2 * EVEN + 1);
                }
                return _heights[i] = height;
            }

            // As far up as the ground is still the slope that RoadGrade left behind the face.
            private float Measured(int i)
            {
                if (_measured.TryGetValue(i, out var height)) return height;
                return _measured[i] = Measure(i * SPACING);
            }

            private float Measure(float s)
            {
                if (s < 0f || s > Section.Length || RoadCrossings.On(_bridges, Road.ID, s)) return 0f;
                // On the inside of a bend tighter than its distance from the road the line folds back: no face there.
                float s0 = Mathf.Max(0f, s - 0.5f), s1 = Mathf.Min(Section.Length, s + 0.5f);
                Vector2 run = Section.Place(s1, 0f) - Section.Place(s0, 0f);
                Vector2 beside = Section.Place(s1, Side * (Line(Road, Section, s1) + 2f)) - Section.Place(s0, Side * (Line(Road, Section, s0) + 2f));
                if (Vector2.Dot(beside, run) < 0.35f * run.sqrMagnitude) return 0f;
                var level = Base(s);
                // Nor where the ground in front stands above the road: another leg of a hairpin.
                if (Ground(s, -0.6f) > level + 0.5f) return 0f;
                var height = 0f;
                for (var w = RoadGrade.HEWN_BACK + 0.25f; w < RoadGrade.MAX_RUN; w += 0.25f)
                {
                    var cut = RoadGrade.HEWN_SLOPE * (w - RoadGrade.HEWN_BACK);
                    var rise = Ground(s, w) - level;
                    if (rise < cut - 0.6f) break;
                    height = Mathf.Min(cut, rise);
                }
                return height;
            }

            /// <summary>Where a bench runs, in metres above the road; the lowest is the road's own level.</summary>
            internal float Bench(int number, float s) => number == 0 ? 0f : TIER * number + BENCH_WANDER * (TerrainTileDetail.Noise(s / 11f, 3.7f * number, _seed) - 0.5f);

            /// <summary>Metres behind its foot that the face lies at a height, between two benches.</summary>
            internal float Front(float s, float up, int tier)
            {
                var back = BATTER * Mathf.Max(0f, up) + RECEDE * (1f - Smooth(Height(s) / RECEDE_HEIGHT));
                for (var i = 1; i <= tier; i++) back += BENCH * Smooth(1.8f * TerrainTileDetail.Noise(s / 7f, 5.3f * i, _seed + 1u) - 0.4f);
                return back + UNEVEN * (TerrainTileDetail.Noise(s / 5f, up / 4f, _seed + 2u) - 0.5f);
            }
        }

        private static float Smooth(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        // Adds the pieces of one tier between two places along the road. False when nothing was hewn so high up here.
        private static bool Column(RoadStones.Part part, Face face, int tier, float s0, float s1, int k, Vector2 min, float originY)
        {
            var seed = (uint)face.Road.Seed + 300u;
            var worn = face.Road.Disrepair;
            float height0 = face.Height(s0), height1 = face.Height(s1);
            float foot0 = face.Bench(tier, s0), foot1 = face.Bench(tier, s1);
            float bench0 = face.Bench(tier + 1, s0), bench1 = face.Bench(tier + 1, s1);
            // The top is the next bench, or the edge of the cut, which slopes with the hillside.
            float head0 = Mathf.Max(0f, Mathf.Min(bench0, height0) - foot0), head1 = Mathf.Max(0f, Mathf.Min(bench1, height1) - foot1);
            var tall = 0.5f * (head0 + head1);
            if (tall < 0.3f || Mathf.Max(height0, height1) < MIN_HEIGHT) return false;

            // Split across at one or two places, or not at all.
            // The joints on either side lean, each its own way, and so do the splits across. Neighbours share them.
            var side = face.Side > 0 ? 1 : 0;
            float lean0 = LEAN * (2f * Hash(k, 50 + side, seed) - 1f), lean1 = LEAN * (2f * Hash(k + MAX_TIERS, 50 + side, seed) - 1f);
            float from = 0f, from0 = 0f, from1 = 0f;
            for (var piece = 0; from < 0.999f; piece++)
            {
                var key = k * 8 + piece * 2 + side;
                var to = piece >= 2 ? 1f : from + (MIN_PIECE + 3f * Hash(key, 1, seed)) / tall;
                if ((1f - to) * tall < MIN_PIECE) to = 1f;
                var last = to >= 1f;
                var slant = last ? 0f : SLANT * (2f * Hash(key, 4, seed) - 1f) * 0.5f * Mathf.Min(s1 - s0, 3f) / tall;
                float to0 = to - slant, to1 = to + slant;
                var proud = -PROUD * (1f + worn) * Hash(key, 3, seed);
                // From an old face pieces have split off, mostly at the top.
                if (Hash(key, 2, seed) < 0.3f * worn * (last ? 1f : 0.4f)) proud += 0.3f;
                var rough = 0.02f + 0.05f * worn;
                var under = piece > 0 ? 0.03f : tier > 0 ? 0.5f : BURIED;
                // Bottom left, bottom right, top right, top left, seen from the road.
                var ends = new[] { s0 + lean0 * (from0 - 0.5f) * head0, s1 + lean1 * (from1 - 0.5f) * head1, s1 + lean1 * (to1 - 0.5f) * head1, s0 + lean0 * (to0 - 0.5f) * head0 };
                var up = new[] { foot0 + from0 * head0 - under, foot1 + from1 * head1 - under, foot1 + to1 * head1, foot0 + to0 * head0 };
                var back = new float[4];
                for (var i = 0; i < 4; i++)
                {
                    if (last && i >= 2) up[i] -= 0.35f * worn * Hash(key, 6 + i, seed) * Hash(key, 10 + i, seed);
                    back[i] = Mathf.Max(-0.2f, face.Front(ends[i], up[i], tier) + proud + rough * (2f * Hash(key, 14 + i, seed) - 1f));
                }
                Piece(part, face.Road, face.Section, face.Side, ends, up, back, face.Base(s0), face.Base(s1), key, tier, min, originY, null, face.Ground, true, last && up[2] >= Mathf.Min(height0, height1) - 1f);
                (from, from0, from1) = (to, to0, to1);
            }
            return true;
        }

        // Adds the pieces of undressed rock that stand out of a bank between two places along the road. False when there are none.
        private static bool Crags(RoadStones.Part part, Road road, TerrainTileRoadMesh.Section section, int side, float s0, float s1, int k, Vector2 min, float originY, Func<float, float, float> ground)
        {
            var mid = 0.5f * (s0 + s1);
            Vector2 run = section.Place(s1, 0f) - section.Place(s0, 0f), beside = section.Place(s1, side * (Line(road, section, s1) + 3f)) - section.Place(s0, side * (Line(road, section, s0) + 3f));
            if (Vector2.Dot(beside, run) < 0.35f * run.sqrMagnitude) return false;
            Vector2 At(float w) => section.Place(mid, side * (Line(road, section, mid) + w));
            float Ground(float w)
            {
                var p = At(w);
                return ground(p.x, p.y);
            }
            var level = ground(section.Place(mid, side * section.Half(mid)).x, section.Place(mid, side * section.Half(mid)).y);
            var seed = (uint)road.Seed + 300u;
            var any = false;
            var w = 0.4f;
            var bottom = Ground(w);
            for (var piece = 0; piece < 24; piece++)
            {
                var key = k * 64 + piece * 2 + (side > 0 ? 1 : 0);
                var top = bottom + Mathf.Lerp(LOW_CRAG, HIGH_CRAG, Hash(key, 1, seed + 5u));
                // Up the bank to where the ground reaches the middle of the piece, as long as it is the steep bank of the cut.
                var middle = 0.5f * (bottom + top);
                var start = w;
                while (w < RoadGrade.MAX_RUN && Ground(w) < middle) w += 0.2f;
                if (w >= RoadGrade.MAX_RUN || w > start + 5f) break;
                var place = At(w);
                var steep = Ground(w + 0.7f) - Ground(w - 0.7f);
                var rock = RoadGrade.Rock(road, place.x, place.y);
                // More of them, and larger ones, in the middle of the rock than at its edges.
                var shown = rock * Mathf.Clamp01((steep - 0.9f) / 0.8f) * Mathf.Clamp01((middle - level) / 0.6f);
                var chance = 0.65f * TerrainTileDetail.Noise(place.x / 3.1f, place.y / 3.1f, seed + 44u) + 0.35f * Hash(key, 2, seed + 5u);
                if (chance < CRAG_SHARE * shown)
                {
                    Crag(part, road, section, side, s0 - 0.25f, s1 + 0.25f, bottom - level - 0.25f, top - level, w - 0.35f - CRAG_PROUD * shown * Hash(key, 3, seed + 5u), level, key, min, originY, ground);
                    any = true;
                }
                bottom = top - 0.1f;
            }
            return any;
        }

        // Adds one piece of undressed rock.
        private static void Crag(RoadStones.Part part, Road road, TerrainTileRoadMesh.Section section, int side, float s0, float s1, float bottom, float top, float front,
            float level, int key, Vector2 min, float originY, Func<float, float, float> ground)
        {
            var seed = (uint)road.Seed + 300u;
            var mid = 0.5f * (s0 + s1);
            float Ground(float s, float w)
            {
                var p = section.Place(s, side * (Line(road, section, s) + w));
                return ground(p.x, p.y);
            }
            // Only where the ground behind closes it off.
            foreach (var s in new[] { s0, mid, s1 })
                if (Ground(s, front + DEEPEST) < level + top) return;

            // The corners, seen from the road: bottom left, bottom right, top right, top left. None is in the plane of the others.
            var turn = 0.4f * (2f * Hash(key, 5, seed) - 1f);
            var dip = DIP * (2f * TerrainTileDetail.Noise(mid / 40f, 0.5f, seed + 45u) - 1f) * 0.5f * (s1 - s0);
            var ends = new[] { s0, s1, s1, s0 };
            var up = new float[4];
            var back = new float[4];
            for (var i = 0; i < 4; i++)
            {
                var high = i >= 2;
                ends[i] = Mathf.Lerp(ends[i], mid, (high ? 0.75f : 0.35f) * Hash(key, 32 + i, seed));   // no two of its ends slope alike
                up[i] = high ? top - 0.55f * Hash(key, 10 + i, seed) + (i == 2 ? dip : -dip) : bottom;
                back[i] = front + (i == 1 || i == 2 ? turn : -turn) + (high ? 0.22f * (top - bottom) : 0f) + 0.22f * (2f * Hash(key, 14 + i, seed) - 1f);
            }
            Piece(part, road, section, side, ends, up, back, level, level, key, key % 8 / 4, min, originY, ground, Ground, false, false);
        }

        // Adds one piece from its four corners, given as metres along the road, above its verge (which is at base0 and base1 at the
        // piece's two ends) and behind the foot of the faces: its face with a broken edge, its top and underside as far back as the
        // ground, and its two ends.
        private static void Piece(RoadStones.Part part, Road road, TerrainTileRoadMesh.Section section, int side, float[] ends, float[] up, float[] back,
            float base0, float base1, int key, int tier, Vector2 min, float originY, Func<float, float, float> ground, Func<float, float, float> behind, bool hewn, bool crest)
        {
            var seed = (uint)road.Seed + 300u;
            float s0 = ends[0], s1 = ends[1], mid = 0.5f * (s0 + s1);
            Vector2 run = section.Place(s1, 0f) - section.Place(s0, 0f);
            Vector2 At(float s, float w) => section.Place(s, side * (Line(road, section, s) + w));
            var mass = Mathf.FloorToInt(mid / MASS + 0.37f * tier);
            var centre = section.Place(Mathf.Clamp((mass + 0.5f) * MASS, 0f, section.Length), side * Line(road, section, mid)) - min;
            var own = 0.44f + 0.07f * Hash(mass, tier, seed + 1u) + (hewn ? HEWN : 0.05f * Hash(key, 30, seed));
            float Level(float along) => Mathf.Lerp(base0, base1, Mathf.InverseLerp(s0, s1, along));
            Vector3 Corner(float along, float w, float y)
            {
                var p = At(along, w);
                return new Vector3(p.x - min.x, Level(along) + y - originY, p.y - min.y);
            }
            var start = At(s0, 0f);
            int Vertex(Vector3 p, Vector3 normal)
            {
                part.Vertices.Add(p);
                part.Normals.Add(normal.normalized);
                part.Centres.Add(centre);
                // Height over the road beside hewn rock, so that its texture runs on from piece to piece, and over the ground beside other rock.
                var share = Vector2.Dot(new Vector2(p.x, p.z) + min - start, run) / Mathf.Max(1e-4f, run.sqrMagnitude);
                part.States.Add(new Vector2(p.y + originY - (hewn ? Mathf.LerpUnclamped(base0, base1, share) : ground(p.x + min.x, p.z + min.y)), own));
                return part.Vertices.Count - 1;
            }
            void Quad(int a, int b, int c, int d)
            {
                RoadStones.Triangle(part, a, b, c);
                RoadStones.Triangle(part, a, c, d);
            }

            var towards = section.Place(mid, 0f) - At(mid, 0f);
            var outward = new Vector3(towards.x, 0f, towards.y).normalized;
            var alongRoad = new Vector3(run.x, 0f, run.y).normalized;

            // The face, and round it the edge that broke when the piece was split off.
            var rim = hewn ? RIM * (0.7f + 1.2f * road.Disrepair) : 0.09f;
            var inner = new Vector3[4];
            for (var i = 0; i < 4; i++)
            {
                var inset = rim * (0.6f + 0.8f * Hash(key, 20 + i, seed));
                inner[i] = Corner(ends[i] + (i == 1 || i == 2 ? -inset : inset), back[i], up[i] + (i >= 2 ? -inset : inset));
            }
            var face = Vector3.Cross(inner[1] - inner[0], inner[3] - inner[0]).normalized;
            if (Vector3.Dot(face, outward) < 0f) face = -face;
            // It broke in four facets that meet near its middle.
            var hub = Vector3.Lerp(Vector3.Lerp(inner[0], inner[1], 0.25f + 0.5f * Hash(key, 40, seed)), Vector3.Lerp(inner[3], inner[2], 0.25f + 0.5f * Hash(key, 41, seed)), 0.25f + 0.5f * Hash(key, 42, seed))
                + face * (hewn ? FACET * (2f * Hash(key, 43, seed) - 0.7f) : 0f);
            for (var i = 0; i < 4; i++)
            {
                Vector3 a = inner[i], b = inner[(i + 1) % 4];
                var facet = Vector3.Cross(b - a, hub - a).normalized;
                if (facet.sqrMagnitude < 0.5f) continue;
                if (Vector3.Dot(facet, face) < 0f) facet = -facet;
                RoadStones.Triangle(part, Vertex(a, facet), Vertex(b, facet), Vertex(hub, facet));
            }
            var edge = new Vector3[4];
            for (var i = 0; i < 4; i++) edge[i] = Corner(ends[i], back[i] + rim * (0.7f + 0.6f * Hash(key, 24 + i, seed)), up[i]);
            for (var i = 0; i < 4; i++)
            {
                var j = (i + 1) % 4;
                var way = i == 0 ? Vector3.down : i == 1 ? alongRoad : i == 2 ? Vector3.up : -alongRoad;
                int a = Vertex(inner[i], face + 0.5f * way), b = Vertex(inner[j], face + 0.5f * way), c = Vertex(edge[j], face + way), d = Vertex(edge[i], face + way);
                Quad(a, b, c, d);
            }

            // Back to where the ground is higher than the piece's top, and a little way into it.
            float Depth(float along, float from, float y)
            {
                var w = from + 0.4f;
                var level = Level(along) + y;
                while (w < from + DEEPEST && behind(along, w) < level + 0.05f) w += 0.2f;
                return w + 0.2f;
            }
            float deep0 = Depth(ends[3], back[3], up[3]), deep1 = Depth(ends[2], back[2], up[2]);
            // The top of a hewn face rises to the ground behind it, so that there is no level shelf.
            float rise0 = 0f, rise1 = 0f;
            if (crest)
            {
                rise0 = Mathf.Clamp(behind(ends[3], deep0) - Level(ends[3]) - up[3] - 0.1f, 0f, CREST_RISE);
                rise1 = Mathf.Clamp(behind(ends[2], deep1) - Level(ends[2]) - up[2] - 0.1f, 0f, CREST_RISE);
            }
            Vector3 rear0 = Corner(ends[3], deep0, up[3] + rise0), rear1 = Corner(ends[2], deep1, up[2] + rise1);
            Quad(Vertex(edge[3], Vector3.up + 0.3f * outward), Vertex(edge[2], Vector3.up + 0.3f * outward), Vertex(rear1, Vector3.up), Vertex(rear0, Vector3.up));
            Vector3 under0 = Corner(ends[0], deep0, up[0]), under1 = Corner(ends[1], deep1, up[1]);
            Quad(Vertex(edge[0], -alongRoad), Vertex(edge[3], -alongRoad), Vertex(rear0, -alongRoad), Vertex(under0, -alongRoad));
            Quad(Vertex(edge[1], alongRoad), Vertex(edge[2], alongRoad), Vertex(rear1, alongRoad), Vertex(under1, alongRoad));
            Quad(Vertex(edge[0], Vector3.down), Vertex(edge[1], Vector3.down), Vertex(under1, Vector3.down), Vertex(under0, Vector3.down));   // what stands out over the piece below
        }

        // A number 0..1 that is always the same for the same piece, use and seed.
        private static float Hash(int a, int b, uint seed)
        {
            unchecked
            {
                var h = seed * 2654435761u ^ (uint)a * 374761393u ^ (uint)b * 668265263u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / (float)0x1000000;
            }
        }
    }
}
