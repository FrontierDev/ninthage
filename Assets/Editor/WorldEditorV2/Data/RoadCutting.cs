using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The rock beside a road where it was cut into a hillside. Beside a paved road it was hewn: one unbroken surface follows the
    /// road, from below the ditch up the face of the cut and over its top until it is under the grass of the hillside. The rock split
    /// along its beds and joints, so the face is made of blocks (<see cref="Face.Relief"/>), each standing a little further out or back
    /// than the next, with narrow benches where it is very high. All of it is a function of the place along the road and the height,
    /// so there are no gaps in it, and tiles meet without a seam. Where the cut grows shallow the face sinks back into the hillside.
    /// An old road's faces are rougher: edges have broken off and blocks have fallen out. RoadGrade keeps the ground behind them
    /// (<see cref="RoadGrade.HEWN_SLOPE"/>). Beside other roads nobody dressed the rock: the same surface follows the
    /// worn bank that RoadGrade left, its edges rounded by the weather, and sinks into it where the bank is earth
    /// (<see cref="RoadGrade.Rock"/>). Everything is drawn like the road's stones (Ninth Age/Road Stone), in the local rock. The same
    /// roads and ground always give the same rock.
    /// </summary>
    internal static class RoadCutting
    {
        internal const int SECTIONS = 4;                // draw sections along a tile's side
        internal const float CULL_METRES = 500f;        // beyond this the ground behind the faces is all there is

        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const float TIER = 4.4f;                // metres of height from one bench to the next
        private const float BENCH_WANDER = 2.6f;        // metres by which the height of a bench changes along the road, following the beds of the rock
        private const float BENCH = 0.55f;              // its width at most; in places there is none
        private const float MIN_BLOCK = 0.9f, MAX_BLOCK = 4.4f;           // metres along the road from one joint in the rock to the next,
        private const float MIN_BED = 0.55f, MAX_BED = 1.7f;              // and of height from one bed to the next
        private const float STAGGER = 0.75f, STEP_BED = 0.45f;            // metres by which a joint shifts from bed to bed, and a bed from block to block
        private const float LEAN = 0.45f;               // metres along the road that joints lean for each metre up, at most
        private const float PROUD = 0.34f;              // metres by which one block stands out from another at most, on a road in good repair,
        private const float TURN = 0.2f;                // how far each is turned out of the plane of the face, as a slope,
        private const float FALLEN = 0.3f;              // and metres the face lies back where a block has fallen out
        private const float CHIP = 0.12f;               // metres its broken edges lie back
        private const float OVERHANG = 0.05f;           // metres one stands out over the one below at most,
        private const float RECOVER = 0.3f;             // and how soon the face comes forward again above one that lies back, in metres for each metre up
        private const float ROUGH = 0.09f;              // metres of finer unevenness
        private const float EDGE = 0.05f, WORN_EDGE = 0.1f;              // half the width of the step from one block to the next, in metres, on hewn rock and on weathered
        private const float CELL = 0.55f;               // size of the facets a block is made of, in metres
        private const float BATTER = 0.17f;             // metres the face leans back for each metre up
        private const float UNEVEN = 0.7f;              // metres by which it stands out in some places and lies back in others
        private const float RECEDE = 1.1f;              // metres it sinks into the hillside where the cut ends,
        private const float NO_FACE = 0.35f, FULL_FACE = 1.2f;            // the depth of cut at which it has, and from which it no longer does
        private const float BROKEN_TOP = 0.3f;          // metres the top edge has broken down at most
        private const float SOFT = 0.45f, WORN_SOFT = 0.5f;               // how much a facet's edges are rounded by the light, 0 = not at all
        private const float HEWN = 2f;                  // added to a stone's own number to tell the shader that masons dressed it (NA_STONE_HEWN)
        private const float BURIED = 0.9f;              // metres the face reaches below the verge
        private const float STANDS = 0.5f;              // metres the rock of a worn bank stands out of the ground on average,
        private const float SUNK = 0.9f;                // metres it lies deeper where the bank is earth,
        private const float ROUNDED = 0.16f;            // and metres the weather has taken off its edges
        private const float MASS = 9f;                  // metres of rock along the road that share a number of their own
        private const float SHELF = 0.35f;              // metres a bench must be wide for earth and grass to lie on it

        /// <summary>
        /// The faces of tile (<paramref name="chunkX"/>, <paramref name="chunkZ"/>), SECTIONS x SECTIONS parts (null where there is
        /// nothing), or null when it has none. <paramref name="originY"/> is the Terrain object's world Y; <paramref name="ground"/>
        /// gives the world Y of the graded ground at a world X, Z. None are built where <paramref name="bridges"/> (may be null) carry a road.
        /// </summary>
        internal static RoadStones.Part[] Build(IReadOnlyList<Road> roads, int chunkX, int chunkZ, float originY, Func<float, float, float> ground, IReadOnlyList<RoadBridge> bridges = null)
        {
            var min = new Vector2((chunkX - 0.5f) * CHUNK, (chunkZ - 0.5f) * CHUNK);
            const float NEAR = 32f;     // metres round the tile that its rock can reach into
            var surfaces = new List<Vector3>();
            foreach (var road in roads)
                if (road.Course != null)
                    foreach (var point in road.Course)
                        if (point.Position.x > min.x - NEAR && point.Position.x < min.x + CHUNK + NEAR && point.Position.y > min.y - NEAR && point.Position.y < min.y + CHUNK + NEAR)
                            surfaces.Add(new Vector3(point.Position.x, point.Position.y, point.HalfWidth));
            RoadStones.Part[] parts = null;
            foreach (var road in roads)
            {
                // A place is cut into a hillside with plain banks: it has no sides for the rock to follow.
                if (road.Course == null || road.Course.Count < 2 || road.Shape == RoadShape.Area) continue;
                var reach = RoadGrade.Reach(road);
                var box = road.Bounds();
                if (box.xMax + reach < min.x || box.xMin - reach > min.x + CHUNK || box.yMax + reach < min.y || box.yMin - reach > min.y + CHUNK) continue;
                var section = new TerrainTileRoadMesh.Section(road);
                // The part a piece belongs to whose middle is at a place, or -1 when that is on another tile.
                int Part(Vector2 middle)
                {
                    if (middle.x < min.x || middle.x >= min.x + CHUNK || middle.y < min.y || middle.y >= min.y + CHUNK) return -1;
                    return Mathf.Min(SECTIONS - 1, (int)((middle.y - min.y) * SECTIONS / CHUNK)) * SECTIONS + Mathf.Min(SECTIONS - 1, (int)((middle.x - min.x) * SECTIONS / CHUNK));
                }
                foreach (var side in new[] { -1, 1 })
                {
                    var face = new Face(road, section, side, ground, surfaces, bridges);
                    for (var k = 0; k < face.Blocks; k++)
                    {
                        var middle = 0.5f * (face.Joint(k) + face.Joint(k + 1));
                        var at = Part(section.Place(middle, side * Line(road, section, middle)));
                        if (at < 0 || !face.Cut(k)) continue;
                        parts ??= new RoadStones.Part[SECTIONS * SECTIONS];
                        Rock(parts[at] ??= new RoadStones.Part(), face, k, min, originY);
                    }
                }
            }
            return parts;
        }

        /// <summary>
        /// Where the rock beside roads can be on a square field of finished ground (world metres, 1 m apart, row = Z, its first
        /// sample at world <paramref name="originX"/>, <paramref name="originZ"/>), or null when there are none. Cliff meshes are to be
        /// left out there: this rock stands in their place.
        /// </summary>
        internal static bool[] Hewn(IReadOnlyList<Road> roads, float[] field, int side, int originX, int originZ)
        {
            const float STEEP = 1.2f, WORN = 0.85f;     // rise in a metre away from the road, on hewn slopes and on worn banks
            const int GROW = 2;          // metres round the slope that are left clear as well
            bool[] hewn = null;
            foreach (var road in roads)
            {
                var course = road.Course;
                if (course == null || course.Count < 2) continue;
                var reach = RoadGrade.Reach(road);
                var steep = RoadPaint.IsPaved(road) ? STEEP : WORN;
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
                            if (rise < steep)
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

        // The hewn face along one side of a road: the joints and beds the rock split along, and where its surface lies.
        private sealed class Face
        {
            private const float SPACING = 0.5f;     // metres along the road between the places where the cut is measured
            private const float LIP_SLOPE = 1.1f;   // ground steeper than this above the face is still the slope that was cut
            private const float BANK_SLOPE = 0.85f; // and steeper than this it is a bank in which rock shows
            private const int NARROW = 3, EVEN = 5; // places to either side over which its height is held down to the lowest, and then evened out
            private const float BED_WANDER = 4f;    // metres by which the beds rise and fall along the road
            private const float DEEP = 1f;          // metres below the ground at which nothing of it can show
            private const float REACH = 3f;         // metres along the road that a joint may be from its foot
            internal const int OVER = 6;            // points from the top of the face back to under the hillside

            // The hillside that was not cut, at one place along the road.
            private struct Hill
            {
                internal float Height;    // metres that were cut away above the road; 0 where there is no face
                internal float Lip;       // metres behind the foot of the face where it begins,
                internal float Level;     // its height there above the road,
                internal float Slope;     // and how steeply it goes on
            }

            /// <summary>A point of the surface.</summary>
            internal struct Point
            {
                internal Vector3 At;         // in the tile's space
                internal Vector3 Ground;     // the normal of the ground there
                internal Vector2 Painted;    // the place, in the tile's space, whose ground lies over the rock
                internal float Bare;         // metres the rock stands out of that, below 0 where it is under it
                internal bool Joint;         // the next point above is on another row of blocks
                internal bool Buried;        // so deep in the ground that nothing shows
            }

            internal readonly Road Road;
            internal readonly TerrainTileRoadMesh.Section Section;
            internal readonly int Side;
            internal readonly bool Worn;          // nobody dressed it: what the weather left of the rock in the bank of a road that is not paved
            private readonly Func<float, float, float> _ground;
            private readonly List<Vector3> _surfaces;     // points of all the roads near by: world X, Z and half the width there
            private readonly IReadOnlyList<RoadBridge> _bridges;
            private readonly uint _seed;
            private readonly List<float> _joints = new() { 0f };
            private readonly List<float> _beds = new() { -BURIED - 0.5f * BED_WANDER - STEP_BED };
            private readonly Dictionary<int, Hill> _measured = new(), _hills = new();

            internal Face(Road road, TerrainTileRoadMesh.Section section, int side, Func<float, float, float> ground, List<Vector3> surfaces, IReadOnlyList<RoadBridge> bridges)
            {
                (Road, Section, Side, _ground, _surfaces, _bridges) = (road, section, side, ground, surfaces, bridges);
                Worn = !RoadPaint.IsPaved(road);
                _seed = (uint)road.Seed + 340u + (side > 0 ? 100u : 0u);
                while (_joints[_joints.Count - 1] < section.Length)
                    _joints.Add(_joints[_joints.Count - 1] + Mathf.Lerp(MIN_BLOCK, MAX_BLOCK, Square(Hash(_joints.Count, 1, _seed))));
                _joints[_joints.Count - 1] = section.Length;
            }

            /// <summary>How many blocks there are along the road, whether there is a face at them or not.</summary>
            internal int Blocks => _joints.Count - 1;

            /// <summary>Metres along the road to the joint before a block.</summary>
            internal float Joint(int block) => _joints[Mathf.Clamp(block, 0, _joints.Count - 1)];

            // Whether there is a face where the hillside was cut so deep, 0..1. A low bank beside an unpaved road is earth.
            private float Whole(Hill hill)
            {
                var height = Worn ? 0.5f * hill.Height : hill.Height;
                return Smooth((height - NO_FACE) / (FULL_FACE - NO_FACE));
            }

            /// <summary>Whether the hillside was cut at this block or the next, so that there is a face.</summary>
            internal bool Cut(int block)
            {
                for (var s = Joint(block) - REACH; s < Joint(block + 2) + REACH; s += SPACING)
                    if (Whole(At(s)) > 0f) return true;
                return false;
            }

            /// <summary>The world Y of the ground, w metres behind the foot of the face.</summary>
            internal float Ground(float s, float w)
            {
                var p = Section.Place(s, Side * (Line(Road, Section, s) + w));
                return _ground(p.x, p.y);
            }

            private bool OnRoad(Vector2 p)
            {
                foreach (var road in _surfaces)
                {
                    float x = p.x - road.x, z = p.y - road.y, reach = road.z + 0.3f;
                    if (x * x + z * z < reach * reach) return true;
                }
                return false;
            }

            /// <summary>The world Y of the verge, from which all heights of the face are counted.</summary>
            internal float Base(float s) => Ground(s, -RoadGrade.DITCH_WIDTH - 0.5f * RoadGrade.Shoulder(Road));

            // It changes gradually along the road.
            private Hill At(float s)
            {
                var at = Mathf.Clamp(s, 0f, Section.Length) / SPACING;
                var i = Mathf.FloorToInt(at);
                Hill a = Even(i), b = Even(i + 1);
                var t = at - i;
                return new Hill { Height = Mathf.Lerp(a.Height, b.Height, t), Lip = Mathf.Lerp(a.Lip, b.Lip, t), Level = Mathf.Lerp(a.Level, b.Level, t), Slope = Mathf.Lerp(a.Slope, b.Slope, t) };
            }

            private Hill Even(int i)
            {
                if (_hills.TryGetValue(i, out var hill)) return hill;
                const float share = 1f / (2 * EVEN + 1);
                for (var a = -EVEN; a <= EVEN; a++)
                {
                    var lowest = float.MaxValue;
                    for (var b = -NARROW; b <= NARROW; b++) lowest = Mathf.Min(lowest, Measured(i + a + b).Height);
                    var one = Measured(i + a);
                    hill.Height += share * lowest;
                    hill.Lip += share * one.Lip;
                    hill.Level += share * one.Level;
                    hill.Slope += share * one.Slope;
                }
                // None at the very ends of the road.
                hill.Height *= Smooth((Mathf.Min(i * SPACING, Section.Length - i * SPACING) - 1f) / 5f);
                return _hills[i] = hill;
            }

            private Hill Measured(int i)
            {
                if (_measured.TryGetValue(i, out var hill)) return hill;
                return _measured[i] = Measure(i * SPACING);
            }

            private Hill Measure(float s)
            {
                var none = new Hill { Lip = RoadGrade.HEWN_BACK };
                if (s < 0f || s > Section.Length || RoadCrossings.On(_bridges, Road.ID, s)) return none;
                // On the inside of a bend tighter than its distance from the road the line folds back: no face there.
                float s0 = Mathf.Max(0f, s - 0.5f), s1 = Mathf.Min(Section.Length, s + 0.5f);
                Vector2 run = Section.Place(s1, 0f) - Section.Place(s0, 0f);
                Vector2 beside = Section.Place(s1, Side * (Line(Road, Section, s1) + 2f)) - Section.Place(s0, Side * (Line(Road, Section, s0) + 2f));
                if (Vector2.Dot(beside, run) < 0.35f * run.sqrMagnitude) return none;
                var level = Base(s);
                // Nor where the ground in front stands above the road: another leg of a hairpin.
                if (Ground(s, -0.6f) > level + 0.5f) return none;
                var hill = none;
                if (Worn)
                {
                    // As far up as the bank is steep, or soon is again.
                    for (float w = 0.5f, gentle = 0f; w < RoadGrade.MAX_RUN && gentle < (hill.Height > 0f ? 1.5f : 4f); w += 0.25f)
                    {
                        gentle += 0.25f;
                        if (Ground(s, w + 0.5f) - Ground(s, w - 0.5f) < BANK_SLOPE) continue;
                        gentle = 0f;
                        hill.Lip = w + 0.4f;
                        hill.Height = Ground(s, hill.Lip) - level;
                    }
                    hill.Level = hill.Height;
                    hill.Slope = 0.5f;
                    return hill;
                }
                // As far up as the ground is still the slope that RoadGrade left behind the face.
                for (var w = RoadGrade.HEWN_BACK + 0.25f; w < RoadGrade.MAX_RUN; w += 0.25f)
                {
                    var cut = RoadGrade.HEWN_SLOPE * (w - RoadGrade.HEWN_BACK);
                    var rise = Ground(s, w) - level;
                    if (rise < cut - 0.6f) break;
                    hill.Height = Mathf.Min(cut, rise);
                    hill.Lip = w;
                }
                var end = hill.Lip + 3f;
                while (hill.Lip < end && Ground(s, hill.Lip + 0.5f) - Ground(s, hill.Lip) > 0.5f * LIP_SLOPE) hill.Lip += 0.25f;
                hill.Lip += 0.2f;
                hill.Level = Ground(s, hill.Lip) - level;
                hill.Slope = Mathf.Clamp((Ground(s, hill.Lip + 2.5f) - Ground(s, hill.Lip)) / 2.5f, -0.3f, LIP_SLOPE);
                return hill;
            }

            /// <summary>Facets of a block along the road.</summary>
            internal int Across(int block) => Mathf.Max(1, Mathf.RoundToInt((Joint(block + 1) - Joint(block)) / CELL));

            // The height of the bed below a row of blocks where nothing shifts it. It is the same all along the road.
            private float Bed(int row)
            {
                while (_beds.Count <= row) _beds.Add(_beds[_beds.Count - 1] + Mathf.Lerp(MIN_BED, MAX_BED, Square(Hash(_beds.Count, 2, _seed))));
                return _beds[row];
            }

            // Where the joint before a block is at a height, and the bed below a row at a place in a block.
            private float Joint(int block, float up)
            {
                var s = Joint(block);
                // They lean, all of them much alike in one place and otherwise in another.
                var lean = LEAN * (2f * TerrainTileDetail.Noise(s / 17f, 0.5f, _seed + 9u) - 1f);
                return Mathf.Clamp(s + lean * (up + BURIED) + STAGGER * (TerrainTileDetail.Noise(up / 1.3f, 1.7f * block, _seed + 1u) - 0.5f), 0f, Section.Length);
            }

            private float Bed(int row, int block, float s) => Bed(row) + BED_WANDER * (TerrainTileDetail.Noise(s / 13f, 0.5f, _seed + 2u) - 0.5f)
                + 0.5f * MIN_BED * (TerrainTileDetail.Noise(s / 1.9f, 1.7f * row, _seed + 10u) - 0.5f) + STEP_BED * (Hash(block, 40 + row, _seed + 3u) - 0.5f);

            /// <summary>
            /// The points of the surface above each other at the step-th of a block's facets. Their number is always the same for a
            /// number of rows; those that would lie above the top of the face are at its top.
            /// </summary>
            internal List<Point> Column(int block, int step, int rows, Vector2 min, float originY)
            {
                var points = new List<Point>();
                var across = Across(block);
                var worn = Road.Disrepair;
                var broken = BROKEN_TOP * (0.5f + 0.5f * worn) * Hash(block, 3, _seed);
                var gap = Worn ? WORN_EDGE : EDGE;
                float s = 0f, w = 0f, y = 0f, level = 0f, front = 0f, under = 0f, before = 0f;
                var hill = default(Hill);
                var topped = false;
                // bare: metres to the nearest edge of the face. painted: metres behind its foot of the ground that lies over it.
                void Add(float bare, float painted, bool joint)
                {
                    var line = Line(Road, Section, s);
                    Vector2 p = Section.Place(s, Side * (line + w)), q = Section.Place(s, Side * (line + painted));
                    float at = level + y - under, here = _ground(p.x, p.y);
                    // Where there is no face, or a road runs, all of it is in the ground.
                    if (Whole(hill) <= 0f || OnRoad(p)) at = Mathf.Min(at, here - DEEP);
                    // Weathered rock comes up out of the bank all over: what counts is how far it stands out of it.
                    if (Worn) bare = Mathf.Min(bare, 0.6f * (at - here) - 0.05f);
                    points.Add(new Point
                    {
                        At = new Vector3(p.x - min.x, at - originY, p.y - min.y),
                        Ground = new Vector3(_ground(p.x - 0.5f, p.y) - _ground(p.x + 0.5f, p.y), 1f, _ground(p.x, p.y - 0.5f) - _ground(p.x, p.y + 0.5f)).normalized,
                        Painted = q - min,
                        Bare = bare,
                        Joint = joint,
                        Buried = Worn && at <= here - DEEP
                    });
                }
                for (var row = 0; row < rows; row++)
                {
                    var up = Rows(row);
                    for (var i = 0; i <= up; i++)
                    {
                        if (topped)
                        {
                            var same = points[points.Count - 1];
                            same.Joint = i == up;
                            points.Add(same);
                            continue;
                        }
                        bool endX = step == 0 || step == across, endY = i == 0 || i == up;
                        var key = (block * 16 + step) * 256 + row * 4 + i;
                        var u = (step + (endX ? 0f : 0.45f * (Hash(key, 4, _seed) - 0.5f))) / across;
                        var v = (i + (endY ? 0f : 0.45f * (Hash(key, 5, _seed) - 0.5f))) / up;
                        // The height and the place depend on each other: twice is close enough. At the top the blocks on either side
                        // of a joint are at the same place, however their beds lie.
                        s = Mathf.Lerp(Joint(block), Joint(block + 1), u);
                        y = Bed(row);
                        var whole = 0f;
                        var top = 0f;
                        for (var turn = 0; turn < 2; turn++)
                        {
                            s = Mathf.Lerp(Joint(block, y) + gap, Joint(block + 1, y) - gap, u);
                            y = Mathf.Max(-BURIED, Mathf.Lerp(Bed(row, block, s) + gap, Bed(row + 1, block, s) - gap, v));
                            hill = At(s);
                            whole = Whole(hill);
                            // The top of a hewn face is where the hillside would have come to if it had not been cut.
                            top = Worn ? Mathf.Min(hill.Level, Ground(s, hill.Lip) - Base(s)) - broken
                                : Mathf.Lerp(-BURIED, Over(hill, s, Front(s, hill.Height, hill.Lip)) - broken, whole);
                            topped = y >= top;
                            if (topped) y = top;
                        }
                        level = Base(s);
                        w = Front(s, y, hill.Lip) + Relief(Piece(block, row), s, y);
                        // The edges have broken off where the next block stands otherwise.
                        var piece = Piece(block, row);
                        var edged = (step == 0 && Piece(block - 1, row) != piece) || (step == across && Piece(block + 1, row) != piece);
                        var ledge = i == up && Piece(block, row + 1) != piece;
                        if (edged || ledge || (i == 0 && Piece(block, row - 1) != piece)) w += CHIP * (0.6f + worn) * Hash(key, 6, _seed);
                        if (edged || ledge) w += (Worn ? ROUNDED : 0.4f * ROUNDED) * (0.5f + 0.5f * Hash(key, 8, _seed));
                        w += 2f * ROUGH * (Hash(key, 7, _seed) - 0.5f);
                        // What stood out over the rock below has mostly fallen.
                        if (points.Count > 0) w = Mathf.Max(w, front - (Worn ? 0f : OVERHANG + RECOVER * Mathf.Max(0f, y - before)));
                        var shelf = points.Count > 0 ? w - front - (y - before) : 0f;
                        (front, before) = (w, y);
                        if (Worn)
                        {
                            // On its way under the earth: back into a steep bank, down below a shelf.
                            w = Mathf.Max(w, -0.1f);
                            under = SUNK * (1f - Mathf.Min(whole, Rock(s, w)));
                            w += under;
                        }
                        else
                        {
                            under = 1f - whole;
                            w = Mathf.Clamp(w, -0.35f, Mathf.Max(0.3f, RoadGrade.HEWN_BACK + Mathf.Max(0f, y) / RoadGrade.HEWN_SLOPE - 0.15f)) + RECEDE * (1f - whole);
                        }
                        // At its foot lies the ground in front of it, and over its top and its wider benches what grows above.
                        float foot = y - Ground(s, -0.3f) + level, rim = 0.25f + top - y;
                        if (shelf > 0f && y > 1f) rim = Mathf.Min(rim, 0.3f * (1f - Smooth(shelf / SHELF)));
                        Add(Mathf.Min(foot, rim), Worn && rim > 0.3f ? w : !Worn && foot < rim ? -0.6f : Mathf.Max(w, hill.Lip) + 1f, i == up);
                    }
                }

                // Over the top and on under the grass, to where the surface is below the ground.
                var solid = Whole(hill) * (Worn ? 1f - under / SUNK : 1f);
                float edge = w, crest = y, rear = Mathf.Max(edge + 0.5f, hill.Lip);
                var away = new[] { Mathf.Min(edge + 0.2f, 0.5f * (edge + rear)), 0.5f * (edge + rear), rear + 0.2f, rear + 1.1f, rear + 1.7f, rear + 2.1f };
                for (var i = 0; i < OVER; i++)
                {
                    w = away[i];
                    under *= i == 0 ? 0.5f : 0f;
                    var floor = Ground(s, w) - level;
                    var lies = i < 2 ? Mathf.Max(Mathf.Lerp(crest, Over(hill, s, w), i == 0 ? 0.55f : 1f), floor + 0.06f) : floor + (i < 4 ? 0.07f : i == 4 ? 0.03f : -0.2f);
                    y = Mathf.Lerp(floor - 0.2f, lies, solid);
                    // From the edge back to the hillside it wears what grows there; from there on every place its own.
                    Add(i == 0 ? 0.12f : -0.2f * i, Worn ? w : Mathf.Lerp(Mathf.Max(w, hill.Lip + 1f), w, 0.5f * (i - 1)), false);
                }
                return points;
            }

            /// <summary>Facets of a row of blocks above each other.</summary>
            internal int Rows(int row) => Mathf.Max(1, Mathf.RoundToInt((Bed(row + 1) - Bed(row)) / CELL));

            /// <summary>Rows of blocks that reach above the face everywhere from one joint to another.</summary>
            internal int Rows(int from, int to)
            {
                var top = 0f;
                for (var s = Joint(from) - REACH; s < Joint(to) + REACH; s += SPACING)
                {
                    var hill = At(s);
                    top = Mathf.Max(top, Mathf.Max(hill.Height, hill.Level));
                }
                var row = 1;
                while (Bed(row) < top + BED_WANDER + STEP_BED + 0.5f) row++;
                return row;
            }

            // The height of the hillside that was cut away, w metres behind the foot of the face.
            private float Over(Hill hill, float s, float w)
                => hill.Level - hill.Slope * (hill.Lip - w) + 0.16f * (TerrainTileDetail.Noise(s / 1.7f, w / 0.9f, _seed + 4u) - 0.5f);

            // Metres behind its foot that the face lies at a height, its blocks aside.
            private float Front(float s, float up, float furthest)
            {
                if (Worn)
                {
                    // Where the bank reaches that height.
                    var level = Base(s) + up;
                    float w = 0f, below = Ground(s, 0f);
                    while (w < furthest)
                    {
                        var above = Ground(s, w + 0.2f);
                        if (above >= level) return w + 0.2f * Mathf.Clamp01((level - below) / Mathf.Max(1e-3f, above - below)) - STANDS;
                        below = above;
                        w += 0.2f;
                    }
                    return furthest - STANDS;
                }
                var back = BATTER * Mathf.Max(0f, up);
                for (var i = 1; i <= 4; i++)
                {
                    var bench = TIER * i + BENCH_WANDER * (TerrainTileDetail.Noise(s / 11f, 3.7f * i, _seed + 5u) - 0.5f);
                    back += BENCH * Smooth(1.8f * TerrainTileDetail.Noise(s / 7f, 5.3f * i, _seed + 6u) - 0.4f) * Smooth((up - bench) / 0.4f);
                }
                return back + UNEVEN * (TerrainTileDetail.Noise(s / 5f, up / 4f, _seed + 7u) - 0.5f);
            }

            // The number of the piece of rock a block belongs to: many are still one with a neighbour.
            private int Piece(int block, int row)
            {
                for (var i = 0; i < 4; i++)
                {
                    var joined = Hash(block, 40 + row, _seed + 8u);
                    if (joined < 0.42f) block--;
                    else if (joined < 0.68f) row--;
                    else break;
                }
                return block * 64 + row + 8;
            }

            // Metres a piece's surface lies behind the face: each is flat, and stands and is turned in its own way.
            private float Relief(int piece, float s, float y)
            {
                var worn = Road.Disrepair;
                var back = (Worn ? 1.3f : 1f) * PROUD * (1f + 0.5f * worn) * (Hash(piece, 10, _seed) - 0.5f);
                if (Hash(piece, 11, _seed) < 0.05f + 0.15f * worn) back += FALLEN;
                float from = Joint(piece >> 6), below = Bed(Mathf.Max(0, (piece & 63) - 8));
                return back + TURN * ((2f * Hash(piece, 12, _seed) - 1f) * Mathf.Clamp(s - from - 1f, -1.5f, 1.5f) + (2f * Hash(piece, 13, _seed) - 1f) * Mathf.Clamp(y - below - 0.5f, -1.5f, 1.5f));
            }

            // How much of the rock stands out of a worn bank at a place, 0..1.
            private float Rock(float s, float w)
            {
                var p = Section.Place(s, Side * (Line(Road, Section, s) + w));
                // Earth and scree lie where the bank is less steep: at its foot and on its shelves.
                return Smooth(1.6f * RoadGrade.Rock(Road, p.x, p.y) + 0.4f) * Smooth((Ground(s, w + 0.5f) - Ground(s, w - 0.5f) - 0.5f) / 0.5f);
            }
        }

        private static float Square(float t) => t * t;

        private static float Smooth(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        // Adds the surface from the joint before a block to the joint after it, with the step to the next one.
        private static void Rock(RoadStones.Part part, Face face, int block, Vector2 min, float originY)
        {
            // Both sides of a step between blocks are worked out for the same rows.
            var rows = face.Rows(block, block + 2);
            var middle = 0.5f * (face.Joint(block) + face.Joint(block + 1));
            var own = HEWN + Hash(Mathf.FloorToInt(middle / MASS), face.Side, (uint)face.Road.Seed + 301u);
            var across = face.Across(block);
            var columns = new List<List<Face.Point>>();
            for (var step = 0; step <= across; step++) columns.Add(face.Column(block, step, rows, min, originY));
            if (block + 1 < face.Blocks) columns.Add(face.Column(block + 1, 0, rows, min, originY));
            var high = columns[0].Count;

            // The way each quad between two columns faces, and each point as its block's quads around it do. Over the top, and on weathered
            // rock, the steps between blocks count as well.
            Vector3 Quad(int c, int i)
            {
                Vector3 a = columns[c][i].At, b = columns[c + 1][i].At, up = columns[c + 1][i + 1].At, d = columns[c][i + 1].At;
                return -face.Side * Vector3.Cross(b + up - a - d, up + d - a - b);
            }
            var quads = new Vector3[columns.Count - 1, high - 1];
            for (var c = 0; c + 1 < columns.Count; c++)
                for (var i = 0; i + 1 < high; i++) quads[c, i] = Quad(c, i);
            bool Step(int c, int i) => i < high - Face.OVER - 1 && (c == across || columns[0][i].Joint);
            Vector3 Smoothed(int c, int i, bool step)
            {
                var sum = Vector3.zero;
                for (var a = Mathf.Max(0, c - 1); a <= Mathf.Min(c, columns.Count - 2); a++)
                    for (var b = Mathf.Max(0, i - 1); b <= Mathf.Min(i, high - 2); b++)
                        if (face.Worn || Step(a, b) == step) sum += quads[a, b];
                return sum.normalized;
            }

            void Facet(bool step, (int C, int I) a, (int C, int I) b, (int C, int I) d)
            {
                Face.Point p = columns[a.C][a.I], q = columns[b.C][b.I], r = columns[d.C][d.I];
                // The first two are along the road or upwards from each other, which tells the front from the back.
                var flat = -face.Side * Vector3.Cross(q.At - p.At, r.At - p.At);
                if (flat.sqrMagnitude < 1e-8f) return;
                flat.Normalize();
                var v = part.Vertices.Count;
                foreach (var (corner, at) in new[] { (p, a), (q, b), (r, d) })
                {
                    var soft = at.I >= high - Face.OVER ? 1f : face.Worn ? WORN_SOFT : SOFT;
                    var normal = Vector3.Lerp(flat, Smoothed(at.C, at.I, step), soft);
                    // Under earth and grass it takes the light as the ground does, so that no edge shows where it goes in.
                    var ground = 1f - Smooth(corner.Bare / 0.3f);
                    if (face.Worn || at.I >= high - Face.OVER) normal = Vector3.Lerp(normal, corner.Ground, ground);
                    part.Vertices.Add(corner.At);
                    part.Normals.Add(normal.normalized);
                    part.Centres.Add(corner.Painted);
                    part.States.Add(new Vector2(corner.Bare, own));
                }
                RoadStones.Triangle(part, v, v + 1, v + 2);
            }

            for (var c = 0; c + 1 < columns.Count; c++)
                for (var i = 0; i + 1 < high; i++)
                {
                    if (columns[c][i].Buried && columns[c + 1][i].Buried && columns[c][i + 1].Buried && columns[c + 1][i + 1].Buried) continue;
                    var step = Step(c, i);
                    if (Hash((block * 16 + c + 1) * 256 + i, 72, (uint)face.Road.Seed + 300u) < 0.5f)
                    {
                        Facet(step, (c, i), (c + 1, i), (c, i + 1));
                        Facet(step, (c + 1, i), (c + 1, i + 1), (c, i + 1));
                    }
                    else
                    {
                        Facet(step, (c, i), (c + 1, i), (c + 1, i + 1));
                        Facet(step, (c, i), (c + 1, i + 1), (c, i + 1));
                    }
                }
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
