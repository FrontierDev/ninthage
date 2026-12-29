using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Rivers are cut after the roads are graded, and a river's valley reaches much further than its water. This gives a road
    /// back the ground it stands on: its surface and verge as they were graded, and beside them ground that falls steeply
    /// towards the river and hardly at all away from it, so a river below a road leaves a rock face there and takes nothing
    /// from behind the road. The channel itself stays free, and so does the ground under bridges; in a ford the road lies across
    /// the channel, just under the water, with a gentle slope of its own on either side. Every value depends only on
    /// the courses and the sample's own heights, so neighbouring tiles agree at their shared edges.
    /// </summary>
    internal static class RoadHold
    {
        private const float REACH = 32f;               // metres from a road's verge over which it holds the ground
        private const float VERGE = 2f;                 // metres beside the road's surface that stay exactly as they were graded
        private const float FACE_SLOPE = 2.1f;          // metres the ground may fall per metre away from the road, towards the river
        private const float FACE_UNEVEN = 0.25f;        // and the share by which that differs from place to place
        private const float BACK_SLOPE = 0.3f;          // the same away from the river
        private const float BEND = 0.035f;              // how much steeper both get with every metre, so that the hold ends in the river's own valley
        private const float BRIDGE_END = 12f;   // metres before a bridge over which the river gives way to the road
        private const float FORD_FADE = 3f;             // metres past the water over which a ford becomes a road again
        private const float FORD_APRON = 4f, FORD_SLOPE = 0.35f;      // metres beside its verge that a ford reaches into the river, and how they fall
        private const float BANK = 0.9f, BANK_FADE = 2.5f;   // metres beside the water that the river keeps, and over which the road takes over

        /// <summary>
        /// Raises <paramref name="carved"/>, a side x side field of world-metre heights that rivers have been cut into, to what
        /// <paramref name="roads"/> hold of <paramref name="ground"/>, the same field before the rivers. Sample (j, k) is at world
        /// (originX + j, originZ + k). Returns the same array when there is nothing to hold, else a new one.
        /// </summary>
        internal static float[] Apply(float[] carved, float[] ground, int side, int originX, int originZ, IReadOnlyList<Road> roads, IReadOnlyList<WaterBody> bodies)
        {
            if (carved == ground || roads.Count == 0) return carved;
            var rivers = new List<(List<RiverPoint> Course, RiverBed.Lanes Lanes)>();
            foreach (var body in bodies)
                if (body.Kind == WaterKind.River && RiverBed.Place(body.Course, RiverBed.REACH, side, originX, originZ) is { } lanes) rivers.Add((body.Course, lanes));
            if (rivers.Count == 0) return carved;

            var bridges = RoadCrossings.Find(roads, bodies);
            var fords = RoadCrossings.Fords(roads, bodies);
            var held = carved;
            foreach (var road in roads)
            {
                if (road.Course.Count < 2) continue;
                var line = Line(road, out var arc);
                var near = RiverBed.Place(line, 0.5f * road.Width + VERGE + REACH, side, originX, originZ);
                if (near == null) continue;
                if (held == carved) held = (float[])carved.Clone();
                for (var s = 0; s < held.Length; s++)
                {
                    var i = near.Point[s];
                    if (i < 0 || carved[s] >= ground[s]) continue;
                    var t = near.Along[s];
                    var run = Mathf.Abs(near.Aside[s]) - Mathf.Lerp(line[i].HalfWidth, line[i + 1].HalfWidth, t) - VERGE;
                    if (RoadCrossings.Past(bridges, road.ID, Mathf.Lerp(arc[i], arc[i + 1], t), run + VERGE > RoadCrossings.WALL ? 0f : RoadCrossings.BEARING) > 0f) continue;
                    var place = new Vector2(originX + s % side, originZ + s / side);
                    var away = place - Vector2.Lerp(line[i].Position, line[i + 1].Position, t);
                    float towards = 0f, dry = 1f;
                    foreach (var (course, lanes) in rivers)
                    {
                        var j = lanes.Point[s];
                        if (j < 0) continue;
                        var u = lanes.Along[s];
                        var distance = Mathf.Abs(lanes.Aside[s]);
                        var bank = Mathf.Lerp(course[j].HalfWidth, course[j + 1].HalfWidth, u) + RiverBed.EDGE + BANK;
                        dry = Mathf.Min(dry, RiverCourse.SmoothStep(bank, bank + BANK_FADE, distance));
                        if (run <= 0f || distance < 0.01f) continue;
                        var river = (Vector2.Lerp(course[j].Position, course[j + 1].Position, u) - place) / distance;
                        towards = Mathf.Max(towards, Vector2.Dot(away.normalized, river) * RiverCourse.SmoothStep(RiverBed.REACH, 0.5f * RiverBed.REACH, distance));
                    }
                    // Up to the end of a bridge the road is held whole: the bridge's walls stand between it and the water.
                    dry = Mathf.Max(dry, Mathf.Clamp01(2f * RoadCrossings.Near(bridges, road.ID, Mathf.Lerp(arc[i], arc[i + 1], t), BRIDGE_END)) * (1f - Mathf.Clamp01(run + VERGE - RoadCrossings.WALL)));
                    var ford = RoadCrossings.Near(fords, road.ID, Mathf.Lerp(arc[i], arc[i + 1], t), FORD_FADE);
                    dry = Mathf.Max(dry, ford * (1f - RiverCourse.SmoothStep(0f, FORD_APRON, run)));
                    var level = Mathf.Lerp(line[i].Level, line[i + 1].Level, t);
                    // The banks that the road cut down to a ford end where the river begins.
                    var floor = Mathf.Lerp(ground[s], Mathf.Min(ground[s], level), ford);
                    if (run > 0f)
                    {
                        var face = FACE_SLOPE * Mathf.Lerp(1f - FACE_UNEVEN, 1f + FACE_UNEVEN, TerrainTileDetail.Noise(place.x / 6f, place.y / 6f, 681u));
                        var slope = Mathf.Lerp(BACK_SLOPE, face, RiverCourse.SmoothStep(0f, 0.7f, towards));
                        slope = Mathf.Lerp(slope, FORD_SLOPE, ford);
                        floor = Mathf.Min(floor, level - (slope + BEND * run) * run);
                    }
                    held[s] = Mathf.Max(held[s], Mathf.Lerp(carved[s], floor, dry));
                }
            }
            return held;
        }

        // A road as a course that samples can be placed along: the level of its edge, and the metres along it to every point.
        private static List<RiverPoint> Line(Road road, out float[] arc)
        {
            var course = road.Course;
            var hollow = RoadGrade.Hollows(road);
            var line = new List<RiverPoint>(course.Count);
            arc = new float[course.Count];
            for (var i = 0; i < course.Count; i++)
            {
                if (i > 0) arc[i] = arc[i - 1] + Vector2.Distance(course[i].Position, course[i - 1].Position);
                line.Add(new RiverPoint { Position = course[i].Position, HalfWidth = course[i].HalfWidth, Level = RoadGrade.Surface(road, course[i], hollow[i], course[i].HalfWidth) - RoadGrade.SINK });
            }
            return line;
        }
    }
}
