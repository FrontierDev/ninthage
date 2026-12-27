using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The bridges that carry roads over rivers, built stone by stone in the local rock (Ninth Age/Road Stone). Paved and rural roads
    /// cross on stone arches: rings of dressed stones, walls of coursed rubble that reach down into the banks, piers with a cutwater
    /// up and down the river, and a deck that rises gently to its middle. The arches lie along the river, however the road crosses it.
    /// A maintained bridge has parapets with a coping; an old one has lost much of them; a rural one has a low wall. A footpath, and
    /// any road too close to the water for arches, crosses on great slabs laid from pier to pier. Everything is counted along the
    /// road, so tiles meet without a seam, and the same roads, rivers and ground always give the same bridge.
    /// </summary>
    internal static class RoadBridges
    {
        internal const float LOD1_METRES = 110f, CULL_METRES = 700f;      // single stones to the first, plain walls to the second

        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const float GAP = 0.1f;                 // metres from the edge of the road's surface to the parapet
        private const float WING = 3.2f;                // metres its walls run on into the banks past the deck
        private const float PIER_SHARE = 0.25f, MIN_PIER = 0.9f, MAX_PIER = 2.4f;         // width of a pier as a share of the arches beside it
        private const float RING_SHARE = 1f / 15f, MIN_RING = 0.32f, MAX_RING = 0.7f;     // height of the arch stones as a share of the arch
        private const float FILL = 0.3f;                // metres from the top of an arch ring to the surface of the deck
        private const float LEAST_RISE = 0.24f;         // the flattest arch, as a share of its span
        private const float LEAST_ARCH = 2.2f;          // metres; narrower arches are not worth building
        private const int MOST_ARCHES = 9;
        private const float HUMP_SLOPE = 0.11f;         // how much steeper than the road the climb to the middle of a bridge may be
        private const float FREEBOARD = 0.15f;          // metres above the water from which arches spring
        private const float FOOT = 0.7f;                // metres walls reach below the ground and piers below the river's bed
        private const float JOINT = 0.03f;              // metres the joints lie behind the faces of the stones
        private const float RING_PROUD = 0.05f, STRING_PROUD = 0.09f, STRING_HEIGHT = 0.2f;   // metres they stand out of the wall
        private const float COPING_HEIGHT = 0.16f, COPING_PROUD = 0.05f;
        private const int INNER_ROWS = 4;               // rows of stones inside the walls before the deck, and their height
        private const float INNER_ROW = 0.35f;
        private const float ABOVE = 5f;                 // the height that stones with no earth against them give the shader
        private const float SLAB_THICKNESS = 0.3f, SLAB_SPAN = 2.7f;      // of a bridge of slabs: how thick they are, and metres from pier to pier
        private const float SLAB_CLEARANCE = 2.6f;      // a footpath higher above the water than this crosses on arches too

        internal sealed class Bridge
        {
            internal string Name;
            internal readonly RoadStones.Part Whole = new();    // every stone, for near by
            internal readonly RoadStones.Part Plain = new();    // smooth walls, for far off and to stand on
        }

        /// <summary>
        /// The bridges, or parts of them, on tile (<paramref name="chunkX"/>, <paramref name="chunkZ"/>). <paramref name="originY"/> is the
        /// Terrain object's world Y; <paramref name="ground"/> gives the world Y of the finished ground at a world X, Z.
        /// </summary>
        internal static List<Bridge> Build(IReadOnlyList<Road> roads, IReadOnlyList<RoadBridge> bridges, int chunkX, int chunkZ, float originY, Func<float, float, float> ground)
        {
            var built = new List<Bridge>();
            if (bridges == null) return built;
            var min = new Vector2((chunkX - 0.5f) * CHUNK, (chunkZ - 0.5f) * CHUNK);
            foreach (var bridge in bridges)
            {
                var around = bridge.To - bridge.From + 10f;
                if (bridge.Place.x < min.x - around || bridge.Place.x > min.x + CHUNK + around || bridge.Place.y < min.y - around || bridge.Place.y > min.y + CHUNK + around) continue;
                foreach (var road in roads)
                {
                    if (road.ID != bridge.RoadID || road.Course == null || road.Course.Count < 2) continue;
                    var one = new Bridge { Name = $"Bridge {road.ID} {bridge.From:0}" };
                    new Mason(road, bridge, one, min, originY, ground).Work();
                    if (one.Whole.Triangles.Count > 0 || one.Plain.Triangles.Count > 0) built.Add(one);
                }
            }
            return built;
        }

        private struct Arch
        {
            internal float Middle, Half;      // metres along the road, where it crosses the middle of the road
            internal float Rise;              // of its underside above where it springs
            internal float Radius, Centre;    // of the circle it is part of: its size, and the world Y of its middle
            internal float Ring;              // height of its stones
        }

        // A surface to lay stones on: the place at metres across and up it, and metres out of it.
        private delegate Vector3 Surface(float across, float up, float outward);

        private sealed class Mason
        {
            private readonly Road _road;
            private readonly RoadBridge _bridge;
            private readonly TerrainTileRoadMesh.Section _section;
            private readonly Bridge _built;
            private readonly Vector2 _min;
            private readonly float _originY;
            private readonly Func<float, float, float> _ground;
            private readonly uint _seed;
            private readonly List<Arch> _arches = new();
            private readonly List<float> _beds = new();     // world Y of the beds of the walls, the lowest first
            private readonly bool _old, _rural, _path;
            private readonly float _rough;                  // 0 dressed and new .. 1 rubble, or badly worn
            private readonly float _outer;                  // metres from the middle of the road to the outside of the walls
            private readonly float _wall;                   // thickness of a parapet
            private float _hump, _spring, _foot;
            private float _size = 1f;                       // how much bigger than usual the stones are

            internal Mason(Road road, RoadBridge bridge, Bridge built, Vector2 min, float originY, Func<float, float, float> ground)
            {
                (_road, _bridge, _built, _min, _originY, _ground) = (road, bridge, built, min, originY, ground);
                _section = new TerrainTileRoadMesh.Section(road);
                _seed = (uint)road.Seed + 5000u + (uint)Mathf.RoundToInt(bridge.From);
                _old = road.Kind == RoadKind.AncientRoad;
                _path = road.Kind == RoadKind.DirtPath;
                _rural = road.Kind == RoadKind.RuralRoad || _path;
                _rough = Mathf.Clamp01((_rural ? 0.55f : 0.1f) + 0.5f * road.Disrepair);
                _wall = _path ? 0.25f : _rural ? 0.34f : 0.42f;
                _outer = _section.Half(0.5f * (bridge.From + bridge.To)) + GAP + _wall;
            }

            internal void Work()
            {
                if ((_path && _bridge.Clearance < SLAB_CLEARANCE) || !Plan())
                {
                    Slabs();
                    return;
                }
                Beds();
                foreach (var side in new[] { -1, 1 })
                {
                    Wall(side);
                    foreach (var arch in _arches) Ring(arch, side);
                    for (var i = 0; i + 1 < _arches.Count; i++) Cutwater(_arches[i], _arches[i + 1], side);
                    if (!_rural) String(side);
                    Ends(side);
                    Ledge(side);
                    Parapet(side);
                }
                for (var i = 0; i < _arches.Count; i++)
                {
                    Vault(_arches[i]);
                    PierFace(_arches[i], -1);
                    PierFace(_arches[i], 1);
                }
                Deck();
                Plain();
            }

            // Chooses the arches: as few as there is height for. False when the road is too low for any.
            private bool Plan()
            {
                var wet = _bridge.WetTo - _bridge.WetFrom;
                var length = _bridge.To - _bridge.From;
                var middle = 0.5f * (_bridge.WetFrom + _bridge.WetTo);
                var widest = _rural ? 8f : _old ? 10f : 12f;
                var steepest = HUMP_SLOPE * length / Mathf.PI;
                _spring = _bridge.Water + FREEBOARD;
                for (var count = 1; count <= MOST_ARCHES; count++)
                {
                    // Piers a quarter as wide as the arches, unless that is too thin or too thick.
                    var span = wet / (count + PIER_SHARE * (count - 1));
                    var pier = count == 1 ? 0f : Mathf.Clamp(PIER_SHARE * span, MIN_PIER, MAX_PIER);
                    span = (wet - pier * (count - 1)) / count;
                    if (span < LEAST_ARCH) return false;
                    if (span > widest && count < MOST_ARCHES) continue;
                    var ring = Mathf.Clamp(RING_SHARE * span, MIN_RING, MAX_RING);
                    // The deck rises as far as the lowest arch needs, and always a little.
                    for (var share = 0.35f; share <= 1.001f; share += 0.13f)
                    {
                        _hump = share * steepest;
                        var lowest = float.MaxValue;
                        for (var i = 0; i < count; i++) lowest = Mathf.Min(lowest, Crown(middle, span, pier, count, i) - ring - FILL - _spring);
                        if (lowest < LEAST_RISE * span) continue;
                        // High above the water the piers are tall and the arches half circles.
                        _spring = Mathf.Max(_spring, _spring + lowest - 0.5f * span);
                        for (var i = 0; i < count; i++)
                        {
                            var rise = Mathf.Min(Crown(middle, span, pier, count, i) - ring - FILL - _spring, 0.5f * span);
                            var radius = (0.25f * span * span + rise * rise) / (2f * rise);
                            _arches.Add(new Arch
                            {
                                Middle = middle + (i - 0.5f * (count - 1)) * (span + pier), Half = 0.5f * span, Rise = rise, Radius = radius,
                                Centre = _spring + rise - radius, Ring = ring
                            });
                        }
                        return true;
                    }
                }
                return false;
            }

            private float Crown(float middle, float span, float pier, int count, int i) => Level(middle + (i - 0.5f * (count - 1)) * (span + pier));

            // The world Y of the deck in the middle of the road: the road's own, and a rise that begins and ends level with it.
            private float Level(float s)
            {
                var t = Mathf.Clamp01((s - _bridge.From) / Mathf.Max(0.1f, _bridge.To - _bridge.From));
                var rise = Mathf.Sin(Mathf.PI * t);
                return _section.Level(Mathf.Clamp(s, 0f, _section.Length)) + _hump * rise * rise;
            }

            // A place on or beside the bridge, in the tile's space.
            private Vector3 At(float s, float aside, float y)
            {
                var on = Mathf.Clamp(s, 0f, _section.Length);
                var p = _section.Place(on, aside);
                if (on != s)
                {
                    // Straight on past the end of the road.
                    var left = _section.Place(on, 1f) - _section.Place(on, 0f);
                    p += (s - on) * new Vector2(left.y, -left.x);
                }
                return new Vector3(p.x - _min.x, y - _originY, p.y - _min.y);
            }

            private float Ground(Vector3 at) => _ground(at.x + _min.x, at.z + _min.y) - _originY;

            private float Begin => Mathf.Max(0f, _bridge.From - WING);
            private float End => Mathf.Min(_section.Length, _bridge.To + WING);

            // Metres along the road by which something lies further on beside the middle of the road: the bridge follows the river.
            private float Skewed(float aside) => _bridge.Skew * aside;

            private void Beds()
            {
                _foot = _bridge.Water - _bridge.Depth - FOOT;
                var top = float.MinValue;
                for (var s = Begin; s <= End; s += 1f)
                {
                    foreach (var side in new[] { -1f, 1f }) _foot = Mathf.Min(_foot, Ground(At(s, side * _outer, 0f)) + _originY - FOOT);
                    top = Mathf.Max(top, Level(s));
                }
                _foot = Mathf.Max(_foot, _spring - 30f);
                // Bigger stones in high walls, or there would be too many.
                var size = (_rural ? 0.8f : 1f) * Mathf.Clamp((top - _foot) / 7f, 1f, 2.2f);
                var up = _spring;
                var below = new List<float>();
                for (var i = 0; up > _foot; i++) below.Add(up -= size * Mathf.Lerp(0.22f, 0.36f, Hash(i, 1, _seed)));
                below.Reverse();
                _beds.AddRange(below);
                _beds.Add(up = _spring);
                for (var i = 0; up < top; i++) _beds.Add(up += size * Mathf.Lerp(0.2f, 0.33f, Hash(i, 2, _seed)));
                _size = size;
            }

            // The world Y below which there is no wall at a place along it: the arch, with half the height of its stones, which cover the rest.
            private float Over(float u)
            {
                foreach (var arch in _arches)
                {
                    var radius = arch.Radius + 0.5f * arch.Ring;
                    var off = u - arch.Middle;
                    if (Mathf.Abs(off) >= radius) continue;
                    var y = arch.Centre + Mathf.Sqrt(radius * radius - off * off);
                    if (y > _spring) return y;
                }
                return float.MinValue;
            }

            private void Wall(int side)
            {
                var shift = Skewed(side * _outer);
                Vector3 Face(float s, float y, float outward) => At(s, side * (_outer + outward), y);
                float Top(float s) => Level(s) - (_rural ? 0f : 0.06f);
                for (var row = 0; row + 1 < _beds.Count; row++)
                {
                    float low = _beds[row], high = _beds[row + 1];
                    var from = Begin;
                    // Under the arches there is wall only at the piers and the banks.
                    for (var i = 0; i <= _arches.Count; i++)
                    {
                        var below = low < _spring - 1e-3f;
                        var to = i < _arches.Count && below ? _arches[i].Middle - _arches[i].Half + shift : End;
                        Row(Face, from, to, low, high, s => Over(s - shift), Top, row, side + 5 + 10 * i, below && from > Begin, below && to < End, 0.34f, 0.8f);
                        if (!below) break;
                        if (i < _arches.Count) from = _arches[i].Middle + _arches[i].Half + shift;
                    }
                }
            }

            // Lays one row of stones on a surface, cut to what lies above `bottom` and below `top`.
            private void Row(Surface face, float from, float to, float low, float high, Func<float, float> bottom, Func<float, float> top, int row, int key, bool cornerFrom, bool cornerTo, float least, float most)
            {
                if (to - from < 0.05f) return;
                var lengths = new List<float> { from };
                for (var i = 0; ; i++)
                {
                    var next = lengths[lengths.Count - 1] + _size * Mathf.Lerp(least, most, Hash(row * 512 + i, key, _seed + 11u)) * (i == 0 ? 0.6f : 1f);
                    if (next > to - 0.6f * _size * least) break;
                    lengths.Add(next);
                }
                lengths.Add(to);
                for (var i = 0; i + 1 < lengths.Count; i++)
                {
                    float a = lengths[i], b = lengths[i + 1];
                    float lowA = low, lowB = low, highA = high, highB = high;
                    if (top != null) (highA, highB) = (Mathf.Min(high, top(a)), Mathf.Min(high, top(b)));
                    if (bottom != null) (lowA, lowB) = (Mathf.Max(low, bottom(a)), Mathf.Max(low, bottom(b)));
                    const float LEAST = 0.02f;
                    if (highA - lowA < LEAST && highB - lowB < LEAST) continue;
                    bool startA = cornerFrom && i == 0, startB = cornerTo && i + 2 == lengths.Count;
                    var shape = new List<(Vector2 At, bool Corner)>();
                    if (highA - lowA < LEAST || highB - lowB < LEAST)
                    {
                        // It ends in a point where the cut runs out of the row.
                        var gone = highA - lowA < LEAST;
                        float gapA = highA - lowA, gapB = highB - lowB;
                        var t = Mathf.Lerp(a, b, gapA / (gapA - gapB));
                        shape.Add((new Vector2(t, Mathf.Lerp(highA, highB, (t - a) / (b - a))), false));
                        if (gone) { shape.Add((new Vector2(b, lowB), startB)); shape.Add((new Vector2(b, highB), startB)); }
                        else { shape.Add((new Vector2(a, highA), startA)); shape.Add((new Vector2(a, lowA), startA)); }
                    }
                    else
                    {
                        shape.Add((new Vector2(a, lowA), startA));
                        shape.Add((new Vector2(b, lowB), startB));
                        shape.Add((new Vector2(b, highB), startB));
                        shape.Add((new Vector2(a, highA), startA));
                    }
                    // Here and there one has weathered back or fallen out.
                    var lift = _rough * 0.05f * (Hash(row * 512 + i, key, _seed + 12u) - 0.3f);
                    if (Hash(row * 512 + i, key, _seed + 13u) < 0.12f * _road.Disrepair) lift = -0.1f;
                    Stone(face, shape, lift, row * 512 + i + 7919 * key, null);
                }
            }

            // One stone: a face standing out of its joints, with a worn edge. The corners of `shape` that lie on a corner of the building
            // stay on it, so that the stones round the corner meet them. above: metres above the earth it lies in, or null to look.
            private void Stone(Surface face, List<(Vector2 At, bool Corner)> shape, float lift, int key, float? above, float joint = JOINT, float worn = 1f)
            {
                var middle = Vector2.zero;
                foreach (var (p, _) in shape) middle += p / shape.Count;
                var hub = face(middle.x, middle.y, lift + 0.012f * worn);
                if (hub.x < 0f || hub.x >= CHUNK || hub.z < 0f || hub.z >= CHUNK) return;
                var part = _built.Whole;
                var earth = above ?? 0f;
                if (above == null)
                {
                    var before = face(middle.x, middle.y, 0.3f);
                    var highest = float.MinValue;
                    foreach (var (p, _) in shape) highest = Mathf.Max(highest, p.y);
                    earth = Ground(before);
                    // All of it in the ground.
                    if (highest - _originY < earth - 0.25f && face(middle.x, middle.y, 0f).y <= highest - _originY + 0.01f) return;
                }
                var outward = (face(middle.x, middle.y, 0.5f) - face(middle.x, middle.y, 0f)).normalized;
                var centre = new Vector2(hub.x, hub.z);
                var own = Mathf.Min(0.999f, Hash(key, 21, _seed));
                int Vertex(Vector3 at, Vector3 normal, float height)
                {
                    part.Vertices.Add(at);
                    part.Normals.Add(normal.normalized);
                    part.Centres.Add(centre);
                    part.States.Add(new Vector2(height, own));
                    return part.Vertices.Count - 1;
                }
                // The rock is laid on by this height, so it must rise as the stone does.
                float Height(Vector3 at) => above == null ? at.y - earth : earth + at.y - hub.y;
                var n = shape.Count;
                var first = part.Vertices.Count;
                for (var i = 0; i < n; i++)
                {
                    var (p, corner) = shape[i];
                    var inward = middle - p;
                    var far = Mathf.Max(0.01f, inward.magnitude);
                    var edge = Mathf.Min(0.42f, worn * (0.028f + 0.045f * _rough * (0.4f + Hash(key, 30 + i, _seed))) / far * 1.4f);
                    var rim = face(p.x, p.y, corner ? 0f : -joint);
                    var q = p + inward * edge;
                    var top = face(q.x, q.y, lift + (0.01f + 0.03f * _rough) * (Hash(key, 40 + i, _seed) - 0.6f));
                    var away = (rim - hub).normalized;
                    Vertex(rim, 0.6f * outward + away, Height(rim));
                    Vertex(top, outward + 0.22f * away, Height(top));
                }
                var crown = Vertex(hub, outward, Height(hub));
                for (var i = 0; i < n; i++)
                {
                    int a = first + 2 * i, b = first + 2 * ((i + 1) % n);
                    RoadStones.Triangle(part, a, b, a + 1);
                    RoadStones.Triangle(part, a + 1, b, b + 1);
                    RoadStones.Triangle(part, a + 1, b + 1, crown);
                }
            }

            private static int Stones(Arch arch) => Mathf.Max(5, 2 * Mathf.RoundToInt(arch.Radius * Spread(arch) / 0.3f) + 1);

            // Half the angle an arch takes up of its circle.
            private static float Spread(Arch arch) => Mathf.Acos(Mathf.Clamp((arch.Radius - arch.Rise) / arch.Radius, -1f, 1f));

            // The dressed stones that make the edge of an arch.
            private void Ring(Arch arch, int side)
            {
                var shift = Skewed(side * _outer);
                var count = Stones(arch);
                var spread = Spread(arch);
                Vector3 Face(float s, float y, float outward) => At(s, side * (_outer + RING_PROUD + outward), y);
                Vector2 Point(float angle, float radius) => new(arch.Middle + shift + radius * Mathf.Sin(angle), arch.Centre + radius * Mathf.Cos(angle));
                for (var i = 0; i < count; i++)
                {
                    float a = Mathf.Lerp(-spread, spread, i / (float)count), b = Mathf.Lerp(-spread, spread, (i + 1f) / count);
                    var tall = arch.Ring * (i == count / 2 ? 1.18f : 1f + 0.12f * _rough * (Hash(i, 51, _seed) - 0.5f));
                    var shape = new List<(Vector2, bool)> { (Point(a, arch.Radius), true), (Point(b, arch.Radius), true), (Point(b, arch.Radius + tall), false), (Point(a, arch.Radius + tall), false) };
                    Stone(Face, shape, 0.012f * _rough * Hash(i, 52, _seed) + (i == count / 2 ? 0.02f : 0f), 100000 + 1000 * side + i + Mathf.RoundToInt(arch.Middle * 7f), ABOVE);
                    // Its upper side, back to the wall.
                    Vector3 Back(float t, float back, float outward)
                    {
                        var p = Point(Mathf.Lerp(a, b, t), arch.Radius + tall + outward);
                        return At(p.x, side * (_outer + RING_PROUD - JOINT - back), p.y);
                    }
                    Quad(_built.Whole, Back(0f, 0f, 0f), Back(1f, 0f, 0f), Back(1f, 0.07f, 0f), Back(0f, 0.07f, 0f), Back(0.5f, 0f, 1f) - Back(0.5f, 0f, 0f), 0.5f);
                }
            }

            // The underside of an arch, in rows along it that continue the joints of its edge.
            private void Vault(Arch arch)
            {
                var count = Stones(arch);
                var spread = Spread(arch);
                var half = _outer + RING_PROUD;
                Vector3 Face(float aside, float along, float outward)
                {
                    var angle = along / arch.Radius;
                    var radius = arch.Radius - outward;
                    return At(arch.Middle + Mathf.Clamp(aside, -_outer, _outer) * _bridge.Skew + radius * Mathf.Sin(angle), aside, arch.Centre + radius * Mathf.Cos(angle));
                }
                for (var i = 0; i < count; i++)
                    Course(Face, -half, half, Mathf.Lerp(-spread, spread, i / (float)count) * arch.Radius, Mathf.Lerp(-spread, spread, (i + 1f) / count) * arch.Radius, i, Mathf.RoundToInt(arch.Middle * 3f) + 300, 0.5f, 1.1f);
            }

            // A row of whole stones from corner to corner of the building.
            private void Course(Surface face, float from, float to, float low, float high, int row, int key, float least, float most)
            {
                var count = Mathf.Max(1, Mathf.RoundToInt((to - from) / (_size * 0.5f * (least + most))));
                float Place(int i) => i == 0 ? from : i == count ? to : Mathf.Lerp(from, to, (i + 0.5f * (row & 1) - 0.25f + 0.3f * (Hash(row * 64 + i, key, _seed + 14u) - 0.5f)) / count);
                for (var i = 0; i < count; i++)
                {
                    float a = Place(i), b = Place(i + 1);
                    var shape = new List<(Vector2, bool)> { (new Vector2(a, low), i == 0), (new Vector2(b, low), i + 1 == count), (new Vector2(b, high), i + 1 == count), (new Vector2(a, high), i == 0) };
                    Stone(face, shape, _rough * 0.03f * (Hash(row * 64 + i, key, _seed + 15u) - 0.4f), row * 64 + i + 7919 * key, ABOVE);
                }
            }

            // The side of a pier or a bank under an arch.
            private void PierFace(Arch arch, int way)
            {
                Vector3 Face(float aside, float y, float outward) => At(arch.Middle + way * (arch.Half - outward) + Skewed(aside), aside, y);
                for (var row = 0; row + 1 < _beds.Count && _beds[row] < _spring - 1e-3f; row++)
                    Course(Face, -_outer, _outer, _beds[row], _beds[row + 1], row, Mathf.RoundToInt(arch.Middle * 3f) + way + 500, 0.4f, 0.9f);
            }

            // The two ends of a wall, across its thickness.
            private void Ends(int side)
            {
                foreach (var way in new[] { -1, 1 })
                {
                    var at = way < 0 ? Begin : End;
                    var top = Level(at);
                    Vector3 Face(float aside, float y, float outward) => At(at + way * outward, side * aside, y);
                    for (var row = 0; row + 1 < _beds.Count && _beds[row] < top - 0.02f; row++)
                        Course(Face, _outer - _wall, _outer, _beds[row], Mathf.Min(top, _beds[row + 1]), row, 600 + way + 10 * side, 0.4f, 0.9f);
                }
            }

            // The top of a wall beside the deck and its inner side, which show where the parapet is gone or the ground is low.
            private void Ledge(int side)
            {
                Vector3 Face(float s, float aside, float outward) => At(s, side * aside, Level(s) + outward);
                Row(Face, Begin, End, _outer - _wall, _outer + 0.02f, null, null, 0, 670 + side, false, false, 0.4f, 0.9f);
                // Before and behind the deck its inner side stands free down to the ground.
                Vector3 Inside(float s, float y, float outward) => At(s, side * (_outer - _wall - outward), y);
                for (var row = 0; row < INNER_ROWS; row++)
                    foreach (var (from, to) in new[] { (Begin, _bridge.From), (_bridge.To, End) })
                    {
                        // In one level row each, the top one cut to the slope of the road.
                        var level = 0.5f * (Level(from) + Level(to));
                        float low = level - (row + 1) * INNER_ROW, high = row == 0 ? level + 1f : level - row * INNER_ROW;
                        Row(Inside, from, to, low, high, null, row == 0 ? Level : null, row, 680 + side + (from == Begin ? 0 : 5), false, false, 0.4f, 0.9f);
                    }
            }

            // The pointed end of a pier, which parts the river, and the sloping stones on its top.
            private void Cutwater(Arch before, Arch after, int side)
            {
                float a = before.Middle + before.Half, b = after.Middle - after.Half, wide = b - a;
                var reach = 0.75f * wide;
                var shift = Skewed(side * _outer);
                var nose = new Vector2(0.5f * (a + b) + Skewed(side * (_outer + reach)), side * (_outer + reach));
                var top = _spring + 0.3f;
                foreach (var way in new[] { -1, 1 })
                {
                    var edge = new Vector2((way < 0 ? a : b) + shift, side * _outer);
                    var along = nose - edge;
                    var length = along.magnitude;
                    along /= length;
                    var across = new Vector2(along.y, -along.x);
                    if (across.x * way < 0f) across = -across;
                    Vector3 Face(float t, float y, float outward)
                    {
                        var p = edge + along * t + across * outward;
                        return At(p.x, p.y, y);
                    }
                    for (var row = 0; row + 1 < _beds.Count && _beds[row] < top - 0.02f; row++)
                        Row(Face, 0f, length, _beds[row], _beds[row + 1], null, _ => top, row, 700 + way + 10 * side + Mathf.RoundToInt(a), true, true, 0.4f, 0.8f);
                    // The cap: from the edge of the pier and its nose up to the wall.
                    Vector3 p0 = At(edge.x, edge.y, top), p1 = At(nose.x, nose.y, top), p2 = At(0.5f * (a + b) + shift, side * _outer, top + 0.8f * wide);
                    var normal = Vector3.Cross(p1 - p0, p2 - p0).normalized;
                    if (normal.y < 0f) normal = -normal;
                    Vector3 Cap(float u, float v, float outward) => p0 + (p1 - p0) * u + (p2 - p0) * v + normal * outward;
                    var rows = Mathf.Max(2, Mathf.RoundToInt((p2 - 0.5f * (p0 + p1)).magnitude / (0.42f * _size)));
                    for (var row = 0; row < rows; row++)
                    {
                        float v0 = row / (float)rows, v1 = (row + 1f) / rows;
                        var shape = new List<(Vector2, bool)> { (new Vector2(0f, v0), true), (new Vector2(1f - v0, v0), true) };
                        if (row + 1 < rows) shape.Add((new Vector2(1f - v1, v1), true));
                        shape.Add((new Vector2(0f, v1), true));
                        // Shares of the cap's sides, not metres.
                        Stone(Cap, shape, 0.02f, 900 + 40 * row + way + 10 * side + Mathf.RoundToInt(a), ABOVE, worn: 1f / Mathf.Max(0.5f, length));
                    }
                }
            }

            // A run of long stones along the bridge, all with one cross-section: points aside (metres outwards from `line`) and up (from the
            // deck), from the inside round to the outside.
            private void Run(int side, float line, Vector2[] section, float from, float to, int key, Func<float, float> level, float shrink = 0.015f)
            {
                var middle = At(0.5f * (from + to), side * line, level(0.5f * (from + to)));
                if (middle.x < 0f || middle.x >= CHUNK || middle.z < 0f || middle.z >= CHUNK) return;
                var part = _built.Whole;
                var own = Mathf.Min(0.999f, Hash(key, 61, _seed));
                var centre = new Vector2(middle.x, middle.z);
                var heart = Vector2.zero;
                foreach (var p in section) heart += p / section.Length;
                var tilt = 0.02f * _rough * (Hash(key, 62, _seed) - 0.5f);
                var push = 0.025f * _rough * (Hash(key, 63, _seed) - 0.5f);
                var bevel = Mathf.Min(0.25f * (to - from), 0.03f);
                var first = part.Vertices.Count;
                var n = section.Length;
                for (var ring = 0; ring < 4; ring++)
                {
                    var s = ring == 0 ? from : ring == 1 ? from + bevel : ring == 2 ? to - bevel : to;
                    var end = ring == 0 || ring == 3;
                    for (var i = 0; i < n; i++)
                    {
                        var p = section[i];
                        var before = section[Mathf.Max(0, i - 1)];
                        var after = section[Mathf.Min(n - 1, i + 1)];
                        var way = new Vector2(-(after.y - before.y), after.x - before.x).normalized;   // out of the stone
                        if (Vector2.Dot(way, p - heart) < 0f) way = -way;
                        if (end) p = Vector2.MoveTowards(p, heart, shrink + JOINT);
                        else p += new Vector2(push, tilt * (ring == 1 ? 1f : -1f));
                        var at = At(s, side * (line + p.x), level(s) + p.y);
                        var normal = At(s, side * (line + p.x + way.x), level(s) + p.y + way.y) - at;
                        if (end) normal += (At(s + (ring == 0 ? -1f : 1f), side * line, 0f) - At(s, side * line, 0f)) * 0.8f;
                        part.Vertices.Add(at);
                        part.Normals.Add(normal.normalized);
                        part.Centres.Add(centre);
                        part.States.Add(new Vector2(ABOVE + p.y, own));
                    }
                }
                for (var ring = 0; ring < 3; ring++)
                    for (var i = 0; i + 1 < n; i++)
                    {
                        int a = first + ring * n + i, b = a + n;
                        RoadStones.Triangle(part, a, b, a + 1);
                        RoadStones.Triangle(part, a + 1, b, b + 1);
                    }
                // Its ends, seen where the next one is gone.
                foreach (var ring in new[] { 0, 3 })
                {
                    var face = part.Vertices.Count;
                    var out3 = (At(ring == 0 ? from - 0.5f : to + 0.5f, 0f, 0f) - At(ring == 0 ? from : to, 0f, 0f)).normalized;
                    for (var i = 0; i < n; i++)
                    {
                        part.Vertices.Add(part.Vertices[first + ring * n + i]);
                        part.Normals.Add(out3);
                        part.Centres.Add(centre);
                        part.States.Add(part.States[first + ring * n + i]);
                    }
                    for (var i = 1; i + 1 < n; i++) RoadStones.Triangle(part, face, face + i, face + i + 1);
                }
            }

            private List<float> Lengths(float from, float to, float least, float most, int key)
            {
                var at = new List<float> { from };
                for (var i = 0; ; i++)
                {
                    var next = at[at.Count - 1] + Mathf.Lerp(least, most, Hash(i, key, _seed + 16u));
                    if (next > to - 0.6f * least) break;
                    at.Add(next);
                }
                at.Add(to);
                return at;
            }

            // The band of stones at the height of the deck.
            private void String(int side)
            {
                var section = new[]
                {
                    new Vector2(-0.05f, 0f), new Vector2(STRING_PROUD - 0.03f, 0f), new Vector2(STRING_PROUD, -0.03f),
                    new Vector2(STRING_PROUD, 0.03f - STRING_HEIGHT), new Vector2(STRING_PROUD - 0.04f, -STRING_HEIGHT), new Vector2(-0.05f, -STRING_HEIGHT)
                };
                var at = Lengths(Begin, End, 0.6f, 1.1f, 70 + side);
                for (var i = 0; i + 1 < at.Count; i++)
                    if (Hash(i, 71 + side, _seed) > 0.2f * _road.Disrepair) Run(side, _outer, section, at[i], at[i + 1], 2000 + 100 * side + i, Level);
            }

            // How much of the parapet still stands at a place, 0..1.
            private float Standing(float s, int side)
            {
                if (!_old) return 1f;
                var kept = TerrainTileDetail.Noise(s / 3.1f, side * 7.7f, _seed + 17u) * 0.75f + TerrainTileDetail.Noise(s / 0.9f, side * 3.1f, _seed + 18u) * 0.25f;
                // Its ends have lasted best.
                var end = Mathf.Clamp01(1f - Mathf.Min(s - Begin, End - s) / 3f);
                return Mathf.Clamp01(1.9f * (kept + 0.25f * end) - 1.15f * _road.Disrepair + 0.35f);
            }

            private void Parapet(int side)
            {
                var beds = _path ? Array.Empty<float>() : _rural ? new[] { 0f, 0.26f } : new[] { 0f, 0.29f, 0.56f, 0.8f };
                var inner = _outer - _wall;
                var middle = inner + 0.5f * _wall;
                var half = 0.5f * _wall;
                // The heavy stones it ends in.
                var post = _rural ? 0f : 0.55f;
                float from = Begin + post, to = End - post;
                for (var row = 0; row + 1 < beds.Length; row++)
                {
                    var at = Lengths(from, to, _rural ? 0.35f : 0.4f, _rural ? 0.7f : 0.85f, 80 + side + 10 * row);
                    float low = row == 0 ? -0.25f : beds[row] - 0.01f, high = beds[row + 1];
                    const float CHAMFER = 0.02f;
                    var section = new[]
                    {
                        new Vector2(-half + CHAMFER, low), new Vector2(-half, low + CHAMFER), new Vector2(-half, high - CHAMFER), new Vector2(-half + CHAMFER, high),
                        new Vector2(half - CHAMFER, high), new Vector2(half, high - CHAMFER), new Vector2(half, low + CHAMFER), new Vector2(half - CHAMFER, low)
                    };
                    for (var i = 0; i + 1 < at.Count; i++)
                    {
                        var s = 0.5f * (at[i] + at[i + 1]);
                        if (Standing(s, side) * beds[beds.Length - 1] < high - 0.05f) continue;
                        Run(side, middle, section, at[i], at[i + 1], 3000 + 1000 * row + 300 * side + i, Level);
                    }
                }
                var top = beds.Length > 0 ? beds[beds.Length - 1] : -0.04f;
                var tall = COPING_HEIGHT * (_rural ? 1.15f : 1f);
                var wide = half + (_rural ? 0.01f : COPING_PROUD);
                var coping = new[]
                {
                    new Vector2(-half + 0.02f, top - 0.005f), new Vector2(-wide, top), new Vector2(-wide, top + 0.6f * tall), new Vector2(-0.6f * wide, top + 0.93f * tall), new Vector2(0f, top + tall),
                    new Vector2(0.6f * wide, top + 0.93f * tall), new Vector2(wide, top + 0.6f * tall), new Vector2(wide, top), new Vector2(half - 0.02f, top - 0.005f)
                };
                var stones = Lengths(from, to, _rural ? 0.35f : 0.65f, _rural ? 0.75f : 1.1f, 95 + side);
                for (var i = 0; i + 1 < stones.Count; i++)
                    if (Standing(0.5f * (stones[i] + stones[i + 1]), side) >= 0.98f && Hash(i, 97 + side, _seed) > 0.35f * Mathf.Max(0f, _road.Disrepair - 0.2f) * (_rural ? 0.4f : 1f))
                        Run(side, middle, coping, stones[i], stones[i + 1], 8000 + 300 * side + i, Level);
                if (post <= 0f) return;
                foreach (var s in new[] { Begin, End - post })
                {
                    var thick = half + 0.07f;
                    var tallest = _old ? 0.75f : 0.98f;
                    float[] parts = { -0.25f, 0.5f * tallest, tallest };
                    for (var i = 0; i + 1 < parts.Length; i++)
                        Run(side, middle, new[]
                        {
                            new Vector2(-thick, parts[i]), new Vector2(-thick, parts[i + 1] - 0.03f), new Vector2(-thick + 0.03f, parts[i + 1]), new Vector2(thick - 0.03f, parts[i + 1]),
                            new Vector2(thick, parts[i + 1] - 0.03f), new Vector2(thick, parts[i])
                        }, s, s + post, 9000 + 100 * side + i + Mathf.RoundToInt(s), Level);
                    if (_old) continue;
                    Run(side, middle, new[]
                    {
                        new Vector2(-thick, tallest), new Vector2(-thick - 0.05f, tallest + 0.03f), new Vector2(-thick - 0.05f, tallest + 0.1f), new Vector2(0f, tallest + 0.27f),
                        new Vector2(thick + 0.05f, tallest + 0.1f), new Vector2(thick + 0.05f, tallest + 0.03f), new Vector2(thick, tallest)
                    }, s - 0.05f, s + post + 0.05f, 9500 + 100 * side + Mathf.RoundToInt(s), Level);
                }
            }

            // The world Y of the deck beside the middle of the road: it is crowned as the road is.
            private float Surface(float s, float aside)
            {
                var middle = Mathf.Clamp(s, 0f, _section.Length);
                return Level(s) + _section.SurfaceY(middle, aside) - _section.Level(middle);
            }

            // Paving stones in rows across the deck. On a rural bridge earth lies over most of them.
            private void Deck()
            {
                var rows = Lengths(_bridge.From, _bridge.To, _old ? 0.5f : 0.3f, _old ? 0.85f : 0.48f, 110);
                var half = _outer - _wall + 0.02f;
                var worn = _road.Disrepair;
                Vector3 Face(float s, float aside, float outward) => At(s, aside, Surface(s, aside) + outward);
                // The step at each end, seen where the road has sunk below the deck.
                foreach (var way in new[] { -1, 1 })
                {
                    var end = way < 0 ? _bridge.From : _bridge.To;
                    Vector3 Step(float aside, float y, float outward) => At(end + way * outward, aside, y);
                    Row(Step, -half, half, Level(end) - 0.5f, Level(end) + 0.2f, null, aside => Surface(end, aside), 0, 650 + way, false, false, 0.5f, 1f);
                }
                for (var row = 0; row + 1 < rows.Count; row++)
                {
                    var across = new List<float> { -half };
                    for (var i = 0; ; i++)
                    {
                        var next = across[across.Count - 1] + Mathf.Lerp(_old ? 0.5f : 0.28f, _old ? 1.1f : 0.6f, Hash(row * 64 + i, 111, _seed)) * (i == 0 && row % 2 == 0 ? 0.6f : 1f);
                        if (next > half - 0.2f) break;
                        across.Add(next);
                    }
                    across.Add(half);
                    for (var i = 0; i + 1 < across.Count; i++)
                    {
                        float a = across[i], b = across[i + 1], s = 0.5f * (rows[row] + rows[row + 1]);
                        var key = 20000 + row * 64 + i;
                        // Wheels keep two tracks clear of earth.
                        var track = _road.Gauge > 0.1f ? Mathf.Exp(-Square((Mathf.Abs(0.5f * (a + b)) - 0.5f * _road.Gauge) / 0.3f)) : Mathf.Exp(-Square(0.5f * (a + b) / 0.4f));
                        var patch = TerrainTileDetail.Noise(s / 1.7f, a / 1.3f, _seed + 19u);
                        var earth = _rural ? 0.045f - 0.03f * track + 0.03f * (patch - 0.5f) : 0.05f * worn * (patch - 0.35f) * (1f - 0.7f * track);
                        var lift = 0.012f * (Hash(key, 23, _seed) - 0.5f) - 0.02f * track * _road.Wear.Ruts;
                        if (Hash(key, 24, _seed) < 0.22f * _road.Wear.SurfaceLoss) (lift, earth) = (-0.03f, 0.05f);
                        var shape = new List<(Vector2, bool)> { (new Vector2(rows[row], a), false), (new Vector2(rows[row + 1], a), false), (new Vector2(rows[row + 1], b), false), (new Vector2(rows[row], b), false) };
                        Stone(Face, shape, lift, key, Mathf.Clamp(0.05f - earth, -0.01f, 0.1f), 0.025f, 0.8f);
                    }
                }
            }

            // Great slabs from pier to pier, for a footpath or where there is no height for arches.
            private void Slabs()
            {
                _hump = 0f;
                _size = 1f;
                float from = _bridge.From + 0.5f, to = _bridge.To - 0.5f;
                var count = Mathf.Max(1, Mathf.RoundToInt((to - from) / SLAB_SPAN));
                var half = _outer - _wall + 0.05f;
                var beside = Mathf.Max(1, Mathf.RoundToInt(2f * half / 1.5f));
                float Pier(int i) => Mathf.Lerp(from, to, i / (float)count) + (i == 0 || i == count ? 0f : 0.5f * (Hash(i, 130, _seed) - 0.5f));
                float Top(float s) => _section.Level(s) + 0.03f;
                for (var i = 0; i < count; i++)
                    for (var j = 0; j < beside; j++)
                    {
                        var key = 30000 + i * 16 + j;
                        float a = Mathf.Lerp(-half, half, j / (float)beside) + 0.02f, b = Mathf.Lerp(-half, half, (j + 1f) / beside) - 0.02f;
                        a += j == 0 ? 0.25f * (Hash(key, 131, _seed) - 0.5f) : 0f;
                        b += j + 1 == beside ? 0.25f * (Hash(key, 132, _seed) - 0.5f) : 0f;
                        var lift = 0.05f * (Hash(key, 133, _seed) - 0.5f);
                        var thick = SLAB_THICKNESS * Mathf.Lerp(0.85f, 1.15f, Hash(key, 134, _seed));
                        Slab(Pier(i) + 0.015f, Pier(i + 1) - 0.015f, a, b, s => Top(s) + lift, thick, key);
                    }
                // The piers: big stones laid dry.
                for (var i = 0; i <= count; i++)
                {
                    var s = Pier(i);
                    var wide = 0.45f + 0.1f * Hash(i, 135, _seed);
                    var y = Top(s) - 0.85f * SLAB_THICKNESS;
                    var foot = Mathf.Min(_bridge.Water - _bridge.Depth, Ground(At(s, 0f, 0f)) + _originY) - 0.4f;
                    for (var row = 0; y > foot && row < 40; row++)
                    {
                        var tall = Mathf.Lerp(0.24f, 0.42f, Hash(i * 64 + row, 136, _seed));
                        var parts = Mathf.Max(1, beside + (row & 1));
                        for (var j = 0; j < parts; j++)
                        {
                            var key = 40000 + i * 1024 + row * 16 + j;
                            float a = Mathf.Lerp(-half - 0.1f, half + 0.1f, j / (float)parts), b = Mathf.Lerp(-half - 0.1f, half + 0.1f, (j + 1f) / parts);
                            var out1 = wide + 0.02f * row + 0.12f * (Hash(key, 137, _seed) - 0.5f);
                            var under = y;
                            Slab(s - out1, s + out1, a + 0.01f, b - 0.01f, _ => under, tall + 0.02f, key);
                        }
                        y -= tall;
                    }
                }
            }

            // One great rough stone, given by its sides along and beside the road, its top and its thickness.
            private void Slab(float from, float to, float a, float b, Func<float, float> top, float thick, int key)
            {
                // Eight corners seen from above, none quite where it should be.
                var outline = new List<Vector2>();
                var plan = new[] { new Vector2(0.08f, 0f), new Vector2(0.5f, 0f), new Vector2(0.92f, 0f), new Vector2(1f, 0.14f), new Vector2(1f, 0.86f), new Vector2(0.92f, 1f), new Vector2(0.5f, 1f), new Vector2(0.08f, 1f), new Vector2(0f, 0.86f), new Vector2(0f, 0.14f) };
                for (var i = 0; i < plan.Length; i++)
                    outline.Add(new Vector2(Mathf.Lerp(from, to, plan[i].x) + 0.05f * (Hash(key, 140 + i, _seed) - 0.5f), Mathf.Lerp(a, b, plan[i].y) + 0.1f * (Hash(key, 155 + i, _seed) - 0.5f)));
                var middle = new Vector2(0.5f * (from + to), 0.5f * (a + b));
                float Shift(Vector2 p) => p.x + Skewed(p.y);
                foreach (var part in new[] { _built.Whole, _built.Plain })
                {
                    var heart = At(Shift(middle), middle.y, top(middle.x));
                    if (heart.x < 0f || heart.x >= CHUNK || heart.z < 0f || heart.z >= CHUNK) return;
                    var own = Mathf.Min(0.999f, Hash(key, 170, _seed));
                    int Vertex(Vector2 p, float y, Vector3 normal)
                    {
                        part.Vertices.Add(At(Shift(p), p.y, y));
                        part.Normals.Add(normal.normalized);
                        part.Centres.Add(new Vector2(heart.x, heart.z));
                        part.States.Add(new Vector2(ABOVE + y - top(middle.x), own));
                        return part.Vertices.Count - 1;
                    }
                    var n = outline.Count;
                    var first = part.Vertices.Count;
                    // Rings: under it, its lower and upper edge, and its worn top.
                    var rings = new[] { (0.12f, -thick, -0.7f), (0f, -0.8f * thick, -0.1f), (0f, -0.22f * thick, 0.35f), (0.1f, 0f, 2.2f) };
                    foreach (var (inset, y, up) in rings)
                        for (var i = 0; i < n; i++)
                        {
                            var p = Vector2.MoveTowards(outline[i], middle, inset * (0.6f + 0.8f * Hash(key, 180 + i, _seed)));
                            var away = At(Shift(outline[i]), outline[i].y, 0f) - At(Shift(middle), middle.y, 0f);
                            Vertex(p, top(p.x) + y + 0.025f * (Hash(key, 200 + i, _seed) - 0.5f), away.normalized + up * Vector3.up);
                        }
                    for (var ring = 0; ring + 1 < rings.Length; ring++)
                        for (var i = 0; i < n; i++)
                        {
                            int p = first + ring * n + i, q = first + ring * n + (i + 1) % n;
                            RoadStones.Triangle(part, p, q, p + n);
                            RoadStones.Triangle(part, p + n, q, q + n);
                        }
                    int crown = Vertex(middle, top(middle.x) + 0.015f, Vector3.up), belly = Vertex(middle, top(middle.x) - thick, Vector3.down);
                    for (var i = 0; i < n; i++)
                    {
                        RoadStones.Triangle(part, first + 3 * n + i, first + 3 * n + (i + 1) % n, crown);
                        RoadStones.Triangle(part, first + i, first + (i + 1) % n, belly);
                    }
                }
            }

            // The bridge without its stones: for far off, and to stand on.
            private void Plain()
            {
                const float STEP = 0.75f;
                var part = _built.Plain;
                // One middle for all of it, so that the rock runs on from wall to wall.
                Vector3? heart = At(0.5f * (Begin + End), 0f, Level(0.5f * (Begin + End)));
                var high = _path ? 0.1f : _rural ? 0.42f : 0.95f;
                float inner = _outer - _wall;
                void Add(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outward) => Quad(part, a, b, c, d, outward, 0.5f, heart);
                var count = Mathf.CeilToInt((End - Begin) / STEP);
                for (var i = 0; i < count; i++)
                {
                    float s = Mathf.Lerp(Begin, End, i / (float)count), t = Mathf.Lerp(Begin, End, (i + 1f) / count);
                    if (t > _bridge.From && s < _bridge.To)
                        for (var j = 0; j < 4; j++)
                        {
                            float a = Mathf.Lerp(-inner, inner, j / 4f), b = Mathf.Lerp(-inner, inner, (j + 1f) / 4f);
                            float s0 = Mathf.Max(s, _bridge.From), t0 = Mathf.Min(t, _bridge.To);
                            Add(At(s0, a, Surface(s0, a)), At(t0, a, Surface(t0, a)), At(t0, b, Surface(t0, b)), At(s0, b, Surface(s0, b)), Vector3.up);
                        }
                    foreach (var side in new[] { -1, 1 })
                    {
                        var out3 = At(s, side * (_outer + 1f), 0f) - At(s, side * _outer, 0f);
                        var tall = high * (_old ? Mathf.Round(3f * Standing(0.5f * (s + t), side)) / 3f : 1f);
                        float y0 = Level(s) + tall, y1 = Level(t) + tall;
                        if (tall > 0.05f)
                        {
                            Add(At(s, side * inner, Level(s) - 0.1f), At(t, side * inner, Level(t) - 0.1f), At(t, side * inner, y1), At(s, side * inner, y0), -out3);
                            Add(At(s, side * inner, y0), At(t, side * inner, y1), At(t, side * _outer, y1), At(s, side * _outer, y0), Vector3.up);
                        }
                        // The wall, down to the ground or the arch, in narrow strips where it is cut.
                        const int STRIPS = 3;
                        var shift = Skewed(side * _outer);
                        for (var k = 0; k < STRIPS; k++)
                        {
                            float a = Mathf.Lerp(s, t, k / (float)STRIPS), b = Mathf.Lerp(s, t, (k + 1f) / STRIPS);
                            float Low(float at)
                            {
                                foreach (var arch in _arches)
                                {
                                    var off = at - shift - arch.Middle;
                                    if (Mathf.Abs(off) < arch.Half) return arch.Centre + Mathf.Sqrt(arch.Radius * arch.Radius - off * off);
                                }
                                return _foot;
                            }
                            Add(At(a, side * _outer, Low(a)), At(b, side * _outer, Low(b)), At(b, side * _outer, Level(b) + tall), At(a, side * _outer, Level(a) + tall), out3);
                        }
                    }
                }
                foreach (var arch in _arches)
                {
                    const int STEPS = 10;
                    var spread = Spread(arch);
                    Vector3 Under(float angle, float aside) => At(arch.Middle + Skewed(aside) + arch.Radius * Mathf.Sin(angle), aside, arch.Centre + arch.Radius * Mathf.Cos(angle));
                    for (var i = 0; i < STEPS; i++)
                    {
                        float a = Mathf.Lerp(-spread, spread, i / (float)STEPS), b = Mathf.Lerp(-spread, spread, (i + 1f) / STEPS);
                        Add(Under(a, -_outer), Under(b, -_outer), Under(b, _outer), Under(a, _outer), Vector3.down + 0.1f * (At(arch.Middle, 0f, 0f) - Under(a, 0f)));
                    }
                    foreach (var way in new[] { -1, 1 })
                    {
                        var s = arch.Middle + way * arch.Half;
                        Add(At(s + Skewed(-_outer), -_outer, _foot), At(s + Skewed(_outer), _outer, _foot), At(s + Skewed(_outer), _outer, _spring), At(s + Skewed(-_outer), -_outer, _spring), At(arch.Middle, 0f, 0f) - At(s, 0f, 0f));
                    }
                }
                for (var i = 0; i + 1 < _arches.Count; i++)
                    foreach (var side in new[] { -1, 1 })
                    {
                        float a = _arches[i].Middle + _arches[i].Half, b = _arches[i + 1].Middle - _arches[i + 1].Half, m = 0.5f * (a + b), reach = _outer + 0.75f * (b - a), top = _spring + 0.3f;
                        Vector3 Edge(float s, float y) => At(s + Skewed(side * _outer), side * _outer, y);
                        Vector3 Nose(float y) => At(m + Skewed(side * reach), side * reach, y);
                        var out3 = Nose(0f) - Edge(m, 0f);
                        foreach (var s in new[] { a, b })
                        {
                            Add(Edge(s, _foot), Nose(_foot), Nose(top), Edge(s, top), out3 + 2f * (Edge(s, 0f) - Edge(m, 0f)));
                            Add(Edge(s, top), Nose(top), Edge(m, top + 0.8f * (b - a)), Edge(m, top + 0.8f * (b - a)), Vector3.up + out3);
                        }
                    }
            }

            // A flat quad, a-b-c-d going round it, on the tile its middle is on.
            private void Quad(RoadStones.Part part, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outward, float own, Vector3? heart = null)
            {
                var middle = 0.25f * (a + b + c + d);
                if (middle.x < 0f || middle.x >= CHUNK || middle.z < 0f || middle.z >= CHUNK) return;
                var normal = Vector3.Cross(c - a, d - b);
                if (normal.sqrMagnitude < 1e-10f) return;
                normal.Normalize();
                if (Vector3.Dot(normal, outward) < 0f) normal = -normal;
                var first = part.Vertices.Count;
                var from = heart ?? middle;
                foreach (var corner in new[] { a, b, c, d })
                {
                    part.Vertices.Add(corner);
                    part.Normals.Add(normal);
                    part.Centres.Add(new Vector2(from.x, from.z));
                    part.States.Add(new Vector2(ABOVE + corner.y - from.y, own));
                }
                RoadStones.Triangle(part, first, first + 1, first + 2);
                RoadStones.Triangle(part, first, first + 2, first + 3);
            }

            private static float Square(float t) => t * t;
        }

        // A number 0..1 that is always the same for the same stone, use and seed.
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
