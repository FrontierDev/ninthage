using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The separate stones of paved roads. An ancient road is laid with large slabs of no regular shape, cut to fit each other,
    /// which have since cracked, tilted, sunk or gone; a cobbled road has a row of kerb stones along each side. Each stone is a
    /// solid of its own, set into the graded ground, and all of them are also drawn on a map (<see cref="Result.Map"/>) from
    /// which the terrain darkens the earth round them, lets grass grow between them, and goes on drawing them past the
    /// distance at which their meshes end. The cobbles themselves are too small for meshes: the terrain draws them from one
    /// repeating picture (<see cref="Cobbles"/>). The same roads and ground always give the same stones.
    /// </summary>
    internal static class RoadStones
    {
        internal const string MAP_NAME = "Road Stones";
        internal const int MAP_SIDE = 2048;             // texels along a tile, the first and last on its edges
        internal const int SECTIONS = 8;                // draw sections along a tile's side
        internal const float LOD1_METRES = 40f, CULL_METRES = 130f;   // whole stones to the first, plain ones to the second, then the terrain's drawing alone

        private const int CHUNK = TerrainChunkExport.CHUNK_METRES;
        private const float MAP_SPACING = CHUNK / (float)(MAP_SIDE - 1);
        private const float MAP_RANGE = 0.125f;         // metres either side of a stone's edge that the map tells apart (NA_ROAD_SLAB_RANGE in the shader)
        private const float SLAB_ALONG = 0.7f, SLAB_ACROSS = 0.8f;    // metres between the middles of slabs
        private const float JITTER = 0.33f;             // how far a slab's middle strays from its place, as a share of those
        private const float MIN_SLAB = 0.05f;           // square metres; smaller pieces are left out
        private const float MIN_SIDE = 0.07f;           // metres; shorter sides are joined to the next
        private const float LIFT = 0.04f;               // metres a slab stands above the ground when laid
        private const float SINK = 0.05f;               // metres it has sunk at most, at full disrepair
        private const float TILT = 0.085f;              // slope it has tilted to at most, at full disrepair
        private const float KERB_WIDTH = 0.2f, KERB_LIFT = 0.075f;
        private const float BURIED = 0.09f;             // metres a stone's sides reach below the ground
        private const float RUT_WIDTH = 0.16f, RUT_DEPTH = 0.022f;    // the grooves that wheels have worn in slabs
        private const float END_FADE = 12f;             // as RoadGrade: metres from either end over which the road runs into the ground

        /// <summary>One draw section's stones, in terrain-local metres.</summary>
        internal sealed class Part
        {
            internal readonly List<Vector3> Vertices = new();
            internal readonly List<Vector3> Normals = new();
            internal readonly List<Vector2> Centres = new();   // the stone's middle (X, Z)
            internal readonly List<Vector2> States = new();    // metres above the ground; a number 0..1 of the stone's own
            internal readonly List<int> Triangles = new();
        }

        internal sealed class Result
        {
            internal readonly Part[] Whole = new Part[SECTIONS * SECTIONS];   // null where a section has no stones
            internal readonly Part[] Plain = new Part[SECTIONS * SECTIONS];
            internal byte[] Map;    // MAP_SIDE x MAP_SIDE, row = Z: distance to the nearest stone's edge, 0 inside it by MAP_RANGE or more .. 255 outside by as much
            internal int Count;
        }

        private sealed class Stone
        {
            internal List<Vector2> Outline;   // metres along the road and aside of it, anticlockwise
            internal Vector2 Middle;          // the same
            internal float Lift;              // of its top above the ground at its middle
            internal Vector2 Tilt;            // slope added to the ground's, along the world's X and Z
            internal float Bevel, Inset;      // how far its worn rim falls, and how wide it is
            internal float Own;               // 0..1
            internal bool Grooved;
            internal float Bed;               // metres aside from its middle to where the ground it is levelled by lies; 0 = right under it
        }

        /// <summary>
        /// The stones of tile (<paramref name="chunkX"/>, <paramref name="chunkZ"/>), or null when it has none.
        /// <paramref name="originY"/> is the Terrain object's world Y; <paramref name="ground"/> gives the world Y of the graded
        /// ground at a world X, Z. Where <paramref name="bridges"/> (may be null) carry a road, its slabs lie on their decks; parapets take the place of kerbs.
        /// </summary>
        internal static Result Build(IReadOnlyList<Road> roads, int chunkX, int chunkZ, float originY, Func<float, float, float> ground, IReadOnlyList<RoadBridge> bridges = null)
        {
            var min = new Vector2((chunkX - 0.5f) * CHUNK, (chunkZ - 0.5f) * CHUNK);
            const float AROUND = 1.5f;   // stones of the neighbouring tile reach over the edge
            var area = Rect.MinMaxRect(min.x - AROUND, min.y - AROUND, min.x + CHUNK + AROUND, min.y + CHUNK + AROUND);
            var rings = RoadLayout.Rings(roads);
            Result result = null;
            float[] distances = null;
            foreach (var road in roads)
            {
                // Kerbs run along roads; a cobbled place has none.
                if (road.Shape == RoadShape.Area && road.Surface == RoadSurface.Cobble) continue;
                if (!RoadPaint.IsPaved(road) || road.Course == null || road.Course.Count < 2) continue;
                var box = road.Bounds();
                if (box.xMax < area.xMin || box.xMin > area.xMax || box.yMax < area.yMin || box.yMin > area.yMax) continue;
                var section = new TerrainTileRoadMesh.Section(road);
                var decks = RoadBridges.Decks(road, bridges, ground);
                RoadBridges.Deck DeckAt(float s) => decks.Find(deck => s >= deck.From && s <= deck.To);
                bool Here(float s, float aside)
                {
                    var place = section.Place(s, aside);
                    if (!area.Contains(place) || RoadLayout.Covered(roads, road, place, Mathf.Abs(aside) - section.Half(s)) || RoadLayout.InRing(rings, road, place)) return false;
                    if (road.Shape == RoadShape.Area && RoadLayout.Box(road, place) > -0.2f) return false;
                    var deck = DeckAt(s);
                    return deck == null || road.Surface == RoadSurface.Flagstone || !deck.Arched || s < deck.From + RoadBridges.LEAD || s > deck.To - RoadBridges.LEAD;
                }
                var stones = road.Surface == RoadSurface.Flagstone ? Slabs(road, section, Here) : Kerbs(road, section, Here);
                foreach (var stone in stones)
                {
                    var middle = section.Place(stone.Middle.x, stone.Middle.y);
                    if (result == null)
                    {
                        result = new Result();
                        distances = new float[MAP_SIDE * MAP_SIDE];
                        Array.Fill(distances, MAP_RANGE);
                    }
                    Draw(distances, stone.Outline.ConvertAll(p => section.Place(p.x, p.y) - min));
                    // Each stone belongs to the tile its middle is in.
                    if (middle.x < min.x || middle.x >= min.x + CHUNK || middle.y < min.y || middle.y >= min.y + CHUNK) continue;
                    var at = Mathf.Min(SECTIONS - 1, (int)((middle.y - min.y) * SECTIONS / CHUNK)) * SECTIONS + Mathf.Min(SECTIONS - 1, (int)((middle.x - min.x) * SECTIONS / CHUNK));
                    Add(result.Whole[at] ??= new Part(), result.Plain[at] ??= new Part(), road, section, stone, middle, min, originY, Under(section, stone, DeckAt(stone.Middle.x), ground));
                    result.Count++;
                }
            }
            if (result == null) return null;
            result.Map = new byte[MAP_SIDE * MAP_SIDE];
            for (var i = 0; i < distances.Length; i++) result.Map[i] = (byte)Mathf.RoundToInt(Mathf.Clamp01(0.5f + 0.5f * distances[i] / MAP_RANGE) * 255f);
            return result;
        }

        // What a stone lies on, as world Y at a world X, Z: the ground, or on a bridge its deck.
        private static Func<float, float, float> Under(TerrainTileRoadMesh.Section section, Stone stone, RoadBridges.Deck deck, Func<float, float, float> ground)
        {
            if (deck == null) return ground;
            float s = stone.Middle.x, aside = stone.Middle.y;
            var middle = section.Place(s, aside);
            var left = section.Place(s, aside + 1f) - middle;
            return (x, z) =>
            {
                var off = new Vector2(x, z) - middle;
                return Mathf.Max(ground(x, z), deck.Height(s + off.x * left.y - off.y * left.x, aside + Vector2.Dot(off, left)));
            };
        }

        // The slabs of an ancient road. Their middles stand on a loose grid; each slab is what lies nearer to its own middle than to
        // any other, less the joint, so every one has its own shape and still fits its neighbours.
        private static List<Stone> Slabs(Road road, TerrainTileRoadMesh.Section section, Func<float, float, bool> here)
        {
            var stones = new List<Stone>();
            var seed = (uint)road.Seed;
            var wear = road.Wear;
            var columns = Mathf.CeilToInt(section.MaxHalf / SLAB_ACROSS) + 1;
            var rows = Mathf.CeilToInt(section.Length / SLAB_ALONG);
            Vector2 Site(int k, int j) => new(
                (k + 0.5f + JITTER * (2f * Hash(k, j, seed + 3u) - 1f)) * SLAB_ALONG,
                (j + 0.5f * (k & 1) + JITTER * (2f * Hash(k, j, seed + 5u) - 1f)) * SLAB_ACROSS);
            for (var k = 0; k < rows; k++)
            {
                if (!here((k + 0.5f) * SLAB_ALONG, 0f) && !here((k + 0.5f) * SLAB_ALONG, section.MaxHalf) && !here((k + 0.5f) * SLAB_ALONG, -section.MaxHalf)) continue;
                for (var j = -columns; j <= columns; j++)
                {
                    var site = Site(k, j);
                    var half = section.Half(Mathf.Clamp(site.x, 0f, section.Length));
                    if (Mathf.Abs(site.y) > half + 0.3f || !here(site.x, site.y)) continue;
                    if (Gone(road, section, site, half, k, j)) continue;
                    var joint = 0.012f + 0.014f * Hash(k, j, seed + 7u) + 0.022f * road.Disrepair * Hash(k, j, seed + 9u);
                    var shape = new List<Vector2> { site + new Vector2(-1.5f, -1.5f), site + new Vector2(1.5f, -1.5f), site + new Vector2(1.5f, 1.5f), site + new Vector2(-1.5f, 1.5f) };
                    for (var dk = -2; dk <= 2; dk++)
                        for (var dj = -2; dj <= 2; dj++)
                        {
                            if (dk == 0 && dj == 0) continue;
                            var across = Site(k + dk, j + dj) - site;
                            var reach = across.magnitude;
                            shape = Cut(shape, across / reach, Vector2.Dot(across / reach, site) + 0.5f * reach - 0.5f * joint);
                        }
                    // The sides of the road: roughly in line, more roughly where the edge is worn.
                    var side = half - (0.04f + 0.3f * wear.EdgeErosion) * Hash(k, j < 0 ? 1 : 2, seed + 11u);
                    shape = Cut(shape, new Vector2(0f, 1f), side);
                    shape = Cut(shape, new Vector2(0f, -1f), side);

                    // Frost and wheels have cracked some across, and the smaller piece of some of those is gone.
                    if (Hash(k, j, seed + 13u) < 0.5f * wear.SurfaceLoss && Area(shape) > 0.2f)
                    {
                        var angle = Mathf.PI * Hash(k, j, seed + 17u);
                        var way = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                        var line = Vector2.Dot(way, Middle(shape)) + 0.12f * (2f * Hash(k, j, seed + 19u) - 1f);
                        var gap = 0.006f + 0.012f * Hash(k, j, seed + 21u);
                        Lay(Cut(shape, way, line - gap), k, j, 100u);
                        if (Hash(k, j, seed + 23u) > 0.25f * wear.SurfaceLoss) Lay(Cut(shape, -way, -line - gap), k, j, 200u);
                    }
                    else Lay(shape, k, j, 0u);
                }
            }
            return stones;

            void Lay(List<Vector2> shape, int k, int j, uint piece)
            {
                shape = Join(shape);
                if (shape.Count < 3 || Area(shape) < MIN_SLAB) return;
                var own = seed + 31u + piece;
                var middle = Middle(shape);
                var sunk = road.Disrepair * SINK * (0.6f * TerrainTileDetail.Noise(middle.x / 1.9f, middle.y / 1.9f, seed + 25u) + 0.4f * Hash(k, j, own + 1u));
                // The slabs run into the ground at the road's ends.
                sunk += 0.05f * (1f - Mathf.Clamp01(RoadGrade.ToEnd(road, middle.x, section.Length) / (0.5f * END_FADE)));
                stones.Add(new Stone
                {
                    Outline = Wear(shape, 0.035f + 0.04f * road.Disrepair, own), Middle = middle, Lift = LIFT + 0.012f * Hash(k, j, own + 2u) - sunk,
                    Tilt = (0.1f + 0.9f * road.Disrepair) * TILT * new Vector2(2f * Hash(k, j, own + 3u) - 1f, 2f * Hash(k, j, own + 4u) - 1f),
                    Bevel = 0.012f + 0.014f * road.Disrepair, Inset = 0.02f + 0.022f * road.Disrepair, Own = Hash(k, j, own + 5u), Grooved = true
                });
            }
        }

        // The kerb stones of a cobbled road: long, narrow and in line.
        private static List<Stone> Kerbs(Road road, TerrainTileRoadMesh.Section section, Func<float, float, bool> here)
        {
            var stones = new List<Stone>();
            var seed = (uint)road.Seed + 1000u;
            foreach (var side in new[] { -1, 1 })
            {
                var s = 0f;
                for (var k = 0; s < section.Length; k++)
                {
                    var length = 0.45f + 0.5f * Hash(k, side, seed);
                    float s0 = s + 0.008f, s1 = Mathf.Min(s + length, section.Length) - 0.008f;
                    s += length;
                    var half = section.Half(Mathf.Min(0.5f * (s0 + s1), section.Length));
                    var middle = new Vector2(0.5f * (s0 + s1), side * (half + 0.5f * KERB_WIDTH));
                    if (s1 - s0 < 0.2f || !here(middle.x, middle.y) || Gone(road, section, middle, half, k, side)) continue;
                    var from = half + 0.015f * Hash(k, side, seed + 1u);
                    var to = half + KERB_WIDTH - 0.03f * Hash(k, side, seed + 2u);
                    float a = side > 0 ? from : -to, b = side > 0 ? to : -from;
                    var shape = new List<Vector2> { new(s0, a), new(s1, a), new(s1, b), new(s0, b) };
                    stones.Add(new Stone
                    {
                        Outline = Wear(shape, 0.025f, seed + 3u), Middle = middle,
                        Lift = KERB_LIFT + 0.012f * (2f * Hash(k, side, seed + 4u) - 1f) - 0.05f * road.Disrepair * Hash(k, side, seed + 5u)
                            - 0.08f * (1f - Mathf.Clamp01(RoadGrade.ToEnd(road, middle.x, section.Length) / (0.5f * END_FADE))),
                        Tilt = (0.15f + road.Disrepair) * 0.07f * new Vector2(2f * Hash(k, side, seed + 6u) - 1f, 2f * Hash(k, side, seed + 7u) - 1f),
                        Bevel = 0.016f, Inset = 0.025f, Own = Hash(k, side, seed + 8u), Bed = 0.4f * -side
                    });
                }
            }
            return stones;
        }

        // Whether a stone has gone from its place: in patches, one here and there, and first from the sides and the ends of the road.
        private static bool Gone(Road road, TerrainTileRoadMesh.Section section, Vector2 place, float half, int k, int j)
        {
            var seed = (uint)road.Seed;
            var kept = 0.62f * TerrainTileDetail.Noise(place.x / 2.8f, place.y / 1.9f, seed + 41u) + 0.38f * Hash(k, j, seed + 43u);
            var outer = Mathf.Clamp01(Mathf.Abs(place.y) / half);
            var end = 1f - Mathf.Clamp01(RoadGrade.ToEnd(road, place.x, section.Length) / END_FADE);
            return kept < 0.41f * road.Wear.SurfaceLoss + 0.2f * road.Wear.EdgeErosion * outer * outer * outer + 0.45f * end * end * (0.3f + road.Disrepair);
        }

        // Adds a stone's two meshes: its top with a worn rim and its sides; and, for further away, a flat top with sloping sides.
        private static void Add(Part whole, Part plain, Road road, TerrainTileRoadMesh.Section section, Stone stone, Vector2 middle, Vector2 min, float originY, Func<float, float, float> ground)
        {
            const float ARM = 0.3f;
            var bed = section.Place(stone.Middle.x, stone.Middle.y + stone.Bed);
            var level = ground(bed.x, bed.y);
            Vector2 slope;
            if (stone.Bed == 0f)
                slope = new Vector2(
                    (ground(middle.x + ARM, middle.y) - ground(middle.x - ARM, middle.y)) / (2f * ARM),
                    (ground(middle.x, middle.y + ARM) - ground(middle.x, middle.y - ARM)) / (2f * ARM));
            else
            {
                // A kerb stands at the break between the road and its bank: it is level with the road, and runs along it.
                Vector2 before = section.Place(stone.Middle.x - ARM, stone.Middle.y + stone.Bed), after = section.Place(stone.Middle.x + ARM, stone.Middle.y + stone.Bed);
                var run = after - before;
                slope = run * ((ground(after.x, after.y) - ground(before.x, before.y)) / Mathf.Max(1e-4f, run.sqrMagnitude));
            }
            slope += stone.Tilt;
            var up = new Vector3(-slope.x, 1f, -slope.y).normalized;
            var centre = middle - min;
            var seed = (uint)road.Seed + 71u;

            // The top at a place of the road, given as metres along it and aside, and in the world.
            float Top(Vector2 p, Vector2 at)
            {
                var y = level + stone.Lift + slope.x * (at.x - middle.x) + slope.y * (at.y - middle.y);
                y += 0.007f * (2f * TerrainTileDetail.Noise(at.x / 0.23f, at.y / 0.23f, seed) - 1f);
                if (stone.Grooved && road.Gauge > 0.1f)
                {
                    var off = (Mathf.Abs(p.y) - 0.5f * road.Gauge) / RUT_WIDTH;
                    y -= RUT_DEPTH * road.Wear.Ruts * Mathf.Exp(-0.5f * off * off);
                }
                return y;
            }
            int Vertex(Part part, Vector2 at, float y, Vector3 normal)
            {
                part.Vertices.Add(new Vector3(at.x - min.x, y - originY, at.y - min.y));
                part.Normals.Add(normal.normalized);
                part.Centres.Add(centre);
                part.States.Add(new Vector2(y - ground(at.x, at.y), stone.Own));
                return part.Vertices.Count - 1;
            }

            var n = stone.Outline.Count;
            var points = stone.Outline.ConvertAll(p => section.Place(p.x, p.y));
            int first = whole.Vertices.Count, plainFirst = plain.Vertices.Count;
            for (var i = 0; i < n; i++)
            {
                var at = points[i];
                var side = points[(i + 1) % n] - points[(i + n - 1) % n];
                var out2 = new Vector2(side.y, -side.x).normalized;   // away from the stone, whichever way its outline runs
                if (Vector2.Dot(out2, at - middle) < 0f) out2 = -out2;
                var outward = new Vector3(out2.x, 0f, out2.y);
                var y = Top(stone.Outline[i], at);
                var foot = Mathf.Min(y - 0.05f, ground(at.x, at.y) - BURIED);
                Vertex(whole, at + out2 * 0.01f, foot, outward + 0.1f * up);
                Vertex(whole, at, y - stone.Bevel * (0.5f + Hash(i, n, seed + 3u + (uint)(stone.Own * 1000f))), outward + 0.8f * up);
                var inward = middle - at;
                var share = Mathf.Min(0.45f, stone.Inset * (0.7f + 0.6f * Hash(i, n, seed + (uint)(stone.Own * 1000f))) / Mathf.Max(0.01f, inward.magnitude));
                var inner = at + inward * share;
                Vertex(whole, inner, Top(Vector2.Lerp(stone.Outline[i], stone.Middle, share), inner), up + 0.05f * outward);
                if (i % 2 != 0) continue;
                Vertex(plain, at + out2 * 0.02f, Mathf.Min(y - 0.04f, ground(at.x, at.y) - 0.04f), outward + 0.4f * up);
                Vertex(plain, at - out2 * 0.01f, y - 0.004f, up + 0.1f * outward);
            }
            var hub = Vertex(whole, middle, Top(stone.Middle, middle), up);
            for (var i = 0; i < n; i++)
            {
                int a = first + i * 3, b = first + (i + 1) % n * 3;
                Triangle(whole, a, b, a + 1);
                Triangle(whole, a + 1, b, b + 1);
                Triangle(whole, a + 1, b + 1, a + 2);
                Triangle(whole, a + 2, b + 1, b + 2);
                Triangle(whole, a + 2, b + 2, hub);
            }
            var corners = (n + 1) / 2;
            for (var i = 0; i < corners; i++)
            {
                int a = plainFirst + i * 2, b = plainFirst + (i + 1) % corners * 2;
                Triangle(plain, a, b, a + 1);
                Triangle(plain, a + 1, b, b + 1);
                if (i > 0 && i < corners - 1) Triangle(plain, plainFirst + 1, a + 1, b + 1);
            }
        }

        // One triangle, turned so that its front is on the side its corners' normals point to.
        internal static void Triangle(Part part, int a, int b, int c)
        {
            var face = Vector3.Cross(part.Vertices[b] - part.Vertices[a], part.Vertices[c] - part.Vertices[a]);
            if (face.sqrMagnitude < 1e-12f) return;
            if (Vector3.Dot(face, part.Normals[a] + part.Normals[b] + part.Normals[c]) < 0f) (b, c) = (c, b);
            part.Triangles.Add(a);
            part.Triangles.Add(b);
            part.Triangles.Add(c);
        }

        // Brings the map up to date with one stone: at each texel, metres to the nearest edge, below 0 inside a stone.
        private static void Draw(float[] distances, List<Vector2> outline)
        {
            float x0 = float.MaxValue, x1 = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue;
            foreach (var p in outline)
            {
                x0 = Mathf.Min(x0, p.x); x1 = Mathf.Max(x1, p.x);
                z0 = Mathf.Min(z0, p.y); z1 = Mathf.Max(z1, p.y);
            }
            int u0 = Mathf.Max(0, Mathf.FloorToInt((x0 - MAP_RANGE) / MAP_SPACING)), u1 = Mathf.Min(MAP_SIDE - 1, Mathf.CeilToInt((x1 + MAP_RANGE) / MAP_SPACING));
            int v0 = Mathf.Max(0, Mathf.FloorToInt((z0 - MAP_RANGE) / MAP_SPACING)), v1 = Mathf.Min(MAP_SIDE - 1, Mathf.CeilToInt((z1 + MAP_RANGE) / MAP_SPACING));
            for (var v = v0; v <= v1; v++)
                for (var u = u0; u <= u1; u++)
                {
                    var p = new Vector2(u * MAP_SPACING, v * MAP_SPACING);
                    var nearest = float.MaxValue;
                    var inside = false;
                    for (int i = 0, j = outline.Count - 1; i < outline.Count; j = i++)
                    {
                        Vector2 a = outline[j], b = outline[i];
                        var ab = b - a;
                        var t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(1e-8f, ab.sqrMagnitude));
                        nearest = Mathf.Min(nearest, (p - a - ab * t).sqrMagnitude);
                        if (a.y > p.y != b.y > p.y && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
                    }
                    var distance = Mathf.Sqrt(nearest) * (inside ? -1f : 1f);
                    var texel = v * MAP_SIDE + u;
                    if (distance < distances[texel]) distances[texel] = distance;
                }
        }

        // The part of a convex shape on the near side of a line: where dot(way, p) <= line.
        private static List<Vector2> Cut(List<Vector2> shape, Vector2 way, float line)
        {
            var kept = new List<Vector2>(shape.Count + 1);
            for (var i = 0; i < shape.Count; i++)
            {
                Vector2 a = shape[i], b = shape[(i + 1) % shape.Count];
                float da = Vector2.Dot(way, a) - line, db = Vector2.Dot(way, b) - line;
                if (da <= 0f) kept.Add(a);
                if (da < 0f != db < 0f && Mathf.Abs(da - db) > 1e-9f) kept.Add(Vector2.Lerp(a, b, da / (da - db)));
            }
            return kept;
        }

        // The shape without its shortest sides: each such side becomes one corner at its middle.
        private static List<Vector2> Join(List<Vector2> shape)
        {
            var kept = new List<Vector2>(shape);
            for (var i = 0; i < kept.Count && kept.Count > 3;)
            {
                var next = (i + 1) % kept.Count;
                if ((kept[next] - kept[i]).sqrMagnitude >= MIN_SIDE * MIN_SIDE) { i++; continue; }
                kept[i] = 0.5f * (kept[i] + kept[next]);
                kept.RemoveAt(next);
                i = 0;
            }
            return kept;
        }

        // The outline with its corners worn off by about `off` metres each, no two alike: two points for each corner.
        private static List<Vector2> Wear(List<Vector2> shape, float off, uint seed)
        {
            var worn = new List<Vector2>(shape.Count * 2);
            for (var i = 0; i < shape.Count; i++)
            {
                Vector2 p = shape[i], before = shape[(i + shape.Count - 1) % shape.Count] - p, after = shape[(i + 1) % shape.Count] - p;
                var place = Mathf.RoundToInt(p.x * 100f);
                var other = Mathf.RoundToInt(p.y * 100f);
                worn.Add(p + before.normalized * Mathf.Min(0.4f * before.magnitude, off * (0.5f + Hash(place, other, seed + 51u))));
                worn.Add(p + after.normalized * Mathf.Min(0.4f * after.magnitude, off * (0.5f + Hash(place, other, seed + 53u))));
            }
            return worn;
        }

        private static float Area(List<Vector2> shape)
        {
            var twice = 0f;
            for (int i = 0, j = shape.Count - 1; i < shape.Count; j = i++)
                twice += (shape[j].x - shape[0].x) * (shape[i].y - shape[0].y) - (shape[i].x - shape[0].x) * (shape[j].y - shape[0].y);
            return Mathf.Abs(twice) * 0.5f;
        }

        private static Vector2 Middle(List<Vector2> shape)
        {
            if (shape.Count == 0) return Vector2.zero;
            var sum = Vector2.zero;
            foreach (var p in shape) sum += p;
            return sum / shape.Count;
        }

        // A number 0..1 that is always the same for the same cell and seed.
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

        private const string COBBLES_PATH = "Assets/Materials/tex_road_cobbles_1.asset";   // raise the number when the picture changes
        internal const int COBBLES_SIDE = 1024;
        private const float COBBLES_METRES = 4f;        // NA_ROAD_COBBLES_METRES in the shader
        private const int COBBLES_ACROSS = 27;          // stones across the picture: about 15 cm each
        private const float COBBLE_HEIGHT = 0.03f;      // metres from the bottom of the joints to the top of the highest cobble
        private const float COBBLE_SLOPE = 1.5f;        // the steepest slope the picture holds (NA_ROAD_COBBLES_SLOPE in the shader)

        /// <summary>The picture cobbles are drawn from, made and saved the first time it is asked for.</summary>
        internal static Texture2D Cobbles()
        {
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(COBBLES_PATH);
            if (texture != null) return texture;
            texture = new Texture2D(COBBLES_SIDE, COBBLES_SIDE, TextureFormat.RGBA32, true, true)
            {
                name = "tex_road_cobbles", filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Repeat, anisoLevel = 8
            };
            texture.SetPixelData(CobblePixels(), 0);
            texture.Apply(true, false);
            AssetDatabase.CreateAsset(texture, COBBLES_PATH);
            return texture;
        }

        /// <summary>COBBLES_SIDE x COBBLES_SIDE texels of four bytes that repeat without a seam: slope along X and Z, height 0..1, and a number of each stone's own.</summary>
        internal static byte[] CobblePixels()
        {
            const int S = COBBLES_SIDE, N = COBBLES_ACROSS;
            const float CELL = COBBLES_METRES / N;
            static int Wrap(int i) => (i % N + N) % N;
            // Every other row is moved by half a stone, and no stone is quite in its place.
            static Vector2 Site(int i, int j) => new(
                (i + 0.5f + 0.34f * (2f * Hash(Wrap(i), Wrap(j), 901u) - 1f)) * CELL,
                (j + 0.5f + 0.34f * (2f * Hash(Wrap(i), Wrap(j), 902u) - 1f)) * CELL);
            var heights = new float[S * S];
            var owns = new float[S * S];
            for (var v = 0; v < S; v++)
                for (var u = 0; u < S; u++)
                {
                    var p = new Vector2((u + 0.5f) * COBBLES_METRES / S, (v + 0.5f) * COBBLES_METRES / S);
                    // The outlines waver a little, as broken stone does.
                    var at = p + 0.02f * new Vector2(Ripple(p, 40, 911u) - 0.5f, Ripple(p, 40, 912u) - 0.5f);
                    int i0 = Mathf.FloorToInt(at.x / CELL), j0 = Mathf.FloorToInt(at.y / CELL), bi = i0, bj = j0;
                    var nearest = float.MaxValue;
                    for (var j = j0 - 1; j <= j0 + 1; j++)
                        for (var i = i0 - 1; i <= i0 + 1; i++)
                        {
                            var d = (Site(i, j) - at).sqrMagnitude;
                            if (d >= nearest) continue;
                            nearest = d;
                            bi = i;
                            bj = j;
                        }
                    // Metres to the stone's side. Adding the sides up softly rounds the corners between them.
                    var site = Site(bi, bj);
                    var sum = 0f;
                    for (var j = bj - 2; j <= bj + 2; j++)
                        for (var i = bi - 2; i <= bi + 2; i++)
                        {
                            if (i == bi && j == bj) continue;
                            var across = Site(i, j) - site;
                            var reach = across.magnitude;
                            sum += Mathf.Exp(-(0.5f * reach - Vector2.Dot(at - site, across / reach)) / 0.007f);
                        }
                    var side = -0.007f * Mathf.Log(sum);
                    int wi = Wrap(bi), wj = Wrap(bj);
                    var t = Mathf.Clamp01((side - 0.004f) / (0.026f + 0.014f * Hash(wi, wj, 903u)));
                    var dome = Mathf.Sqrt(1f - (1f - t) * (1f - t));
                    // Each stands a little higher or lower, leans a little, and has a worn, uneven top.
                    var lean = new Vector2(2f * Hash(wi, wj, 904u) - 1f, 2f * Hash(wi, wj, 905u) - 1f);
                    var own = 0.82f + 0.18f * Hash(wi, wj, 906u);
                    var h = dome * (own + 1.1f * Vector2.Dot(at - site, lean) - 0.1f * (Ripple(p, 90, 913u) - 0.3f)) - 0.05f * (1f - dome) * Ripple(p, 170, 914u);
                    heights[v * S + u] = Mathf.Clamp01(0.06f + 0.94f * h);
                    owns[v * S + u] = Hash(wi, wj, 907u);
                }
            var pixels = new byte[S * S * 4];
            const float ACROSS = 2f * COBBLES_METRES / S;
            for (var v = 0; v < S; v++)
                for (var u = 0; u < S; u++)
                {
                    float Height(int du, int dv) => heights[(v + dv + S) % S * S + (u + du + S) % S];
                    var dx = (Height(1, 0) - Height(-1, 0)) * COBBLE_HEIGHT / ACROSS;
                    var dz = (Height(0, 1) - Height(0, -1)) * COBBLE_HEIGHT / ACROSS;
                    var texel = (v * S + u) * 4;
                    pixels[texel] = Byte(0.5f + 0.5f * dx / COBBLE_SLOPE);
                    pixels[texel + 1] = Byte(0.5f + 0.5f * dz / COBBLE_SLOPE);
                    pixels[texel + 2] = Byte(Height(0, 0));
                    pixels[texel + 3] = Byte(owns[v * S + u]);
                }
            return pixels;

            static byte Byte(float share) => (byte)Mathf.RoundToInt(Mathf.Clamp01(share) * 255f);

            // Smooth noise 0..1 that repeats with the picture, `across` bumps along it.
            static float Ripple(Vector2 p, int across, uint seed)
            {
                float x = p.x / COBBLES_METRES * across, z = p.y / COBBLES_METRES * across;
                int i = Mathf.FloorToInt(x), j = Mathf.FloorToInt(z);
                float fx = x - i, fz = z - j;
                fx = fx * fx * (3f - 2f * fx);
                fz = fz * fz * (3f - 2f * fz);
                float At(int a, int b) => Hash((a % across + across) % across, (b % across + across) % across, seed);
                return Mathf.Lerp(Mathf.Lerp(At(i, j), At(i + 1, j), fx), Mathf.Lerp(At(i, j + 1), At(i + 1, j + 1), fx), fz);
            }
        }
    }
}
