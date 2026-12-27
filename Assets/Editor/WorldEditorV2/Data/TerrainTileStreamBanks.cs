using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The low, upright banks of upland streams (<see cref="RiverBed.Cut"/>) on one exported tile. Such a brook has cut a hand or two
    /// deep into the peat, down to stones: too small and too sharp a step for 1 m ground samples. RiverBed steps the ground up a little
    /// behind the water's edge, and this surface stands in front of the step and covers it: a soft, uneven face of peat, hollowed out
    /// under turf that hangs over it and runs back until it is under the grass. Where a stream has no such banks it sinks back into the
    /// ground. Everything is a function of the place along the river and of the final ground, so tiles meet without a seam and
    /// building again gives the same banks. It is drawn like road stones (Ninth Age/Road Stone).
    /// </summary>
    internal static class TerrainTileStreamBanks
    {
        internal const int SECTIONS = 4;                // draw sections along a tile's side
        internal const float LOD1_METRES = 60f;         // all of it to here, then a simpler one
        internal const float CULL_METRES = 220f;        // beyond this the ground behind it is all there is
        internal const int TURF_SIDE = 1024;            // texels along a tile's turf map (Turf)
        internal const float TURF_LIFT = 1.5f;          // metres above the ground that its red channel reaches

        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const float EDGE = -0.2f;              // metres past the water's edge where the bank stands on average: over the foot of the step, so grass grows close to it
        private const float SEGMENT = 0.75f;            // metres along the river between two columns of points
        private const float WANDER = 0.55f;             // metres by which its line wanders in and out at most, over a few metres,
        private const float WANDER_FINE = 0.3f;         // and over less than one
        private const float BURIED = 0.35f;             // metres it reaches below the bed
        private const float HOLLOW = 0.16f;             // metres the water has hollowed it out under the turf at most
        private const float TURF = 0.09f;               // thickness of the turf's edge
        private const float DROOP = 0.13f;              // metres its edge hangs down
        private const float SHOULDER = 0.07f;           // metres by which the turf rounds off towards it,
        private const float ROUNDED = 0.24f;            // over this many
        private const float LOWEST = 0.25f;             // share of its height that the bank has where it has slumped most
        private const float SLUMP = 1.4f;               // metres behind the edge over which such a place climbs back to the land
        private const float OVER = RiverBed.CUT_ROOM + 1.1f;         // metres behind the edge where the surface is under the ground again
        private const float GRASS = RiverBed.CUT_ROOM + 1.2f;        // and from which the ground there is painted as the land around it
        private const float LEAN = 0.4f;                // share of the slope of the land behind it that the turf has up to its edge
        private const float GAP_FROM = 0.52f, GAP_FULL = 0.72f;      // where a noise is above this the bank has worn away, down to a beach of stones
        private const float LEAST = 0.17f;              // metres above the water that its turf is at least, or water would lie on it: where it cannot be, there is no bank
        private const float SINKS_BACK = 1f;            // metres further from the river that it ends where it wears away,
        private const float SINKS_DOWN = 0.12f;         // and how deep in the ground it lies past its end
        private const float DROWNED = 0.95f;            // wet from this much up, no grass grows on it
        private const float LOW = 0.15f, HIGH = 0.3f;   // height of the land above the water at which there is none yet, and from which it is whole
        private const float SPACING = 0.5f;             // metres along the river between the places where the bank is measured
        private const int EVEN = 3;                     // places to either side it is evened out over
        private const float WET_ABOVE = 0.03f, WET_FADE = 0.16f, WET_WHITE = 0.12f;    // metres above the water that stay wet, and how much more beside white water
        private const float STREAM = 4f;                // added to how wet a point is to tell the shader what this is (NA_STONE_STREAM)
        private const float PEAT = -0.3f, GROWN = -1.2f;             // what shows, for the shader: peat, or below NA_STONE_PEAT_NONE what grows on the land

        private const float FACE = 0.7f;                // metres in front of the turf's edge where no grass grows
        private const int ROWS = 9;                     // points above each other
        private const int TOP = 5;                      // the edge of the turf
        private static readonly int[] ALL_ROWS = { 0, 1, 2, 3, 4, 5, 6, 7, 8 };
        private static readonly int[] FAR_ROWS = { 0, 3, 5, 7, 8 };

        /// <summary>
        /// Where the turf of these banks lies over a tile's ground, for the grass that stands on it (GrassGeneration): two bytes for each
        /// of TURF_SIDE x TURF_SIDE texels. The first is how far it lies above the ground, 255 for TURF_LIFT metres and 0 where there is
        /// none. The second is how close to its edge it is, 255 at the edge; where the first is 0, 255 says that nothing grows there and
        /// BESIDE_STONE that a stone may hide the ground there.
        /// </summary>
        internal sealed class Turf
        {
            internal const byte BESIDE_STONE = 128;
            internal readonly byte[] Texels = new byte[2 * TURF_SIDE * TURF_SIDE];
        }

        /// <summary>One draw section, close by and further away.</summary>
        internal sealed class Section
        {
            internal readonly RoadStones.Part Near = new(), Far = new();
        }

        // The bank beside the water at one place along the river.
        private struct Bank
        {
            internal float Level;    // world Y of the water,
            internal float Bed;      // of the bed,
            internal float Lip;      // and of the land where the bank stands
            internal float Slope;    // how steeply it goes on from there
            internal float Whole;    // 0 no such bank .. 1
        }

        private struct Point
        {
            internal Vector3 At;         // in the tile's space
            internal Vector2 Painted;    // the place, in the tile's space, whose ground grows over it
            internal Vector2 State;      // what shows; STREAM plus how wet it is
            internal Vector3 Turf;       // the normal of the land there, for what grows on it
        }

        /// <summary>
        /// The banks on tile (<paramref name="chunkX"/>, <paramref name="chunkZ"/>), SECTIONS x SECTIONS sections (null where there is
        /// nothing), or null when it has none. <paramref name="originY"/> is the Terrain object's world Y; <paramref name="ground"/>
        /// gives the world Y of the final ground at a world X, Z, on the tiles around this one too. <paramref name="turf"/> is null
        /// when none of their turf lies on this tile.
        /// </summary>
        internal static Section[] Build(IReadOnlyList<WaterBody> bodies, int chunkX, int chunkZ, float originY, Func<float, float, float> ground, out Turf turf)
        {
            const float OVERLAP = 4f;    // metres that a segment of the next tile can reach over this one
            turf = null;
            var min = new Vector2((chunkX - 0.5f) * CHUNK, (chunkZ - 0.5f) * CHUNK);
            Section[] sections = null;
            foreach (var body in bodies)
            {
                if (body.Kind != WaterKind.River || body.Course.Count < 2 || !Near(body.Course, min)) continue;
                var count = Mathf.FloorToInt(Length(body.Course) / SEGMENT);
                foreach (var side in new[] { -1, 1 })
                {
                    var line = new Line(body, side, bodies, min, originY, ground);
                    for (var k = 0; k < count; k++)
                    {
                        // Each segment belongs to the tile its middle is on.
                        var middle = line.Place((k + 0.5f) * SEGMENT, 0f) - min;
                        if (middle.x < -OVERLAP || middle.x >= CHUNK + OVERLAP || middle.y < -OVERLAP || middle.y >= CHUNK + OVERLAP || !line.Stands(k * SEGMENT)) continue;
                        turf ??= new Turf();
                        Lay(turf, line.Column(k), line.Column(k + 1), (x, z) => ground(min.x + x, min.y + z) - originY);
                        if (middle.x < 0f || middle.x >= CHUNK || middle.y < 0f || middle.y >= CHUNK) continue;
                        sections ??= new Section[SECTIONS * SECTIONS];
                        var section = sections[(int)(middle.y * SECTIONS / CHUNK) * SECTIONS + (int)(middle.x * SECTIONS / CHUNK)] ??= new Section();
                        var columns = new[] { line.Column(k - 1), line.Column(k), line.Column(k + 1), line.Column(k + 2) };
                        Add(section.Near, columns, ALL_ROWS, side);
                        Add(section.Far, columns, FAR_ROWS, side);
                    }
                }
            }
            return sections;
        }

        // Whether the course has such banks on or close to the tile.
        private static bool Near(List<RiverPoint> course, Vector2 min)
        {
            const float REACH = RiverCourse.MAX_WIDTH + 6f;
            for (var i = 0; i + 1 < course.Count; i++)
            {
                var p = course[i].Position - min;
                if (p.x > -REACH && p.y > -REACH && p.x < CHUNK + REACH && p.y < CHUNK + REACH && RiverBed.Cut(course[i], course[i + 1], 0f) > 0f) return true;
            }
            return false;
        }

        private static float Length(List<RiverPoint> course)
        {
            var length = 0f;
            for (var i = 1; i < course.Count; i++) length += Vector2.Distance(course[i].Position, course[i - 1].Position);
            return length;
        }

        // The bank along one side of a river.
        private sealed class Line
        {
            private readonly List<RiverPoint> _course;
            private readonly int _side;                  // 1 left of the river, -1 right
            private readonly Vector2 _min;
            private readonly float _originY;
            private readonly Func<float, float, float> _ground;
            private readonly uint _seed;
            private readonly float[] _along;
            private readonly List<Vector4> _others = new();              // points of other rivers near by: world X, Z, half the width, level
            private readonly Dictionary<int, Bank> _measured = new(), _banks = new();

            internal Line(WaterBody body, int side, IReadOnlyList<WaterBody> bodies, Vector2 min, float originY, Func<float, float, float> ground)
            {
                (_course, _side, _min, _originY, _ground) = (body.Course, side, min, originY, ground);
                _seed = (uint)body.ID * 7u + (side > 0 ? 700u : 703u);
                _along = new float[_course.Count];
                for (var i = 1; i < _along.Length; i++) _along[i] = _along[i - 1] + Vector2.Distance(_course[i].Position, _course[i - 1].Position);
                const float NEAR = 24f;
                foreach (var other in bodies)
                    if (other != body && other.Kind == WaterKind.River)
                        foreach (var point in other.Course)
                            if (point.Position.x > min.x - NEAR && point.Position.x < min.x + CHUNK + NEAR && point.Position.y > min.y - NEAR && point.Position.y < min.y + CHUNK + NEAR)
                                _others.Add(new Vector4(point.Position.x, point.Position.y, point.HalfWidth, point.Level));
            }

            // The course point before a place along the river, and how far it is from there to the next.
            private int Find(float s, out float t)
            {
                int low = 0, high = _along.Length - 2;
                while (low < high)
                {
                    var middle = (low + high + 1) / 2;
                    if (_along[middle] <= s) low = middle;
                    else high = middle - 1;
                }
                t = Mathf.Clamp01((s - _along[low]) / Mathf.Max(_along[low + 1] - _along[low], 1e-4f));
                return low;
            }

            private Vector2 Middle(float s)
            {
                var i = Find(s, out var t);
                return Vector2.Lerp(_course[i].Position, _course[i + 1].Position, t);
            }

            /// <summary>The world X, Z of a place along the river, metres behind the edge of the water.</summary>
            internal Vector2 Place(float s, float behind)
            {
                const float BEND = 1.5f;     // metres of river either way that say which way it runs
                var i = Find(s, out var t);
                var along = (Middle(Mathf.Min(s + BEND, _along[^1])) - Middle(Mathf.Max(s - BEND, 0f))).normalized;
                return Middle(s) + RiverCourse.Left(along) * (_side * (Mathf.Lerp(_course[i].HalfWidth, _course[i + 1].HalfWidth, t) + EDGE + behind));
            }

            private float Ground(float s, float behind)
            {
                var p = Place(s, behind);
                return _ground(p.x, p.y);
            }

            /// <summary>Whether any of the segment that starts there shows.</summary>
            internal bool Stands(float from)
            {
                for (var s = from; s < from + SEGMENT + SPACING; s += SPACING)
                    if (At(s).Whole > 0f) return true;
                return false;
            }

            private Bank At(float s)
            {
                var at = Mathf.Clamp(s, 0f, _along[^1]) / SPACING;
                var i = Mathf.FloorToInt(at);
                Bank a = Evened(i), b = Evened(i + 1);
                var t = at - i;
                return new Bank { Level = Mathf.Lerp(a.Level, b.Level, t), Bed = Mathf.Lerp(a.Bed, b.Bed, t), Lip = Mathf.Lerp(a.Lip, b.Lip, t), Slope = Mathf.Lerp(a.Slope, b.Slope, t), Whole = Mathf.Lerp(a.Whole, b.Whole, t) };
            }

            private Bank Evened(int i)
            {
                if (_banks.TryGetValue(i, out var bank)) return bank;
                const float share = 1f / (2 * EVEN + 1);
                for (var a = i - EVEN; a <= i + EVEN; a++)
                {
                    var one = Measured(a);
                    bank.Lip += share * one.Lip;
                    bank.Slope += share * one.Slope;
                    bank.Whole += share * Mathf.Min(one.Whole, Mathf.Min(Measured(a - 1).Whole, Measured(a + 1).Whole));
                }
                (bank.Level, bank.Bed) = (Measured(i).Level, Measured(i).Bed);
                return _banks[i] = bank;
            }

            private Bank Measured(int i)
            {
                if (_measured.TryGetValue(i, out var bank)) return bank;
                return _measured[i] = Measure(Mathf.Clamp(i * SPACING, 0f, _along[^1]));
            }

            private Bank Measure(float s)
            {
                // Where the ground behind the step is the land again, and a little further.
                const float FROM = RiverBed.CUT_ROOM + 1.2f, ONWARD = 1.5f;
                var i = Find(s, out var t);
                RiverPoint a = _course[i], b = _course[i + 1];
                var bank = new Bank { Level = Mathf.Lerp(a.Level, b.Level, t) };
                bank.Bed = bank.Level - Mathf.Lerp(a.Depth, b.Depth, t);
                float land = Ground(s, FROM);
                var steep = (Ground(s, FROM + ONWARD) - land) / ONWARD;
                bank.Slope = LEAN * Mathf.Clamp(steep, -0.2f, 0.7f);
                bank.Lip = land - bank.Slope * FROM;
                bank.Whole = (1f - RiverCourse.SmoothStep(GAP_FROM, GAP_FULL, Noise(s / 5.5f, 7u))) * RiverCourse.SmoothStep(0.4f, 0.9f, RiverBed.Cut(a, b, t)) * RiverCourse.SmoothStep(LOW, HIGH, bank.Lip - bank.Level)
                    * (1f - RiverCourse.SmoothStep(0.4f, 0.8f, -steep)) * (1f - RiverCourse.SmoothStep(1f, 1.6f, steep));     // none on the edge of a cliff or at its foot
                // None in the tapered ends of a river, nor on the inside of a bend so tight that the line folds back.
                float s0 = Mathf.Max(0f, s - 0.5f), s1 = Mathf.Min(_along[^1], s + 0.5f);
                Vector2 run = Middle(s1) - Middle(s0), beside = Place(s1, 0f) - Place(s0, 0f);
                if (Mathf.Min(a.Fade, b.Fade) < 1f || Vector2.Dot(beside, run) < 0.3f * run.sqrMagnitude) bank.Whole = 0f;
                return bank;
            }

            /// <summary>The points of the bank above each other, at the start of a segment.</summary>
            internal Point[] Column(int segment)
            {
                var s = Mathf.Clamp(segment * SEGMENT, 0f, _along[^1]);
                var bank = At(s);
                var i = Find(s, out var t);
                var white = Mathf.Lerp(_course[i].White, _course[i + 1].White, t);
                var slump = RiverCourse.SmoothStep(0.4f, 0.75f, Noise(s / 3.7f, 1u));
                var high = Mathf.Max(bank.Lip - bank.Level, 0f);
                // Towards its end it gets lower, down to the least that the water leaves dry, and past that there is none.
                var none = 1f - bank.Whole;
                var lip = bank.Level + Mathf.Lerp(Mathf.Max(high * Mathf.Lerp(1f, LOWEST, slump) + 0.05f * (Noise(s / 1.3f, 5u) - 0.5f), LEAST), LEAST, 2f * none);
                var edge = WANDER * (Noise(s / 4.5f, 2u) - 0.5f) + WANDER_FINE * (Noise(s / 0.9f, 3u) - 0.5f);
                var hollow = HOLLOW * Noise(s / 2.3f, 4u) * (1f - 0.7f * slump);

                var points = new Point[ROWS];
                void Set(int row, float behind, float height, float shows)
                {
                    behind += SINKS_BACK * none * (row < ROWS - 1 ? 1f : 0f);
                    var p = Place(s, behind);
                    if (none > 0.5f) height = Mathf.Min(height, _ground(p.x, p.y) - SINKS_DOWN);
                    // It opens where another river comes in.
                    foreach (var other in _others)
                    {
                        float x = p.x - other.x, z = p.y - other.y, reach = other.z + 0.3f;
                        if (x * x + z * z < reach * reach) height = Mathf.Min(height, Mathf.Min(other.w - BURIED, _ground(p.x, p.y) - SINKS_DOWN));
                    }
                    var wet = 1f - RiverCourse.SmoothStep(WET_ABOVE, WET_ABOVE + WET_FADE, height - bank.Level - WET_WHITE * white);
                    var painted = Place(s, Mathf.Max(behind, GRASS));
                    points[row] = new Point
                    {
                        At = new Vector3(p.x - _min.x, height - _originY, p.y - _min.y),
                        Painted = painted - _min,
                        Turf = new Vector3(_ground(painted.x - 1f, painted.y) - _ground(painted.x + 1f, painted.y), 2f, _ground(painted.x, painted.y - 1f) - _ground(painted.x, painted.y + 1f)).normalized,
                        State = new Vector2(row < TOP ? shows : Mathf.Lerp(shows, GROWN, 2f * none), STREAM + 0.9f * wet)
                    };
                }
                var under = lip - TURF;
                Set(0, edge - 0.1f, bank.Bed - BURIED, PEAT);
                Set(1, edge + 0.02f + 0.3f * hollow, bank.Level - 0.04f, PEAT);
                Set(2, edge + 0.04f + 0.8f * hollow, Mathf.Lerp(bank.Level, under, 0.5f), PEAT);
                Set(3, edge + 0.05f + hollow, under, PEAT);
                Set(4, edge, under - DROOP * Noise(s / 0.8f, 6u), PEAT);
                Set(TOP, edge + 0.03f, lip - SHOULDER, Mathf.Lerp(PEAT, GROWN, 1f / (ROWS - TOP)));
                for (var row = TOP + 1; row < ROWS; row++)
                {
                    // Back over the step in the ground, until that has reached the height of the land.
                    var behind = Mathf.Lerp(edge + ROUNDED, OVER, (row - TOP - 1f) / (ROWS - TOP - 2f));
                    var land = Mathf.Lerp(lip, Mathf.Max(bank.Lip, lip), RiverCourse.SmoothStep(0f, SLUMP, behind - edge)) + bank.Slope * behind;
                    land = Mathf.Max(land, bank.Level + LEAST - SHOULDER);
                    var floor = Ground(s, behind);
                    Set(row, behind, row < ROWS - 1 ? Mathf.Max(land, floor + 0.015f) : floor - 0.15f, Mathf.Lerp(PEAT, GROWN, (row - TOP + 1f) / (ROWS - TOP)));
                }
                return points;
            }

            // Noise along the river, evenly spread over 0..1.
            private float Noise(float x, uint use) => RiverCourse.SmoothStep(0.15f, 0.85f, TerrainTileDetail.Noise(x, 0.5f, _seed + use));
        }

        // Writes the turf between two columns of points into the map, and in front of its edge that nothing grows.
        private static void Lay(Turf turf, Point[] from, Point[] to, Func<float, float, float> ground)
        {
            Point Before(Point[] column)
            {
                var ahead = column[TOP].At - column[ROWS - 1].At;
                ahead.y = 0f;
                return new Point { At = column[TOP].At + FACE * ahead.normalized };
            }
            Fill(Before(from), Before(to), from[TOP], to[TOP], false);
            for (var row = TOP; row + 1 < ROWS; row++) Fill(from[row], to[row], from[row + 1], to[row + 1], true);

            void Fill(Point a, Point b, Point c, Point d, bool grown)
            {
                Triangle(a, b, c, grown);
                Triangle(c, b, d, grown);
            }

            void Triangle(Point a, Point b, Point c, bool grown) => Cover(a.At, b.At, c.At, (at, x, z, u, v) =>
            {
                if (!grown)
                {
                    // Only where the edge stands out of the ground: where the bank has worn away it lies in it.
                    if (turf.Texels[at] == 0 && c.At.y > ground(c.At.x, c.At.z)) turf.Texels[at + 1] = 255;
                    return;
                }
                var lift = a.At.y + u * (b.At.y - a.At.y) + v * (c.At.y - a.At.y) - ground(x, z);
                if (lift <= 0f) return;
                if (a.State.y + u * (b.State.y - a.State.y) + v * (c.State.y - a.State.y) > STREAM + 0.9f * DROWNED)
                {
                    if (turf.Texels[at] == 0) turf.Texels[at + 1] = 255;
                    return;
                }
                var above = (byte)Mathf.Clamp(Mathf.RoundToInt(lift * (255f / TURF_LIFT)), 1, 255);
                if (above < turf.Texels[at]) return;
                turf.Texels[at] = above;
                turf.Texels[at + 1] = (byte)Mathf.RoundToInt(255f * Mathf.InverseLerp(GROWN, PEAT, a.State.x + u * (b.State.x - a.State.x) + v * (c.State.x - a.State.x)));
            });
        }

        /// <summary>
        /// Marks where the tile's boulders stand out of the ground, or of the turf over it, so that no grass grows through them, and what
        /// lies beside them.
        /// </summary>
        internal static void Clear(Turf turf, TerrainTileBoulders.MeshData boulders, int chunkX, int chunkZ, float originY, Func<float, float, float> ground)
        {
            const float OUT = 0.03f;    // metres
            const int BESIDE = 3;       // texels
            var cleared = new HashSet<int>();
            float originX = (chunkX - 0.5f) * CHUNK, originZ = (chunkZ - 0.5f) * CHUNK;
            for (var i = 0; i < boulders.Triangles.Count; i += 3)
            {
                Vector3 a = boulders.Vertices[boulders.Triangles[i]], b = boulders.Vertices[boulders.Triangles[i + 1]], c = boulders.Vertices[boulders.Triangles[i + 2]];
                Cover(a, b, c, (at, x, z, u, v) =>
                {
                    var above = a.y + u * (b.y - a.y) + v * (c.y - a.y) + originY - ground(originX + x, originZ + z);
                    if (above > OUT + turf.Texels[at] * (TURF_LIFT / 255f)) (turf.Texels[at], turf.Texels[at + 1]) = (0, 255);
                    else return;
                    cleared.Add(at / 2);
                });
            }
            foreach (var texel in cleared)
                for (var j = Math.Max(texel / TURF_SIDE - BESIDE, 0); j <= Math.Min(texel / TURF_SIDE + BESIDE, TURF_SIDE - 1); j++)
                    for (var i = Math.Max(texel % TURF_SIDE - BESIDE, 0); i <= Math.Min(texel % TURF_SIDE + BESIDE, TURF_SIDE - 1); i++)
                    {
                        var at = 2 * (j * TURF_SIDE + i);
                        if (turf.Texels[at] == 0 && turf.Texels[at + 1] == 0) turf.Texels[at + 1] = Turf.BESIDE_STONE;
                    }
        }

        // Calls for each texel of the turf map under a triangle: its first byte, terrain-local X and Z, and how far towards b and c it is.
        private static void Cover(Vector3 a, Vector3 b, Vector3 c, Action<int, float, float, float, float> each)
        {
            const float TEXEL = (float)CHUNK / TURF_SIDE;
            Vector3 ab = b - a, ac = c - a;
            var area = ab.x * ac.z - ab.z * ac.x;
            if (Mathf.Abs(area) < 1e-6f) return;
            int x0 = Texel(Mathf.Min(a.x, Mathf.Min(b.x, c.x))), x1 = Texel(Mathf.Max(a.x, Mathf.Max(b.x, c.x)));
            int z0 = Texel(Mathf.Min(a.z, Mathf.Min(b.z, c.z))), z1 = Texel(Mathf.Max(a.z, Mathf.Max(b.z, c.z)));
            for (var j = z0; j <= z1; j++)
                for (var i = x0; i <= x1; i++)
                {
                    float x = (i + 0.5f) * TEXEL, z = (j + 0.5f) * TEXEL;
                    float u = ((x - a.x) * ac.z - (z - a.z) * ac.x) / area, v = (ab.x * (z - a.z) - ab.z * (x - a.x)) / area;
                    if (u >= 0f && v >= 0f && u + v <= 1f) each(2 * (j * TURF_SIDE + i), x, z, u, v);
                }

            int Texel(float metres) => Mathf.Clamp(Mathf.FloorToInt(metres / TEXEL), 0, TURF_SIDE - 1);
        }

        // Adds the surface between the middle two of four columns of points. Peat takes the light as one soft face, and turf as one with the land.
        private static void Add(RoadStones.Part part, Point[][] columns, int[] rows, int side)
        {
            Vector3 Smooth(int c, int r)
            {
                Vector3 along = columns[c + 1][rows[r]].At - columns[c - 1][rows[r]].At;
                Vector3 up = columns[c][rows[Mathf.Min(r + 1, rows.Length - 1)]].At - columns[c][rows[Mathf.Max(r - 1, 0)]].At;
                return (side * Vector3.Cross(up, along)).normalized;
            }
            var first = part.Vertices.Count;
            for (var c = 1; c <= 2; c++)
                for (var r = 0; r < rows.Length; r++)
                {
                    var point = columns[c][rows[r]];
                    part.Vertices.Add(point.At);
                    part.Normals.Add(rows[r] < TOP ? Smooth(c, r) : point.Turf);
                    part.Centres.Add(point.Painted);
                    part.States.Add(point.State);
                }
            for (var r = 0; r + 1 < rows.Length; r++)
            {
                int a = first + r, b = a + 1, c = a + rows.Length, d = c + 1;
                part.Triangles.AddRange(side > 0 ? new[] { a, b, c, c, b, d } : new[] { a, c, b, c, d, b });
            }
        }
    }
}
