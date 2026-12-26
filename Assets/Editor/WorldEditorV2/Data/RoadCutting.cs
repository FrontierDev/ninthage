using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The rock beside a road where it was cut into a hillside. Beside a paved road it was hewn: one face that follows the road, as
    /// high as the hillside was cut, with a narrow bench across it where it is very high. It was split off piece by piece, and every
    /// piece broke along the beds and cracks of the rock, so its face is a patchwork of rough plates. Its crest has weathered: it is
    /// broken down unevenly and slopes back to the hillside under a cover of soil. Where the cut grows shallow the face sinks back
    /// into the hillside, so it has no open ends.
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
        private const float MIN_COLUMN = 1.2f, MAX_COLUMN = 4f;           // metres along the road that were split off at a time
        private const float MIN_PIECE = 1.1f;           // metres of height of the lowest piece of a column
        private const float MIN_HEIGHT = 0.5f;          // no face where the cut is shallower than this
        private const float LEAN = 0.35f;               // metres along the road that a joint leans for each metre up, at most
        private const float SLANT = 0.22f;              // the same for the split across a column
        private const float PROUD = 0.07f;              // metres by which one piece stands out from another, on a road in good repair
        private const float BATTER = 0.17f;             // metres a face leans back for each metre up
        private const float RECEDE = 0.7f, RECEDE_HEIGHT = 2.5f;          // metres a face sinks into the hillside where the cut ends, and height of the cut from which it no longer does
        private const float UNEVEN = 0.7f;              // metres by which the face as a whole stands out in some places and lies back in others
        private const float CELL = 0.45f;               // size of the facets a face is made of, in metres
        private const float PLATE_LONG = 2.1f, PLATE_HIGH = 1.15f;        // size of the plates the rock broke into, along the road and up,
        private const float PLATE_PROUD = 0.3f;         // metres by which one stands out from another at most,
        private const float PLATE_TURN = 0.3f;          // and how far each is turned out of the plane of the face, as a slope
        private const float ROUGH = 0.07f;              // metres of finer unevenness
        private const float CREST_DROP = 1.4f, CREST_SHARE = 0.42f;       // metres the crest has broken down at most, and as a share of the height of the cut
        private const int CREST_STEPS = 3;              // facets from there up to the hillside
        private const float SOFT = 0.45f;               // how much a facet's edges are rounded by the light, 0 = not at all
        private const float RIM = 0.04f;                // metres a piece's broken edges lie back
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
            private const float LIP_SLOPE = 1.1f;   // ground steeper than this above the face is still the slope that was cut
            private const int NARROW = 3, EVEN = 5; // places to either side over which its height is held down to the lowest, and then evened out

            internal readonly Road Road;
            internal readonly TerrainTileRoadMesh.Section Section;
            internal readonly int Side;
            private readonly Func<float, float, float> _ground;
            private readonly IReadOnlyList<RoadBridge> _bridges;
            private readonly uint _seed;
            private readonly Dictionary<int, float> _measured = new(), _heights = new(), _lips = new();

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

            /// <summary>The height of the face itself. From there its broken crest slopes back up to where the hillside was cut (<see cref="Height"/>).</summary>
            internal float Crest(float s)
            {
                var height = Height(s);
                var broken = 0.6f * TerrainTileDetail.Noise(s / 3.1f, 0.5f, _seed + 3u) + 0.4f * TerrainTileDetail.Noise(s / 1.1f, 0.5f, _seed + 4u);
                return height - Mathf.Min(CREST_DROP, CREST_SHARE * height) * Mathf.Lerp(0.3f, 1f, broken);
            }

            /// <summary>Metres behind the foot of the face at which the hillside begins that was not cut: where the steep ground ends.</summary>
            internal float Rear(float s)
            {
                var at = s / SPACING;
                var i = Mathf.FloorToInt(at);
                return Mathf.Lerp(Lip(i), Lip(i + 1), at - i);
            }

            private float Lip(int i)
            {
                if (_lips.TryGetValue(i, out var lip)) return lip;
                var s = Mathf.Clamp(i * SPACING, 0f, Section.Length);
                lip = Inside(Height(s)) - 0.4f;
                var end = lip + 3f;
                while (lip < end && Ground(s, lip + 0.5f) - Ground(s, lip) > 0.5f * LIP_SLOPE) lip += 0.25f;
                return _lips[i] = lip + 0.2f;
            }

            /// <summary>Metres behind the foot of the face that are inside the ground behind it, at a height.</summary>
            internal static float Inside(float up) => RoadGrade.HEWN_BACK + Mathf.Max(0f, up) / RoadGrade.HEWN_SLOPE + 0.4f;

            /// <summary>Metres the rock lies back behind the plane of the face: its plates, and finer unevenness.</summary>
            internal float Relief(float s, float up)
            {
                float x = s / PLATE_LONG, y = up / PLATE_HIGH + 1.5f * TerrainTileDetail.Noise(s / 8f, 0.5f, _seed + 5u);
                var row = Mathf.FloorToInt(y);
                float back = 0f, sum = 0f;
                for (var j = row - 1; j <= row + 1; j++)
                {
                    var shift = Hash(j, 60, _seed);
                    var column = Mathf.FloorToInt(x + shift);
                    for (var i = column - 1; i <= column + 1; i++)
                    {
                        var key = i * 131 + j;
                        float dx = x + shift - i - 0.15f - 0.7f * Hash(key, 61, _seed), dy = y - j - 0.2f - 0.6f * Hash(key, 62, _seed);
                        // The nearest plate counts for nearly all, except close to the line where two meet.
                        var weight = Mathf.Exp(-14f * (dx * dx + dy * dy));
                        sum += weight;
                        back += weight * (PLATE_PROUD * (Hash(key, 63, _seed) - 0.5f)
                            + PLATE_TURN * ((2f * Hash(key, 64, _seed) - 1f) * dx * PLATE_LONG + (2f * Hash(key, 65, _seed) - 0.6f) * dy * PLATE_HIGH));
                    }
                }
                back /= Mathf.Max(1e-9f, sum);
                return Mathf.Clamp(back, -0.6f * PLATE_PROUD, 0.8f * PLATE_PROUD) + ROUGH * (2f * TerrainTileDetail.Noise(s / 0.7f, up / 0.5f, _seed + 6u) - 1f);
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
            float height0 = face.Crest(s0), height1 = face.Crest(s1);
            float foot0 = face.Bench(tier, s0), foot1 = face.Bench(tier, s1);
            float bench0 = face.Bench(tier + 1, s0), bench1 = face.Bench(tier + 1, s1);
            // The top is the next bench, or the edge of the cut, which slopes with the hillside.
            float head0 = Mathf.Max(0f, Mathf.Min(bench0, height0) - foot0), head1 = Mathf.Max(0f, Mathf.Min(bench1, height1) - foot1);
            var tall = 0.5f * (head0 + head1);
            if (tall < 0.15f || Mathf.Max(face.Height(s0), face.Height(s1)) < MIN_HEIGHT) return false;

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
                var under = piece > 0 ? 0.03f : tier > 0 ? 0.5f : BURIED;
                // Bottom left, bottom right, top right, top left, seen from the road.
                var ends = new[] { s0 + lean0 * (from0 - 0.5f) * head0, s1 + lean1 * (from1 - 0.5f) * head1, s1 + lean1 * (to1 - 0.5f) * head1, s0 + lean0 * (to0 - 0.5f) * head0 };
                var up = new[] { foot0 + from0 * head0 - under, foot1 + from1 * head1 - under, foot1 + to1 * head1, foot0 + to0 * head0 };
                Hewn(part, face, tier, ends, up, proud, key, piece > 0 || tier > 0, last, min, originY);
                (from, from0, from1) = (to, to0, to1);
            }
            return true;
        }

        // Adds one piece of a hewn face from its four corners, given as metres along the road and above its verge: its broken face, its
        // two ends, and its top and underside, all back to inside the ground. Where the piece is the last below the edge of the cut its
        // top is the crest, which slopes back to the hillside.
        private static void Hewn(RoadStones.Part part, Face face, int tier, float[] ends, float[] up, float proud, int key, bool open, bool last, Vector2 min, float originY)
        {
            var seed = (uint)face.Road.Seed + 300u;
            float s0 = ends[0], s1 = ends[1], mid = 0.5f * (s0 + s1), base0 = face.Base(s0), base1 = face.Base(s1);
            var mass = Mathf.FloorToInt(mid / MASS + 0.37f * tier);
            var centre = face.Section.Place(Mathf.Clamp((mass + 0.5f) * MASS, 0f, face.Section.Length), face.Side * Line(face.Road, face.Section, mid)) - min;
            var own = HEWN + 0.44f + 0.07f * Hash(mass, tier, seed + 1u);
            Vector3 At(float s, float w, float y)
            {
                var p = face.Section.Place(s, face.Side * (Line(face.Road, face.Section, s) + w));
                return new Vector3(p.x - min.x, Mathf.LerpUnclamped(base0, base1, (s - s0) / (s1 - s0)) + y - originY, p.y - min.y);
            }
            // Broken rock is nearly flat between its edges, so triangles do not share normals; they only lean towards the smooth ones. "above" is what the shader takes for the
            // height over the ground: near 0 there is soil.
            void Facet(Vector3 a, Vector3 b, Vector3 c, Vector3 towards, float aboveA, float aboveB, float aboveC, Vector3 softA = default, Vector3 softB = default, Vector3 softC = default)
            {
                var normal = Vector3.Cross(b - a, c - a);
                if (normal.sqrMagnitude < 1e-8f) return;
                normal = normal.normalized;
                if (Vector3.Dot(normal, towards) < 0f) normal = -normal;
                var v = part.Vertices.Count;
                part.Vertices.Add(a); part.Vertices.Add(b); part.Vertices.Add(c);
                for (var i = 0; i < 3; i++)
                {
                    part.Normals.Add((normal + SOFT * (i == 0 ? softA : i == 1 ? softB : softC)).normalized);
                    part.Centres.Add(centre);
                    part.States.Add(new Vector2(i == 0 ? aboveA : i == 1 ? aboveB : aboveC, own));
                }
                RoadStones.Triangle(part, v, v + 1, v + 2);
            }
            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 towards, bool turned, float aboveA, float aboveB, float aboveC, float aboveD)
            {
                if (turned)
                {
                    Facet(a, b, d, towards, aboveA, aboveB, aboveD);
                    Facet(b, c, d, towards, aboveB, aboveC, aboveD);
                }
                else
                {
                    Facet(a, b, c, towards, aboveA, aboveB, aboveC);
                    Facet(a, c, d, towards, aboveA, aboveC, aboveD);
                }
            }

            Vector2 run = face.Section.Place(s1, 0f) - face.Section.Place(s0, 0f), beside = face.Section.Place(mid, 0f) - face.Section.Place(mid, face.Side);
            Vector3 alongRoad = new Vector3(run.x, 0f, run.y).normalized, outward = new Vector3(beside.x, 0f, beside.y).normalized;

            // The face, in facets whose corners lie anywhere but in rows.
            int nx = Mathf.Max(1, Mathf.RoundToInt((s1 - s0) / CELL)), ny = Mathf.Max(1, Mathf.RoundToInt(0.5f * (up[2] + up[3] - up[0] - up[1]) / CELL));
            float[,] along = new float[nx + 1, ny + 1], height = new float[nx + 1, ny + 1], back = new float[nx + 1, ny + 1];
            var points = new Vector3[nx + 1, ny + 1];
            for (var i = 0; i <= nx; i++)
            for (var j = 0; j <= ny; j++)
            {
                var cell = key * 1024 + i * 32 + j;
                bool endX = i == 0 || i == nx, endY = j == 0 || j == ny;
                float u = (i + (endX ? 0f : 0.5f * (Hash(cell, 70, seed) - 0.5f))) / nx, v = (j + (endY ? 0f : 0.5f * (Hash(cell, 71, seed) - 0.5f))) / ny;
                var s = Mathf.Lerp(Mathf.Lerp(ends[0], ends[1], u), Mathf.Lerp(ends[3], ends[2], u), v);
                // The crest follows the edge of the cut from place to place, not only from corner to corner.
                var top = last ? Mathf.Lerp(up[3], up[2], u) + Mathf.Min(0f, Mathf.Min(face.Bench(tier + 1, s), face.Crest(s)) - Mathf.Lerp(up[3], up[2], u)) : Mathf.Lerp(up[3], up[2], u);
                var bottom = Mathf.Lerp(up[0], up[1], u);
                var y = Mathf.Lerp(bottom, Mathf.Max(bottom + 0.05f, top), v);
                var w = Mathf.Max(-0.3f, face.Front(s, y, tier) + proud + face.Relief(s, y)) + (endX || endY ? RIM * (0.6f + face.Road.Disrepair) : 0f);
                (along[i, j], height[i, j], back[i, j], points[i, j]) = (s, y, w, At(s, w, y));
            }
            var toRoad = outward + 0.2f * Vector3.up;
            Vector3 Soft(int i, int j)
            {
                var normal = Vector3.Cross(points[Mathf.Min(i + 1, nx), j] - points[Mathf.Max(i - 1, 0), j], points[i, Mathf.Min(j + 1, ny)] - points[i, Mathf.Max(j - 1, 0)]).normalized;
                return Vector3.Dot(normal, toRoad) < 0f ? -normal : normal;
            }
            for (var i = 0; i < nx; i++)
            for (var j = 0; j < ny; j++)
            {
                // Which way a cell is split: at random, so that no direction repeats.
                int m = i + 1, n = j + 1;
                if (Hash(key * 1024 + i * 32 + j, 72, seed) < 0.5f)
                {
                    Facet(points[i, j], points[m, j], points[i, n], toRoad, height[i, j], height[m, j], height[i, n], Soft(i, j), Soft(m, j), Soft(i, n));
                    Facet(points[m, j], points[m, n], points[i, n], toRoad, height[m, j], height[m, n], height[i, n], Soft(m, j), Soft(m, n), Soft(i, n));
                }
                else
                {
                    Facet(points[i, j], points[m, j], points[m, n], toRoad, height[i, j], height[m, j], height[m, n], Soft(i, j), Soft(m, j), Soft(m, n));
                    Facet(points[i, j], points[m, n], points[i, n], toRoad, height[i, j], height[m, n], height[i, n], Soft(i, j), Soft(m, n), Soft(i, n));
                }
            }

            // Its two ends.
            for (var j = 0; j < ny; j++)
            foreach (var i in new[] { 0, nx })
            {
                var way = i == 0 ? -alongRoad : alongRoad;
                Vector3 low = At(along[i, j], Mathf.Max(back[i, j] + 0.1f, Face.Inside(height[i, j])), height[i, j]), high = At(along[i, j + 1], Mathf.Max(back[i, j + 1] + 0.1f, Face.Inside(height[i, j + 1])), height[i, j + 1]);
                Quad(points[i, j], points[i, j + 1], high, low, way, false, height[i, j], height[i, j + 1], height[i, j + 1], height[i, j]);
            }

            // A place on the crest above a place on the edge of the face. Neighbours share it, so it depends on the place alone.
            Vector3 Slope(float at, float y, float w, int step, out float above)
            {
                var share = step / (float)CREST_STEPS;
                var end = step == CREST_STEPS;
                if (!end) share += 0.2f * (TerrainTileDetail.Noise(at / 0.8f, 7.5f * step, seed + 46u) - 0.5f);
                var rear = Mathf.Max(w + 0.3f, face.Rear(at));
                w = Mathf.Lerp(w, rear, share);
                var level = Mathf.LerpUnclamped(base0, base1, (at - s0) / (s1 - s0));
                var hill = Mathf.Max(y, face.Ground(at, rear) - level + 0.03f);
                y = Mathf.Max(Mathf.Lerp(y, hill, share), Mathf.Min(hill, face.Ground(at, w) - level + 0.06f));
                if (!end) w += 0.8f * Mathf.Min(0f, face.Relief(at, y));
                above = end ? -0.05f : 0.35f * (1f - share) + 0.3f * TerrainTileDetail.Noise(at / 1.3f, 3.5f * step, seed + 47u) - 0.2f;
                return At(at, w, y);
            }

            for (var i = 0; i < nx; i++)
            {
                Vector3 a = points[i, ny], b = points[i + 1, ny];
                float s = along[i, ny], t = along[i + 1, ny], ya = height[i, ny], yb = height[i + 1, ny];
                var crest = last && ya + yb < face.Bench(tier + 1, s) + face.Bench(tier + 1, t) - 0.02f;
                if (crest)
                {
                    // Up to the hillside in three steps, the further ones under soil.
                    Vector3 c = a, d = b;
                    float aboveC = 0.3f, aboveD = 0.3f;
                    for (var step = 1; step <= CREST_STEPS; step++)
                    {
                        Vector3 f = Slope(s, ya, back[i, ny], step, out var aboveF), g = Slope(t, yb, back[i + 1, ny], step, out var aboveG);
                        Quad(c, d, g, f, Vector3.up + 0.3f * outward, Hash(key * 1024 + i * 8 + step, 73, seed) < 0.5f, aboveC, aboveD, aboveG, aboveF);
                        (c, d, aboveC, aboveD) = (f, g, aboveF, aboveG);
                    }
                }
                else Quad(a, b, At(t, Mathf.Max(back[i + 1, ny] + 0.1f, Face.Inside(yb)), yb), At(s, Mathf.Max(back[i, ny] + 0.1f, Face.Inside(ya)), ya), Vector3.up, false, ya, yb, yb, ya);

                // What stands out over the piece below.
                if (!open) continue;
                (a, b, s, t, ya, yb) = (points[i, 0], points[i + 1, 0], along[i, 0], along[i + 1, 0], height[i, 0], height[i + 1, 0]);
                Quad(a, b, At(t, Mathf.Max(back[i + 1, 0] + 0.1f, Face.Inside(yb)), yb), At(s, Mathf.Max(back[i, 0] + 0.1f, Face.Inside(ya)), ya), Vector3.down, false, ya, yb, yb, ya);
            }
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
            Piece(part, road, section, side, ends, up, back, level, key, key % 8 / 4, min, originY, ground, Ground);
        }

        // Adds a piece of undressed rock from its four corners, given as metres along the road, above its verge (at world Y level) and
        // behind the foot of the bank: its face with a broken edge, its top and underside as far back as the
        // ground, and its two ends.
        private static void Piece(RoadStones.Part part, Road road, TerrainTileRoadMesh.Section section, int side, float[] ends, float[] up, float[] back,
            float level, int key, int tier, Vector2 min, float originY, Func<float, float, float> ground, Func<float, float, float> behind)
        {
            var seed = (uint)road.Seed + 300u;
            float s0 = ends[0], s1 = ends[1], mid = 0.5f * (s0 + s1);
            Vector2 run = section.Place(s1, 0f) - section.Place(s0, 0f);
            Vector2 At(float s, float w) => section.Place(s, side * (Line(road, section, s) + w));
            var mass = Mathf.FloorToInt(mid / MASS + 0.37f * tier);
            var centre = section.Place(Mathf.Clamp((mass + 0.5f) * MASS, 0f, section.Length), side * Line(road, section, mid)) - min;
            var own = 0.44f + 0.07f * Hash(mass, tier, seed + 1u) + 0.05f * Hash(key, 30, seed);
            Vector3 Corner(float along, float w, float y)
            {
                var p = At(along, w);
                return new Vector3(p.x - min.x, level + y - originY, p.y - min.y);
            }
            int Vertex(Vector3 p, Vector3 normal)
            {
                part.Vertices.Add(p);
                part.Normals.Add(normal.normalized);
                part.Centres.Add(centre);
                part.States.Add(new Vector2(p.y + originY - ground(p.x + min.x, p.z + min.y), own));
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
            const float rim = 0.09f;
            var inner = new Vector3[4];
            for (var i = 0; i < 4; i++)
            {
                var inset = rim * (0.6f + 0.8f * Hash(key, 20 + i, seed));
                inner[i] = Corner(ends[i] + (i == 1 || i == 2 ? -inset : inset), back[i], up[i] + (i >= 2 ? -inset : inset));
            }
            var face = Vector3.Cross(inner[1] - inner[0], inner[3] - inner[0]).normalized;
            if (Vector3.Dot(face, outward) < 0f) face = -face;
            var f = part.Vertices.Count;
            for (var i = 0; i < 4; i++) Vertex(inner[i], face);
            Quad(f, f + 1, f + 2, f + 3);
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
                while (w < from + DEEPEST && behind(along, w) < level + y + 0.05f) w += 0.2f;
                return w + 0.2f;
            }
            float deep0 = Depth(ends[3], back[3], up[3]), deep1 = Depth(ends[2], back[2], up[2]);
            Vector3 rear0 = Corner(ends[3], deep0, up[3]), rear1 = Corner(ends[2], deep1, up[2]);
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
