using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The shape of a cave as signed distances: negative in the open air of a chamber or passage, positive in the rock, in about
    /// metres. CaveLayout uses it to keep new passages clear of what is there; the bake samples it on a grid and smooths the joins.
    /// </summary>
    internal static class CaveShape
    {
        /// <summary>A chamber's distance at a place. The walls lean in by Dome towards the roof and bow out by Bulge halfway up; the floor stays flat.</summary>
        internal static float Chamber(CaveChamber chamber, Vector3 place)
        {
            var q = Quaternion.Inverse(chamber.Turn) * (place - chamber.Centre);
            var half = chamber.Size * 0.5f;
            var t = Mathf.Clamp01((q.y + half.y) / Mathf.Max(2f * half.y, 0.01f));
            var shrink = 1f - chamber.Dome * t * t;
            var middle = 2f * t - 1f;
            var swell = 1f + chamber.Bulge * (1f - middle * middle);
            var reachX = half.x * shrink * swell;
            var reachZ = half.z * shrink * swell;
            var corner = Mathf.Min(half.x, half.z) * 0.35f;
            var dx = Mathf.Abs(q.x) - reachX + corner;
            var dz = Mathf.Abs(q.z) - reachZ + corner;
            var across = Rounded(dx, dz, corner);
            var dy = Mathf.Abs(q.y) - half.y;
            return Mathf.Max(across, dy) * 0.8f;   // the lean and bow stretch distances; 0.8 keeps the field from overshooting
        }

        /// <summary>
        /// A passage's distance at a place: the nearest of its stretches, each a rounded box swept from one section to the next.
        /// The cross-section stands upright whatever the slope, so floors stay level across the way.
        /// </summary>
        internal static float Passage(CavePassage passage, Vector3 place)
        {
            var best = float.MaxValue;
            for (var i = 0; i + 1 < passage.Sections.Count; i++) best = Mathf.Min(best, Stretch(passage.Sections[i], passage.Sections[i + 1], passage.Round, place));
            return best;
        }

        /// <summary>One stretch of a passage, from section a to section b.</summary>
        internal static float Stretch(CaveSection a, CaveSection b, float round, Vector3 place)
        {
            var ab = b.Floor - a.Floor;
            var length = ab.magnitude;
            if (length < 1e-3f) return float.MaxValue;
            var forward = ab / length;
            var side = Vector3.Cross(Vector3.up, forward);
            side = side.sqrMagnitude > 1e-6f ? side.normalized : Vector3.right;   // a vertical stretch has no side of its own
            var fromA = place - a.Floor;
            var t = Mathf.Clamp01(Vector3.Dot(fromA, forward) / length);
            var width = Mathf.Lerp(a.Width, b.Width, t);
            var height = Mathf.Lerp(a.Height, b.Height, t);
            var local = fromA - t * ab;
            var x = Vector3.Dot(local, side);
            var y = local.y - height * 0.5f;   // the section stands on its floor point
            var along = Vector3.Dot(local, forward);
            var corner = Mathf.Min(width, height) * round;
            var across = Rounded(Mathf.Abs(x) - width * 0.5f + corner, Mathf.Abs(y) - height * 0.5f + corner, corner);
            var end = Mathf.Abs(along) - corner;   // rounds off the ends, so a passage that stops is closed
            return Rounded(across, end, 0f);
        }

        /// <summary>The nearest chamber or passage of a cave, with no smoothing at the joins.</summary>
        internal static float Distance(Cave cave, Vector3 place)
        {
            var best = float.MaxValue;
            foreach (var chamber in cave.Chambers) best = Mathf.Min(best, Chamber(chamber, place));
            foreach (var passage in cave.Passages) best = Mathf.Min(best, Passage(passage, place));
            return best;
        }

        /// <summary>The two together, the way two crossing pieces of open air become one with a rounded crease of about k metres.</summary>
        internal static float SmoothUnion(float a, float b, float k)
        {
            var h = Mathf.Clamp01(0.5f + 0.5f * (b - a) / k);
            return Mathf.Lerp(b, a, h) - k * h * (1f - h);
        }

        // The distance to a rounded rectangle, given how far past each of its inset sides a point lies.
        private static float Rounded(float a, float b, float corner)
        {
            var outA = Mathf.Max(a, 0f);
            var outB = Mathf.Max(b, 0f);
            return Mathf.Sqrt(outA * outA + outB * outB) + Mathf.Min(Mathf.Max(a, b), 0f) - corner;
        }
    }
}
