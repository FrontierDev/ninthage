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
        internal const float MIN_WIDTH = 1.5f, MAX_WIDTH = 60f, DEFAULT_WIDTH = 6f;

        /// <summary>World X and Z.</summary>
        public Vector2 Position;
        /// <summary>Metres from bank to bank here; it changes evenly between nodes.</summary>
        public float Width = DEFAULT_WIDTH;
    }

    /// <summary>One cross-section of a worked-out river, square to its flow.</summary>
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
    }

    /// <summary>A river's course: the limits and small sums that everything reading or making one shares. RiverCourse_Solver works it out.</summary>
    internal static partial class RiverCourse
    {
        internal const int MIN_NODES = 2, MAX_NODES = 256, MAX_POINTS = 16384;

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
