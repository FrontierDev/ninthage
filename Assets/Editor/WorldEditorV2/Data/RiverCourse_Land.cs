using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// What the biome, the altitude and the rock make of a river: how wide and deep its floods cut it, how much of that the water
    /// fills now, and where it splits into many channels. Width, depth and speed grow with the water as measured on real rivers:
    /// from river to river, width goes with the land drained to the power 0.33 to 0.5 and with the square root of the water
    /// (Leopold and Maddock 1953; Parker and others 2007); at one place, as the water rises and falls, width goes with its
    /// power 0.26 and depth with 0.4 (Leopold and Maddock 1953).
    /// </summary>
    internal static partial class RiverCourse
    {
        private const float WIDTH_KM2 = 3.3f;           // metres a river in average land is wide in flood where 1 square km drains into it,
        private const float WIDTH_POWER = 0.4f;         // growing with the area to this power
        private const float PLAIN_WIDTHS = 1.7f;        // river widths of flat ground on each side, in average rock
        private const float FLOOD_SHARE = 5f;           // how much more water than average the floods of a river that is dry between them bring
        private const float GAIN_METRES = 600f;         // metres over which a river gathers the water of wetter land it runs into,
        private const float LOSS_METRES = 4000f;        // and loses its water to drier land: rivers from the mountains cross deserts
        private const int JOIN_RADIUS = 5;              // points either way over which its width evens out, twice
        private const int ROCK_RADIUS = 12;             // points either way over which rock is averaged, twice: a river feels no thin layer
        private const float LOW_EVEN = 0.6f;            // share of a flood's water left at the driest time of year, without seasons
        private const float LOW_DRY = 0.03f;            // and with the strongest
        private const float HARD_WIDTHS = 0.2f;         // share by which the hardest rock makes a river narrower and deeper, and the weakest the reverse
        private const float HARD_PLAIN = 0.9f;          // e to the power of this is how many times wider its flood plain is in the weakest rock than in average
        private const float BRAID_WIDER = 1.6f;         // share by which a braided river is wider, all channels and islands together,
        private const float BRAID_SHALLOWER = 0.8f;     // and what its depth is multiplied by (Leopold and Wolman 1957)
        private const float BAR_GROWS = 0.3f;           // metres by which gravel beside the water may widen in a metre of river
        private const float SUNK_SLOPE_FROM = 0.02f;    // the fall of the valley from which a river cuts into it, and where it does in full
        private const float SUNK_SLOPE_FULL = 0.045f;
        private const int SUNK_RADIUS = 15;             // points either way over which that fall is measured
        private const float SUNK_WIDTH_FULL = 8f;       // metres of width up to which altitude alone does the same, and from which it doesn't
        private const float SUNK_WIDTH_NONE = 16f;
        private const float SUNK_SHORE = 25f;           // metres from a lake or the sea over which it comes level with the land
        private const float SUNK_NARROWER = 0.15f;      // share by which its banks hold it narrower
        private const float LEAST_WIDTH = 3f;            // a narrower channel would fall between the 1 m samples of the ground

        private sealed class Land
        {
            internal readonly float[] Width;    // of the river in flood, in metres
            internal readonly float[] Wet;      // the width of its water now over that
            internal readonly float[] Deep;     // its depth now over its depth in flood
            internal readonly float[] Season, Hard, Blocks, Ledge, High;
            internal readonly float[] Area;     // square kilometres that drain into it
            internal readonly bool Known;       // false when no tile says how much does
            internal readonly float Brings;     // the water at its end, as square kilometres of average land

            internal Land(Line line, WaterBody river, Upstream upstream, float stage)
            {
                var n = line.Count;
                Area = upstream.Drained(line, river, out Known);
                var joining = upstream.Joining(line, river);
                Width = new float[n];
                Wet = new float[n];
                Deep = new float[n];
                Season = new float[n];
                Hard = new float[n];
                Blocks = new float[n];
                Ledge = new float[n];
                High = new float[n];
                var height = float.NaN;
                for (var i = 0; i < n && float.IsNaN(height); i++)
                    if (upstream.Height(line[i], out var found)) height = found;
                float flow = 0f, season = 0f;
                for (var i = 0; i < n; i++)
                {
                    if (upstream.Height(line[i], out var here)) height = here;
                    var land = upstream.Site != null && !float.IsNaN(height) ? upstream.Site(line[i], height) : RiverSite.Average;
                    if (i == 0) (flow, season) = (land.Flow, land.Season);
                    var share = 1f - Mathf.Exp(-SPACING / (land.Flow > flow ? GAIN_METRES : LOSS_METRES));
                    flow = Mathf.Lerp(flow, land.Flow, share);
                    season = Mathf.Lerp(season, land.Season, share);
                    // Water from other rivers counts as the land here that would give as much. Where the map has that land already, it
                    // is not added again.
                    var before = i > 0 ? Area[i - 1] : 0f;
                    if (joining.TryGetValue(i, out var joins)) before = (i > 0 ? before : Area[0]) + joins / Mathf.Max(flow * river.Water, 0.05f);
                    Area[i] = Mathf.Max(Area[i], before);
                    var flood = flow * river.Water * (1f + FLOOD_SHARE * season * season) / (1f + FLOOD_SHARE * RiverSite.AVERAGE_SEASON * RiverSite.AVERAGE_SEASON);
                    var now = Mathf.Pow(Mathf.Lerp(LOW_EVEN, LOW_DRY, season), 1f - stage);
                    Width[i] = WIDTH_KM2 * Mathf.Pow(Area[i], WIDTH_POWER) * Mathf.Sqrt(Mathf.Max(flood, 0.01f));
                    Wet[i] = Mathf.Pow(now, 0.26f);
                    Deep[i] = Mathf.Pow(now, 0.4f);
                    Season[i] = season;
                    Hard[i] = land.Hard;
                    Blocks[i] = land.Blocks;
                    Ledge[i] = land.Ledge;
                    High[i] = land.High;
                    Brings = Area[i] * flow * river.Water;
                }
                // It widens over a few widths below another river, not all at once.
                Width = Mean(Mean(Width, JOIN_RADIUS), JOIN_RADIUS);
                Hard = Mean(Mean(Hard, ROCK_RADIUS), ROCK_RADIUS);
                Blocks = Mean(Mean(Blocks, ROCK_RADIUS), ROCK_RADIUS);
                Ledge = Mean(Mean(Ledge, ROCK_RADIUS), ROCK_RADIUS);
                High = Mean(Mean(High, ROCK_RADIUS), ROCK_RADIUS);
                for (var i = 0; i < n; i++) Width[i] = Mathf.Clamp(Width[i] * (1f - HARD_WIDTHS * Hard[i]), LEAST_WIDTH, MAX_WIDTH);
            }
        }

        // 0..1 for every point: how far the river has cut down into the land. Steep streams have no flood plain and stand between
        // their banks (Rosgen's type A, above 4%), those below 2% have one (types C and E); high up a stream is set into the
        // ground on gentle slopes too, unless it is a big one. It comes level with the land again towards a lake or the sea.
        private static float[] Sunk(Line line, Land land, float[] widths, float[] bed, int first, int last, bool leaves, bool still)
        {
            var sunk = new float[line.Count];
            for (var i = 0; i < sunk.Length; i++)
            {
                int a = Math.Max(i - SUNK_RADIUS, 0), b = Math.Min(i + SUNK_RADIUS, sunk.Length - 1);
                var steep = SmoothStep(SUNK_SLOPE_FROM, SUNK_SLOPE_FULL, (bed[a] - bed[b]) / Mathf.Max((b - a) * SPACING, 1f));
                var high = land.High[i] * (1f - SmoothStep(SUNK_WIDTH_FULL, SUNK_WIDTH_NONE, widths[i]));
                sunk[i] = 1f - (1f - steep) * (1f - high);
            }
            sunk = Mean(Mean(sunk, 6), 6);
            for (var i = 0; i < sunk.Length; i++)
            {
                if (leaves) sunk[i] *= SmoothStep(0f, SUNK_SHORE, (i - first) * SPACING);
                if (still) sunk[i] *= SmoothStep(0f, SUNK_SHORE, (last - i) * SPACING);
            }
            return sunk;
        }

        // Metres a sunk river lies lower in the ground than another one.
        private static float SunkDepth(float width) => Mathf.Clamp(0.36f + 0.03f * width, 0.42f, 0.7f);

        // 0..1 for every point: 1 where the ground beside the river is low enough for it to spread out.
        private static float[] Room(Line line, float[] widths, float[] level, Ground ground)
        {
            var room = new float[line.Count];
            for (var i = 0; i < room.Length; i++)
            {
                var side = Left(line.Direction(i)) * (0.5f * widths[i] * (1f + BRAID_WIDER) + 1f);
                var highest = 0f;
                foreach (var place in new[] { line[i] + side, line[i] - side })
                    if (ground(place.x, place.y, out var height)) highest = Mathf.Max(highest, height - level[i]);
                room[i] = 1f - SmoothStep(2f, 5f, highest);
            }
            return room;
        }

        // 0..1 for every point: how far the river has split into many channels. It does so above the slope Leopold and Wolman (1957)
        // found to divide braided rivers from winding ones, 0.0125 times the flood in cubic metres per second to the power -0.44,
        // when its floods come and go, its banks give way and there is room.
        private static float[] Braids(Line line, Land land, float[] room, float[] widths, float[] sunk, float[] slopes)
        {
            var braids = new float[line.Count];
            slopes = Mean(slopes, 12);   // of the valley, not of one riffle
            for (var i = 0; i < braids.Length; i++)
            {
                var flood = 0.0625f * widths[i] * widths[i];   // from the width, which is about 4 times its square root
                var needed = 0.0125f * Mathf.Pow(flood, -0.44f);
                var spread = Mathf.Abs(line.Bend(i, 0.5f * widths[i] * (1f + BRAID_WIDER)));
                braids[i] = SmoothStep(0.6f * needed, 1.6f * needed, slopes[i]) * (1f - SmoothStep(0.045f, 0.08f, slopes[i]))
                    * SmoothStep(0.4f, 0.75f, land.Season[i]) * (1f - 0.85f * SmoothStep(0f, 0.7f, land.Hard[i]))
                    * SmoothStep(4.5f, 9f, widths[i]) * room[i] * (1f - SmoothStep(0.5f, 0.9f, spread)) * (1f - sunk[i]);
            }
            return Mean(Mean(braids, 6), 6);
        }

        // Lets the gravel beside the water and the spread of its channels run out towards lakes and falls instead of stopping there.
        private static void Narrow(List<RiverPoint> points)
        {
            for (var step = 1; step >= -1; step -= 2)
                for (var i = step > 0 ? 1 : points.Count - 2; i >= 0 && i < points.Count; i += step)
                {
                    RiverPoint point = points[i], before = points[i - step];
                    var metres = Vector2.Distance(point.Position, before.Position);
                    point.Bar = Mathf.Min(point.Bar, before.Bar + BAR_GROWS * metres);
                    point.Rise = Mathf.Min(point.Rise, before.Rise + 0.1f * metres);
                    point.Braid = Mathf.Min(point.Braid, before.Braid + 0.5f * metres / Mathf.Max(2f * point.HalfWidth, 1f));
                    points[i] = point;
                }
        }
    }
}
