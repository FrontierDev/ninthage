using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>How a mouth meets the land: chosen from the ground and the way in (Auto), a hole in the ground, or walked in through a face.</summary>
    internal enum CaveMouthKind { Auto = 0, Hole = 1, WalkIn = 2 }

    /// <summary>A chamber's floor: smoothed flat, or rough and jagged (broken rock, which also gathers more debris).</summary>
    internal enum CaveFloorFinish { Smooth = 0, Rough = 1 }

    /// <summary>
    /// What lies on the floor round a node: chosen from the wet, the stream and the paths (Auto), bare rock, or the biome's own
    /// dirt, gravel or mud (the materials roads use).
    /// </summary>
    internal enum CaveFloorCover { Auto = 0, Rock = 1, Dirt = 2, Gravel = 3, Mud = 4 }

    /// <summary>
    /// One node of a cave, placed by hand like a river's. The first node is a mouth, on the ground; every other node is built on
    /// from one before it (<see cref="Parent"/>), so the cave grows inwards from its mouth and branches wherever more than one node
    /// is built on from the same node. Passages run on a smooth curve through the nodes, each node's section shaping the passage
    /// round it. A node can be a chamber as well, a box standing on its floor.
    /// </summary>
    [Serializable]
    internal sealed class CaveNode
    {
        /// <summary>World position of the middle of the floor.</summary>
        public Vector3 Floor;
        /// <summary>The node this one was built on from, or -1 for the first node, the cave's mouth.</summary>
        public int Parent = -1;
        /// <summary>The passage's section at this node: metres across and from floor to roof.</summary>
        public float Width = CaveDocument.PASSAGE_WIDTH;
        public float Height = CaveDocument.PASSAGE_HEIGHT;
        /// <summary>0.1..0.5: how round the section's corners are, as a share of its smaller side. 0.5 is a tube.</summary>
        public float Round = 0.45f;
        /// <summary>Degrees the section leans over to the right of the way in, as a rift does; up to <see cref="CaveDocument.MOST_LEAN"/> either way.</summary>
        public float Lean;
        /// <summary>Whether the node is a chamber: a box of <see cref="Size"/> standing on <see cref="Floor"/>.</summary>
        public bool Chamber;
        /// <summary>The chamber's width, height and length in metres.</summary>
        public Vector3 Size = new(24f, 12f, 30f);
        /// <summary>The chamber's turn about the vertical, in degrees.</summary>
        public float Yaw;
        /// <summary>0..0.8: how much the chamber's walls lean in towards the roof.</summary>
        public float Dome = 0.3f;
        /// <summary>0..0.4: how much they bow out halfway up.</summary>
        public float Bulge = 0.12f;
        /// <summary>When the node is a mouth (at the ground): how it meets the land.</summary>
        public CaveMouthKind Mouth;
        /// <summary>
        /// 0..1: how irregular the cave is round this node: how much a passage's width, height and lean wander and how far it winds
        /// from side to side, and how far a chamber's walls are pushed in and out of its box.
        /// </summary>
        public float Irregular = CaveDocument.IRREGULAR;
        /// <summary>A chamber's floor: smoothed, or rough and jagged.</summary>
        public CaveFloorFinish Finish;
        /// <summary>What lies on the floor round this node, and along the passage on to it.</summary>
        public CaveFloorCover Cover;
    }

    /// <summary>A room of a cave, built from a chamber node: a box turned about the vertical, standing on its floor.</summary>
    internal sealed class CaveChamber
    {
        /// <summary>World position of the middle of the floor.</summary>
        public Vector3 Floor;
        /// <summary>x = width, y = height, z = length, in metres.</summary>
        public Vector3 Size;
        /// <summary>Turn about the vertical, in degrees.</summary>
        public float Yaw;
        /// <summary>0..0.8: how much the walls lean in towards the roof.</summary>
        public float Dome;
        /// <summary>0..0.4: how much the walls bow out halfway up.</summary>
        public float Bulge;
        /// <summary>The node it was built from.</summary>
        public int Node;
        /// <summary>0..1: how far its walls are pushed in and out of the box.</summary>
        public float Irregular;
        /// <summary>Its floor: smoothed, or rough and jagged.</summary>
        public CaveFloorFinish Finish;

        /// <summary>World position of the middle of the box.</summary>
        internal Vector3 Centre => Floor + Vector3.up * (Size.y * 0.5f);
        internal Quaternion Turn => Quaternion.Euler(0f, Yaw, 0f);
    }

    /// <summary>One cross-section of a built passage: a box across the way, standing on its floor point.</summary>
    internal sealed class CaveSection
    {
        /// <summary>World position of the middle of the floor.</summary>
        public Vector3 Floor;
        public float Width;
        public float Height;
        /// <summary>0.1..0.5: how round the corners are.</summary>
        public float Round = 0.45f;
        /// <summary>Degrees the section leans over to the right of the way the passage runs.</summary>
        public float Lean;
        /// <summary>0..1: how irregular the passage is here (CaveNode.Irregular).</summary>
        public float Irregular;
        /// <summary>What lies on the floor here: the nearer node's.</summary>
        public CaveFloorCover Cover;
    }

    /// <summary>A built way through the rock: sections in order along the curve through a run of nodes.</summary>
    internal sealed class CavePassage
    {
        public List<CaveSection> Sections = new();
        /// <summary>The nodes it runs through, in order.</summary>
        public List<int> Nodes = new();
    }

    /// <summary>A way out of a cave: the node it opens at and the sections leading out to it, from inside out.</summary>
    internal sealed class CaveEntrance
    {
        public int Node;
        public List<CaveSection> Sections = new();
        /// <summary>The level way out of the cave at the mouth.</summary>
        public Vector3 Outward = Vector3.forward;
        /// <summary>Degrees the way goes down from the mouth over its first few metres.</summary>
        public float Angle;
        internal CaveSection Mouth => Sections[Sections.Count - 1];
    }

    /// <summary>
    /// One cave system. Everything is in world coordinates. What is saved is the nodes; the chambers, passages and entrances are
    /// built from them by <see cref="CaveGraph.Build"/>. A cave is saved as a file of its own by <see cref="CaveStore"/> and baked
    /// into a scene of its own by CaveBake.
    /// </summary>
    [Serializable]
    internal sealed class Cave
    {
        public int ID;
        public string Name = "";
        /// <summary>Seeds the noise of the walls and the mouths.</summary>
        public int Seed;
        /// <summary>Metres the walls and roof are pushed in and out by noise. Floors are kept smooth.</summary>
        public float Roughness = CaveDocument.ROUGHNESS;
        public List<CaveNode> Nodes = new();
        /// <summary>Whether a stream runs through the cave.</summary>
        public bool Stream = true;
        /// <summary>The chamber the stream rises in: -1 for the highest, <see cref="CaveDocument.MOUTH"/> for a river that runs in at the mouth.</summary>
        public int StreamFrom = -1;
        /// <summary>The chamber it ends in, in a lake: -1 for the lowest roomy one, <see cref="CaveDocument.MOUTH"/> to run out at the mouth.</summary>
        public int StreamTo = -1;
        /// <summary>More chambers the stream rises in, or <see cref="CaveDocument.MOUTH"/>: each sends a stream of its own down to join it.</summary>
        public List<int> Springs = new();
        /// <summary>0..1: how wet the cave is: 0 dry, 0.5 damp, 1 wet. Wet rock is darker and glossier, and mud lies in the hollows.</summary>
        public float Wetness = CaveDocument.WETNESS;
        /// <summary>How much loose rock lies on the floors, 0..1.</summary>
        public float Debris = CaveDocument.DEBRIS;
        /// <summary>Whether worn paths lead from the mouth to every chamber.</summary>
        public bool Paths = true;
        /// <summary>Metres across the worn paths.</summary>
        public float PathWidth = 2.4f;
        /// <summary>0..0.8: how far the walls of the cut in front of a walked-in mouth lean back, in metres out for each metre up.</summary>
        public float MouthLean = 0.35f;
        /// <summary>
        /// 0..<see cref="CaveDocument.MOST_CRAG"/>: the most metres a crag of the local rock may rise out of the land round a walked-in
        /// mouth to carry the rock over the opening. 0 for none: then the approach is sunk until the ground alone is high enough.
        /// </summary>
        public float MouthCrag = 8f;
        /// <summary>The surface road the cave handed its path to at the first mouth, or 0 for none yet.</summary>
        public int HandoffRoad;
        /// <summary>The surface river the cave handed its stream to at the first mouth, or 0 for none yet.</summary>
        public int HandoffRiver;

        /// <summary>Built from the nodes by <see cref="CaveGraph.Build"/>; not saved.</summary>
        [NonSerialized] internal List<CaveChamber> Chambers = new();
        [NonSerialized] internal List<CavePassage> Passages = new();
        /// <summary>
        /// The ways out, one for each end node at the ground, the first node's first. Built by <see cref="CaveGraph.Build"/>; not saved.
        /// </summary>
        [NonSerialized] internal List<CaveEntrance> Entrances = new();

        /// <summary>The name of the cave's scene and of the folder its meshes are written to.</summary>
        internal string SceneName => $"Cave_{ID}";

        /// <summary>A box round every node, chamber and passage, walls included.</summary>
        internal Bounds Extent()
        {
            var bounds = new Bounds();
            var any = false;
            void Grow(Vector3 low, Vector3 high)
            {
                if (!any) bounds = new Bounds((low + high) * 0.5f, high - low);
                else
                {
                    bounds.Encapsulate(low);
                    bounds.Encapsulate(high);
                }
                any = true;
            }
            foreach (var chamber in Chambers)
            {
                var reach = 0.5f * new Vector2(chamber.Size.x, chamber.Size.z).magnitude * (1f + chamber.Bulge);
                Grow(chamber.Floor - new Vector3(reach, 0f, reach), chamber.Floor + new Vector3(reach, chamber.Size.y, reach));
            }
            foreach (var passage in Passages)
                foreach (var section in passage.Sections)
                {
                    var reach = Mathf.Max(section.Width, section.Height);
                    Grow(section.Floor - Vector3.one * reach, section.Floor + new Vector3(reach, section.Height + reach, reach));
                }
            foreach (var node in Nodes) Grow(node.Floor - Vector3.one * node.Width, node.Floor + Vector3.one * Mathf.Max(node.Width, node.Height));
            bounds.Expand(2f * (Roughness + 2f));
            return bounds;
        }
    }

    /// <summary>
    /// Every cave of the world, and the limits that keep the game's camera comfortable in them. A third-person camera behind a 2 m
    /// player needs about 6 m of height and 5 m of width to swing without hitting rock.
    /// </summary>
    [Serializable]
    internal sealed class CaveDocument
    {
        internal const float MIN_PASSAGE_WIDTH = 5f;
        internal const float MIN_PASSAGE_HEIGHT = 6f;
        internal const float PASSAGE_WIDTH = 7f;
        internal const float PASSAGE_HEIGHT = 7f;
        internal const float MIN_CHAMBER_SIDE = 10f;
        internal const float MIN_CHAMBER_HEIGHT = 8f;
        internal const float MAX_SIZE = 200f;
        internal const float MOST_LEAN = 35f;
        internal const float ROUGHNESS = 1.8f;
        internal const float IRREGULAR = 0.5f;       // a new node's irregularity
        internal const float WETNESS = 0.4f;
        internal const float DEBRIS = 0.5f;         // a new cave's wetness: damp
        /// <summary>The tallest crag a mouth may raise out of the land, in metres.</summary>
        internal const float MOST_CRAG = 14f;
        /// <summary>The steepest floor a player can walk, in degrees: the game's NavMesh agent's slope (ProjectSettings/NavMeshAreas).</summary>
        internal const float WALK_SLOPE = 45f;
        /// <summary>The steepest entrance, in degrees, whose mouth is walked into through the land's face; steeper is a hole in the ground.</summary>
        internal const float WALK_ANGLE = WALK_SLOPE;
        /// <summary>Stands for the mouth in <see cref="Cave.StreamFrom"/> and <see cref="Cave.StreamTo"/>.</summary>
        internal const int MOUTH = -2;

        public List<Cave> Caves = new();
        public int NextID = 1;

        internal Cave Find(int id) => Caves.Find(cave => cave.ID == id);

        /// <summary>Adds an empty cave with the next ID.</summary>
        internal Cave Add(string name)
        {
            var cave = new Cave { ID = NextID, Name = name, Seed = NextID * 7919 + 13 };
            NextID++;
            Caves.Add(cave);
            return cave;
        }

        /// <summary>What breaks the camera's limits in a cave's nodes, one line each; empty when nothing does.</summary>
        internal static List<string> Problems(Cave cave)
        {
            var problems = new List<string>();
            if (cave.Nodes.Count == 0) problems.Add("The cave has no nodes yet. Place its mouth.");
            else if (cave.Nodes.Count == 1) problems.Add("Add a node to lead in from the mouth.");
            for (var i = 0; i < cave.Nodes.Count; i++)
            {
                var node = cave.Nodes[i];
                if (node.Chamber)
                {
                    if (node.Size.y < MIN_CHAMBER_HEIGHT) problems.Add($"Node {i + 1}'s chamber is {node.Size.y:0.#} m high; at least {MIN_CHAMBER_HEIGHT:0} m keeps the camera clear.");
                    if (Mathf.Min(node.Size.x, node.Size.z) < MIN_CHAMBER_SIDE) problems.Add($"Node {i + 1}'s chamber is {Mathf.Min(node.Size.x, node.Size.z):0.#} m across; at least {MIN_CHAMBER_SIDE:0} m.");
                }
                if (node.Width < MIN_PASSAGE_WIDTH) problems.Add($"Node {i + 1} is {node.Width:0.#} m wide; at least {MIN_PASSAGE_WIDTH:0} m.");
                if (node.Height < MIN_PASSAGE_HEIGHT) problems.Add($"Node {i + 1} is {node.Height:0.#} m high; at least {MIN_PASSAGE_HEIGHT:0} m.");
            }
            return problems;
        }
    }
}
