using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>The kind of cave system <see cref="CaveLayout"/> lays out. Each is only a start: every chamber and passage can be changed afterwards.</summary>
    internal enum CaveStyle { Network = 0, Hall = 1, Tube = 2, Shaft = 3, Rift = 4, Grotto = 5 }

    /// <summary>A room of a cave: a box turned about the vertical, standing on its floor. Its walls can lean in and bow out.</summary>
    [Serializable]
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

        /// <summary>World position of the middle of the box.</summary>
        internal Vector3 Centre => Floor + Vector3.up * (Size.y * 0.5f);
        internal Quaternion Turn => Quaternion.Euler(0f, Yaw, 0f);
    }

    /// <summary>One cross-section of a passage: a box across the way, standing on its floor point.</summary>
    [Serializable]
    internal sealed class CaveSection
    {
        /// <summary>World position of the middle of the floor.</summary>
        public Vector3 Floor;
        public float Width;
        public float Height;
    }

    /// <summary>
    /// The open shaft under a mouth that is a hole in the ground: a column of open air with a flat floor, its middle moving by
    /// <see cref="Lean"/> for each metre down, so it leans into the hill. The entrance passage spirals down its walls as a ledge.
    /// </summary>
    [Serializable]
    internal sealed class CaveShaft
    {
        /// <summary>The shaft's middle at the level of the mouth's floor.</summary>
        public Vector3 Top;
        /// <summary>Metres from its middle to its walls; 0 for no shaft.</summary>
        public float Radius;
        /// <summary>Metres from <see cref="Top"/> down to its floor.</summary>
        public float Depth;
        /// <summary>How far its middle moves, seen from above, for each metre down (y is 0); zero for a shaft straight down.</summary>
        public Vector3 Lean;
        /// <summary>The entrance passage as it was before it became the ramp, so a gentler angle can give it back.</summary>
        public List<CaveSection> WalkIn = new();

        /// <summary>Metres its open air stands over Top, so it comes up through the ground however the ground slopes there.</summary>
        internal const float OVER = 12f;

        internal bool Any => Radius > 0f;
        /// <summary>The shaft's middle at a height.</summary>
        internal Vector3 Middle(float y) => new Vector3(Top.x + Lean.x * (Top.y - y), y, Top.z + Lean.z * (Top.y - y));
    }

    /// <summary>A way through the rock: sections in order, the cave's shape swept from one to the next.</summary>
    [Serializable]
    internal sealed class CavePassage
    {
        public List<CaveSection> Sections = new();
        /// <summary>0.1..0.5: how round the section's corners are, as a share of its smaller side.</summary>
        public float Round = 0.45f;
    }

    /// <summary>
    /// One cave system. Everything is in world coordinates. The passage named by <see cref="Entrance"/> leads out: its last section
    /// is the mouth. A cave is saved as a file of its own by <see cref="CaveStore"/> and baked into a scene of its own by CaveBake.
    /// </summary>
    [Serializable]
    internal sealed class Cave
    {
        public int ID;
        public string Name = "";
        public CaveStyle Style;
        /// <summary>The seed the layout was made from. Laying out again with the same seed, style and mouth gives the same cave.</summary>
        public int Seed;
        /// <summary>Metres the walls and roof are pushed in and out by noise. Floors are kept smooth.</summary>
        public float Roughness = CaveDocument.ROUGHNESS;
        public List<CaveChamber> Chambers = new();
        public List<CavePassage> Passages = new();
        /// <summary>The passage that leads out, or -1 for none.</summary>
        public int Entrance = -1;
        /// <summary>Whether a stream runs through the cave.</summary>
        public bool Stream = true;
        /// <summary>The chamber the stream rises in: -1 for the highest, <see cref="CaveDocument.MOUTH"/> for a river that runs in at the mouth.</summary>
        public int StreamFrom = -1;
        /// <summary>The chamber it ends in, in a lake: -1 for the lowest roomy one, <see cref="CaveDocument.MOUTH"/> to run out at the mouth.</summary>
        public int StreamTo = -1;
        /// <summary>Whether worn paths lead from the mouth to every chamber.</summary>
        public bool Paths = true;
        /// <summary>Metres across the worn paths.</summary>
        public float PathWidth = 2.4f;
        /// <summary>0..0.8: how far the walls of the cut in front of the mouth lean back, in metres out for each metre up.</summary>
        public float MouthLean = 0.35f;
        /// <summary>
        /// 0..<see cref="CaveDocument.MOST_CRAG"/>: the most metres a crag of the local rock may rise out of the land round the
        /// mouth to carry the rock over the opening. 0 for none: then the approach is sunk until the ground alone is high enough.
        /// </summary>
        public float MouthCrag = 8f;
        /// <summary>
        /// 0..90: how steeply the entrance goes down from the mouth, in degrees. Up to <see cref="CaveDocument.WALK_ANGLE"/> the
        /// entrance passage goes down at that slope (0 walks straight in, for a hillside); steeper, the mouth is a hole in the
        /// ground over a <see cref="Shaft"/> that leans into the hill by the angle (straight down at 90). Set with CaveLayout.Pitch.
        /// </summary>
        public float MouthAngle = CaveDocument.MOUTH_ANGLE;
        /// <summary>The shaft under a steep mouth; its Radius is 0 when the entrance is walked into.</summary>
        public CaveShaft Shaft = new();
        /// <summary>The surface road the cave handed its path to at the mouth, or 0 for none yet.</summary>
        public int HandoffRoad;
        /// <summary>The surface river the cave handed its stream to at the mouth, or 0 for none yet.</summary>
        public int HandoffRiver;

        /// <summary>The name of the cave's scene and of the folder its meshes are written to.</summary>
        internal string SceneName => $"Cave_{ID}";

        /// <summary>The mouth: the floor of the entrance passage's last section. False when the cave has no entrance.</summary>
        internal bool Mouth(out CaveSection mouth, out Vector3 outward)
        {
            mouth = null;
            outward = Vector3.forward;
            if (Entrance < 0 || Entrance >= Passages.Count || Passages[Entrance].Sections.Count < 2) return false;
            var sections = Passages[Entrance].Sections;
            mouth = sections[sections.Count - 1];
            var way = mouth.Floor - sections[sections.Count - 2].Floor;
            way.y = 0f;
            if (way.sqrMagnitude > 1e-4f) outward = way.normalized;
            return true;
        }

        /// <summary>A box round every chamber and passage, walls included.</summary>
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
                    Grow(section.Floor - new Vector3(reach, 0f, reach), section.Floor + new Vector3(reach, section.Height, reach));
                }
            if (Shaft.Any)
            {
                var reach = Shaft.Radius * 1.2f;
                foreach (var y in new[] { Shaft.Top.y - Shaft.Depth, Shaft.Top.y + CaveShaft.OVER })
                {
                    var middle = Shaft.Middle(y);
                    Grow(middle - new Vector3(reach, 0f, reach), middle + new Vector3(reach, 0f, reach));
                }
            }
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
        /// <summary>The steepest a passage's floor may climb between two sections, as a fraction (0.5 is about 27 degrees).</summary>
        internal const float MAX_GRADE = 0.5f;
        internal const float ROUGHNESS = 1.8f;
        /// <summary>The tallest crag a mouth may raise out of the land, in metres.</summary>
        internal const float MOST_CRAG = 14f;
        /// <summary>The steepest entrance, in degrees, that is still a passage walked down from the mouth; steeper is a shaft.</summary>
        internal const float WALK_ANGLE = 25f;
        /// <summary>A new cave's entrance angle, in degrees.</summary>
        internal const float MOUTH_ANGLE = 20f;
        /// <summary>Stands for the mouth in <see cref="Cave.StreamFrom"/> and <see cref="Cave.StreamTo"/>.</summary>
        internal const int MOUTH = -2;

        public List<Cave> Caves = new();
        public int NextID = 1;

        internal Cave Find(int id) => Caves.Find(cave => cave.ID == id);

        /// <summary>Adds an empty cave with the next ID.</summary>
        internal Cave Add(string name)
        {
            var cave = new Cave { ID = NextID++, Name = name };
            Caves.Add(cave);
            return cave;
        }

        /// <summary>What is wrong with a cave's shape, one line each; empty when nothing is.</summary>
        internal static List<string> Problems(Cave cave)
        {
            var problems = new List<string>();
            if (cave.Chambers.Count == 0 && cave.Passages.Count == 0) problems.Add("The cave is empty.");
            if (!cave.Mouth(out _, out _)) problems.Add("The cave has no entrance.");
            for (var i = 0; i < cave.Chambers.Count; i++)
            {
                var size = cave.Chambers[i].Size;
                if (size.y < MIN_CHAMBER_HEIGHT) problems.Add($"Chamber {i + 1} is {size.y:0.#} m high; at least {MIN_CHAMBER_HEIGHT:0} m keeps the camera clear.");
                if (Mathf.Min(size.x, size.z) < MIN_CHAMBER_SIDE) problems.Add($"Chamber {i + 1} is {Mathf.Min(size.x, size.z):0.#} m across; at least {MIN_CHAMBER_SIDE:0} m.");
            }
            for (var i = 0; i < cave.Passages.Count; i++)
            {
                var sections = cave.Passages[i].Sections;
                if (sections.Count < 2) problems.Add($"Passage {i + 1} needs at least two sections.");
                for (var j = 0; j < sections.Count; j++)
                {
                    var section = sections[j];
                    if (section.Width < MIN_PASSAGE_WIDTH) problems.Add($"Passage {i + 1}, section {j + 1} is {section.Width:0.#} m wide; at least {MIN_PASSAGE_WIDTH:0} m.");
                    if (section.Height < MIN_PASSAGE_HEIGHT) problems.Add($"Passage {i + 1}, section {j + 1} is {section.Height:0.#} m high; at least {MIN_PASSAGE_HEIGHT:0} m.");
                    if (j == 0) continue;
                    var step = section.Floor - sections[j - 1].Floor;
                    var run = new Vector2(step.x, step.z).magnitude;
                    if (Mathf.Abs(step.y) > MAX_GRADE * Mathf.Max(run, 0.5f))
                        problems.Add($"Passage {i + 1} climbs too steeply before section {j + 1} ({Mathf.Abs(step.y) / Mathf.Max(run, 0.5f) * 100f:0}%, at most {MAX_GRADE * 100f:0}%).");
                }
            }
            return problems;
        }
    }
}
