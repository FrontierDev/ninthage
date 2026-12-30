using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The shape of a cave as signed distances: negative in the open air of a chamber or passage, positive in the rock, in about
    /// metres. Chambers and passages are built from the nodes by CaveGraph; the bake samples it on a grid and smooths the joins.
    /// </summary>
    internal static class CaveShape
    {
        private const float STEEP_LOW = 0.6f;      // the sine of the slope (about 37 degrees) from which a stretch's section starts to move onto its line
        private const float STEEP_HIGH = 0.9f;     // and (about 64 degrees) by which it is centred on it
        private const float FLOOR_ROUND = 0.12f;   // how round a passage's floor corners are, at the most (times its width or height): floors stay flat
        private const float END_RISE = 0.6f;       // how steeply a passage's floor rises past the ends of a stretch: more than the steepest climb (MAX_GRADE)
        internal const float WARP_SHARE = 0.18f;    // how far an irregular chamber's walls are pushed in and out, at irregularity 1, times its smaller side
        private const float WARP_SIZE = 0.45f;     // metres between those pushes, times its smaller side,
        private const float WARP_SIZE_LEAST = 6f;  // at the least
        private const float WARP_ROUGH_UP = 0.35f; // how much of the push a rough floor takes up and down (a smooth one stays level)

        /// <summary>A chamber's distance at a place. The walls lean in by Dome towards the roof and bow out by Bulge halfway up; the floor stays flat.</summary>
        internal static float Chamber(CaveChamber chamber, Vector3 place)
        {
            if (chamber.Irregular > 0f)
            {
                // Irregular: the place is moved by smooth noise before the box is measured, so the walls bulge in and out of it in
                // lobes and bays. Level only, unless the floor is rough, so a smooth floor stays flat.
                var smaller = Mathf.Min(chamber.Size.x, chamber.Size.z);
                var reach = chamber.Irregular * WARP_SHARE * smaller;
                var at = place / Mathf.Max(WARP_SIZE_LEAST, WARP_SIZE * smaller);
                var seed = 7919u + (uint)chamber.Node * 104729u;
                var up = chamber.Finish == CaveFloorFinish.Rough ? WARP_ROUGH_UP : 0f;
                place += reach * new Vector3(CaveField.Noise(at, seed), up * CaveField.Noise(at + new Vector3(31.7f, 0f, 0f), seed + 1u),
                    CaveField.Noise(at + new Vector3(0f, 0f, 57.3f), seed + 2u));
            }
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
        /// Floors stay level across the way; along it the cross-section stands square to the stretch, so a steep or straight-down
        /// stretch keeps its full width and height.
        /// </summary>
        internal static float Passage(CavePassage passage, Vector3 place)
        {
            var best = float.MaxValue;
            for (var i = 0; i + 1 < passage.Sections.Count; i++) best = Mathf.Min(best, Stretch(passage.Sections[i], passage.Sections[i + 1], place));
            return best;
        }

        /// <summary>
        /// One stretch of a passage, from section a to section b. Its width, height, roundness and lean are blended from a's to b's;
        /// a lean tips the section over about its middle, to the right of the way from a to b.
        /// </summary>
        internal static float Stretch(CaveSection a, CaveSection b, Vector3 place)
        {
            var ab = b.Floor - a.Floor;
            var length = ab.magnitude;
            if (length < 1e-3f) return float.MaxValue;
            var forward = ab / length;
            var side = Vector3.Cross(Vector3.up, forward);
            side = side.sqrMagnitude > 1e-6f ? side.normalized : Vector3.right;   // a vertical stretch has no side of its own
            var up = Vector3.Cross(forward, side);   // square to the stretch, level across it
            // A steep stretch is no floor to stand on: its section is centred on the line instead of standing on it, so a drop is
            // a shaft round the line.
            var centred = Mathf.Clamp01((Mathf.Abs(forward.y) - STEEP_LOW) / (STEEP_HIGH - STEEP_LOW));
            var fromA = place - a.Floor;
            var t = Mathf.Clamp01(Vector3.Dot(fromA, forward) / length);
            var width = Mathf.Lerp(a.Width, b.Width, t);
            var height = Mathf.Lerp(a.Height, b.Height, t);
            var round = Mathf.Lerp(a.Round, b.Round, t);
            var lean = Mathf.Lerp(a.Lean, b.Lean, t) * Mathf.Deg2Rad;
            var local = fromA - t * ab;
            var x = Vector3.Dot(local, side);
            var along = Vector3.Dot(local, forward);
            // Past its ends the stretch reaches on, to fill the outside of a bend, but its floor rises there by END_RISE for each
            // metre, so it never lies under the next stretch's floor where that one climbs: no step where a passage starts up.
            var rise = Mathf.Min(Mathf.Abs(along) * END_RISE, height * 0.5f);
            var y = Vector3.Dot(local, up) - (height * (1f - centred) + rise) * 0.5f;   // the section stands on its floor point
            if (Mathf.Abs(lean) > 1e-4f)
            {
                // Tipped over about the section's middle: the floor stays where it is under the middle, the roof goes over to the side.
                float c = Mathf.Cos(lean), s = Mathf.Sin(lean);
                var tipped = c * x - s * y;
                y = s * x + c * y;
                x = tipped;
            }
            var half = (height - rise) * 0.5f;
            // The roof's corners are as round as the section asks; the floor's stay nearly square, so the floor is flat and wide
            // and the section reads as a way worn through rock, not a tube.
            var roof = Mathf.Min(Mathf.Min(width, height) * round, half);
            var corner = y > 0f ? roof : Mathf.Min(roof, Mathf.Min(width, height) * FLOOR_ROUND);
            var across = Rounded(Mathf.Abs(x) - width * 0.5f + corner, Mathf.Abs(y) - half + corner, corner);
            var end = Mathf.Abs(along) - roof;   // rounds off the ends, so a passage that stops is closed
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
