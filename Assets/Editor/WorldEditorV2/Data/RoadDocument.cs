using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>What a road is. Each kind starts from the values in <see cref="RoadPresets"/>, which can then be changed one by one.</summary>
    internal enum RoadKind { DirtPath = 0, AncientRoad = 1, RuralRoad = 2, MaintainedRoad = 3 }

    /// <summary>What a road is made of. The terrain draws all of it in its own ground (RoadPaint): dirt, gravel, cobble and flagstone too, with slabs and kerbs as stones of their own on it (RoadStones).</summary>
    internal enum RoadSurface { Dirt = 0, Gravel = 1, Cobble = 2, Flagstone = 3 }

    /// <summary>A place the road must pass through. Nodes are in order, from one end of the road to the other.</summary>
    [Serializable]
    internal sealed class RoadNode
    {
        /// <summary>x = world X, y = world Z.</summary>
        public Vector2 Position;
    }

    /// <summary>
    /// One cross-section of a worked-out road. The road is a list of these, about every metre. RoadStore saves them as they lie in
    /// memory, so any change to the fields needs a new <see cref="RoadDocument.FORMAT"/>.
    /// </summary>
    [Serializable]
    internal struct RoadPoint
    {
        internal const int FLOATS = 7;

        public Vector2 Position;
        /// <summary>World Y of the road surface on the centre line.</summary>
        public float Level;
        /// <summary>Half the width of the driven surface, in metres.</summary>
        public float HalfWidth;
        /// <summary>Signed curvature in 1/m: positive turns left, negative right, seen from above.</summary>
        public float Curve;
        /// <summary>0..1: how much of a hairpin turn this point belongs to.</summary>
        public float Hairpin;
        /// <summary>Slope along the road as a fraction (0.1 is 10%); positive climbs towards the next point.</summary>
        public float Grade;
    }

    /// <summary>
    /// How worn a road is. Every value is 0..1: 0 is new, 1 is as bad as that wear gets. <see cref="RoadPresets.Wear"/> works the
    /// whole set out from one master value and the kind of road; each can then be set by hand.
    /// </summary>
    [Serializable]
    internal sealed class RoadWear
    {
        /// <summary>How much of the paving or gravel is gone, showing the earth beneath.</summary>
        public float SurfaceLoss;
        /// <summary>How deep the wheel tracks are.</summary>
        public float Ruts;
        /// <summary>How many potholes there are, and how deep.</summary>
        public float Potholes;
        /// <summary>How ragged the edges are and how much the road has narrowed.</summary>
        public float EdgeErosion;
        /// <summary>Gullies where rain ran down the road.</summary>
        public float Washouts;
        /// <summary>Grass, weeds and scrub on the centre and the edges.</summary>
        public float Overgrowth;
        /// <summary>How flat the crown of the road has become and how full the ditches are.</summary>
        public float CamberLoss;
        /// <summary>Banks fallen onto the road and edges sunk away.</summary>
        public float Slumping;
        /// <summary>How much the track has split into side tracks where it is wet or steep.</summary>
        public float Braiding;

        internal RoadWear Copy() => (RoadWear)MemberwiseClone();

        internal bool IsValid() => In(SurfaceLoss) && In(Ruts) && In(Potholes) && In(EdgeErosion) && In(Washouts)
            && In(Overgrowth) && In(CamberLoss) && In(Slumping) && In(Braiding);

        private static bool In(float value) => value >= 0f && value <= 1f;
    }

    /// <summary>How the end of a road comes into the road it joins: the way it was drawn, at a right angle, or slowly, nearly the way the other runs.</summary>
    internal enum RoadMeeting { AsDrawn = 0, Square = 1, Merging = 2 }

    /// <summary>What an end of a road does where it lies on or beside another road (RoadLayout).</summary>
    [Serializable]
    internal sealed class RoadEnd
    {
        /// <summary>It ends by itself, even beside another road.</summary>
        public bool Apart;
        public RoadMeeting Meeting;
        /// <summary>Metres over which it turns into the other road; 0 for what suits the road.</summary>
        public float Length;
        /// <summary>Radius of the two corners there in metres; 0 for what suits the road.</summary>
        public float Corner;
    }

    /// <summary>Another road that a laid road meets, and the radius of the corners between them.</summary>
    [Serializable]
    internal struct RoadMeet
    {
        public int ID;
        public float Corner;
    }

    /// <summary>What a laid road covers: a strip along its course, a square or round place around it, or a ring that closes on itself.</summary>
    internal enum RoadShape { Line = 0, Area = 1, Ring = 2 }

    /// <summary>What a junction looks like: a round place where any number of roads meet, a ring road round an island, or an open square.</summary>
    internal enum RoadJunctionKind { Crossroads = 0, Roundabout = 1, Square = 2 }

    /// <summary>
    /// A place that is made for roads to meet. A road whose end lies in it or close beside it joins it, and one that runs through it
    /// rises or falls to its level. RoadLayout turns it into a laid road of its own (<see cref="RoadShape"/>).
    /// </summary>
    [Serializable]
    internal sealed class RoadJunction
    {
        public int ID;
        public string Name = "";
        public RoadJunctionKind Kind;
        /// <summary>Its middle: x = world X, y = world Z.</summary>
        public Vector2 Position;
        /// <summary>Metres across, from edge to edge.</summary>
        public float Width;
        /// <summary>Metres from end to end of a square; not used by the round ones.</summary>
        public float Length;
        /// <summary>Radius of a square's own corners, in metres.</summary>
        public float Round;
        /// <summary>Degrees that a square is turned, clockwise from above.</summary>
        public float Turn;
        /// <summary>Width of a roundabout's ring road, in metres.</summary>
        public float Lane;
        public RoadSurface Surface;
        /// <summary>0 new .. 1 ruined.</summary>
        public float Disrepair;
        /// <summary>World Y of the land there: its average height when the junction was last placed or changed.</summary>
        public float Level;
        /// <summary>Metres that it lies above that, or below.</summary>
        public float Raise;
    }

    /// <summary>
    /// One road or path: the nodes it is made to pass through, how it is built and how worn it is. RoadCourse (a later issue) works
    /// out <see cref="Course"/> from the nodes and the ground.
    /// </summary>
    [Serializable]
    internal sealed class Road
    {
        public int ID;
        public string Name = "";
        public RoadKind Kind;
        public RoadSurface Surface;
        public List<RoadNode> Nodes = new();
        /// <summary>Width of the driven surface in metres, without ditches and verges.</summary>
        public float Width;
        /// <summary>The steepest the road may climb, as a fraction (0.1 is 10%).</summary>
        public float MaxGrade;
        /// <summary>The grade the road is laid out for where the ground allows it, as a fraction.</summary>
        public float PreferredGrade;
        /// <summary>Smallest radius of the inside of a hairpin turn, in metres.</summary>
        public float MinRadius;
        /// <summary>Distance between the two wheel tracks in metres. 0 for a road with no wheel tracks.</summary>
        public float Gauge;
        /// <summary>0..1: the master value the wear was worked out from.</summary>
        public float Disrepair;
        public RoadWear Wear = new();
        /// <summary>Makes every random choice of this road repeatable.</summary>
        public int Seed;
        /// <summary>How its first and last node join another road.</summary>
        public RoadEnd Start = new(), End = new();
        /// <summary>IDs of the rivers this road wades through instead of crossing them on a bridge.</summary>
        public List<int> Fords = new();
        /// <summary>Set by RoadLayout on the copies it lays, and empty on saved roads: the IDs of the roads its two ends run into (0 where it just ends), and all roads it meets.</summary>
        public int StartAt, EndAt;
        /// <summary>Set with them: the end lies in the middle of the other road, not the other road's end at this one.</summary>
        public bool StartInto, EndInto;
        public List<RoadMeet> Meets = new();
        /// <summary>Set by RoadLayout for a junction that it lays as a road: what it covers, and the radius of a place's corners. A place lies round its course from end to end.</summary>
        public RoadShape Shape;
        public float Round;
        /// <summary>What RoadCourse made of the nodes. Kept with the road, so tiles built at different times still match.</summary>
        [NonSerialized] public List<RoadPoint> Course = new();
        /// <summary>The <see cref="RoadRouter.VERSION"/> that worked out the course. The Roads tab works out one from an older version again.</summary>
        public int Solver;
        /// <summary>The course as saved: RoadStore packs it before writing and unpacks it after reading.</summary>
        public string Packed = "";

        /// <summary>A copy for RoadLayout to lay, with a course of its own. It shares the nodes and the settings with this road.</summary>
        internal Road Copy()
        {
            var copy = (Road)MemberwiseClone();
            copy.Course = new List<RoadPoint>(Course);
            copy.Meets = new List<RoadMeet>();
            copy.StartAt = copy.EndAt = 0;
            copy.StartInto = copy.EndInto = false;
            return copy;
        }

        /// <summary>The place the road is filed under: its first node.</summary>
        internal Vector2 Anchor => Nodes[0].Position;

        /// <summary>Smallest rectangle (x = X, y = Z) holding every node and every point of the course.</summary>
        internal Rect Bounds()
        {
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            void Add(Vector2 point)
            {
                minX = Mathf.Min(minX, point.x); maxX = Mathf.Max(maxX, point.x);
                minZ = Mathf.Min(minZ, point.y); maxZ = Mathf.Max(maxZ, point.y);
            }
            foreach (var node in Nodes) Add(node.Position);
            foreach (var point in Course) Add(point.Position);
            return Rect.MinMaxRect(minX, minZ, maxX, maxZ);
        }

        /// <summary>Writes <see cref="Course"/> into <see cref="Packed"/>.</summary>
        internal void Pack()
        {
            var floats = new float[Course.Count * RoadPoint.FLOATS];
            for (var i = 0; i < Course.Count; i++)
            {
                var point = Course[i];
                var k = i * RoadPoint.FLOATS;
                floats[k] = point.Position.x;
                floats[k + 1] = point.Position.y;
                floats[k + 2] = point.Level;
                floats[k + 3] = point.HalfWidth;
                floats[k + 4] = point.Curve;
                floats[k + 5] = point.Hairpin;
                floats[k + 6] = point.Grade;
            }
            var bytes = new byte[floats.Length * sizeof(float)];
            Buffer.BlockCopy(floats, 0, bytes, 0, bytes.Length);
            Packed = Convert.ToBase64String(bytes);
        }

        /// <summary>Reads <see cref="Packed"/> into <see cref="Course"/>. Throws <see cref="InvalidDataException"/> when it is not a whole number of points.</summary>
        internal void Unpack()
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(Packed ?? ""); }
            catch (FormatException e) { throw new InvalidDataException($"Road {ID} has a course that is not valid base64.", e); }
            if (bytes.Length % (RoadPoint.FLOATS * sizeof(float)) != 0) throw new InvalidDataException($"Road {ID} has a course of the wrong length.");
            var floats = new float[bytes.Length / sizeof(float)];
            Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length);
            Course = new List<RoadPoint>(floats.Length / RoadPoint.FLOATS);
            for (var k = 0; k < floats.Length; k += RoadPoint.FLOATS)
                Course.Add(new RoadPoint
                {
                    Position = new Vector2(floats[k], floats[k + 1]), Level = floats[k + 2], HalfWidth = floats[k + 3],
                    Curve = floats[k + 4], Hairpin = floats[k + 5], Grade = floats[k + 6]
                });
        }
    }

    /// <summary>
    /// The roads in memory: those of the regions that have been opened (see <see cref="RoadStore"/>). A world can hold any number of
    /// roads, so a document may hold only some of them.
    /// </summary>
    internal sealed class RoadDocument
    {
        internal const int FORMAT = 1;
        internal const int MIN_NODES = 2, MAX_NODES = 256, MAX_POINTS = 8192, MAX_NAME_LENGTH = 64;
        /// <summary>
        /// Furthest any node may lie from the first one, in X and in Z. A road is filed under its first node, so the roads that
        /// touch a place all lie in the regions within this distance of it.
        /// </summary>
        internal const float MAX_SPAN = 4000f;
        internal const float MIN_WIDTH = 0.8f, MAX_WIDTH = 12f, MIN_GRADE = 0.02f, MAX_GRADE = 0.3f, MIN_RADIUS = 2f, MAX_RADIUS = 40f, MAX_GAUGE = 2.5f;
        internal const float MIN_JUNCTION = 4f, MAX_ROUND_JUNCTION = 50f, MAX_SQUARE = 80f, MIN_LANE = 1.5f, MAX_LANE = 10f, MIN_ISLAND = 2f, MAX_RAISE = 5f;

        internal int NextID = 1;
        internal readonly List<Road> Roads = new();
        /// <summary>The junctions of the same regions. Roads and junctions share their IDs.</summary>
        internal readonly List<RoadJunction> Junctions = new();
        /// <summary>The regions whose roads are all in <see cref="Roads"/>. Only these can be saved.</summary>
        internal readonly HashSet<Vector2Int> Loaded = new();
        /// <summary>What the files hold: each saved road's or junction's region and a hash of its text. RoadStore.Save writes what differs.</summary>
        internal readonly Dictionary<int, (Vector2Int Region, Hash128 Hash)> Saved = new();

        internal Road Find(int id)
        {
            foreach (var road in Roads)
                if (road.ID == id) return road;
            return null;
        }

        /// <summary>
        /// Adds a road of this kind through these positions (x = world X, y = world Z), with the kind's preset values, and gives it
        /// the next ID. Throws <see cref="InvalidOperationException"/> when the region of the first position is not in
        /// <see cref="Loaded"/> (open it with RoadStore.Load first) and <see cref="ArgumentException"/> for fewer than
        /// <see cref="MIN_NODES"/> or more than <see cref="MAX_NODES"/> positions.
        /// </summary>
        internal Road Add(RoadKind kind, IReadOnlyList<Vector2> positions)
        {
            if (positions.Count < MIN_NODES || positions.Count > MAX_NODES) throw new ArgumentException($"A road needs {MIN_NODES} to {MAX_NODES} nodes.", nameof(positions));
            var region = RegionFiles.Of(positions[0]);
            if (!Loaded.Contains(region)) throw new InvalidOperationException($"Region {region.x}, {region.y} is not open.");
            var road = new Road { ID = NextID++ };
            road.Seed = road.ID * 7919 + 17;
            foreach (var position in positions) road.Nodes.Add(new RoadNode { Position = position });
            RoadPresets.Apply(road, kind);
            Roads.Add(road);
            return road;
        }

        internal void Remove(Road road) => Roads.Remove(road);

        internal RoadJunction FindJunction(int id) => Junctions.Find(junction => junction.ID == id);

        /// <summary>
        /// Adds a junction with its middle at <paramref name="position"/> (x = world X, y = world Z) and the usual size of its kind, and
        /// gives it the next ID. Its <see cref="RoadJunction.Level"/> is still to be set. Throws <see cref="InvalidOperationException"/>
        /// when the region of the position is not in <see cref="Loaded"/>.
        /// </summary>
        internal RoadJunction AddJunction(RoadJunctionKind kind, Vector2 position)
        {
            var region = RegionFiles.Of(position);
            if (!Loaded.Contains(region)) throw new InvalidOperationException($"Region {region.x}, {region.y} is not open.");
            var junction = new RoadJunction { ID = NextID++, Position = position };
            Reset(junction, kind);
            Junctions.Add(junction);
            return junction;
        }

        /// <summary>Gives a junction the usual size and surface of a kind.</summary>
        internal static void Reset(RoadJunction junction, RoadJunctionKind kind)
        {
            junction.Kind = kind;
            junction.Width = kind switch { RoadJunctionKind.Crossroads => 9f, RoadJunctionKind.Roundabout => 26f, _ => 24f };
            junction.Length = kind == RoadJunctionKind.Square ? 32f : junction.Width;
            junction.Round = 3f;
            junction.Lane = 5.5f;
            junction.Surface = RoadSurface.Cobble;
            junction.Disrepair = 0.15f;
        }
    }
}
