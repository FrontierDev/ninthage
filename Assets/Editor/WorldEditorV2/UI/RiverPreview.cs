using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// A river's course as lines laid over the terrain in the Scene view: where its water will meet its banks, its middle in the
    /// colour of what the water does there, the height of every waterfall, and the edges of the tiles it crosses.
    /// </summary>
    internal sealed class RiverPreview
    {
        private const float LIFT = 0.3f;          // metres above the ground
        private const int EDGE_STEPS = 32;        // pieces a tile edge is drawn in
        private const float BRAIDED = 0.3f;       // Braid from which a river counts as braided,
        private const float GORGE = 0.3f;         // and Gorge from which it runs in one
        private static readonly Color BankColour = new(1f, 0.42f, 0.05f, 1f);
        private static readonly Color TileColour = new(1f, 1f, 1f, 0.35f);
        private static readonly Color MissingColour = new(1f, 0.15f, 0.1f, 0.9f);
        private static readonly Color[] ReachColours =   // by RiverReach
        {
            new(0.15f, 0.5f, 1f, 1f), new(0.3f, 0.85f, 1f, 1f), new(0.6f, 1f, 0.75f, 1f), new(1f, 0.95f, 0.35f, 1f), new(1f, 0.35f, 0.9f, 1f)
        };

        private readonly List<RiverPoint> _course;
        private readonly Vector3[] _left, _right;
        private readonly List<(RiverReach Reach, Vector3[] Line)> _middle = new();
        private readonly List<(Vector3 Place, float Height)> _falls = new();
        private readonly List<(bool Missing, Vector3[] Line)> _tiles = new();
        private readonly float[] _metres = new float[ReachColours.Length];

        /// <summary>Metres: along the river, from its narrowest to its widest water, down from its start to its end, and along its braided channels and its gorges.</summary>
        internal float Length { get; }
        internal float Narrowest { get; }
        internal float Widest { get; }
        internal float Drop { get; }
        internal float Braided { get; }
        internal float Gorge { get; }
        internal int Falls => _falls.Count;
        internal float TallestFall { get; }

        internal static Color Colour(RiverReach reach) => ReachColours[(int)reach];
        /// <summary>Metres of river that are like this.</summary>
        internal float Metres(RiverReach reach) => _metres[(int)reach];

        internal RiverPreview(WaterBody river, WaterGround ground)
        {
            _course = river.Course;
            var count = _course.Count;
            _left = new Vector3[count];
            _right = new Vector3[count];
            var middle = new Vector3[count];
            float length = 0f, braided = 0f, gorge = 0f, narrowest = float.PositiveInfinity, widest = 0f;
            for (var i = 0; i < count; i++)
            {
                var point = _course[i];
                var side = RiverCourse.Left((_course[Mathf.Min(i + 1, count - 1)].Position - _course[Mathf.Max(i - 1, 0)].Position).normalized) * point.HalfWidth;
                _left[i] = On(ground, point.Position + side, point.Level);
                _right[i] = On(ground, point.Position - side, point.Level);
                middle[i] = On(ground, point.Position, point.Level);
                narrowest = Mathf.Min(narrowest, 2f * point.HalfWidth);
                widest = Mathf.Max(widest, 2f * point.HalfWidth);
                if (i == 0) continue;
                var step = Vector2.Distance(point.Position, _course[i - 1].Position);
                length += step;
                _metres[(int)point.Reach] += step;
                if (point.Braid > BRAIDED) braided += step;
                if (point.Gorge > GORGE) gorge += step;
            }
            for (var i = 0; i + 1 < count;)
            {
                var from = i;
                var reach = _course[i + 1].Reach;
                while (i + 1 < count && _course[i + 1].Reach == reach) i++;
                _middle.Add((reach, middle[from..(i + 1)]));
                if (reach == RiverReach.Fall) _falls.Add((middle[from], _course[from].Level - _course[i].Level));
            }

            var tiles = new HashSet<Vector2Int>();
            river.AddChunks(tiles, 0f);
            foreach (var tile in tiles)
            {
                const float C = TerrainChunkExport.CHUNK_METRES;
                var corner = new Vector2(tile.x - 0.5f, tile.y - 0.5f) * C;
                var missing = !ground.Height(corner.x + 0.5f * C, corner.y + 0.5f * C, out _);
                var level = count > 0 ? _course[RiverCourse.Nearest(_course, corner + new Vector2(C, C) * 0.5f)].Level : 0f;
                var line = new Vector3[4 * EDGE_STEPS + 1];
                for (var i = 0; i < line.Length; i++)
                {
                    var t = (float)(i % EDGE_STEPS) / EDGE_STEPS;
                    var at = (i / EDGE_STEPS) switch { 1 => new Vector2(1f, t), 2 => new Vector2(1f - t, 1f), 3 => new Vector2(0f, 1f - t), _ => new Vector2(i == line.Length - 1 ? 0f : t, 0f) };
                    line[i] = On(ground, corner + at * C, missing ? level : float.NegativeInfinity);
                    if (float.IsInfinity(line[i].y)) line[i].y = level;
                }
                _tiles.Add((missing, line));
            }

            Length = length;
            if (count < 2) return;
            foreach (var (_, height) in _falls) TallestFall = Mathf.Max(TallestFall, height);
            Narrowest = narrowest;
            Widest = widest;
            Drop = _course[0].Level - _course[^1].Level;
            Braided = braided;
            Gorge = gorge;
        }

        /// <summary>Whether this is still what the river's course looks like.</summary>
        internal bool Shows(WaterBody river) => _course == river.Course;

        /// <summary>Call from a Scene view repaint.</summary>
        internal void Draw(bool selected)
        {
            if (_course.Count < 2) return;
            var fade = selected ? 1f : 0.45f;
            Color Faded(Color colour) => new(colour.r, colour.g, colour.b, colour.a * fade);
            if (selected)
                foreach (var (missing, line) in _tiles)
                {
                    Handles.color = missing ? MissingColour : TileColour;
                    Handles.DrawAAPolyLine(missing ? 4f : 2f, line);
                }
            Handles.color = Faded(BankColour);
            Handles.DrawAAPolyLine(selected ? 3f : 2f, _left);
            Handles.DrawAAPolyLine(selected ? 3f : 2f, _right);
            foreach (var (reach, line) in _middle)
            {
                Handles.color = Faded(ReachColours[(int)reach]);
                Handles.DrawAAPolyLine(selected ? 5f : 3f, line);
            }
            if (!selected) return;
            foreach (var (place, height) in _falls) Handles.Label(place + Vector3.up * HandleUtility.GetHandleSize(place) * 0.25f, $"Waterfall {height:0.#} m");
        }

        /// <summary>A place on the ground, or on the water where that is higher or no tile is exported.</summary>
        internal static Vector3 On(WaterGround ground, Vector2 place, float level)
            => new(place.x, (ground.Height(place.x, place.y, out var height) ? Mathf.Max(height, level) : level) + LIFT, place.y);
    }
}
