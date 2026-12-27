using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>What a stretch of river is like, from how steeply it falls.</summary>
    internal enum RiverReach { Calm = 0, Riffle = 1, Rapids = 2, Cascade = 3, Fall = 4 }

    /// <summary>One place a river must pass through, in flow order.</summary>
    [Serializable]
    internal sealed class RiverNode
    {
        /// <summary>World X and Z.</summary>
        public Vector2 Position;
        /// <summary>The drops below this node, down to the next such node, are gathered into one waterfall here, with a gorge below it.</summary>
        public bool Waterfall;
        /// <summary>How far the waterfalls nearest to this node have worn their way back upstream. 0 leaves them where the ground drops; 1 is what the river's size and the rock call for.</summary>
        public float CutBack;
    }

    /// <summary>What rivers do in one biome. The Local Terrain Editor edits it; RiverWorld fills in a biome that has none.</summary>
    [Serializable]
    internal sealed class RiverClimate
    {
        internal const float MAX_FLOW = 4f;

        /// <summary>The biome's ID and name in the World Editor's environmental data.</summary>
        public int BiomeID;
        public string Name = "";
        /// <summary>Water over a whole year; 1 is a temperate forest.</summary>
        public float Flow = RiverSite.AVERAGE_FLOW;
        /// <summary>0..1: how much of that water comes at once. 0 is even all year, 1 is a dry bed between floods.</summary>
        public float Season = RiverSite.AVERAGE_SEASON;

        internal RiverClimate Copy() => (RiverClimate)MemberwiseClone();
    }

    /// <summary>What the land at one place makes of a river there.</summary>
    internal readonly struct RiverSite
    {
        internal const float AVERAGE_FLOW = 1f, AVERAGE_SEASON = 0.35f, AVERAGE_BLOCKS = 0.5f;

        internal readonly float Flow;      // water over a year, 1 = average
        internal readonly float Season;    // 0 even all year .. 1 dry between floods
        internal readonly float Hard;      // -1 rock that washes away easily .. 0 average .. 1 the most resistant
        internal readonly float Blocks;    // 0 rock that breaks down to mud .. 1 rock that breaks into boulders
        internal readonly float Ledge;     // 0 rock that wears to a smooth slope .. 1 level beds that wear back into broad steps
        internal readonly float High;      // 0 lowland .. 1 upland, by altitude alone

        internal RiverSite(float flow, float season, float hard, float blocks, float ledge, float high)
        {
            Flow = flow; Season = season; Hard = hard; Blocks = blocks; Ledge = ledge; High = high;
        }

        internal static RiverSite Average => new(AVERAGE_FLOW, AVERAGE_SEASON, 0f, AVERAGE_BLOCKS, 0f, 0f);
    }

    /// <summary>
    /// One cross-section of a worked-out river, square to its flow. WaterStore saves these as they lie in memory, so any change to
    /// the fields needs a new WaterDocument.FORMAT.
    /// </summary>
    [Serializable]
    internal struct RiverPoint
    {
        /// <summary>World X and Z of the middle of the channel.</summary>
        public Vector2 Position;
        /// <summary>World Y of the water surface. Never higher than at the point before.</summary>
        public float Level;
        public float HalfWidth;
        /// <summary>Metres of water at the deepest place.</summary>
        public float Depth;
        /// <summary>-1..1: how sharply it bends, above 0 to the left. The outside of a bend is deeper and its bank steeper.</summary>
        public float Bend;
        /// <summary>Metres per second.</summary>
        public float Speed;
        /// <summary>0 smooth .. 1 white water.</summary>
        public float White;
        /// <summary>Metres of flat ground beside the channel.</summary>
        public float Plain;
        /// <summary>1 = all river, falling to 0 where it has become the water it runs into, or has not yet left the water it comes from.</summary>
        public float Fade;
        public RiverReach Reach;
        /// <summary>Metres of bare gravel beside the water, averaged over both sides: bed that only floods cover.</summary>
        public float Bar;
        /// <summary>Metres from the water up to where a flood reaches.</summary>
        public float Rise;
        /// <summary>0 one channel .. 1 many, winding around gravel islands.</summary>
        public float Braid;
        /// <summary>-1..1 and 0..1: the rock here, as in RiverSite.</summary>
        public float Hard, Blocks;
        /// <summary>Square kilometres of land that drain into the river above here.</summary>
        public float Area;
        /// <summary>0 open valley .. 1 a gorge with sheer walls, freshly cut by the waterfall at its head.</summary>
        public float Gorge;
        /// <summary>0..1: how far the rock here wears into ledges, as in RiverSite.</summary>
        public float Ledge;
        /// <summary>0..1: how far it is set down into the land between grassy banks, as upland streams are, and not beside a flood plain.</summary>
        public float Sunk;

        internal bool Same(in RiverPoint other)
            => Position.x == other.Position.x && Position.y == other.Position.y && Level == other.Level && HalfWidth == other.HalfWidth && Depth == other.Depth
                && Bend == other.Bend && Speed == other.Speed && White == other.White && Plain == other.Plain && Fade == other.Fade && Reach == other.Reach
                && Bar == other.Bar && Rise == other.Rise && Braid == other.Braid && Hard == other.Hard && Blocks == other.Blocks && Area == other.Area && Gorge == other.Gorge && Ledge == other.Ledge && Sunk == other.Sunk;
    }

    /// <summary>A river's course: the limits and small sums that everything reading or making one shares. RiverCourse_Solver works it out.</summary>
    internal static partial class RiverCourse
    {
        internal const int MIN_NODES = 2, MAX_NODES = 256, MAX_POINTS = 16384;
        internal const float MAX_WIDTH = 60f;

        /// <summary>The index of the point of a course nearest to a place.</summary>
        internal static int Nearest(List<RiverPoint> course, Vector2 place)
        {
            var nearest = 0;
            for (var i = 1; i < course.Count; i++)
                if ((course[i].Position - place).sqrMagnitude < (course[nearest].Position - place).sqrMagnitude) nearest = i;
            return nearest;
        }

        internal static string Name(WaterBody body) => body.Name.Length > 0 ? body.Name : $"#{body.ID}";

        internal static Vector2 Left(Vector2 direction) => new(-direction.y, direction.x);

        internal static float SmoothStep(float a, float b, float x)
        {
            var t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }
    }
}
