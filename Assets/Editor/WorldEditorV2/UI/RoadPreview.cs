using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>What a stretch of road is like, as the preview colours it.</summary>
    internal enum RoadStretch { Easy, Steep, Hairpin, Bridge, Ford }

    /// <summary>
    /// A road's course as lines laid over the terrain in the Scene view: its two edges, its middle in the colour of what the road
    /// does there, posts that show how deep it is cut into the ground or how high it is banked up, and the edges of the tiles it crosses.
    /// </summary>
    internal sealed class RoadPreview
    {
        private const float LIFT = 0.3f;            // metres above the ground
        private const int TILE_EDGE_STEPS = 32;     // pieces a tile edge is drawn in
        private const float HAIRPIN = 0.5f;         // Hairpin from which a point belongs to one
        private const float GRADE_SLACK = 0.002f;   // over the easy grade before a stretch counts as steep
        private const float POST_STEP = 8f;         // metres along the road between posts
        private const float POST_LEAST = 0.4f;      // metres of cut or bank that are worth a post
        private const float STRAIGHT = 1e-3f;       // 1/m: flatter curves are not turns
        private static readonly Color EdgeColour = new(1f, 0.42f, 0.05f, 1f);
        private static readonly Color CutColour = new(1f, 0.3f, 0.25f, 1f);
        private static readonly Color BankColour = new(0.35f, 0.75f, 1f, 1f);
        private static readonly Color TileColour = new(1f, 1f, 1f, 0.35f);
        private static readonly Color MissingColour = new(1f, 0.15f, 0.1f, 0.9f);
        private static readonly Color[] StretchColours =   // by RoadStretch
        {
            new(0.5f, 1f, 0.55f, 1f), new(1f, 0.95f, 0.35f, 1f), new(1f, 0.35f, 0.9f, 1f), new(0.3f, 0.85f, 1f, 1f), new(0.25f, 0.45f, 1f, 1f)
        };

        private readonly List<RoadPoint> _course;
        private readonly bool _built;
        private readonly Vector3[] _left, _right;
        private readonly List<(RoadStretch Stretch, Vector3[] Line)> _middle = new();
        private readonly List<(bool Cut, Vector3 From, Vector3 To)> _posts = new();
        private readonly List<(Vector3 Place, string Text)> _labels = new();
        private readonly List<(bool Missing, Vector3[] Line)> _tiles = new();
        private readonly float[] _metres = new float[StretchColours.Length];

        /// <summary>Metres along the road, up and down it from its start, deepest cut and highest bank, and its tightest radius (0 when it is straight).</summary>
        internal float Length { get; }
        internal float Climb { get; }
        internal float Descent { get; }
        internal float DeepestCut { get; }
        internal float HighestBank { get; }
        internal float TightestTurn { get; }
        /// <summary>Steepest grade as a fraction, either way.</summary>
        internal float Steepest { get; }
        internal int Hairpins { get; }
        internal IReadOnlyList<RoadBridge> Bridges { get; }
        internal IReadOnlyList<RoadBridge> Fords { get; }

        internal static Color Colour(RoadStretch stretch) => StretchColours[(int)stretch];
        /// <summary>Metres of road that are like this.</summary>
        internal float Metres(RoadStretch stretch) => _metres[(int)stretch];

        /// <summary>
        /// <paramref name="built"/> is whether the tiles hold the road as it is here: its lines then lie on the road itself, and
        /// otherwise on the ground it has yet to be cut into. <paramref name="rivers"/> (may be null) are those it may cross.
        /// </summary>
        internal RoadPreview(Road road, WaterGround ground, IReadOnlyList<WaterBody> rivers, bool built)
        {
            _course = road.Course;
            _built = built;
            var count = _course.Count;
            Bridges = RoadCrossings.Find(new[] { road }, rivers);
            Fords = RoadCrossings.Fords(new[] { road }, rivers);
            _left = new Vector3[count];
            _right = new Vector3[count];
            var middle = new Vector3[count];
            var stretches = new RoadStretch[count];
            float length = 0f, climb = 0f, descent = 0f, cut = 0f, bank = 0f, steepest = 0f, curve = 0f, post = 0f;
            int hairpins = 0, deepest = -1, highest = -1;
            for (var i = 0; i < count; i++)
            {
                var point = _course[i];
                var side = Side(_course, i) * point.HalfWidth;
                _left[i] = Lay(ground, point.Position + side, point.Level, built);
                _right[i] = Lay(ground, point.Position - side, point.Level, built);
                middle[i] = Lay(ground, point.Position, point.Level, built);
                steepest = Mathf.Max(steepest, Mathf.Abs(point.Grade));
                curve = Mathf.Max(curve, Mathf.Abs(point.Curve));
                var step = i == 0 ? 0f : Vector2.Distance(point.Position, _course[i - 1].Position);
                length += step;
                var bridged = RoadCrossings.On(Bridges, road.ID, length);
                stretches[i] = bridged ? RoadStretch.Bridge : RoadCrossings.On(Fords, road.ID, length) ? RoadStretch.Ford : point.Hairpin > HAIRPIN ? RoadStretch.Hairpin
                    : Mathf.Abs(point.Grade) > road.PreferredGrade + GRADE_SLACK ? RoadStretch.Steep : RoadStretch.Easy;
                if (point.Hairpin > HAIRPIN && (i == 0 || _course[i - 1].Hairpin <= HAIRPIN)) hairpins++;
                if (i > 0)
                {
                    _metres[(int)stretches[i]] += step;
                    var up = point.Level - _course[i - 1].Level;
                    if (up > 0f) climb += up; else descent -= up;
                }
                if (bridged || !ground.Height(point.Position.x, point.Position.y, out var height)) continue;
                var over = point.Level - height;
                if (-over > cut) (cut, deepest) = (-over, i);
                if (over > bank) (bank, highest) = (over, i);
                if (Mathf.Abs(over) < POST_LEAST || length < post) continue;
                post = length + POST_STEP;
                _posts.Add((over < 0f, new Vector3(point.Position.x, height, point.Position.y), new Vector3(point.Position.x, point.Level, point.Position.y)));
            }
            for (var i = 0; i + 1 < count;)
            {
                var from = i;
                var stretch = stretches[i + 1];
                while (i + 1 < count && stretches[i + 1] == stretch) i++;
                _middle.Add((stretch, middle[from..(i + 1)]));
            }
            if (deepest >= 0 && cut >= POST_LEAST) _labels.Add((middle[deepest], $"Cut {cut:0.#} m"));
            if (highest >= 0 && bank >= POST_LEAST) _labels.Add((middle[highest], $"Bank {bank:0.#} m"));
            foreach (var bridge in Bridges)
                _labels.Add((new Vector3(bridge.Place.x, _course[Nearest(_course, bridge.Place)].Level + LIFT, bridge.Place.y), $"Bridge {bridge.To - bridge.From:0} m"));
            foreach (var ford in Fords)
                _labels.Add((new Vector3(ford.Place.x, ford.Water + LIFT, ford.Place.y), $"Ford {ford.To - ford.From:0} m"));

            foreach (var tile in Tiles(road))
            {
                const float C = TerrainChunkExport.CHUNK_METRES;
                var corner = new Vector2(tile.x - 0.5f, tile.y - 0.5f) * C;
                var missing = !ground.Height(corner.x + 0.5f * C, corner.y + 0.5f * C, out _);
                var level = _course[Nearest(_course, corner + new Vector2(C, C) * 0.5f)].Level;
                var line = new Vector3[4 * TILE_EDGE_STEPS + 1];
                for (var i = 0; i < line.Length; i++)
                {
                    var t = (float)(i % TILE_EDGE_STEPS) / TILE_EDGE_STEPS;
                    var at = (i / TILE_EDGE_STEPS) switch { 1 => new Vector2(1f, t), 2 => new Vector2(1f - t, 1f), 3 => new Vector2(0f, 1f - t), _ => new Vector2(i == line.Length - 1 ? 0f : t, 0f) };
                    var place = corner + at * C;
                    line[i] = new Vector3(place.x, (ground.Height(place.x, place.y, out var height) ? height : level) + LIFT, place.y);
                }
                _tiles.Add((missing, line));
            }

            Length = length;
            Climb = climb;
            Descent = descent;
            DeepestCut = cut;
            HighestBank = bank;
            Steepest = steepest;
            Hairpins = hairpins;
            TightestTurn = curve > STRAIGHT ? 1f / curve : 0f;
        }

        /// <summary>Whether this is still what the road's course looks like.</summary>
        internal bool Shows(Road road, bool built) => _course == road.Course && _built == built;

        /// <summary>Call from a Scene view repaint. <paramref name="old"/> is for a course that is being worked out again.</summary>
        internal void Draw(bool selected, bool old)
        {
            var fade = old ? 0.25f : selected ? 1f : 0.45f;
            Color Faded(Color colour) => new(colour.r, colour.g, colour.b, colour.a * fade);
            if (selected && !old)
                foreach (var (missing, line) in _tiles)
                {
                    Handles.color = missing ? MissingColour : TileColour;
                    Handles.DrawAAPolyLine(missing ? 4f : 2f, line);
                }
            Handles.color = Faded(EdgeColour);
            Handles.DrawAAPolyLine(selected ? 3f : 2f, _left);
            Handles.DrawAAPolyLine(selected ? 3f : 2f, _right);
            foreach (var (stretch, line) in _middle)
            {
                Handles.color = Faded(StretchColours[(int)stretch]);
                Handles.DrawAAPolyLine(selected ? 5f : 3f, line);
            }
            if (!selected || old) return;
            if (!_built)
                foreach (var (cut, from, to) in _posts)
                {
                    Handles.color = cut ? CutColour : BankColour;
                    Handles.DrawAAPolyLine(3f, from, to);
                }
            foreach (var (place, text) in _labels) Handles.Label(place + Vector3.up * HandleUtility.GetHandleSize(place) * 0.25f, text);
        }

        /// <summary>A place on the ground, or on the road where that is higher, where no tile is exported, or when the road is <paramref name="built"/>.</summary>
        internal static Vector3 Lay(WaterGround ground, Vector2 place, float level, bool built = false)
            => new(place.x, (!built && ground.Height(place.x, place.y, out var height) ? Mathf.Max(height, level) : level) + LIFT, place.y);

        /// <summary>The way to the left of the course at a point, one metre long.</summary>
        internal static Vector2 Side(IReadOnlyList<RoadPoint> course, int i)
        {
            var along = (course[Mathf.Min(i + 1, course.Count - 1)].Position - course[Mathf.Max(i - 1, 0)].Position).normalized;
            return new Vector2(-along.y, along.x);
        }

        /// <summary>The point of a course that is nearest to a place.</summary>
        internal static int Nearest(IReadOnlyList<RoadPoint> course, Vector2 place)
        {
            var best = 0;
            for (var i = 1; i < course.Count; i++)
                if ((course[i].Position - place).sqrMagnitude < (course[best].Position - place).sqrMagnitude) best = i;
            return best;
        }

        /// <summary>The tiles under a road's course, from edge to edge.</summary>
        internal static HashSet<Vector2Int> Tiles(Road road)
        {
            const float C = TerrainChunkExport.CHUNK_METRES;
            var tiles = new HashSet<Vector2Int>();
            for (var i = 0; i < road.Course.Count; i++)
            {
                var side = Side(road.Course, i) * road.Course[i].HalfWidth;
                for (var k = -1; k <= 1; k++)
                {
                    var place = road.Course[i].Position + side * k;
                    tiles.Add(new Vector2Int(Mathf.FloorToInt(place.x / C + 0.5f), Mathf.FloorToInt(place.y / C + 0.5f)));
                }
            }
            return tiles;
        }
    }
}
