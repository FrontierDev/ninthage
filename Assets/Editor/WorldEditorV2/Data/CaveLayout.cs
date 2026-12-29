using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Lays out a whole cave system from a style, a seed and the place of its mouth. The layout is worked out in a space of its own,
    /// about 220 m square, and then turned and moved so that its entrance passage ends at the mouth, heading into the hill.
    /// Rules every style keeps, so that a player can walk from the mouth to every chamber:
    /// passages stay level until they have left the chambers at their ends, then climb evenly; passages between chambers climb at
    /// most about 16 degrees and the entrance about 17; the entrance passage heads the way that keeps it furthest from the rest.
    /// </summary>
    internal static class CaveLayout
    {
        private const float GRAPH_GRADE = 0.28f;      // the steepest climb between two chambers of a network
        private const float ENTRANCE_GRADE = 0.3f;    // the entrance passage's climb, as a fraction
        private const float ENTRANCE_LEVEL = 30f;     // metres of the entrance passage that do not count towards its climb
        private const int HEADINGS = 16;              // headings tried for the entrance passage
        private const float CLEAR_WANT = 8f;          // metres a straight entrance keeps from the rest of the cave before the cave is turned for it
        private const float CLEAR_MORE = 4f;          // metres a walked-in entrance runs level past the wall of the chamber it leads to
        private const float STRAIGHT_STEP = 6f;       // metres between the sections of a straight entrance

        /// <summary>
        /// Replaces the cave's chambers and passages with a new layout. <paramref name="mouth"/> is the world position of the mouth's
        /// floor and <paramref name="inward"/> the heading into the hill, in degrees about the vertical (0 is +Z, 90 is +X).
        /// <paramref name="depth"/> is about how far below the mouth the cave's main level lies.
        /// </summary>
        internal static void LayOut(Cave cave, CaveStyle style, int seed, Vector3 mouth, float inward, float depth)
        {
            var random = new CaveRandom(seed);
            var made = new Made();
            Vector3 inner, outer;
            switch (style)
            {
                case CaveStyle.Hall: Hall(random, made, out inner, out outer); break;
                case CaveStyle.Tube: Tube(random, made, out inner, out outer); break;
                case CaveStyle.Shaft: Shaft(random, made, out inner, out outer); break;
                case CaveStyle.Rift: Rift(random, made, out inner, out outer); break;
                case CaveStyle.Grotto: Grotto(random, made, out inner, out outer); break;
                default: Network(random, made, out inner, out outer); break;
            }
            outer.y = inner.y + Mathf.Max(depth, 8f);

            // The entrance climbs at most ENTRANCE_GRADE, and heads the way that keeps it clearest of everything else.
            var rise = outer.y - inner.y;
            var flat = new Vector2(outer.x - inner.x, outer.z - inner.z).magnitude;
            var run = Mathf.Max(rise / ENTRANCE_GRADE + ENTRANCE_LEVEL, flat);
            var best = float.MinValue;
            var probe = new Cave { Chambers = made.Chambers, Passages = made.Passages };
            for (var k = 0; k < HEADINGS; k++)
            {
                var angle = k * Mathf.PI * 2f / HEADINGS;
                var end = inner + new Vector3(Mathf.Cos(angle) * run, rise, Mathf.Sin(angle) * run);
                var clear = float.MaxValue;
                for (var i = 0; i < 24; i++)
                {
                    var u = Mathf.Lerp(0.2f, 1f, i / 23f);
                    clear = Mathf.Min(clear, CaveShape.Distance(probe, Vector3.Lerp(inner, end, u)));
                }
                if (clear <= best) continue;
                best = clear;
                outer = end;
            }
            var entrance = Between(random, made, inner, outer, 7f, 9f, 7f, 8f, 10f);
            made.Passages.Add(entrance);

            // Turn the layout about its mouth so the entrance heads into the hill, then move it onto the mouth.
            var into = inner - outer;
            var turn = Quaternion.Euler(0f, inward - Mathf.Atan2(into.x, into.z) * Mathf.Rad2Deg, 0f);
            var yaw = turn.eulerAngles.y;
            Vector3 Place(Vector3 local) => mouth + turn * (local - outer);
            foreach (var chamber in made.Chambers)
            {
                chamber.Floor = Place(chamber.Floor);
                chamber.Yaw = Mathf.Repeat(chamber.Yaw + yaw, 360f);
            }
            foreach (var passage in made.Passages)
                foreach (var section in passage.Sections) section.Floor = Place(section.Floor);

            cave.Style = style;
            cave.Seed = seed;
            cave.Chambers = made.Chambers;
            cave.Passages = made.Passages;
            cave.Entrance = made.Passages.Count - 1;
            Pitch(cave, cave.MouthAngle);
        }

        /// <summary>
        /// Sets how steeply the entrance goes down, in degrees, and lays it out again: one straight passage from the mouth, heading
        /// the way it headed, at that angle down to the level of the chamber it leads to. The rest of the cave moves, level, so
        /// that chamber's end of the entrance is where the straight way comes down: at 90 the entrance is a drop straight into it.
        /// The mouth stays where it is.
        /// </summary>
        internal static void Pitch(Cave cave, float degrees)
        {
            cave.MouthAngle = Mathf.Clamp(degrees, CaveDocument.LEAST_ANGLE, 90f);
            if (!cave.Mouth(out var mouth, out var outward)) return;
            cave.MouthOutward = outward;
            var entrance = cave.Passages[cave.Entrance];
            var inner = entrance.Sections[0];
            var top = mouth.Floor;
            var depth = top.y - inner.Floor.y;
            if (depth < 1f) return;   // the cave lies level with the mouth or above it: there is nothing to go down
            var run = cave.MouthAngle >= 89.9f ? 0f : depth / Mathf.Tan(cave.MouthAngle * Mathf.Deg2Rad);
            var foot = new Vector3(top.x - outward.x * run, inner.Floor.y, top.z - outward.z * run);
            // A way walked in comes down outside the chamber and goes on level into it, so there is no step at its wall; a hole's
            // way comes down into the chamber itself.
            var level = cave.MouthAngle <= CaveDocument.WALK_ANGLE ? Clear(cave, inner.Floor, outward, Mathf.Max(CaveDocument.MIN_PASSAGE_HEIGHT, inner.Height)) : 0f;
            var end = foot - outward * level;

            // The rest of the cave moves so the entrance's inner end is where the straight way, and its level part, end. It turns
            // about that end too, if it has to, so the straight way keeps clear of the cave's other passages and chambers.
            var yaw = ClearTurn(cave, inner.Floor, end, top);
            var turn = Quaternion.Euler(0f, yaw, 0f);
            Vector3 Place(Vector3 place) => end + turn * (place - inner.Floor);
            foreach (var chamber in cave.Chambers)
            {
                chamber.Floor = Place(chamber.Floor);
                chamber.Yaw = Mathf.Repeat(chamber.Yaw + yaw, 360f);
            }
            for (var p = 0; p < cave.Passages.Count; p++)
                if (p != cave.Entrance)
                    foreach (var section in cave.Passages[p].Sections) section.Floor = Place(section.Floor);

            var width = Mathf.Max(CaveDocument.MIN_PASSAGE_WIDTH, inner.Width);
            var height = Mathf.Max(CaveDocument.MIN_PASSAGE_HEIGHT, inner.Height);
            var count = Mathf.Max(1, Mathf.CeilToInt((top - foot).magnitude / STRAIGHT_STEP));
            var sections = new List<CaveSection>();
            if (level > 0f) sections.Add(new CaveSection { Floor = end, Width = width, Height = height });
            for (var i = 0; i <= count; i++)
                sections.Add(new CaveSection { Floor = i == count ? top : Vector3.Lerp(foot, top, i / (float)count), Width = width, Height = height });
            entrance.Sections = sections;
        }

        // The turn, in degrees about the inner end, that keeps a straight entrance from `end` up to `top` clearest of the rest of
        // the cave once it is moved there: none if that is clear by CLEAR_WANT already. The chamber the entrance starts in does not
        // count; the way starts in it.
        private static float ClearTurn(Cave cave, Vector3 inner, Vector3 end, Vector3 top)
        {
            var bestYaw = 0f;
            var best = float.MinValue;
            for (var k = 0; k < HEADINGS; k++)
            {
                var yaw = k * 360f / HEADINGS;
                var turn = Quaternion.Euler(0f, yaw, 0f);
                var probe = new Cave();
                foreach (var chamber in cave.Chambers)
                    if (CaveShape.Chamber(chamber, inner + Vector3.up) > 0f)
                        probe.Chambers.Add(new CaveChamber { Floor = end + turn * (chamber.Floor - inner), Size = chamber.Size, Yaw = chamber.Yaw + yaw, Dome = chamber.Dome, Bulge = chamber.Bulge });
                for (var p = 0; p < cave.Passages.Count; p++)
                {
                    if (p == cave.Entrance) continue;
                    var passage = new CavePassage { Round = cave.Passages[p].Round };
                    foreach (var section in cave.Passages[p].Sections)
                        passage.Sections.Add(new CaveSection { Floor = end + turn * (section.Floor - inner), Width = section.Width, Height = section.Height });
                    probe.Passages.Add(passage);
                }
                var clear = float.MaxValue;
                for (var i = 1; i <= 40; i++)
                    clear = Mathf.Min(clear, CaveShape.Distance(probe, Vector3.Lerp(end, top, i / 40f) + Vector3.up * 3f));
                if (k == 0 && clear >= CLEAR_WANT) return 0f;
                if (clear <= best + 0.5f) continue;   // only a clearly better turn is worth turning the cave for
                best = clear;
                bestYaw = yaw;
            }
            return bestYaw;
        }

        // How far from a chamber's floor, going a way, until the passage's height over the floor (twice over, for walls that bow
        // out higher up) is out of every chamber, plus CLEAR_MORE.
        private static float Clear(Cave cave, Vector3 from, Vector3 way, float height)
        {
            for (var walked = 0f; walked < 200f; walked += 1f)
            {
                var clear = true;
                for (var up = 1f; up <= 2f * height && clear; up += 1f)
                {
                    var place = from + way * walked + Vector3.up * up;
                    clear = cave.Chambers.TrueForAll(chamber => CaveShape.Chamber(chamber, place) > 0f);
                }
                if (clear) return walked + CLEAR_MORE;
            }
            return 200f;
        }

        /// <summary>
        /// Turns a whole cave about its mouth, by degrees about the vertical (clockwise seen from above, as Unity's yaw), so its
        /// entrance heads into the hill another way. Nothing else changes; the mouth stays where it is.
        /// </summary>
        internal static void Turn(Cave cave, float degrees)
        {
            if (!cave.Mouth(out var mouth, out _)) return;
            var pivot = mouth.Floor;
            var turn = Quaternion.Euler(0f, degrees, 0f);
            Vector3 Place(Vector3 place) => pivot + turn * (place - pivot);
            foreach (var chamber in cave.Chambers)
            {
                chamber.Floor = Place(chamber.Floor);
                chamber.Yaw = Mathf.Repeat(chamber.Yaw + degrees, 360f);
            }
            foreach (var passage in cave.Passages)
                foreach (var section in passage.Sections) section.Floor = Place(section.Floor);
            cave.MouthOutward = turn * cave.MouthOutward;
        }

        // What a style has made so far. New passages keep level until they leave the chambers already here.
        private sealed class Made
        {
            internal readonly List<CaveChamber> Chambers = new();
            internal readonly List<CavePassage> Passages = new();
        }

        /// <summary>Karst network: five to eight chambers joined as a tree with a few loops, at gently different levels.</summary>
        private static void Network(CaveRandom random, Made made, out Vector3 inner, out Vector3 outer)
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
            var edges = Tree(nodes, random, 2);
            Relax(nodes, edges);
            foreach (var node in nodes)
                AddChamber(made, node, new Vector3(random.Range(18f, 34f), random.Range(10f, 16f), random.Range(18f, 34f)), random.Range(0f, 180f), random.Range(0.2f, 0.5f), random.Range(0f, 0.25f));
            foreach (var (a, b) in edges) made.Passages.Add(Between(random, made, nodes[a], nodes[b]));
            inner = nodes[0];
            outer = inner + new Vector3(-30f, 40f, -20f);
        }

        /// <summary>One great hall with four to six side galleries round it.</summary>
        private static void Hall(CaveRandom random, Made made, out Vector3 inner, out Vector3 outer)
        {
            var centre = new Vector3(110f, 10f, 110f);
            AddChamber(made, centre, new Vector3(random.Range(60f, 80f), random.Range(30f, 40f), random.Range(45f, 60f)), random.Range(0f, 180f), 0.55f, 0.15f);
            var count = random.Int(4, 7);
            for (var i = 0; i < count; i++)
            {
                var angle = i * Mathf.PI * 2f / count + random.Range(-0.3f, 0.3f);
                var reach = random.Range(65f, 85f);
                var floor = centre + new Vector3(Mathf.Cos(angle) * reach, random.Range(0f, 12f), Mathf.Sin(angle) * reach);
                AddChamber(made, floor, new Vector3(random.Range(14f, 22f), random.Range(9f, 13f), random.Range(14f, 22f)), angle * Mathf.Rad2Deg, 0.3f, 0.1f);
                made.Passages.Add(Between(random, made, centre + new Vector3(Mathf.Cos(angle) * 25f, 0f, Mathf.Sin(angle) * 25f), floor, wiggle: 5f));
            }
            inner = centre;
            outer = centre + new Vector3(60f, 45f, -60f);
        }

        /// <summary>Lava tube: one long winding round tube with two collapse chambers and three side spurs.</summary>
        private static void Tube(CaveRandom random, Made made, out Vector3 inner, out Vector3 outer)
        {
            var a = new Vector3(10f, 30f, random.Range(40f, 180f));
            var b = new Vector3(215f, 12f, random.Range(40f, 180f));
            var points = Path(random, made, a, b, 30f, 22);
            var tube = new CavePassage { Round = 0.5f };
            foreach (var point in points) tube.Sections.Add(new CaveSection { Floor = point, Width = random.Range(9f, 13f), Height = random.Range(8f, 11f) });
            made.Passages.Add(tube);
            foreach (var i in new[] { 6, 14 }) AddChamber(made, points[i], new Vector3(26f, 14f, 30f), random.Range(0f, 180f), 0.6f, 0.2f);
            foreach (var i in new[] { 4, 11, 18 })
            {
                var from = points[i];
                var to = from + new Vector3(random.Range(-35f, 35f), random.Range(-3f, 3f), (random.Value() < 0.5f ? -1f : 1f) * random.Range(25f, 40f));
                made.Passages.Add(Between(random, made, from, to, 5.5f, 7f, 6.2f, 7.5f, 6f));
            }
            inner = points[0];
            outer = inner + new Vector3(-25f, 30f, 0f);
        }

        /// <summary>Three levels round a deep shaft, joined by a ramp that spirals down its side.</summary>
        private static void Shaft(CaveRandom random, Made made, out Vector3 inner, out Vector3 outer)
        {
            var centre = new Vector3(110f, 0f, 110f);
            AddChamber(made, centre + new Vector3(0f, 4f, 0f), new Vector3(26f, 60f, 26f), 0f, 0.15f, 0.05f);   // its floor at the ramp's foot
            Vector3 Spiral(float t) => centre + new Vector3(Mathf.Cos(t * Mathf.PI * 2f * 1.6f) * 24f, 4f + t * 44f, Mathf.Sin(t * Mathf.PI * 2f * 1.6f) * 24f);
            var ramp = new CavePassage();
            for (var i = 0; i <= 24; i++) ramp.Sections.Add(new CaveSection { Floor = Spiral(i / 24f), Width = 6.5f, Height = 7f });
            made.Passages.Add(ramp);
            made.Passages.Add(Between(random, made, centre + new Vector3(0f, 4f, 0f), Spiral(0f), wiggle: 2f));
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
                    AddChamber(made, floor, new Vector3(random.Range(16f, 26f), random.Range(9f, 12f), random.Range(16f, 26f)), angle * Mathf.Rad2Deg, 0.3f, 0.15f);
                    made.Passages.Add(Between(random, made, from, floor, wiggle: 6f));
                }
            }
            inner = Spiral(1f);
            outer = inner + new Vector3(40f, 25f, 40f);
        }

        /// <summary>Four tall, narrow fissures (still at least 5 m wide) crossed by wider ways with chambers where they meet.</summary>
        private static void Rift(CaveRandom random, Made made, out Vector3 inner, out Vector3 outer)
        {
            var crossings = new List<(Vector3, Vector3)>();
            for (var i = 0; i < 4; i++)
            {
                var a = new Vector3(random.Range(10f, 60f), random.Range(6f, 14f), 20f + i * 55f);
                var b = new Vector3(random.Range(160f, 210f), random.Range(6f, 14f), 20f + i * 55f + random.Range(-25f, 25f));
                var points = Path(random, made, a, b, 10f, 0);
                var rift = new CavePassage { Round = 0.25f };
                foreach (var point in points) rift.Sections.Add(new CaveSection { Floor = point, Width = random.Range(5.2f, 7f), Height = random.Range(16f, 26f) });
                made.Passages.Add(rift);
                crossings.Add((points[points.Count / 3], points[2 * points.Count / 3]));
            }
            for (var i = 0; i < 3; i++)
            {
                var from = i % 2 == 0 ? crossings[i].Item1 : crossings[i].Item2;
                var to = i % 2 == 0 ? crossings[i + 1].Item1 : crossings[i + 1].Item2;
                made.Passages.Add(Between(random, made, from, to, 7f, 10f, 10f, 14f, 8f));
                AddChamber(made, from, new Vector3(24f, 18f, 24f), random.Range(0f, 180f), 0.4f, 0.1f);
            }
            inner = crossings[0].Item1;
            outer = inner + new Vector3(0f, 40f, -40f);
        }

        /// <summary>
        /// Four or five broad, low chambers with dished floors, joined as a tree, each a little lower than the one before it from the
        /// first: the style for a stream that ends in a cave lake.
        /// </summary>
        private static void Grotto(CaveRandom random, Made made, out Vector3 inner, out Vector3 outer)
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
            var edges = Tree(nodes, random, 1);
            // Each chamber 1.5 m lower for every link it lies from the first, so water can run down from there to any other.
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
                AddChamber(made, nodes[i], new Vector3(random.Range(30f, 45f), random.Range(10f, 13f), random.Range(30f, 45f)), random.Range(0f, 180f), 0.45f, 0.3f);
            }
            foreach (var (a, b) in edges) made.Passages.Add(Between(random, made, nodes[a], nodes[b], 8f, 12f));
            inner = nodes[0];
            outer = inner + new Vector3(30f, 40f, 30f);
        }

        private static void AddChamber(Made made, Vector3 floor, Vector3 size, float yaw, float dome, float bulge)
            => made.Chambers.Add(new CaveChamber { Floor = floor, Size = size, Yaw = Mathf.Repeat(yaw, 360f), Dome = dome, Bulge = bulge });

        /// <summary>A passage from floor a to floor b, wandering from side to side by about <paramref name="wiggle"/> metres.</summary>
        private static CavePassage Between(CaveRandom random, Made made, Vector3 a, Vector3 b,
            float widthLow = 6f, float widthHigh = 9f, float heightLow = 6.5f, float heightHigh = 9f, float wiggle = 8f)
        {
            var passage = new CavePassage();
            foreach (var point in Path(random, made, a, b, wiggle, 0))
                passage.Sections.Add(new CaveSection
                {
                    Floor = point,
                    Width = Mathf.Max(CaveDocument.MIN_PASSAGE_WIDTH, random.Range(widthLow, widthHigh)),
                    Height = Mathf.Max(CaveDocument.MIN_PASSAGE_HEIGHT, random.Range(heightLow, heightHigh))
                });
            return passage;
        }

        /// <summary>
        /// The floor points of a passage from a to b, one about every 6 m (or <paramref name="count"/> stretches). The floor stays at
        /// the level of each end until the passage has left the chambers there, and climbs evenly between.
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

        // The share of the way from p0 towards p1 at which a point 1 m above the floor is out of every chamber made so far, plus 5 m.
        private static float Leave(Made made, Vector3 p0, Vector3 p1, float length)
        {
            for (var i = 0; i <= 60; i++)
            {
                var u = i * 0.01f;
                var point = Vector3.Lerp(p0, p1, u) + Vector3.up;
                if (made.Chambers.TrueForAll(chamber => CaveShape.Chamber(chamber, point) > 0f)) return Mathf.Min(u + 5f / Mathf.Max(length, 1f), 0.4f);
            }
            return 0.4f;
        }

        /// <summary>The shortest tree joining the nodes, plus up to <paramref name="extra"/> of the next shortest links as loops.</summary>
        private static List<(int, int)> Tree(List<Vector3> nodes, CaveRandom random, int extra)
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
            var others = new List<(float Distance, int A, int B)>();
            for (var a = 0; a < nodes.Count; a++)
                for (var b = a + 1; b < nodes.Count; b++)
                    if (!edges.Contains((a, b)) && !edges.Contains((b, a))) others.Add(((nodes[a] - nodes[b]).magnitude, a, b));
            others.Sort((x, y) => x.Distance.CompareTo(y.Distance));
            for (var i = 0; i < Mathf.Min(extra, others.Count); i++)
                if (random.Value() < 0.7f) edges.Add((others[i].A, others[i].B));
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
