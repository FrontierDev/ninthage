using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Builds a cave's chambers, passages and entrances from its nodes, and edits the nodes. A passage runs through each run of
    /// nodes that has no branch or chamber in it, on a smooth curve through their floors: each node's section (width, height,
    /// roundness, lean) shapes the passage round it, blended to the next. Floors never overshoot a node's level on the curve, so a
    /// passage never dips below both its ends. The first node, and every end node, that lies at the ground is a mouth.
    /// </summary>
    internal static class CaveGraph
    {
        private const float STEP = 3f;          // metres between a passage's built sections
        internal const float AT_GROUND = 2f;    // metres: a node whose floor is no lower than this under the ground is at the ground
        internal const float ROOF_LEAST = 2f;   // metres of rock the bake keeps over the cave away from its mouths
        private const float ANGLE_RUN = 10f;    // metres of the way in over which a mouth's angle and heading are measured

        /// <summary>The nodes built on from a node, in order.</summary>
        internal static List<int> Children(Cave cave, int node)
        {
            var children = new List<int>();
            for (var i = 0; i < cave.Nodes.Count; i++)
                if (cave.Nodes[i].Parent == node) children.Add(i);
            return children;
        }

        /// <summary>
        /// Builds the cave's chambers, passages and entrances from its nodes. With the ground (the land as it was before the cave),
        /// the nodes at the ground become mouths, and what comes too near the ground elsewhere is listed, one line each.
        /// </summary>
        internal static List<string> Build(Cave cave, GroundAt ground)
        {
            var notes = new List<string>();
            cave.Chambers.Clear();
            cave.Passages.Clear();
            cave.Entrances.Clear();
            var nodes = cave.Nodes;
            if (nodes.Count == 0) return notes;
            var children = new List<int>[nodes.Count];
            for (var i = 0; i < nodes.Count; i++) children[i] = new List<int>();
            for (var i = 0; i < nodes.Count; i++)
                if (nodes[i].Parent >= 0 && nodes[i].Parent < nodes.Count && nodes[i].Parent != i) children[nodes[i].Parent].Add(i);

            for (var i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node.Chamber) cave.Chambers.Add(new CaveChamber { Floor = node.Floor, Size = node.Size, Yaw = node.Yaw, Dome = node.Dome, Bulge = node.Bulge, Node = i });
            }

            // A run starts at the first node and at every node that branches, ends or is a chamber, and goes on through nodes with
            // one node built on from them.
            bool Breaks(int i) => nodes[i].Parent < 0 || children[i].Count != 1 || nodes[i].Chamber;
            for (var start = 0; start < nodes.Count; start++)
            {
                if (!Breaks(start)) continue;
                foreach (var first in children[start])
                {
                    var run = new List<int> { start };
                    var at = first;
                    while (true)
                    {
                        run.Add(at);
                        if (children[at].Count != 1 || nodes[at].Chamber || run.Count > nodes.Count) break;
                        at = children[at][0];
                    }
                    cave.Passages.Add(Curve(cave, run));
                }
            }

            if (ground == null) return notes;
            FindEntrances(cave, ground, children, notes);
            NearGround(cave, ground, notes);
            return notes;
        }

        // The passage along a run of nodes: a curve through their floors, a section every STEP metres or so.
        private static CavePassage Curve(Cave cave, List<int> run)
        {
            var nodes = cave.Nodes;
            var passage = new CavePassage { Nodes = new List<int>(run) };
            var points = new List<Vector3>();
            foreach (var i in run) points.Add(nodes[i].Floor);
            // The way into the run's first node carries on through it, if it is a passage of its own: no kink at a branch.
            var first = nodes[run[0]];
            var before = first.Parent >= 0 && !first.Chamber ? nodes[first.Parent].Floor : 2f * points[0] - points[1];
            var after = 2f * points[points.Count - 1] - points[points.Count - 2];
            var tangents = new Vector3[points.Count];
            for (var k = 0; k < points.Count; k++)
            {
                var previous = k > 0 ? points[k - 1] : before;
                var next = k + 1 < points.Count ? points[k + 1] : after;
                var tangent = (next - previous) * 0.5f;
                // Level at a node that is the highest or lowest of its neighbours, and never steeper than the climb on either side
                // allows, so the floor between two nodes never goes above or below both.
                float down = points[k].y - previous.y, up = next.y - points[k].y;
                tangent.y = down * up <= 0f ? 0f : Mathf.Sign(tangent.y) * Mathf.Min(Mathf.Abs(tangent.y), 3f * Mathf.Min(Mathf.Abs(down), Mathf.Abs(up)));
                tangents[k] = tangent;
            }
            for (var k = 0; k + 1 < points.Count; k++)
            {
                CaveNode a = nodes[run[k]], b = nodes[run[k + 1]];
                var count = Mathf.Max(1, Mathf.CeilToInt((points[k + 1] - points[k]).magnitude / STEP));
                for (var j = 0; j < count; j++)
                {
                    var t = (float)j / count;
                    passage.Sections.Add(Section(Hermite(points[k], tangents[k], points[k + 1], tangents[k + 1], t), a, b, t));
                }
            }
            passage.Sections.Add(Section(points[points.Count - 1], nodes[run[run.Count - 2]], nodes[run[run.Count - 1]], 1f));
            return passage;
        }

        private static CaveSection Section(Vector3 floor, CaveNode a, CaveNode b, float t) => new()
        {
            Floor = floor,
            Width = Mathf.Lerp(a.Width, b.Width, t),
            Height = Mathf.Lerp(a.Height, b.Height, t),
            Round = Mathf.Lerp(a.Round, b.Round, t),
            Lean = Mathf.Lerp(a.Lean, b.Lean, t),
        };

        private static Vector3 Hermite(Vector3 p0, Vector3 m0, Vector3 p1, Vector3 m1, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return (2f * t3 - 3f * t2 + 1f) * p0 + (t3 - 2f * t2 + t) * m0 + (-2f * t3 + 3f * t2) * p1 + (t3 - t2) * m1;
        }

        // The mouths: the first node and every end node at the ground, each with the way out to it.
        private static void FindEntrances(Cave cave, GroundAt ground, List<int>[] children, List<string> notes)
        {
            var nodes = cave.Nodes;
            for (var i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                var end = node.Parent < 0 || children[i].Count == 0;
                if (!ground(node.Floor.x, node.Floor.z, out var height)) continue;
                var under = height - node.Floor.y;
                if (under > AT_GROUND)
                {
                    if (node.Parent < 0) notes.Add($"Node 1 is {under:0.#} m under the ground, so the cave does not open there.");
                    continue;
                }
                if (!end)
                {
                    notes.Add($"Node {i + 1} reaches the ground but the cave goes on past it; only an end node opens as a mouth.");
                    continue;
                }
                if (node.Chamber)
                {
                    notes.Add($"Node {i + 1} is a chamber at the ground; only a passage opens as a mouth.");
                    continue;
                }
                var passage = cave.Passages.Find(p => p.Nodes[p.Nodes.Count - 1] == i) ?? cave.Passages.Find(p => p.Nodes[0] == i);
                if (passage == null || passage.Sections.Count < 2) continue;
                var entrance = new CaveEntrance { Node = i };
                if (passage.Nodes[passage.Nodes.Count - 1] == i)
                    foreach (var section in passage.Sections) entrance.Sections.Add(section);
                else
                    for (var j = passage.Sections.Count - 1; j >= 0; j--)
                    {
                        var s = passage.Sections[j];
                        entrance.Sections.Add(new CaveSection { Floor = s.Floor, Width = s.Width, Height = s.Height, Round = s.Round, Lean = -s.Lean });
                    }
                Aim(entrance);
                if (node.Parent < 0) cave.Entrances.Insert(0, entrance);
                else cave.Entrances.Add(entrance);
            }
        }

        // The mouth's level way out and how steeply the way goes down from it, over the last ANGLE_RUN metres of the way.
        private static void Aim(CaveEntrance entrance)
        {
            var sections = entrance.Sections;
            var mouth = sections[sections.Count - 1].Floor;
            var back = mouth;
            var walked = 0f;
            for (var j = sections.Count - 2; j >= 0 && walked < ANGLE_RUN; j--)
            {
                walked += (sections[j + 1].Floor - sections[j].Floor).magnitude;
                back = sections[j].Floor;
            }
            var way = mouth - back;
            var level = new Vector3(way.x, 0f, way.z);
            entrance.Angle = Mathf.Atan2(way.y, level.magnitude) * Mathf.Rad2Deg;   // the way rises to the mouth as much as it goes down from it
            if (level.sqrMagnitude > 0.25f) entrance.Outward = level.normalized;
            else
            {
                // A drop heads no way of its own: it faces away from where the cave goes on below it.
                var onward = mouth - sections[0].Floor;
                onward.y = 0f;
                entrance.Outward = onward.sqrMagnitude > 0.25f ? onward.normalized : Vector3.forward;
            }
        }

        // One line for each chamber and passage whose roof comes within ROOF_LEAST of the ground away from the mouths: the bake
        // keeps that much rock over it there, flattening its roof.
        private static void NearGround(Cave cave, GroundAt ground, List<string> notes)
        {
            var mouths = new HashSet<int>();
            foreach (var entrance in cave.Entrances) mouths.Add(entrance.Node);
            float Under(Vector3 floor, float height)
            {
                return ground(floor.x, floor.z, out var land) ? land - (floor.y + height + cave.Roughness) : float.MaxValue;
            }
            foreach (var chamber in cave.Chambers)
            {
                var least = float.MaxValue;
                for (var dz = -1; dz <= 1; dz++)
                    for (var dx = -1; dx <= 1; dx++)
                        least = Mathf.Min(least, Under(chamber.Floor + chamber.Turn * new Vector3(dx * chamber.Size.x * 0.5f, 0f, dz * chamber.Size.z * 0.5f), chamber.Size.y));
                if (least < ROOF_LEAST) notes.Add($"Node {chamber.Node + 1}'s chamber comes within {Mathf.Max(0f, least):0.#} m of the ground; its roof is kept {ROOF_LEAST:0} m under it.");
            }
            foreach (var passage in cave.Passages)
            {
                var sections = passage.Sections;
                // From a mouth in, the passage may come up to the ground until it first lies deep enough.
                int from = 0, to = sections.Count - 1;
                if (mouths.Contains(passage.Nodes[0]))
                    while (from <= to && Under(sections[from].Floor, sections[from].Height) < ROOF_LEAST) from++;
                if (mouths.Contains(passage.Nodes[passage.Nodes.Count - 1]))
                    while (to >= from && Under(sections[to].Floor, sections[to].Height) < ROOF_LEAST) to--;
                var least = float.MaxValue;
                for (var j = from; j <= to; j++) least = Mathf.Min(least, Under(sections[j].Floor, sections[j].Height));
                if (least < ROOF_LEAST)
                    notes.Add($"The passage from node {passage.Nodes[0] + 1} to node {passage.Nodes[passage.Nodes.Count - 1] + 1} comes within {Mathf.Max(0f, least):0.#} m of the ground; its roof is kept {ROOF_LEAST:0} m under it.");
            }
        }

        /// <summary>
        /// Removes a node. What was built on from it is built on from its parent instead. The first node can go only when one node
        /// is built on from it, which then becomes the first. False when the node cannot be removed.
        /// </summary>
        internal static bool Remove(Cave cave, int index)
        {
            var nodes = cave.Nodes;
            if (index < 0 || index >= nodes.Count) return false;
            var parent = nodes[index].Parent;
            var children = Children(cave, index);
            if (parent < 0 && children.Count > 1) return false;
            foreach (var child in children) nodes[child].Parent = parent;
            nodes.RemoveAt(index);
            foreach (var node in nodes)
                if (node.Parent > index) node.Parent--;
            return true;
        }

        /// <summary>Adds a node halfway between a node and the one it was built on from, its section between theirs. Returns its index.</summary>
        internal static int Insert(Cave cave, int child)
        {
            var nodes = cave.Nodes;
            CaveNode b = nodes[child], a = nodes[b.Parent];
            var added = new CaveNode
            {
                Floor = (a.Floor + b.Floor) * 0.5f, Parent = b.Parent,
                Width = (a.Width + b.Width) * 0.5f, Height = (a.Height + b.Height) * 0.5f, Round = (a.Round + b.Round) * 0.5f, Lean = (a.Lean + b.Lean) * 0.5f,
            };
            nodes.Add(added);
            b.Parent = nodes.Count - 1;
            return nodes.Count - 1;
        }

        /// <summary>
        /// Adds a node built on from another, at a place seen from above, going down from it by an angle in degrees (negative climbs).
        /// It takes its section from the node it is built on from. Returns its index.
        /// </summary>
        internal static int Extend(Cave cave, int from, Vector3 place, float descent)
        {
            var source = cave.Nodes[from];
            var run = new Vector2(place.x - source.Floor.x, place.z - source.Floor.z).magnitude;
            var y = source.Floor.y - run * Mathf.Tan(Mathf.Clamp(descent, -60f, 89f) * Mathf.Deg2Rad);
            cave.Nodes.Add(new CaveNode
            {
                Floor = new Vector3(place.x, y, place.z), Parent = from,
                Width = source.Width, Height = source.Height, Round = source.Round, Lean = source.Lean,
            });
            return cave.Nodes.Count - 1;
        }
    }
}
