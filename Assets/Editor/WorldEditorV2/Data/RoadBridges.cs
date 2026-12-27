using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The bridges that carry roads over rivers: simple meshes of a thousand triangles or so, on which Ninth Age/Masonry draws every
    /// stone (RoadMasonry). Paved and rural roads cross on stone arches: walls that reach down into the banks, piers with a cutwater
    /// up and down the river, and a deck that rises gently to its middle. The arches lie along the river, however the road crosses it.
    /// A maintained bridge has parapets with a coping; an old one has lost much of them; a rural one has a low wall. A footpath, and
    /// any road too close to the water for arches, crosses on great slabs laid from pier to pier. Everything is counted along the
    /// road, so tiles meet without a seam, and the same roads, rivers and ground always give the same bridge.
    /// </summary>
    internal static class RoadBridges
    {
        internal const float CULL_METRES = 700f;

        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const float STEP = 2.5f;                // metres along the bridge between the corners of its walls and deck
        private const int ARCH_STEPS = 10;              // flat pieces an arch is made of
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
        private const float RING_PROUD = 0.06f, STRING_PROUD = 0.1f, STRING_HEIGHT = 0.2f;   // metres they stand out of the wall
        private const float COPING_HEIGHT = 0.18f, COPING_PROUD = 0.06f;
        private const float POST = 0.55f, POST_PROUD = 0.07f;             // length of the heavy ends of a parapet
        private const float BROKEN_STEP = 0.9f, COURSE = 0.27f;           // lengths and heights in which an old parapet is broken away
        private const float LIFT = 0.05f;               // metres a deck lies above the road before it
        internal const float LEAD = 0.5f;               // metres the deck reaches into the ground past the walls
        private const float ROW = 0.8f;                 // metres between the corners of the road on the deck, where it leaves the ground
        private const float EDGE = 0.3f;                // metres from the road on such a deck down to the slabs that carry it
        private const float OPEN_VERGE = 0.27f;         // metres of deck beside the road where there are no parapets, for its kerbs
        private const float SLAB_THICKNESS = 0.36f, SLAB_SPAN = 2.7f;      // of a bridge of slabs: how thick they are, and metres from pier to pier
        private const float SLAB_CLEARANCE = 2.6f;      // a footpath higher above the water than this crosses on arches too

        /// <summary>One bridge, or the part of it on a tile. Tile space, metres.</summary>
        internal sealed class Bridge
        {
            internal string Name;
            internal readonly List<Vector3> Vertices = new();
            internal readonly List<Vector3> Normals = new();
            internal readonly List<Vector4> Tangents = new();
            internal readonly List<Vector4> Places = new();     // place in the picture of stonework (x, y), and metres the picture covers across and up (z, w)
            internal readonly List<Vector4> Stones = new();     // which picture, metres from its lowest to its highest, how overgrown 0..1, how many stones are gone 0..1
            internal readonly List<Vector3> Soils = new();      // metres above the ground, metres above the water, earth lying on it 0..1
            internal readonly List<Vector2> Middles = new();    // the bridge's middle (X, Z), whose rock it is built of
            internal readonly List<int> Triangles = new();
            // The road on its deck, on the same vertices, which here hold for Ninth Age/Road Deck: Tangents = which way is left of the road;
            // Places = metres left of the road's middle, metres to its mapped edge, half its gauge, what it is made of (RoadPaint);
            // Stones = its wear (RoadPaint); Soils = metres (X, Z) to the place on the bank whose plants grow on it.
            internal readonly List<int> RoadTriangles = new();
        }

        /// <summary>The surface on which a bridge carries its road. It begins and ends on the banks, a little below the ground.</summary>
        internal sealed class Deck
        {
            internal int RoadID;
            internal float From, To;                        // metres along the road
            internal bool Arched;                           // between parapets, else on slabs with open sides
            internal Func<float, float, float> Height;      // world Y at metres along the road and aside of its middle
        }

        /// <summary>The decks of <paramref name="road"/>'s bridges. A path that crosses on bare slabs has none.</summary>
        internal static List<Deck> Decks(Road road, IReadOnlyList<RoadBridge> bridges, Func<float, float, float> ground)
        {
            var decks = new List<Deck>();
            if (bridges == null) return decks;
            foreach (var bridge in bridges)
            {
                if (bridge.RoadID != road.ID) continue;
                var deck = new Mason(road, bridge, null, Vector2.zero, 0f, ground).Carriageway();
                if (deck != null) decks.Add(deck);
            }
            return decks;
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
                    if (one.Triangles.Count + one.RoadTriangles.Count > 0) built.Add(one);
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

            // Half the angle it takes up of its circle.
            internal float Spread => Mathf.Acos(Mathf.Clamp((Radius - Rise) / Radius, -1f, 1f));

            // Metres from its middle, and the world Y of its underside, at one of the ends of its flat pieces.
            internal Vector2 Point(int step, float radius)
            {
                var angle = Mathf.Lerp(-Spread, Spread, step / (float)ARCH_STEPS);
                return new Vector2(radius * Mathf.Sin(angle), Centre + radius * Mathf.Cos(angle));
            }
        }

        // How a face is drawn: which picture, the metres it covers across and up, and how far its stones stand out.
        private struct Look
        {
            internal int Picture;
            internal float Wide, High, Relief, Earth;
        }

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
            private readonly bool _old, _rural, _path;
            private readonly float _outer;                  // metres from the middle of the road to the outside of the walls
            private readonly float _wall;                   // thickness of a parapet
            private readonly float _loss;                   // share of the stones that are gone
            private readonly Look _face;
            private readonly bool _arched;
            private float _hump, _spring, _foot;

            internal Mason(Road road, RoadBridge bridge, Bridge built, Vector2 min, float originY, Func<float, float, float> ground)
            {
                (_road, _bridge, _built, _min, _originY, _ground) = (road, bridge, built, min, originY, ground);
                _section = new TerrainTileRoadMesh.Section(road);
                _seed = (uint)road.Seed + 5000u + (uint)Mathf.RoundToInt(bridge.From);
                _old = road.Kind == RoadKind.AncientRoad;
                _path = road.Kind == RoadKind.DirtPath;
                _rural = road.Kind == RoadKind.RuralRoad || _path;
                _wall = _path ? 0.25f : _rural ? 0.34f : 0.42f;
                _outer = _section.Half(0.5f * (bridge.From + bridge.To)) + GAP + _wall;
                _loss = 0.06f * road.Disrepair * road.Disrepair;
                // Dressed stone lies flatter than rubble.
                var size = RoadMasonry.TILE * (_rural ? 0.85f : 1.05f);
                _face = new Look { Picture = RoadMasonry.COURSED, Wide = size, High = size, Relief = Mathf.Lerp(0.035f, 0.075f, _rural ? 0.6f + 0.4f * road.Disrepair : road.Disrepair) };
                _arched = !(_path && _bridge.Clearance < SLAB_CLEARANCE) && Plan();
                if (!_arched) _hump = 0f;
            }

            internal void Work()
            {
                if (!_arched)
                {
                    Slabs();
                    if (!_path) Carry();
                    return;
                }
                Depths();
                foreach (var side in new[] { -1, 1 })
                {
                    Wall(side);
                    foreach (var arch in _arches) Ring(arch, side);
                    for (var i = 0; i + 1 < _arches.Count; i++) Cutwater(_arches[i], _arches[i + 1], side);
                    if (!_rural) String(side);
                    if (_old) Broken(side);
                    else Parapet(side);
                    if (!_rural) foreach (var s in new[] { Begin - POST_PROUD, End + POST_PROUD - POST }) Post(side, s);
                }
                foreach (var arch in _arches) Vault(arch);
                Carry();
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
                    float Middle(int i) => middle + (i - 0.5f * (count - 1)) * (span + pier);
                    float Room(int i) => Level(Middle(i)) - ring - FILL - _spring;
                    // The deck rises as far as the lowest arch needs, and always a little.
                    for (var share = 0.35f; share <= 1.001f; share += 0.13f)
                    {
                        _hump = share * steepest;
                        var lowest = float.MaxValue;
                        for (var i = 0; i < count; i++) lowest = Mathf.Min(lowest, Room(i));
                        if (lowest < LEAST_RISE * span) continue;
                        // High above the water the piers are tall and the arches half circles.
                        _spring = Mathf.Max(_spring, _spring + lowest - 0.5f * span);
                        for (var i = 0; i < count; i++)
                        {
                            var rise = Mathf.Min(Room(i), 0.5f * span);
                            var radius = (0.25f * span * span + rise * rise) / (2f * rise);
                            _arches.Add(new Arch { Middle = Middle(i), Half = 0.5f * span, Rise = rise, Radius = radius, Centre = _spring + rise - radius, Ring = ring });
                        }
                        return true;
                    }
                }
                return false;
            }

            // How deep the walls go.
            private void Depths()
            {
                _foot = _bridge.Water - _bridge.Depth - FOOT;
                for (var s = Begin; s <= End; s += 1f)
                    foreach (var side in new[] { -1f, 1f }) _foot = Mathf.Min(_foot, Ground(At(s, side * _outer, 0f)) - FOOT);
                _foot = Mathf.Max(_foot, _spring - 30f);
            }

            private float Begin => _bridge.From - WING;
            private float End => _bridge.To + WING;

            // Metres along the road by which something lies further on beside the middle of the road: the bridge follows the river.
            private float Skewed(float aside) => _bridge.Skew * aside;

            // The world Y of the deck in the middle of the road: the road's own, and a rise that begins and ends level with it.
            private float Level(float s)
            {
                var t = Mathf.Clamp01((s - _bridge.From) / Mathf.Max(0.1f, _bridge.To - _bridge.From));
                var rise = Mathf.Sin(Mathf.PI * t);
                // It is a little higher than the road before it, so that no ground comes through.
                var lift = _path && !_arched ? 0f : LIFT * Mathf.SmoothStep(0f, 1f, Mathf.Min(s - Begin, End - s) / WING);
                return _section.Level(Mathf.Clamp(s, 0f, _section.Length)) + _hump * rise * rise + lift;
            }

            // The same beside the middle of the road: it is crowned as the road is.
            private float Surface(float s, float aside)
            {
                var on = Mathf.Clamp(s, 0f, _section.Length);
                return Level(s) + _section.SurfaceY(on, aside) - _section.Level(on);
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

            // The world Y of the ground.
            private float Ground(Vector3 at) => _ground(at.x + _min.x, at.z + _min.y);

            // Places along the bridge from one to another, STEP metres apart or a little less, and at the ends of the deck.
            private List<float> Along(float from, float to)
            {
                var places = new List<float> { from };
                foreach (var end in new[] { _bridge.From, _bridge.To, to })
                {
                    var last = places[places.Count - 1];
                    if (end <= last + 0.05f || end > to + 1e-3f) continue;
                    var count = Mathf.CeilToInt((end - last) / STEP);
                    for (var i = 1; i <= count; i++) places.Add(Mathf.Lerp(last, end, i / (float)count));
                }
                return places;
            }

            // The outside of the wall, from its foot or the arches to the deck, and on up to the top of a parapet that is whole.
            private void Wall(int side)
            {
                var shift = Skewed(side * _outer);
                var places = new List<(float S, float Low)>();
                void Bank(float from, float to)
                {
                    foreach (var s in Along(from, to)) places.Add((s, _foot));
                }
                var last = Begin;
                foreach (var arch in _arches)
                {
                    Bank(last, arch.Middle - arch.Half + shift);
                    for (var i = 0; i <= ARCH_STEPS; i++)
                    {
                        var p = arch.Point(i, arch.Radius);
                        places.Add((arch.Middle + shift + p.x, p.y));
                    }
                    last = arch.Middle + arch.Half + shift;
                }
                Bank(last, End);
                var tall = _old ? 0f : Tall;
                for (var i = 0; i + 1 < places.Count; i++)
                {
                    var (s, low) = places[i];
                    var (t, next) = places[i + 1];
                    if (t - s < 1e-3f) continue;
                    var outward = At(s, side * (_outer + 1f), 0f) - At(s, side * _outer, 0f);
                    float top = Level(s) + tall, after = Level(t) + tall;
                    Quad(_face, outward, (At(s, side * _outer, low), s, low - _spring), (At(t, side * _outer, next), t, next - _spring),
                        (At(t, side * _outer, after), t, after - _spring), (At(s, side * _outer, top), s, top - _spring));
                }
                // Its two ends, across its thickness.
                foreach (var way in new[] { -1, 1 })
                {
                    var s = way < 0 ? Begin : End;
                    float top = Level(s) + tall, inner = _outer - _wall;
                    Quad(_face, At(s + way, 0f, 0f) - At(s, 0f, 0f), (At(s, side * inner, _foot), 0f, _foot - _spring), (At(s, side * _outer, _foot), _wall, _foot - _spring),
                        (At(s, side * _outer, top), _wall, top - _spring), (At(s, side * inner, top), 0f, top - _spring));
                }
            }

            // Height of a whole parapet without its coping.
            private float Tall => _path ? 0f : _rural ? 0.28f : 0.8f;

            // A strip along the bridge: one flat face per step for each side of its cross-section, which is given as metres outwards from
            // `line` and up from the deck, from the inside round to the outside. The picture goes once over the whole section.
            private void Run(int side, float line, Vector2[] section, float from, float to, float stone, int key, bool ends)
            {
                var round = 0f;
                for (var i = 0; i + 1 < section.Length; i++) round += Vector2.Distance(section[i], section[i + 1]);
                var look = Row(round, stone, false, 0.03f);
                var row = RowOf(key, false);
                var heart = Vector2.zero;
                foreach (var p in section) heart += p / section.Length;
                var along = Along(from, to);
                for (var i = 0; i + 1 < along.Count; i++)
                {
                    float s = along[i], t = along[i + 1], done = row * round;
                    for (var j = 0; j + 1 < section.Length; j++)
                    {
                        Vector2 a = section[j], b = section[j + 1];
                        var next = done + Vector2.Distance(a, b);
                        var middle = 0.5f * (a + b);
                        var way = new Vector2(-(b.y - a.y), b.x - a.x);
                        if (Vector2.Dot(way, middle - heart) < 0f) way = -way;
                        Vector3 Place(float at, Vector2 p) => At(at, side * (line + p.x), Level(at) + p.y);
                        Quad(look, Place(s, middle + way) - Place(s, middle), (Place(s, a), s, done), (Place(t, a), t, done), (Place(t, b), t, next), (Place(s, b), s, next));
                        done = next;
                    }
                }
                if (!ends) return;
                foreach (var s in new[] { from, to })
                {
                    Vector3 Place(Vector2 p) => At(s, side * (line + p.x), Level(s) + p.y);
                    for (var j = 1; j + 1 < section.Length; j++)
                        Quad(_face, (s == from ? -1f : 1f) * (At(s + 0.5f, 0f, 0f) - At(s, 0f, 0f)), (Place(section[0]), section[0].x, section[0].y), (Place(section[j]), section[j].x, section[j].y),
                            (Place(section[j + 1]), section[j + 1].x, section[j + 1].y), (Place(section[j + 1]), section[j + 1].x, section[j + 1].y));
                }
            }

            // The look of one row of stones `high` metres high and about `stone` metres long. Heights are given from the picture's first row.
            private static Look Row(float high, float stone, bool even, float relief) => new()
            {
                Picture = RoadMasonry.RUNS, Wide = even ? stone * RoadMasonry.EVEN : stone * RoadMasonry.TILE / RoadMasonry.UNEVEN, High = high * RoadMasonry.ROWS, Relief = relief
            };

            private int RowOf(int key, bool even) => 2 * Mathf.FloorToInt(RoadMasonry.Hash(key, 1, _seed) * RoadMasonry.ROWS / 2) + (even ? 1 : 0);

            // The dressed stones that make the edge of an arch: their face, and the ledges above and below it.
            private void Ring(Arch arch, int side)
            {
                var shift = Skewed(side * _outer);
                var round = 2f * arch.Spread * arch.Radius;
                var count = Mathf.Max(5, 2 * Mathf.RoundToInt(0.5f * round / 0.3f) + 1);
                var look = Row(arch.Ring, round / count, true, 0.04f);
                var row = RowOf(Mathf.RoundToInt(arch.Middle), true) * arch.Ring;
                Vector3 Place(int step, float radius, float aside)
                {
                    var p = arch.Point(step, radius);
                    return At(arch.Middle + shift + p.x, side * aside, p.y);
                }
                float inside = arch.Radius, outside = arch.Radius + arch.Ring, face = _outer + RING_PROUD;
                for (var i = 0; i < ARCH_STEPS; i++)
                {
                    float a = round * i / ARCH_STEPS, b = round * (i + 1) / ARCH_STEPS;
                    var up = Place(i, outside, _outer) - Place(i, inside, _outer);
                    Quad(look, Place(i, inside, _outer + 1f) - Place(i, inside, _outer), (Place(i, inside, face), a, row), (Place(i + 1, inside, face), b, row), (Place(i + 1, outside, face), b, row + arch.Ring), (Place(i, outside, face), a, row + arch.Ring));
                    Quad(look, up, (Place(i, outside, face), a, row + 0.7f * arch.Ring), (Place(i + 1, outside, face), b, row + 0.7f * arch.Ring), (Place(i + 1, outside, _outer), b, row + 0.7f * arch.Ring + RING_PROUD), (Place(i, outside, _outer), a, row + 0.7f * arch.Ring + RING_PROUD));
                    Quad(look, -up, (Place(i, inside, face), a, row + 0.3f * arch.Ring), (Place(i + 1, inside, face), b, row + 0.3f * arch.Ring), (Place(i + 1, inside, _outer), b, row + 0.3f * arch.Ring + RING_PROUD), (Place(i, inside, _outer), a, row + 0.3f * arch.Ring + RING_PROUD));
                }
            }

            // The underside of an arch and the sides of the piers under it.
            private void Vault(Arch arch)
            {
                Vector3 Place(int step, int side)
                {
                    var p = arch.Point(step, arch.Radius);
                    return At(arch.Middle + Skewed(side * _outer) + p.x, side * _outer, p.y);
                }
                var middle = At(arch.Middle, 0f, arch.Centre);
                var round = 2f * arch.Spread * arch.Radius;
                for (var i = 0; i < ARCH_STEPS; i++)
                {
                    // Smooth, and lit as one curve.
                    float a = round * i / ARCH_STEPS, b = round * (i + 1) / ARCH_STEPS;
                    Quad(_face, middle - Place(i, 0), (Place(i, -1), -_outer, a), (Place(i + 1, -1), -_outer, b), (Place(i + 1, 1), _outer, b), (Place(i, 1), _outer, a),
                        arch.Point(i, 1f), arch.Point(i + 1, 1f), arch);
                }
                foreach (var way in new[] { -1, 1 })
                {
                    Vector3 Edge(int side, float y) => At(arch.Middle + way * arch.Half + Skewed(side * _outer), side * _outer, y);
                    Quad(_face, At(arch.Middle, 0f, 0f) - At(arch.Middle + way * arch.Half, 0f, 0f), (Edge(-1, _foot), -_outer, _foot - _spring), (Edge(1, _foot), _outer, _foot - _spring),
                        (Edge(1, _spring), _outer, 0f), (Edge(-1, _spring), -_outer, 0f));
                }
            }

            // The pointed end of a pier, which parts the river, and the sloping stones on its top.
            private void Cutwater(Arch before, Arch after, int side)
            {
                float a = before.Middle + before.Half, b = after.Middle - after.Half, wide = b - a;
                float reach = _outer + 0.75f * wide, top = _spring + 0.3f, peak = top + 0.8f * wide;
                Vector3 Edge(float s, float y) => At(s + Skewed(side * _outer), side * _outer, y);
                Vector3 Nose(float y) => At(0.5f * (a + b) + Skewed(side * reach), side * reach, y);
                var out3 = Nose(0f) - Edge(0.5f * (a + b), 0f);
                foreach (var s in new[] { a, b })
                {
                    var length = Vector3.Distance(Edge(s, 0f), Nose(0f));
                    var outward = out3 + 2f * (Edge(s, 0f) - Edge(0.5f * (a + b), 0f));
                    Quad(_face, outward, (Edge(s, _foot), s, _foot - _spring), (Nose(_foot), s + length, _foot - _spring), (Nose(top), s + length, top - _spring), (Edge(s, top), s, top - _spring));
                    var slope = Vector3.Distance(Edge(0.5f * (a + b), peak), 0.5f * (Edge(s, top) + Nose(top)));
                    var tip = Edge(0.5f * (a + b), peak);
                    Quad(_face, Vector3.up * wide + outward, (Edge(s, top), s, 0f), (Nose(top), s + length, 0f), (tip, s + 0.5f * length, slope), (tip, s + 0.5f * length, slope));
                }
            }

            // The band of stones at the height of the deck.
            private void String(int side) => Run(side, _outer, new[]
            {
                new Vector2(-0.02f, 0f), new Vector2(STRING_PROUD, -0.04f), new Vector2(STRING_PROUD, -STRING_HEIGHT), new Vector2(-0.02f, -STRING_HEIGHT - 0.03f)
            }, Begin, End, 0.85f, 20 + side, true);

            // A parapet that is whole: its inner side, and the coping.
            private void Parapet(int side)
            {
                float inner = _outer - _wall, half = 0.5f * _wall, end = _rural ? 0f : POST;
                Inside(side, inner, Begin, End, _ => Tall);
                var wide = half + (_rural ? 0.02f : COPING_PROUD);
                Run(side, inner + half, new[]
                {
                    new Vector2(-half + 0.01f, Tall - 0.01f), new Vector2(-wide, Tall), new Vector2(-wide, Tall + 0.55f * COPING_HEIGHT), new Vector2(-0.35f * wide, Tall + COPING_HEIGHT),
                    new Vector2(0.35f * wide, Tall + COPING_HEIGHT), new Vector2(wide, Tall + 0.55f * COPING_HEIGHT), new Vector2(wide, Tall), new Vector2(half - 0.01f, Tall - 0.01f)
                }, Begin + end, End - end, _rural ? 0.6f : 0.95f, 30 + side, true);
            }

            // The inner side of a parapet, down to a little under the deck, and before and behind it down into the ground.
            private void Inside(int side, float inner, float from, float to, Func<float, float> tall)
            {
                var along = Along(from, to);
                for (var i = 0; i + 1 < along.Count; i++)
                {
                    float s = along[i], t = along[i + 1], deep = 0.5f * (s + t) > _bridge.From && 0.5f * (s + t) < _bridge.To ? 0.3f : 1.5f;
                    var up = tall(0.5f * (s + t));
                    Quad(_face, At(s, 0f, 0f) - At(s, side * inner, 0f), (At(s, side * inner, Level(s) - deep), s, -deep), (At(t, side * inner, Level(t) - deep), t, -deep),
                        (At(t, side * inner, Level(t) + up), t, up), (At(s, side * inner, Level(s) + up), s, up));
                }
            }

            // An old parapet: lengths of it that still stand to one height or another.
            private void Broken(int side)
            {
                float from = Begin + POST, to = End - POST, inner = _outer - _wall;
                var count = Mathf.Max(1, Mathf.RoundToInt((to - from) / BROKEN_STEP));
                float Height(int i)
                {
                    if (i < 0 || i >= count) return 0f;
                    var s = Mathf.Lerp(from, to, (i + 0.5f) / count);
                    var kept = TerrainTileDetail.Noise(s / 3.1f, side * 7.7f, _seed + 17u) * 0.75f + TerrainTileDetail.Noise(s / 0.9f, side * 3.1f, _seed + 18u) * 0.25f;
                    // Its ends have lasted best.
                    var end = Mathf.Clamp01(1f - Mathf.Min(s - Begin, End - s) / 3f);
                    return Mathf.Floor(3.99f * Mathf.Clamp01(1.9f * (kept + 0.25f * end) - 1.15f * _road.Disrepair + 0.35f)) * COURSE;
                }
                Inside(side, inner, Begin, End, _ => 0f);
                for (var i = 0; i < count;)
                {
                    var first = i;
                    var high = Height(i);
                    while (i < count && Height(i) == high) i++;
                    float s0 = Mathf.Lerp(from, to, first / (float)count), s1 = Mathf.Lerp(from, to, i / (float)count);
                    if (high <= 0f)
                    {
                        // Only the top of the wall is left.
                        Run(side, inner, new[] { new Vector2(0f, 0f), new Vector2(_wall, 0f) }, s0, s1, 0.8f, 40 + first, false);
                        continue;
                    }
                    var along = Along(s0, s1);
                    for (var k = 0; k + 1 < along.Count; k++)
                    {
                        float s = along[k], t = along[k + 1];
                        foreach (var aside in new[] { inner, _outer })
                            Quad(_face, (aside == inner ? -1f : 1f) * (At(s, side, 0f) - At(s, 0f, 0f)), (At(s, side * aside, Level(s) - 0.02f), s, 0f), (At(t, side * aside, Level(t) - 0.02f), t, 0f),
                                (At(t, side * aside, Level(t) + high), t, high), (At(s, side * aside, Level(s) + high), s, high));
                    }
                    Run(side, inner, new[] { new Vector2(0f, high), new Vector2(_wall, high) }, s0, s1, 0.7f, 40 + first, false);
                    foreach (var (s, way, beside) in new[] { (s0, -1f, Height(first - 1)), (s1, 1f, Height(i)) })
                        if (beside < high)
                            Quad(_face, way * (At(s + 0.5f, 0f, 0f) - At(s, 0f, 0f)), (At(s, side * inner, Level(s) + beside), 0f, beside), (At(s, side * _outer, Level(s) + beside), _wall, beside),
                                (At(s, side * _outer, Level(s) + high), _wall, high), (At(s, side * inner, Level(s) + high), 0f, high));
                }
            }

            // The heavy stones a parapet ends in.
            private void Post(int side, float from)
            {
                float a = _outer - _wall - POST_PROUD, b = _outer + POST_PROUD, tall = _old ? 0.74f : 1f, to = from + POST, low = -0.35f;
                Vector3 Corner(int i, float grow, float y) => At((i == 0 || i == 3 ? from - grow : to + grow), side * (i < 2 ? a - grow : b + grow), Level(from) + y);
                var middle = At(0.5f * (from + to), side * 0.5f * (a + b), Level(from));
                var stone = new Look { Picture = RoadMasonry.SINGLE, Relief = 0.035f };
                for (var i = 0; i < 4; i++)
                {
                    var j = (i + 1) % 4;
                    var outward = Corner(i, 0f, 0f) + Corner(j, 0f, 0f) - 2f * middle;
                    var wide = Vector3.Distance(Corner(i, 0f, 0f), Corner(j, 0f, 0f));
                    void Side(float y0, float grow0, float y1, float grow1)
                    {
                        (stone.Wide, stone.High) = (wide, Mathf.Max(0.12f, y1 - y0));
                        Quad(stone, outward + (grow1 < grow0 ? 0.5f * Vector3.up : Vector3.zero), (Corner(i, grow0, y0), 0f, 0f), (Corner(j, grow0, y0), wide, 0f), (Corner(j, grow1, y1), wide, stone.High), (Corner(i, grow1, y1), 0f, stone.High));
                    }
                    Side(low, 0f, 0.5f * tall, 0f);
                    Side(0.5f * tall, 0f, tall, 0f);
                    if (_old) continue;
                    Side(tall, 0.05f, tall + 0.09f, 0.05f);
                    (stone.Wide, stone.High) = (wide, wide);
                    var tip = At(0.5f * (from + to), side * 0.5f * (a + b), Level(from) + tall + 0.26f);
                    Quad(stone, outward + Vector3.up, (Corner(i, 0.05f, tall + 0.09f), 0f, 0f), (Corner(j, 0.05f, tall + 0.09f), wide, 0f), (tip, 0.5f * wide, 0.6f * wide), (tip, 0.5f * wide, 0.6f * wide));
                }
                if (!_old) return;
                (stone.Wide, stone.High) = (POST, b - a);
                Quad(stone, Vector3.up, (Corner(0, 0f, tall), 0f, 0f), (Corner(1, 0f, tall), POST, 0f), (Corner(2, 0f, tall), POST, b - a), (Corner(3, 0f, tall), 0f, b - a));
            }

            // Metres from the middle of the road to the side of the deck.
            private float Aside => _arched ? _outer - _wall : _section.Half(0.5f * (_bridge.From + _bridge.To)) + OPEN_VERGE;

            // The world Y of the road on the bridge. On the banks it comes up out of the ground.
            private float Carried(float s, float aside)
            {
                var on = Surface(s, aside);
                var bank = Mathf.Min(s - Begin, End - s) + LEAD;
                return bank >= WING + LEAD ? on : Mathf.Lerp(Ground(At(s, aside, 0f)) - LIFT, on, Mathf.SmoothStep(0f, 1f, bank / (WING + LEAD)));
            }

            internal Deck Carriageway() => _path && !_arched ? null : new Deck { RoadID = _road.ID, From = Begin - LEAD, To = End + LEAD, Arched = _arched, Height = Carried };

            // The road across the bridge, which Ninth Age/Road Deck draws as the terrain draws it before and after.
            private void Carry()
            {
                var half = Aside;
                var columns = Mathf.Max(4, 2 * Mathf.CeilToInt(half));
                var along = new List<float>();
                foreach (var (from, to, step) in new[] { (Begin - LEAD, _bridge.From, ROW), (_bridge.From, _bridge.To, STEP), (_bridge.To, End + LEAD, ROW) })
                {
                    var count = Mathf.CeilToInt((to - from) / step);
                    for (var i = along.Count == 0 ? 0 : 1; i <= count; i++) along.Add(Mathf.Lerp(from, to, i / (float)count));
                }
                float Column(int j) => Mathf.Lerp(-half, half, j / (float)columns);
                var corners = new Dictionary<(int, int), int>();
                int Corner(int i, int j)
                {
                    if (corners.TryGetValue((i, j), out var known)) return known;
                    float s = along[i], aside = Column(j);
                    var at = At(s, aside, Carried(s, aside));
                    // Lit as the road itself, however rough the ground is that it comes out of.
                    const float ARM = 0.4f;
                    var normal = Vector3.Cross(At(s + ARM, aside, Surface(s + ARM, aside)) - At(s - ARM, aside, Surface(s - ARM, aside)),
                        At(s, aside + ARM, Surface(s, aside + ARM)) - At(s, aside - ARM, Surface(s, aside - ARM))).normalized;
                    var left = (At(s, aside + 1f, 0f) - At(s, aside, 0f)).normalized;
                    // Under it is the river's bed. What grows on it is what grows on the nearer bank.
                    var bank = At(s < 0.5f * (_bridge.From + _bridge.To) ? along[0] - Mathf.Min(s - along[0], WING) : along[along.Count - 1] + Mathf.Min(along[along.Count - 1] - s, WING), aside, 0f);
                    var wear = _road.Wear;
                    corners[(i, j)] = _built.Vertices.Count;
                    _built.Vertices.Add(at);
                    _built.Normals.Add(normal.y < 0f ? -normal : normal);
                    _built.Tangents.Add(new Vector4(left.x, left.y, left.z, 1f));
                    _built.Places.Add(new Vector4(aside, RoadPaint.Width(_road, _section.Half(Mathf.Clamp(s, 0f, _section.Length)), at.x + _min.x, at.z + _min.y), 0.5f * _road.Gauge, RoadPaint.Made(_road.Surface)));
                    _built.Stones.Add(new Vector4(wear.Ruts, wear.Overgrowth, wear.SurfaceLoss, wear.Potholes));
                    _built.Soils.Add(new Vector3(bank.x - at.x, bank.z - at.z, 0f));
                    _built.Middles.Add(Vector2.zero);
                    return _built.Vertices.Count - 1;
                }
                for (var i = 0; i + 1 < along.Count; i++)
                    for (var j = 0; j < columns; j++)
                    {
                        var middle = At(0.5f * (along[i] + along[i + 1]), 0.5f * (Column(j) + Column(j + 1)), 0f);
                        if (middle.x < 0f || middle.x >= CHUNK || middle.z < 0f || middle.z >= CHUNK) continue;
                        int a = Corner(i, j), b = Corner(i + 1, j), c = Corner(i + 1, j + 1), d = Corner(i, j + 1);
                        Triangle(_built.RoadTriangles, a, b, c, Vector3.up);
                        Triangle(_built.RoadTriangles, a, c, d, Vector3.up);
                    }
                if (_arched) return;
                // The edge of what the slabs carry.
                foreach (var side in new[] { -1, 1 })
                    for (var i = 0; i + 1 < along.Count; i++)
                    {
                        float s = along[i], t = along[i + 1], low = -EDGE, y = Carried(s, side * half), after = Carried(t, side * half);
                        Quad(_face, At(s, side, 0f) - At(s, 0f, 0f), (At(s, side * half, y + low), s, low), (At(t, side * half, after + low), t, low), (At(t, side * half, after), t, 0f), (At(s, side * half, y), s, 0f));
                    }
            }

            // Great slabs from pier to pier, for a footpath or where there is no height for arches.
            private void Slabs()
            {
                _hump = 0f;
                _spring = _bridge.Water;
                float from = _bridge.From + 0.5f, to = _bridge.To - 0.5f;
                var count = Mathf.Max(1, Mathf.RoundToInt((to - from) / SLAB_SPAN));
                var half = _path ? _outer - _wall + 0.05f : Aside;
                var beside = Mathf.Max(1, Mathf.RoundToInt(2f * half / 1.5f));
                float Pier(int i) => Mathf.Lerp(from, to, i / (float)count) + (i == 0 || i == count ? 0f : 0.5f * (Hash(i, 130) - 0.5f));
                for (var i = 0; i < count; i++)
                    for (var j = 0; j < beside; j++)
                    {
                        var key = 30000 + i * 16 + j;
                        float a = Mathf.Lerp(-half, half, j / (float)beside) + 0.02f, b = Mathf.Lerp(-half, half, (j + 1f) / beside) - 0.02f;
                        a += j == 0 ? 0.4f * (Hash(key, 131) - 0.5f) : 0f;
                        b += j + 1 == beside ? 0.4f * (Hash(key, 132) - 0.5f) : 0f;
                        Slab(Pier(i) + 0.02f, Pier(i + 1) - 0.02f, a, b, (_path ? 0.04f : -0.2f) + 0.09f * (Hash(key, 133) - 0.5f), SLAB_THICKNESS * Mathf.Lerp(0.8f, 1.25f, Hash(key, 134)), key);
                    }
                // The piers: stones laid dry, a little wider at the foot.
                var look = _face;
                (look.Wide, look.High, look.Relief) = (2.4f * RoadMasonry.TILE, 1.25f * RoadMasonry.TILE, 0.12f);
                for (var i = 0; i <= count; i++)
                {
                    var s = Pier(i);
                    var wide = 0.45f + 0.1f * Hash(i, 135);
                    float top = Level(s) - 0.85f * SLAB_THICKNESS - (_path ? 0f : 0.24f), foot = Mathf.Min(_bridge.Water - _bridge.Depth, Ground(At(s, 0f, 0f))) - 0.4f, grow = 0.06f * (top - foot);
                    Vector3 Corner(int k, float y, float more)
                    {
                        var aside = (k < 2 ? -1f : 1f) * (half + 0.08f + more);
                        return At(s + (k == 0 || k == 3 ? -1f : 1f) * (wide + more) + Skewed(aside), aside, y);
                    }
                    for (var k = 0; k < 4; k++)
                    {
                        var n = (k + 1) % 4;
                        var length = Vector3.Distance(Corner(k, 0f, 0f), Corner(n, 0f, 0f));
                        Quad(look, Corner(k, 0f, 0f) + Corner(n, 0f, 0f) - 2f * At(s, 0f, 0f), (Corner(k, foot, grow), 7f * i + 3f * k, foot - _spring), (Corner(n, foot, grow), 7f * i + 3f * k + length, foot - _spring),
                            (Corner(n, top, 0f), 7f * i + 3f * k + length, top - _spring), (Corner(k, top, 0f), 7f * i + 3f * k, top - _spring));
                    }
                    Quad(look, Vector3.up, (Corner(0, top, 0f), 0f, 0f), (Corner(1, top, 0f), 2f * wide, 0f), (Corner(2, top, 0f), 2f * wide, 2f * half), (Corner(3, top, 0f), 0f, 2f * half));
                }
            }

            // One great stone with worn edges, given by its sides along and beside the road, its top above the road's, and its thickness.
            private void Slab(float from, float to, float a, float b, float top, float thick, int key)
            {
                const float WORN = 0.13f;
                // Four corners, none quite where it should be: at the top, the shoulder and the underside.
                Vector3 Corner(int i, float inset, float down)
                {
                    float s = i == 0 || i == 3 ? from + inset + 0.1f * Hash(key, 140 + i) : to - inset - 0.1f * Hash(key, 140 + i);
                    float aside = i < 2 ? a + inset + 0.2f * Hash(key, 150 + i) : b - inset - 0.2f * Hash(key, 150 + i);
                    return At(s + Skewed(aside), aside, Level(s) + top - down - 0.04f * Hash(key, 160 + i));
                }
                var middle = At(0.5f * (from + to) + Skewed(0.5f * (a + b)), 0.5f * (a + b), Level(0.5f * (from + to)) + top - 0.5f * thick);
                float length = to - from, wide = b - a;
                var look = new Look { Picture = RoadMasonry.SINGLE, Wide = length, High = wide, Relief = 0.05f, Earth = 0.1f };
                Quad(look, Vector3.up, (Corner(0, WORN, 0f), 0.06f * length, 0.06f * wide), (Corner(1, WORN, 0f), 0.94f * length, 0.06f * wide), (Corner(2, WORN, 0f), 0.94f * length, 0.94f * wide), (Corner(3, WORN, 0f), 0.06f * length, 0.94f * wide));
                Quad(look, Vector3.down, (Corner(0, 0f, thick), 0f, 0f), (Corner(1, 0f, thick), length, 0f), (Corner(2, 0f, thick), length, wide), (Corner(3, 0f, thick), 0f, wide));
                for (var i = 0; i < 4; i++)
                {
                    var j = (i + 1) % 4;
                    var side = Vector3.Distance(Corner(i, 0f, 0f), Corner(j, 0f, 0f));
                    var outward = Corner(i, 0f, 0f) + Corner(j, 0f, 0f) - 2f * middle;
                    outward.y = 0f;
                    (look.Wide, look.High) = (side, 1.3f * thick);
                    Quad(look, outward.normalized + Vector3.up, (Corner(i, 0f, 0.3f * thick), 0f, 0.8f * thick), (Corner(j, 0f, 0.3f * thick), side, 0.8f * thick), (Corner(j, WORN, 0f), 0.94f * side, 1.15f * thick), (Corner(i, WORN, 0f), 0.06f * side, 1.15f * thick));
                    Quad(look, outward, (Corner(i, 0f, thick), 0f, 0.1f * thick), (Corner(j, 0f, thick), side, 0.1f * thick), (Corner(j, 0f, 0.3f * thick), side, 0.8f * thick), (Corner(i, 0f, 0.3f * thick), 0f, 0.8f * thick));
                }
            }

            private float Hash(int a, int b) => RoadMasonry.Hash(a, b, _seed);

            // A piece of an arch's underside, lit as the curve it is part of.
            private void Quad(Look look, Vector3 outward, (Vector3 At, float U, float V) a, (Vector3 At, float U, float V) b, (Vector3 At, float U, float V) c, (Vector3 At, float U, float V) d, Vector2 before, Vector2 after, Arch arch)
            {
                var first = _built.Vertices.Count;
                Quad(look, outward, a, b, c, d);
                if (_built.Vertices.Count == first) return;
                var way = (At(arch.Middle + 0.5f, 0f, 0f) - At(arch.Middle - 0.5f, 0f, 0f)).normalized;
                Vector3 Inward(Vector2 p) => -(way * p.x + Vector3.up * (p.y - arch.Centre)).normalized;
                _built.Normals[first] = _built.Normals[first + 3] = Inward(before);
                _built.Normals[first + 1] = _built.Normals[first + 2] = Inward(after);
            }

            // A flat face, a-b-c-d going round it, each corner with its place in the stonework in metres. It is drawn by the tile its
            // middle is on. c and d in one place make a triangle.
            private void Quad(Look look, Vector3 outward, (Vector3 At, float U, float V) a, (Vector3 At, float U, float V) b, (Vector3 At, float U, float V) c, (Vector3 At, float U, float V) d)
            {
                var middle = 0.25f * (a.At + b.At + c.At + d.At);
                if (middle.x < 0f || middle.x >= CHUNK || middle.z < 0f || middle.z >= CHUNK) return;
                var normal = Vector3.Cross(c.At - a.At, d.At - b.At);
                if (normal.magnitude < 1e-4f) return;
                normal /= normal.magnitude;
                if (Vector3.Dot(normal, outward) < 0f) normal = -normal;
                // The way in which U grows, from the side of the face where it changes most.
                Vector3 p = c.At - a.At, q = d.At - b.At;
                float pu = c.U - a.U, pv = c.V - a.V, qu = d.U - b.U, qv = d.V - b.V, det = pu * qv - qu * pv;
                if (Mathf.Abs(det) < 1e-6f) return;
                Vector3 across = (p * qv - q * pv) / det, up = (q * pu - p * qu) / det;
                across = (across - normal * Vector3.Dot(across, normal)).normalized;
                var hand = Vector3.Dot(Vector3.Cross(normal, across), up) < 0f ? -1f : 1f;
                var first = _built.Vertices.Count;
                var heart = At(0.5f * (_bridge.From + _bridge.To), 0f, 0f);
                var overgrown = _road.Wear.Overgrowth;
                void Vertex((Vector3 At, float U, float V) corner)
                {
                    _built.Vertices.Add(corner.At);
                    _built.Normals.Add(normal);
                    _built.Tangents.Add(new Vector4(across.x, across.y, across.z, hand));
                    _built.Places.Add(new Vector4(corner.U / look.Wide, corner.V / look.High, look.Wide, look.High));
                    _built.Stones.Add(new Vector4(look.Picture, look.Relief, overgrown, look.Picture == RoadMasonry.COURSED ? _loss : 0f));
                    var before = corner.At + 0.3f * normal;
                    var y = corner.At.y + _originY;
                    _built.Soils.Add(new Vector3(normal.y > 0.7f ? 5f : y - Ground(before), y - _bridge.Water, look.Earth));
                    _built.Middles.Add(new Vector2(Mathf.Clamp(heart.x, 0f, CHUNK), Mathf.Clamp(heart.z, 0f, CHUNK)));
                }
                Vertex(a);
                Vertex(b);
                Vertex(c);
                if (d.At != c.At) Vertex(d);
                Triangle(_built.Triangles, first, first + 1, first + 2, normal);
                if (d.At != c.At) Triangle(_built.Triangles, first, first + 2, first + 3, normal);
            }

            private void Triangle(List<int> triangles, int a, int b, int c, Vector3 normal)
            {
                var face = Vector3.Cross(_built.Vertices[b] - _built.Vertices[a], _built.Vertices[c] - _built.Vertices[a]);
                if (face.sqrMagnitude < 1e-10f) return;
                if (Vector3.Dot(face, normal) < 0f) (b, c) = (c, b);
                triangles.Add(a);
                triangles.Add(b);
                triangles.Add(c);
            }
        }
    }
}
