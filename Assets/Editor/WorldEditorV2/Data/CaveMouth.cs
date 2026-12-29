using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The shape of a cave's mouth on the land above, worked out from the entrance passage and the ground. Going in from the mouth:
    /// the lip, where the floor meets open ground; the approach, a cut open to the sky with walls that lean back; the face, a wall
    /// of rock that stands where the ground has risen <see cref="LINTEL"/> metres over the top of the opening; then the passage.
    /// On flat ground the approach is long and sunken, on a steep slope it is short and the face tall, and at a cliff's foot there is
    /// almost none: the opening is in the cliff.
    /// </summary>
    internal sealed class CaveMouth
    {
        internal const float LINTEL = 4f;        // metres of rock the face keeps over the top of the opening
        internal const float SKIRT = 3f;         // metres round the hole the shell runs on under the terrain, so the hole's edge never shows
        internal const float SKIN = 0.05f;       // metres the shell's skirt lies under the terrain
        internal const float RIM = 0.2f;         // shell within this of the ground, or above it, belongs to the land, not the cave
        internal const float OUTSIDE = 4f;       // metres past the lip where the handed-off road or river node goes
        private const float STEP = 1f;           // metres between the approach's sections
        private const float LONGEST = 90f;       // the longest approach looked for

        /// <summary>The approach's sections, from the lip in to the face, about every metre.</summary>
        internal readonly List<CaveSection> Approach = new();
        /// <summary>The lip's floor, and the level way out of the cave.</summary>
        internal Vector3 Lip;
        internal Vector3 Outward;
        private float _lean;
        private Rect _region;

        /// <summary>The ground above the mouth's region: x = X, y = Z.</summary>
        internal Rect Region => _region;
        /// <summary>The face's floor point, where the open cut becomes a passage under rock.</summary>
        internal Vector3 Face => Approach[Approach.Count - 1].Floor;
        /// <summary>Where the node handed to the land outside goes.</summary>
        internal Vector3 Outside => Lip + Outward * OUTSIDE;
        /// <summary>A place on the floor just inside the lip, where a stream or path leaves the cave.</summary>
        internal Vector3 Inside => Approach[Mathf.Min(2, Approach.Count - 1)].Floor;

        /// <summary>The mouth of a cave on this ground, or null when it has no entrance or no ground was exported there.</summary>
        internal static CaveMouth Find(Cave cave, WaterGround ground)
        {
            if (ground == null || !cave.Mouth(out var mouth, out var outward)) return null;
            if (!ground.Height(mouth.Floor.x, mouth.Floor.z, out _)) return null;
            var sections = cave.Passages[cave.Entrance].Sections;
            var found = new CaveMouth { Lip = mouth.Floor, Outward = outward, _lean = Mathf.Clamp(cave.MouthLean, 0f, 0.8f) };
            // Walk in from the mouth until the ground stands LINTEL over the top of the opening.
            var walked = 0f;
            var faced = false;
            for (var i = sections.Count - 1; i > 0 && walked < LONGEST && !faced; i--)
            {
                CaveSection a = sections[i], b = sections[i - 1];
                var length = (b.Floor - a.Floor).magnitude;
                for (var s = 0f; s < length && walked < LONGEST && !faced; s += STEP, walked += STEP)
                {
                    var t = s / Mathf.Max(length, 1e-3f);
                    var section = new CaveSection { Floor = Vector3.Lerp(a.Floor, b.Floor, t), Width = Mathf.Lerp(a.Width, b.Width, t), Height = Mathf.Lerp(a.Height, b.Height, t) };
                    found.Approach.Add(section);
                    faced = ground.Height(section.Floor.x, section.Floor.z, out var height) && height >= section.Floor.y + section.Height + LINTEL;
                }
            }
            if (found.Approach.Count == 0) found.Approach.Add(mouth);
            var low = new Vector2(float.MaxValue, float.MaxValue);
            var high = new Vector2(float.MinValue, float.MinValue);
            foreach (var section in found.Approach)
            {
                ground.Height(section.Floor.x, section.Floor.z, out var height);
                var reach = section.Width * 0.5f + found._lean * Mathf.Max(0f, height - section.Floor.y) + SKIRT + 4f;
                low = Vector2.Min(low, new Vector2(section.Floor.x - reach, section.Floor.z - reach));
                high = Vector2.Max(high, new Vector2(section.Floor.x + reach, section.Floor.z + reach));
            }
            found._region = Rect.MinMaxRect(low.x, low.y, high.x, high.y);
            return found;
        }

        internal bool InRegion(Vector3 place) => _region.Contains(new Vector2(place.x, place.z));

        /// <summary>
        /// The approach cut's distance at a place, in about metres: below 0 in the open air of the cut. Its floor follows the
        /// passage's; its walls lean back as they rise, and so does its end at the face.
        /// </summary>
        internal float Cut(Vector3 place)
        {
            Nearest(place, out var aside, out var floor, out var width);
            var half = width * 0.5f + _lean * Mathf.Max(0f, place.y - floor);
            return Mathf.Max(floor - place.y, aside - half) * 0.8f;
        }

        /// <summary>How far a place on the ground lies outside the cut's edge there, in metres.</summary>
        internal float BeyondEdge(Vector3 place, float groundY)
        {
            Nearest(place, out var aside, out var floor, out var width);
            return aside - (width * 0.5f + _lean * Mathf.Max(0f, groundY - floor));
        }

        // The approach's floor level and width nearest a place, seen from above, and how far from its middle the place is.
        private void Nearest(Vector3 place, out float aside, out float floor, out float width)
        {
            var p = new Vector2(place.x, place.z);
            aside = float.MaxValue;
            floor = Approach[0].Floor.y;
            width = Approach[0].Width;
            for (var i = 0; i < Approach.Count; i++)
            {
                var a = Approach[i];
                var b = Approach[Mathf.Min(i + 1, Approach.Count - 1)];
                var pa = new Vector2(a.Floor.x, a.Floor.z);
                var ab = new Vector2(b.Floor.x, b.Floor.z) - pa;
                var t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - pa, ab) / ab.sqrMagnitude) : 0f;
                var distance = (p - (pa + ab * t)).magnitude;
                if (distance >= aside) continue;
                aside = distance;
                floor = Mathf.Lerp(a.Floor.y, b.Floor.y, t);
                width = Mathf.Lerp(a.Width, b.Width, t);
            }
        }
    }
}
