using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>What a water body is. Oceans will be added here.</summary>
    internal enum WaterKind { Lake = 0, River = 1, Marsh = 2 }

    /// <summary>
    /// One water body. A lake is a flat outline in world X/Z metres at one world height. A river is a list of nodes in flow order,
    /// from which RiverCourse works out its course; it uses neither Level nor Outline. A marsh is an outline that MarshBed prints
    /// pools and wet ground into, wherever the ground lies; it does not use Level.
    /// </summary>
    [Serializable]
    internal sealed class WaterBody
    {
        internal const float MAX_EROSION_HEIGHT = 20f;
        internal const float MAX_EROSION_RANGE = 64f;
        internal const float DEFAULT_EROSION_HEIGHT = 2f;
        internal const float DEFAULT_EROSION_RANGE = 10f;
        internal const float MIN_WATER = 0.25f, MAX_WATER = 4f, MAX_PLAIN = 3f, MAX_CUT_BACK = 5f, MAX_POOLS = 2f;
        internal const float DEFAULT_MEANDER = 0.6f, DEFAULT_BOULDERS = 1f, MAX_BOULDERS = 2f;

        public int ID;
        public string Name = "";
        public WaterKind Kind;
        /// <summary>World Y of the water surface.</summary>
        public float Level;
        /// <summary>How far above the water the bank is cut, and how far below it the shelf is laid, in metres. 0 leaves the ground alone.</summary>
        public float ErosionHeight = DEFAULT_EROSION_HEIGHT;
        /// <summary>How far from the waterline the ground is shaped, on land and under water, in metres. 0 leaves the ground alone.</summary>
        public float ErosionRange = DEFAULT_EROSION_RANGE;
        /// <summary>The unit direction (x = world X, y = world Z) the wind blows towards. Set when water is applied; zero when there is none.</summary>
        public Vector2 Wind;
        /// <summary>Outline vertices: x = world X, y = world Z. Either winding; no repeated closing vertex.</summary>
        public List<Vector2> Outline = new();
        /// <summary>A river's nodes, from where it rises to where it ends.</summary>
        public List<RiverNode> Nodes = new();
        /// <summary>ID of the lake or marsh a river flows out of, or 0.</summary>
        public int FromID;
        /// <summary>ID of the lake, river or marsh a river flows into, or 0. A river that ends below sea level needs none.</summary>
        public int IntoID;
        /// <summary>0..1: how far a river swings from side to side on flat ground.</summary>
        public float Meander = DEFAULT_MEANDER;
        /// <summary>How much water a river has. 1 is what the land gives it, and its width and depth follow from that.</summary>
        public float Water = 1f;
        /// <summary>How wide the flat ground beside a river is where its valley is gentle. 1 is what its size and rock call for.</summary>
        public float Plain = 1f;
        /// <summary>How many boulders a river has. 1 is what its slope and rock call for.</summary>
        public float Boulders = DEFAULT_BOULDERS;
        /// <summary>How much of a marsh is open water. 1 is what the biome and the slope call for; 0 is wet ground only.</summary>
        public float Pools = 1f;
        /// <summary>What MarshBed.Survey found for a marsh: metres from one pool down to the next, and the share of flat ground that is open water, 0..1.</summary>
        public float Step, Open;
        /// <summary>
        /// What RiverCourse made of the nodes. Kept with the river, so tiles built at different times still match. A new list each time:
        /// one that is here never changes, so bodies may share it. WaterStore saves it as CourseData.
        /// </summary>
        public List<RiverPoint> Course = new();
        /// <summary>Course as it is written to a file; empty otherwise.</summary>
        public string CourseData = "";
        /// <summary>The water a river has at its end, as square kilometres of average land, or below 0 when it is yet to be worked out.</summary>
        public float Brings = -1f;
        /// <summary>What needs the user's attention, one sentence each, from the last time the course was worked out.</summary>
        public List<string> Notes = new();
        [NonSerialized] private (List<RiverPoint> Mine, List<RiverPoint> Other) _alike;   // the last two courses found to be the same
        /// <summary>This body, the ground under it or the biomes have changed since RiverCourse last looked at it.</summary>
        public bool Stale;

        /// <summary>A body that can be changed without changing this one.</summary>
        internal WaterBody Copy()
        {
            var copy = (WaterBody)MemberwiseClone();
            copy.Outline = new List<Vector2>(Outline);
            copy.Nodes = Nodes.ConvertAll(node => new RiverNode { Position = node.Position, Waterfall = node.Waterfall, CutBack = node.CutBack });
            copy.Notes = new List<string>(Notes);
            return copy;
        }

        /// <summary>Whether tiles built for this body and for the other one look the same, apart from the wind.</summary>
        internal bool SameOnTiles(WaterBody other)
        {
            if (Kind != other.Kind || FromID != other.FromID || IntoID != other.IntoID) return false;
            if (Kind == WaterKind.Marsh) return Pools == other.Pools && Step == other.Step && Open == other.Open && SamePoints(Outline, other.Outline);
            if (ErosionHeight != other.ErosionHeight || ErosionRange != other.ErosionRange) return false;
            if (Kind == WaterKind.Lake) return Level == other.Level && SamePoints(Outline, other.Outline);
            return Boulders == other.Boulders && Plain == other.Plain && SameCourse(other);
        }

        /// <summary>Whether two rivers run in the same places at the same heights and widths, and just as fast.</summary>
        internal bool SameCourse(WaterBody other)
        {
            if (ReferenceEquals(Course, other.Course) || ReferenceEquals(Course, _alike.Mine) && ReferenceEquals(other.Course, _alike.Other)) return true;
            if (Course.Count != other.Course.Count) return false;
            for (var i = 0; i < Course.Count; i++)
                if (!Course[i].Same(other.Course[i])) return false;
            _alike = (Course, other.Course);
            return true;
        }

        private static bool SamePoints(List<Vector2> a, List<Vector2> b)
        {
            if (a.Count != b.Count) return false;
            for (var i = 0; i < a.Count; i++)
                if (a[i].x != b[i].x || a[i].y != b[i].y) return false;
            return true;
        }

        /// <summary>The place that decides in which region's file this body is saved.</summary>
        internal Vector2 Anchor => Kind == WaterKind.River ? Nodes.Count > 0 ? Nodes[0].Position : Vector2.zero : Outline[0];

        /// <summary>Average of the outline vertices, or the middle of a river.</summary>
        internal Vector2 Centre()
        {
            if (Kind == WaterKind.River) return Course.Count > 0 ? Course[Course.Count / 2].Position : Nodes[Nodes.Count / 2].Position;
            var sum = Vector2.zero;
            foreach (var point in Outline) sum += point;
            return sum / Outline.Count;
        }

        /// <summary>Smallest rectangle (x = X, y = Z) holding every outline vertex, or a river's nodes and course.</summary>
        internal Rect Bounds()
        {
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            void Add(Vector2 point)
            {
                minX = Mathf.Min(minX, point.x); maxX = Mathf.Max(maxX, point.x);
                minZ = Mathf.Min(minZ, point.y); maxZ = Mathf.Max(maxZ, point.y);
            }
            if (Kind == WaterKind.River)
            {
                foreach (var node in Nodes) Add(node.Position);
                foreach (var point in Course) Add(point.Position);
            }
            else
                foreach (var point in Outline) Add(point);
            return Rect.MinMaxRect(minX, minZ, maxX, maxZ);
        }

        /// <summary>
        /// The inclusive range of chunk indices (the X and Y in <c>World_X_Y</c>) the outline's bounds touch when grown by
        /// <paramref name="margin"/> metres on every side.
        /// </summary>
        internal void ChunkRange(out int x0, out int z0, out int x1, out int z1, float margin = 0f)
        {
            var bounds = Bounds();
            x0 = ChunkIndex(bounds.xMin - margin);
            x1 = ChunkIndex(bounds.xMax + margin);
            z0 = ChunkIndex(bounds.yMin - margin);
            z1 = ChunkIndex(bounds.yMax + margin);
        }

        /// <summary>
        /// Adds the chunks (the X and Y in <c>World_X_Y</c>) with ground this body may change, or hold water on when
        /// <paramref name="margin"/> is 0: every one its bounds touch for a lake, only those along its course for a river.
        /// </summary>
        internal void AddChunks(HashSet<Vector2Int> chunks, float margin)
        {
            void Add(float minX, float minZ, float maxX, float maxZ)
            {
                for (var z = ChunkIndex(minZ - margin); z <= ChunkIndex(maxZ + margin); z++)
                    for (var x = ChunkIndex(minX - margin); x <= ChunkIndex(maxX + margin); x++) chunks.Add(new Vector2Int(x, z));
            }
            if (Kind == WaterKind.River)
                foreach (var point in Course)
                {
                    var reach = margin > 0f ? RiverBed.REACH : point.HalfWidth + RiverBed.EDGE + 2f;   // 2 m to the next point
                    Add(point.Position.x - reach, point.Position.y - reach, point.Position.x + reach, point.Position.y + reach);
                }
            else
            {
                var bounds = Bounds();
                Add(bounds.xMin, bounds.yMin, bounds.xMax, bounds.yMax);
            }
        }

        /// <summary>
        /// Writes this body's surface height into every sample of a side x side field it covers, where no higher surface is
        /// written yet, <paramref name="index"/> into owner there, into rush how white the water is (0..1), and into reach and high what
        /// shares of ErosionRange and ErosionHeight its shore takes.
        /// Sample (j, k) is at world (originX + j, originZ + k).
        /// This is all the shore shaping and painting know about a body: a kind whose surface slopes writes its own heights here.
        /// </summary>
        internal void Fill(float[] level, int[] owner, float[] rush, float[] reach, float[] high, int index, int side, int originX, int originZ, IReadOnlyList<WaterBody> bodies)
        {
            if (Kind == WaterKind.River)
            {
                RiverBed.Fill(this, level, owner, rush, reach, high, index, side, originX, originZ, bodies);
                return;
            }
            if (Kind == WaterKind.Marsh) return;   // its pools have no shores: MarshBed made their banks
            var bounds = Bounds();
            if (bounds.xMax < originX || bounds.xMin > originX + side - 1 || bounds.yMax < originZ || bounds.yMin > originZ + side - 1) return;
            int first = Math.Max(0, Mathf.CeilToInt(bounds.yMin - originZ)), last = Math.Min(side - 1, Mathf.FloorToInt(bounds.yMax - originZ));
            var crossings = new List<float>();
            for (var k = first; k <= last; k++)
            {
                float z = originZ + k;
                crossings.Clear();
                for (int i = 0, j = Outline.Count - 1; i < Outline.Count; j = i++)
                {
                    Vector2 a = Outline[i], b = Outline[j];
                    if ((a.y > z) != (b.y > z)) crossings.Add((b.x - a.x) * (z - a.y) / (b.y - a.y) + a.x);
                }
                crossings.Sort();
                for (var c = 0; c + 1 < crossings.Count; c += 2)
                {
                    int from = Math.Max(0, Mathf.CeilToInt(crossings[c] - originX)), to = Math.Min(side - 1, Mathf.FloorToInt(crossings[c + 1] - originX));
                    for (var x = from; x <= to; x++)
                    {
                        var s = k * side + x;
                        if (Level <= level[s]) continue;
                        level[s] = Level;
                        owner[s] = index;
                        rush[s] = 0f;
                        reach[s] = 1f;
                        high[s] = 1f;
                    }
                }
            }
        }

        private static int ChunkIndex(float metres) => Mathf.FloorToInt(metres / TerrainChunkExport.CHUNK_METRES + 0.5f);
    }

    /// <summary>Every water body of the world, saved by region by <see cref="WaterStore"/>.</summary>
    [Serializable]
    internal sealed class WaterDocument
    {
        internal const int FORMAT = 10;
        internal const int MIN_VERTICES = 3;
        internal const int MAX_VERTICES = 256;
        internal const int MAX_NAME_LENGTH = 48;
        internal const int MAX_CLIMATES = 1024;
        internal const float DEFAULT_STAGE = 0.5f;
        internal static readonly Comparer<WaterBody> BY_ID = Comparer<WaterBody>.Create((a, b) => a.ID.CompareTo(b.ID));

        public int Format = FORMAT;
        /// <summary>The ID the next body gets; IDs are never reused.</summary>
        public int NextID = 1;
        /// <summary>In the order of their IDs. Only this class adds to it and takes from it.</summary>
        public List<WaterBody> Bodies = new();
        /// <summary>0 the driest time of year .. 1 rivers in flood. Rivers in a biome with a Season rise and fall with it.</summary>
        public float Stage = DEFAULT_STAGE;
        /// <summary>What rivers do in each biome.</summary>
        public List<RiverClimate> Climates = new();
        /// <summary>For applied water: the tiles a run that was stopped had still to build. The next one does them.</summary>
        public List<Vector2Int> Unfinished = new();

        /// <summary>The TerrainTileWaterApply.BUILD the courses were worked out with, and for applied water the one its tiles were last all built with.</summary>
        public int Build;

        /// <summary>For WaterStore.</summary>
        [NonSerialized] internal WaterStore.Snapshot Saved;
        [NonSerialized] private Dictionary<int, WaterBody> _byID;

        /// <summary>Incremented by every change; not saved.</summary>
        internal int Version { get; private set; }

        /// <summary>Call after any edit made directly to a body.</summary>
        internal void Touch() => Version++;

        /// <summary>The body with this ID, or null.</summary>
        internal WaterBody Find(int id)
        {
            if (_byID == null)
            {
                _byID = new Dictionary<int, WaterBody>(Bodies.Count);
                foreach (var body in Bodies) _byID[body.ID] = body;
            }
            return _byID.TryGetValue(id, out var found) ? found : null;
        }

        /// <summary>Puts a body in, in place of the one with its ID if there is one.</summary>
        internal void Put(WaterBody body)
        {
            var at = Bodies.BinarySearch(body, BY_ID);
            if (at >= 0) Bodies[at] = body;
            else Bodies.Insert(~at, body);
            if (_byID != null) _byID[body.ID] = body;
        }

        /// <summary>Takes the body with this ID out and leaves the others as they are.</summary>
        internal void Take(int id)
        {
            var body = Find(id);
            if (body == null) return;
            Bodies.RemoveAt(Bodies.BinarySearch(body, BY_ID));
            _byID.Remove(id);
        }

        /// <summary>Adds a square lake of side <paramref name="halfSize"/> * 2 centred on <paramref name="centre"/>.</summary>
        internal WaterBody AddLake(string name, Vector2 centre, float level, float halfSize)
        {
            var body = new WaterBody { ID = NextID++, Stale = true, Name = CleanName(name), Kind = WaterKind.Lake, Level = level };
            body.Outline.Add(centre + new Vector2(-halfSize, -halfSize));
            body.Outline.Add(centre + new Vector2(-halfSize, halfSize));
            body.Outline.Add(centre + new Vector2(halfSize, halfSize));
            body.Outline.Add(centre + new Vector2(halfSize, -halfSize));
            Put(body);
            Version++;
            return body;
        }

        /// <summary>Adds a marsh with this outline.</summary>
        internal WaterBody AddMarsh(string name, List<Vector2> outline)
        {
            var body = new WaterBody { ID = NextID++, Stale = true, Name = CleanName(name), Kind = WaterKind.Marsh, Outline = outline };
            Put(body);
            Version++;
            return body;
        }

        /// <summary>Adds a river with no nodes yet. It must be given two before it is saved.</summary>
        internal WaterBody AddRiver(string name)
        {
            var body = new WaterBody { ID = NextID++, Stale = true, Name = CleanName(name), Kind = WaterKind.River };
            Put(body);
            Version++;
            return body;
        }

        /// <summary>
        /// Removes the body with this ID, and any river's link to it; false when there is none. The water it ran into and the rivers
        /// it was joined to are marked as changed.
        /// </summary>
        internal bool Remove(int id)
        {
            var body = Find(id);
            if (body == null) return false;
            Take(id);
            if (Find(body.IntoID) is { } into) into.Stale = true;
            foreach (var other in Bodies)
            {
                if (other.FromID != id && other.IntoID != id)
                {
                    if (body.Kind == WaterKind.Lake && other.Kind == WaterKind.River && other.Nodes.Count > 0 && other.Bounds().Overlaps(body.Bounds())) other.Stale = true;
                    continue;
                }
                if (other.FromID == id) other.FromID = 0;
                if (other.IntoID == id) other.IntoID = 0;
                other.Stale = true;
            }
            Version++;
            return true;
        }

        /// <summary>Trims the name (null becomes empty) and cuts it to MAX_NAME_LENGTH characters.</summary>
        internal static string CleanName(string name)
        {
            name = (name ?? "").Trim();
            return name.Length > MAX_NAME_LENGTH ? name.Substring(0, MAX_NAME_LENGTH) : name;
        }
    }
}
