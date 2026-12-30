using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>The automatic layouts a cave can grow from a node.</summary>
    internal enum CaveStyle { Network = 0, Hall = 1, Tube = 2, Shaft = 3, Rift = 4, Grotto = 5 }

    /// <summary>
    /// Automatic layouts, grown as ordinary nodes from a node of a cave, so they can be edited like nodes placed by hand. The mouth
    /// and the way in to the first chamber are placed by hand (any angle, any length); <see cref="Grow"/> then makes the node at the
    /// end of that way the layout's first chamber (or, for a tube or a shaft, the start of its main passage) and builds the rest on
    /// from it: chambers as chamber nodes, passages as chains of nodes about <see cref="NODE_SPACING"/> apart. The layout is turned
    /// to head on the way the way in heads, and nothing of it is higher than the node it grows from. Nodes make a tree, so a style's
    /// loops (a network's extra links) are left out.
    /// </summary>
    internal static class CaveLayout
    {
        private const float NODE_SPACING = 15f;   // metres between the nodes a layout's passage becomes
        private const float TOUCH = 12f;          // metres from a node at which a passage of the layout starts from it
        private const float GRAPH_GRADE = 0.28f;  // the steepest climb between two chambers of a network
        private const float COVER = CaveGraph.ROOF_LEAST + 4f;   // metres of ground kept over a grown layout's roofs, at least

        /// <summary>
        /// Grows a layout from a node that has a way in (a node built on from another). With <paramref name="ground"/>, chambers and
        /// passages are made no taller than leaves <see cref="COVER"/> metres of ground over their roofs (down to the camera's
        /// least height). Returns how many nodes it added, or 0 when the node is the mouth itself.
        /// </summary>
        internal static int Grow(Cave cave, int from, CaveStyle style, int seed, GroundAt ground = null)
        {
            if (from <= 0 || from >= cave.Nodes.Count || cave.Nodes[from].Parent < 0) return 0;
            var random = new CaveRandom(seed);
            var made = new Made();
            Vector3 inner;
            switch (style)
            {
                case CaveStyle.Hall: inner = Hall(random, made); break;
                case CaveStyle.Tube: inner = Tube(random, made); break;
                case CaveStyle.Shaft: inner = Shaft(random, made); break;
                case CaveStyle.Rift: inner = Rift(random, made); break;
                case CaveStyle.Grotto: inner = Grotto(random, made); break;
                default: inner = Network(random, made); break;
            }

            // Turn the layout so it heads on the way the way in heads, and keep all of it at or below the node it grows from.
            var start = cave.Nodes[from];
            var heading = start.Floor - cave.Nodes[start.Parent].Floor;
            heading.y = 0f;
            if (heading.sqrMagnitude < 1e-4f) heading = Vector3.forward;
            var centre = Vector3.zero;
            var count = 0;
            foreach (var room in made.Rooms) { centre += room.Floor; count++; }
            foreach (var way in made.Ways)
                foreach (var point in way.Points) { centre += point; count++; }
            var away = centre / Mathf.Max(1, count) - inner;
            away.y = 0f;
            if (away.sqrMagnitude < 1e-4f) away = Vector3.forward;
            var yaw = Vector3.SignedAngle(away, heading, Vector3.up);
            var turn = Quaternion.Euler(0f, yaw, 0f);
            Vector3 Place(Vector3 local)
            {
                var placed = start.Floor + turn * new Vector3(local.x - inner.x, 0f, local.z - inner.z);
                placed.y = start.Floor.y + Mathf.Min(0f, local.y - inner.y);
                return placed;
            }

            var added = cave.Nodes.Count;
            var roomNode = new int[made.Rooms.Count];
            Array.Fill(roomNode, -1);
            var chainNodes = new List<(Vector3 Local, int Node)>();   // the nodes passages became, where they lie in the layout
            int RoomAt(Vector3 local)
            {
                for (var r = 0; r < made.Rooms.Count; r++)
                    if (CaveShape.Chamber(made.Rooms[r].AsChamber(), local + Vector3.up) < 0f) return r;
                return -1;
            }
            int AddRoom(int r, int parent)
            {
                var room = made.Rooms[r];
                cave.Nodes.Add(new CaveNode
                {
                    Floor = Place(room.Floor), Parent = parent, Chamber = true, Size = room.Size, Yaw = Mathf.Repeat(room.Yaw + yaw, 360f),
                    Dome = room.Dome, Bulge = room.Bulge, Width = cave.Nodes[parent].Width, Height = cave.Nodes[parent].Height,
                });
                roomNode[r] = cave.Nodes.Count - 1;
                return roomNode[r];
            }

            // The node grown from: the first chamber, where the layout starts in one.
            var first = RoomAt(inner);
            if (first >= 0)
            {
                var room = made.Rooms[first];
                start.Chamber = true;
                start.Size = room.Size;
                if (ground != null && ground(start.Floor.x, start.Floor.z, out var above))   // no taller than the ground over it allows
                    start.Size.y = Mathf.Clamp(above - COVER - start.Floor.y, CaveDocument.MIN_PASSAGE_HEIGHT, room.Size.y);
                start.Yaw = Mathf.Repeat(room.Yaw + yaw, 360f);
                start.Dome = room.Dome;
                start.Bulge = room.Bulge;
                roomNode[first] = from;
            }
            chainNodes.Add((inner, from));

            // Where a passage of the layout meets what is built so far: a chamber already made, or a node a passage became.
            int Attached(Vector3 local)
            {
                var r = RoomAt(local);
                if (r >= 0) return roomNode[r];
                var best = -1;
                var nearest = TOUCH;
                foreach (var (place, node) in chainNodes)
                {
                    var distance = (place - local).magnitude;
                    if (distance >= nearest) continue;
                    nearest = distance;
                    best = node;
                }
                return best;
            }

            // A passage walked on from a node: a node every NODE_SPACING metres, a chamber node where it enters a chamber not yet made
            // (then on through it), and an end where it enters one already made, which would close a loop.
            void Walk(Way way, List<int> order, int parent)
            {
                var inside = RoomAt(way.Points[order[0]]);
                var walked = 0f;
                var last = way.Points[order[0]];
                for (var k = 1; k < order.Count; k++)
                {
                    var point = way.Points[order[k]];
                    walked += (point - last).magnitude;
                    last = point;
                    var room = RoomAt(point);
                    if (room >= 0 && room == inside) continue;
                    if (room >= 0)
                    {
                        if (roomNode[room] >= 0) return;
                        parent = AddRoom(room, parent);
                        inside = room;
                        walked = 0f;
                        continue;
                    }
                    inside = -1;
                    if (walked < NODE_SPACING && k < order.Count - 1) continue;
                    var i = order[k];
                    cave.Nodes.Add(new CaveNode
                    {
                        Floor = Place(point), Parent = parent, Round = way.Round,
                        Width = Mathf.Max(CaveDocument.MIN_PASSAGE_WIDTH, way.Widths[i]), Height = Mathf.Max(CaveDocument.MIN_PASSAGE_HEIGHT, way.Heights[i]),
                    });
                    parent = cave.Nodes.Count - 1;
                    chainNodes.Add((point, parent));
                    walked = 0f;
                }
            }

            // Passages are taken on, one at a time, wherever they meet what is built; one that meets it at both ends is a loop and
            // is left out.
            var used = new bool[made.Ways.Count];
            for (var changed = true; changed;)
            {
                changed = false;
                for (var w = 0; w < made.Ways.Count; w++)
                {
                    if (used[w]) continue;
                    var way = made.Ways[w];
                    var n = way.Points.Count;
                    if (n < 2) { used[w] = true; continue; }
                    var atStart = Attached(way.Points[0]);
                    var atEnd = Attached(way.Points[n - 1]);
                    if (atStart >= 0 && atEnd >= 0 && atStart != atEnd && RoomAt(way.Points[0]) >= 0 && RoomAt(way.Points[n - 1]) >= 0)
                    {
                        used[w] = true;
                        continue;
                    }
                    var meet = -1;
                    var node = -1;
                    for (var k = 0; k < n && meet < 0; k++)
                    {
                        node = Attached(way.Points[k]);
                        if (node >= 0) meet = k;
                    }
                    if (meet < 0) continue;
                    used[w] = true;
                    changed = true;
                    var forward = new List<int>();
                    for (var k = meet; k < n; k++) forward.Add(k);
                    var back = new List<int>();
                    for (var k = meet; k >= 0; k--) back.Add(k);
                    if (forward.Count > 1) Walk(way, forward, node);
                    if (back.Count > 1) Walk(way, back, node);
                }
            }
            // No taller than the ground over each node allows, so a tall style grown near the surface keeps its roofs under it
            // without moving any floor (which would make drops no one can walk).
            if (ground != null)
                for (var i = added; i < cave.Nodes.Count; i++)
                {
                    var node = cave.Nodes[i];
                    if (!ground(node.Floor.x, node.Floor.z, out var height)) continue;
                    var room = Mathf.Max(CaveDocument.MIN_PASSAGE_HEIGHT, height - COVER - node.Floor.y);
                    if (node.Chamber) node.Size.y = Mathf.Min(node.Size.y, room);
                    else node.Height = Mathf.Min(node.Height, room);
                }
            return cave.Nodes.Count - added;
        }

        /// <summary>Removes every node built on from a node, however far on, so a layout can be grown there again.</summary>
        internal static void Clear(Cave cave, int from)
        {
            for (var found = true; found;)
            {
                found = false;
                for (var i = cave.Nodes.Count - 1; i >= 0 && !found; i--)
                {
                    if (i == from || CaveGraph.Children(cave, i).Count > 0 || !Below(cave, i, from)) continue;
                    CaveGraph.Remove(cave, i);
                    if (i < from) from--;
                    found = true;
                }
            }
        }

        // Whether a node is built on from another, however far on.
        private static bool Below(Cave cave, int node, int from)
        {
            for (var p = cave.Nodes[node].Parent; p >= 0; p = cave.Nodes[p].Parent)
                if (p == from) return true;
            return false;
        }

        // What a style makes, in its own space: rooms and the passages between them.
        private sealed class Made
        {
            internal readonly List<Room> Rooms = new();
            internal readonly List<Way> Ways = new();
        }

        private sealed class Room
        {
            internal Vector3 Floor, Size;
            internal float Yaw, Dome, Bulge;
            internal CaveChamber AsChamber() => new() { Floor = Floor, Size = Size, Yaw = Yaw, Dome = Dome, Bulge = Bulge };
        }

        private sealed class Way
        {
            internal readonly List<Vector3> Points = new();
            internal readonly List<float> Widths = new();
            internal readonly List<float> Heights = new();
            internal float Round = 0.45f;
        }

        /// <summary>Karst network: five to eight chambers joined as a tree at gently different levels.</summary>
        private static Vector3 Network(CaveRandom random, Made made)
        {
            var count = random.Int(5, 9);
            var nodes = new List<Vector3>();
            for (var i = 0; i < count; i++)
            {
                var node = Vector3.zero;
                for (var attempt = 0; attempt < 60; attempt++)
                {
                    node = new Vector3(random.Range(25f, 195f), random.Range(8f, 30f), random.Range(25f, 195f));
                    if (nodes.TrueForAll(other => Flat(node - other) > 45f)) break;
                }
                nodes.Add(node);
            }
            var edges = Tree(nodes);
            Relax(nodes, edges);
            foreach (var node in nodes)
                AddRoom(made, node, new Vector3(random.Range(18f, 34f), random.Range(10f, 16f), random.Range(18f, 34f)), random.Range(0f, 180f), random.Range(0.2f, 0.5f), random.Range(0f, 0.25f));
            foreach (var (a, b) in edges) made.Ways.Add(Between(random, made, nodes[a], nodes[b]));
            return nodes[0];
        }

        /// <summary>One great hall with four to six side galleries round it.</summary>
        private static Vector3 Hall(CaveRandom random, Made made)
        {
            var centre = new Vector3(110f, 10f, 110f);
            AddRoom(made, centre, new Vector3(random.Range(60f, 80f), random.Range(30f, 40f), random.Range(45f, 60f)), random.Range(0f, 180f), 0.55f, 0.15f);
            var count = random.Int(4, 7);
            for (var i = 0; i < count; i++)
            {
                var angle = i * Mathf.PI * 2f / count + random.Range(-0.3f, 0.3f);
                var reach = random.Range(65f, 85f);
                var floor = centre + new Vector3(Mathf.Cos(angle) * reach, -random.Range(0f, 12f), Mathf.Sin(angle) * reach);
                AddRoom(made, floor, new Vector3(random.Range(14f, 22f), random.Range(9f, 13f), random.Range(14f, 22f)), angle * Mathf.Rad2Deg, 0.3f, 0.1f);
                made.Ways.Add(Between(random, made, centre + new Vector3(Mathf.Cos(angle) * 20f, 0f, Mathf.Sin(angle) * 20f), floor, wiggle: 5f));
            }
            return centre;
        }

        /// <summary>Lava tube: one long winding round tube with two collapse chambers and three side spurs.</summary>
        private static Vector3 Tube(CaveRandom random, Made made)
        {
            var a = new Vector3(10f, 30f, random.Range(40f, 180f));
            var b = new Vector3(215f, 12f, random.Range(40f, 180f));
            var points = Path(random, made, a, b, 30f, 22);
            var tube = new Way { Round = 0.5f };
            foreach (var point in points) Add(tube, point, random.Range(9f, 13f), random.Range(8f, 11f));
            made.Ways.Add(tube);
            foreach (var i in new[] { 6, 14 }) AddRoom(made, points[i], new Vector3(26f, 14f, 30f), random.Range(0f, 180f), 0.6f, 0.2f);
            foreach (var i in new[] { 4, 11, 18 })
            {
                var from = points[i];
                var to = from + new Vector3(random.Range(-35f, 35f), -random.Range(0f, 3f), (random.Value() < 0.5f ? -1f : 1f) * random.Range(25f, 40f));
                made.Ways.Add(Between(random, made, from, to, 5.5f, 7f, 6.2f, 7.5f, 6f));
            }
            return points[0];
        }

        /// <summary>Three levels round a deep shaft, joined by a ramp that spirals down its side; grown from the ramp's top.</summary>
        private static Vector3 Shaft(CaveRandom random, Made made)
        {
            var centre = new Vector3(110f, 0f, 110f);
            AddRoom(made, centre + new Vector3(0f, 4f, 0f), new Vector3(26f, 60f, 26f), 0f, 0.15f, 0.05f);
            Vector3 Spiral(float t) => centre + new Vector3(Mathf.Cos(t * Mathf.PI * 2f * 1.6f) * 24f, 4f + t * 44f, Mathf.Sin(t * Mathf.PI * 2f * 1.6f) * 24f);
            var ramp = new Way();
            for (var i = 24; i >= 0; i--) Add(ramp, Spiral(i / 24f), 6.5f, 7f);   // from the top down, so it is walked from where it grows
            made.Ways.Add(ramp);
            made.Ways.Add(Between(random, made, Spiral(0f), centre + new Vector3(0f, 4f, 0f), wiggle: 2f));
            foreach (var level in new[] { 4f, 26f, 48f })
            {
                var count = random.Int(2, 4);
                var t = (level - 4f) / 44f;
                for (var i = 0; i < count; i++)
                {
                    var from = Spiral(Mathf.Clamp01(t + random.Range(-0.04f, 0.04f)));
                    var angle = Mathf.Atan2(from.z - centre.z, from.x - centre.x) + random.Range(-0.6f, 0.6f);
                    var reach = random.Range(60f, 90f);
                    var floor = new Vector3(centre.x + Mathf.Cos(angle) * reach, from.y, centre.z + Mathf.Sin(angle) * reach);
                    AddRoom(made, floor, new Vector3(random.Range(16f, 26f), random.Range(9f, 12f), random.Range(16f, 26f)), angle * Mathf.Rad2Deg, 0.3f, 0.15f);
                    made.Ways.Add(Between(random, made, from, floor, wiggle: 6f));
                }
            }
            return Spiral(1f);
        }

        /// <summary>Four tall, narrow fissures (still at least 5 m wide) crossed by wider ways with chambers where they meet.</summary>
        private static Vector3 Rift(CaveRandom random, Made made)
        {
            var crossings = new List<(Vector3, Vector3)>();
            for (var i = 0; i < 4; i++)
            {
                var a = new Vector3(random.Range(10f, 60f), random.Range(6f, 14f), 20f + i * 55f);
                var b = new Vector3(random.Range(160f, 210f), random.Range(6f, 14f), 20f + i * 55f + random.Range(-25f, 25f));
                var points = Path(random, made, a, b, 10f, 0);
                var rift = new Way { Round = 0.25f };
                foreach (var point in points) Add(rift, point, random.Range(5.2f, 7f), random.Range(16f, 26f));
                made.Ways.Add(rift);
                crossings.Add((points[points.Count / 3], points[2 * points.Count / 3]));
            }
            for (var i = 0; i < 3; i++)
            {
                var from = i % 2 == 0 ? crossings[i].Item1 : crossings[i].Item2;
                var to = i % 2 == 0 ? crossings[i + 1].Item1 : crossings[i + 1].Item2;
                made.Ways.Add(Between(random, made, from, to, 7f, 10f, 10f, 14f, 8f));
                AddRoom(made, from, new Vector3(24f, 18f, 24f), random.Range(0f, 180f), 0.4f, 0.1f);
            }
            return crossings[0].Item1;
        }

        /// <summary>
        /// Four or five broad, low chambers with dished floors, joined as a tree, each a little lower than the one before it from the
        /// first: the style for a stream that ends in a cave lake.
        /// </summary>
        private static Vector3 Grotto(CaveRandom random, Made made)
        {
            var count = random.Int(4, 6);
            var nodes = new List<Vector3>();
            for (var i = 0; i < count; i++)
            {
                var node = Vector3.zero;
                for (var attempt = 0; attempt < 60; attempt++)
                {
                    node = new Vector3(random.Range(30f, 190f), 3f, random.Range(30f, 190f));
                    if (nodes.TrueForAll(other => (node - other).magnitude > 50f)) break;
                }
                nodes.Add(node);
            }
            var edges = Tree(nodes);
            var depth = new int[count];
            for (var i = 1; i < count; i++) depth[i] = -1;
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var (a, b) in edges)
                {
                    if (depth[a] >= 0 && depth[b] < 0) { depth[b] = depth[a] + 1; changed = true; }
                    if (depth[b] >= 0 && depth[a] < 0) { depth[a] = depth[b] + 1; changed = true; }
                }
            }
            for (var i = 0; i < count; i++)
            {
                nodes[i] -= new Vector3(0f, 1.5f * depth[i], 0f);
                AddRoom(made, nodes[i], new Vector3(random.Range(30f, 45f), random.Range(10f, 13f), random.Range(30f, 45f)), random.Range(0f, 180f), 0.45f, 0.3f);
            }
            foreach (var (a, b) in edges) made.Ways.Add(Between(random, made, nodes[a], nodes[b], 8f, 12f));
            return nodes[0];
        }

        private static void AddRoom(Made made, Vector3 floor, Vector3 size, float yaw, float dome, float bulge)
            => made.Rooms.Add(new Room { Floor = floor, Size = size, Yaw = Mathf.Repeat(yaw, 360f), Dome = dome, Bulge = bulge });

        private static void Add(Way way, Vector3 point, float width, float height)
        {
            way.Points.Add(point);
            way.Widths.Add(width);
            way.Heights.Add(height);
        }

        /// <summary>A passage from floor a to floor b, wandering from side to side by about <paramref name="wiggle"/> metres.</summary>
        private static Way Between(CaveRandom random, Made made, Vector3 a, Vector3 b,
            float widthLow = 6f, float widthHigh = 9f, float heightLow = 6.5f, float heightHigh = 9f, float wiggle = 8f)
        {
            var way = new Way();
            foreach (var point in Path(random, made, a, b, wiggle, 0)) Add(way, point, random.Range(widthLow, widthHigh), random.Range(heightLow, heightHigh));
            return way;
        }

        /// <summary>
        /// The floor points of a passage from a to b, one about every 6 m (or <paramref name="count"/> stretches). The floor stays at
        /// the level of each end until the passage has left the rooms there, and climbs evenly between.
        /// </summary>
        private static List<Vector3> Path(CaveRandom random, Made made, Vector3 a, Vector3 b, float wiggle, int count)
        {
            var length = (b - a).magnitude;
            if (count <= 0) count = Mathf.Max(6, (int)(length / 6f));
            var side = Vector3.Cross(Vector3.up, b - a);
            side = side.sqrMagnitude > 1e-6f ? side.normalized : Vector3.right;
            var phase = random.Value() * Mathf.PI * 2f;
            var leaveA = Leave(made, a, b, length);
            var leaveB = Leave(made, b, a, length);
            var points = new List<Vector3>(count + 1);
            for (var i = 0; i <= count; i++)
            {
                var t = i / (float)count;
                var point = Vector3.Lerp(a, b, t);
                var climb = Mathf.Clamp01((t - leaveA) / Mathf.Max(1f - leaveA - leaveB, 1e-3f));
                point.y = Mathf.Lerp(a.y, b.y, climb);
                if (i > 0 && i < count)
                    point += side * (Mathf.Sin(t * Mathf.PI * 2f + phase) * wiggle * Mathf.Sin(t * Mathf.PI) + random.Normal(0f, wiggle * 0.25f));
                points.Add(point);
            }
            return points;
        }

        // The share of the way from p0 towards p1 at which a point 1 m above the floor is out of every room made so far, plus 5 m.
        private static float Leave(Made made, Vector3 p0, Vector3 p1, float length)
        {
            for (var i = 0; i <= 60; i++)
            {
                var u = i * 0.01f;
                var point = Vector3.Lerp(p0, p1, u) + Vector3.up;
                if (made.Rooms.TrueForAll(room => CaveShape.Chamber(room.AsChamber(), point) > 0f)) return Mathf.Min(u + 5f / Mathf.Max(length, 1f), 0.4f);
            }
            return 0.4f;
        }

        /// <summary>The shortest tree joining the nodes, from the first.</summary>
        private static List<(int, int)> Tree(List<Vector3> nodes)
        {
            var edges = new List<(int, int)>();
            var used = new HashSet<int> { 0 };
            while (used.Count < nodes.Count)
            {
                var best = (Distance: float.MaxValue, A: 0, B: 0);
                foreach (var a in used)
                    for (var b = 0; b < nodes.Count; b++)
                    {
                        if (used.Contains(b)) continue;
                        var distance = (nodes[a] - nodes[b]).magnitude;
                        if (distance < best.Distance) best = (distance, a, b);
                    }
                edges.Add((best.A, best.B));
                used.Add(best.B);
            }
            return edges;
        }

        // Pulls linked nodes' heights together until no link climbs more than GRAPH_GRADE over its length less the chambers' 36 m.
        private static void Relax(List<Vector3> nodes, List<(int, int)> edges)
        {
            for (var pass = 0; pass < 50; pass++)
                foreach (var (i, j) in edges)
                {
                    var most = GRAPH_GRADE * Mathf.Max(Flat(nodes[i] - nodes[j]) - 36f, 4f);
                    var rise = nodes[j].y - nodes[i].y;
                    if (Mathf.Abs(rise) <= most) continue;
                    var fix = (Mathf.Abs(rise) - most) * 0.5f * Mathf.Sign(rise);
                    nodes[i] += new Vector3(0f, fix, 0f);
                    nodes[j] -= new Vector3(0f, fix, 0f);
                }
        }

        private static float Flat(Vector3 v) => new Vector2(v.x, v.z).magnitude;
    }

    /// <summary>A small repeatable random source, so a seed lays out the same cave on every machine and Unity version.</summary>
    internal sealed class CaveRandom
    {
        private uint _state;

        internal CaveRandom(int seed)
        {
            _state = unchecked((uint)seed * 747796405u + 2891336453u);
            if (_state == 0u) _state = 1u;
        }

        /// <summary>0 (included) to 1 (not included).</summary>
        internal float Value()
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (_state >> 8) * (1f / 16777216f);
        }

        internal float Range(float low, float high) => low + (high - low) * Value();

        /// <summary>low (included) to high (not included).</summary>
        internal int Int(int low, int high) => low + Math.Min((int)(Value() * (high - low)), high - low - 1);

        internal float Normal(float mean, float spread)
        {
            var u = Mathf.Max(Value(), 1e-7f);
            return mean + spread * Mathf.Sqrt(-2f * Mathf.Log(u)) * Mathf.Cos(2f * Mathf.PI * Value());
        }
    }
}
