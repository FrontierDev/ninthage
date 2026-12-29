using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The shape of a cave's mouth on the land above, worked out from the entrance passage and the ground. Going in from the mouth:
    /// the lip, where the floor meets open ground; the approach, a cut open to the sky that sinks as it goes in, with banks at the
    /// lip and rough, steep rock walls deeper in; the face, a flat wall of rock across the way in, with a brow that overhangs the
    /// opening; then the passage. Where the ground does not stand <see cref="LINTEL"/> metres over the opening by itself, a crag of
    /// the local rock rises out of the land round the face and carries the rest (up to the cave's MouthCrag), so the approach can
    /// stay a few metres deep on any slope instead of becoming a pit.
    /// </summary>
    internal sealed class CaveMouth
    {
        internal const float LINTEL = 4f;        // metres of rock the face keeps over the top of the opening
        internal const float SKIRT = 3f;         // metres round the hole the shell runs on under the terrain, so the hole's edge never shows
        internal const float SKIN = 0.05f;       // metres the shell's skirt lies under the terrain
        internal const float CRAG_SKIN = 0.5f;   // metres under the terrain the crag's walls reach, so no gap shows at their foot
        internal const float RIM = 0.2f;         // shell within this of the ground, or above it, belongs to the land, not the cave
        internal const float OUTSIDE = 4f;       // metres past the lip where the handed-off road or river node goes
        private const float STEP = 1f;           // metres between the approach's sections
        private const float LONGEST = 90f;       // the longest approach looked for
        private const float SHORTEST = 5f;       // the shortest: the face never stands right at the lip
        private const float LEAST_CUT = 2.5f;    // metres the approach is sunk at the face, at least, crag or not
        private const float FLARE = 0.6f;        // how much wider than the passage the approach is at the lip (times the width)
        private const float BANK = 2.5f;         // metres under the ground in which the walls round over into banks
        private const float BANK_LEAN = 1.1f;    // how far the banks lean back, in metres out for each metre up
        private const float BROW = 1.6f;         // metres the brow overhangs the opening
        private const float WALL_NOISE = 1.4f;   // metres the approach's walls and the crag are pushed in and out
        private const float TIER = 2.2f;         // metres between the beds of the rock
        private const float CRAG_SIDE = 5f;      // metres the crag reaches past the opening on each side, at its foot
        private const float CRAG_DEPTH = 9f;     // metres the crag reaches back from the face, at least
        private const float CRAG_TAPER = 0.15f;  // how far its sides and back lean in, in metres in for each metre up

        /// <summary>The approach's sections, from the lip in to the face, about every metre.</summary>
        internal readonly List<CaveSection> Approach = new();
        /// <summary>The lip's floor, and the level way out of the cave.</summary>
        internal Vector3 Lip;
        internal Vector3 Outward;
        /// <summary>How high the crag stands over the ground at the face: 0 for none.</summary>
        internal float Crag;
        private float _lean;
        private float _length;
        private float _cragTop;
        private uint _seed;
        private Rect _region;

        /// <summary>The ground above the mouth's region: x = X, y = Z.</summary>
        internal Rect Region => _region;
        /// <summary>The face's floor point, where the open cut becomes a passage under rock.</summary>
        internal Vector3 Face => Approach[Approach.Count - 1].Floor;
        /// <summary>Where the node handed to the land outside goes.</summary>
        internal Vector3 Outside => Lip + Outward * OUTSIDE;
        /// <summary>A place on the floor just inside the lip, where a stream or path leaves the cave.</summary>
        internal Vector3 Inside => Approach[Mathf.Min(2, Approach.Count - 1)].Floor;
        private CaveSection Opening => Approach[Approach.Count - 1];
        private float CragDepth => CRAG_DEPTH + Crag * 0.6f;

        /// <summary>The mouth of a cave on this ground, or null when it has no entrance or no ground was exported there.</summary>
        internal static CaveMouth Find(Cave cave, WaterGround ground)
        {
            if (ground == null || !cave.Mouth(out var mouth, out var outward)) return null;
            if (!ground.Height(mouth.Floor.x, mouth.Floor.z, out _)) return null;
            var sections = cave.Passages[cave.Entrance].Sections;
            var crag = Mathf.Clamp(cave.MouthCrag, 0f, CaveDocument.MOST_CRAG);
            var found = new CaveMouth
            {
                Lip = mouth.Floor, Outward = outward, _lean = Mathf.Clamp(cave.MouthLean, 0f, 0.8f),
                _seed = (uint)cave.Seed * 2246822519u + 13u,
            };
            // Walk in from the mouth until the approach is sunk LEAST_CUT and the ground, with the crag, stands LINTEL over the
            // top of the opening.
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
                    if (walked < SHORTEST || !ground.Height(section.Floor.x, section.Floor.z, out var height)) continue;
                    var sunk = height - section.Floor.y;
                    faced = sunk >= LEAST_CUT && sunk + crag >= section.Height + LINTEL;
                }
            }
            if (found.Approach.Count == 0) found.Approach.Add(mouth);
            found._length = Mathf.Max(1f, found.Along(found.Face));

            // The crag: whatever the ground lacks over the opening, plus a metre, so its top is never level with the lintel.
            var opening = found.Opening;
            ground.Height(opening.Floor.x, opening.Floor.z, out var faceGround);
            var need = opening.Floor.y + opening.Height + LINTEL + 1f;
            found.Crag = need > faceGround ? Mathf.Min(need - faceGround, crag + 1f) : 0f;
            found._cragTop = faceGround + found.Crag;

            // The region: the approach and the crag, with room for the banks and the skirt.
            var low = new Vector2(float.MaxValue, float.MaxValue);
            var high = new Vector2(float.MinValue, float.MinValue);
            void Grow(Vector3 place, float reach)
            {
                low = Vector2.Min(low, new Vector2(place.x - reach, place.z - reach));
                high = Vector2.Max(high, new Vector2(place.x + reach, place.z + reach));
            }
            foreach (var section in found.Approach)
            {
                ground.Height(section.Floor.x, section.Floor.z, out var height);
                var depth = Mathf.Max(0f, height - section.Floor.y);
                Grow(section.Floor, section.Width * 0.5f * (1f + FLARE) + found._lean * depth + BANK_LEAN * BANK + WALL_NOISE + SKIRT + 2f);
            }
            if (found.Crag > 0f)
            {
                var reach = opening.Width * 0.5f + CRAG_SIDE + WALL_NOISE + SKIRT + 2f;
                Grow(opening.Floor + outward * (BROW + 1f), reach);
                Grow(opening.Floor - outward * (found.CragDepth + 2f), reach);
            }
            found._region = Rect.MinMaxRect(low.x, low.y, high.x, high.y);
            return found;
        }

        internal bool InRegion(Vector3 place) => _region.Contains(new Vector2(place.x, place.z));

        // How far in from the lip a place is, along the way in.
        private float Along(Vector3 place) => -((place.x - Lip.x) * Outward.x + (place.z - Lip.z) * Outward.z);
        // How far to the side of the way in, measured from the opening's middle.
        private float Across(Vector3 place) => (place.x - Face.x) * -Outward.z + (place.z - Face.z) * Outward.x;

        // Noise in beds: each bed of rock, TIER metres thick, stands out or is set back by its own amount, as bedded, jointed stone
        // does, with smaller bumps over it. The steps between beds make the ledges.
        private float Rough(Vector3 place)
        {
            var bed = Mathf.Floor(place.y / TIER);
            return WALL_NOISE * (0.6f * CaveField.Noise(new Vector3(place.x / 6f, bed * 1.7f, place.z / 6f), _seed)
                + 0.25f * CaveField.Noise(new Vector3(place.x / 9f, place.y / 2.2f, place.z / 9f), _seed + 1u)
                + 0.15f * CaveField.Noise(new Vector3(place.x / 2.5f, place.y / 1.2f, place.z / 2.5f), _seed + 2u));
        }

        /// <summary>
        /// The approach cut's distance at a place, in about metres: below 0 in the open air of the cut. Its floor follows the
        /// passage's; its walls are steep and rough below the ground and round over into banks near it; it widens towards the lip
        /// and ends at the face, which is flat across the way in.
        /// </summary>
        internal float Cut(Vector3 place, float groundY)
        {
            Nearest(place, out var aside, out var floor, out var width);
            var along = Along(place);
            var open = 1f - Mathf.Clamp01(along / _length);              // 1 at the lip, 0 at the face
            var up = Mathf.Max(0f, place.y - floor);
            var bank = Mathf.Max(0f, place.y - (groundY - BANK));
            var half = width * 0.5f * (1f + FLARE * open * open) + _lean * up + BANK_LEAN * bank;
            var wall = aside - half + Rough(place) * Mathf.Clamp01(up / 2f);
            var end = along - Along(Face) + 0.5f * Rough(place + Vector3.up * 50f);
            return Mathf.Max(floor - place.y, Mathf.Max(wall, end)) * 0.8f;
        }

        /// <summary>
        /// The crag's distance at a place, in about metres: below 0 in its rock. MaxValue where there is no crag. Its front is the
        /// face, with the brow over the opening; its sides and back lean in as it rises, and its top falls away behind and to
        /// the sides, so it reads as an outcrop of the hill.
        /// </summary>
        internal float CragRock(Vector3 place)
        {
            if (Crag <= 0f) return float.MaxValue;
            var opening = Opening;
            var along = Along(place) - Along(Face);                       // 0 at the face, rising inwards
            var across = Mathf.Abs(Across(place));
            var above = place.y - (opening.Floor.y + opening.Height);    // over the top of the opening
            var brow = BROW * Mathf.Clamp01((above - 0.4f) / 1.2f) * Mathf.Clamp01((LINTEL + 1.5f - above) / 2f);
            var rise = Mathf.Max(0f, place.y - (_cragTop - Crag));
            var side = opening.Width * 0.5f + CRAG_SIDE - CRAG_TAPER * rise;
            var back = CragDepth - CRAG_TAPER * rise;
            var top = _cragTop - 0.25f * Mathf.Max(0f, along) - 0.45f * Mathf.Max(0f, across - opening.Width * 0.5f - 1f);
            var front = -along - brow;
            var box = Mathf.Max(Mathf.Max(front, across - side), Mathf.Max(along - back, place.y - top));
            return box + Rough(place);
        }

        /// <summary>How far a place on the ground lies outside the cut's edge there, in metres.</summary>
        internal float BeyondEdge(Vector3 place, float groundY)
        {
            Nearest(place, out var aside, out var floor, out var width);
            var open = 1f - Mathf.Clamp01(Along(place) / _length);
            var half = width * 0.5f * (1f + FLARE * open * open) + _lean * Mathf.Max(0f, groundY - floor) + BANK_LEAN * BANK;
            return Mathf.Max(aside - half, Along(place) - Along(Face));
        }

        // The approach's floor level and width nearest a place, seen from above, and how far from its middle the place is. Past
        // the face the cut does not go on, so there it is measured straight across from the face's section.
        private void Nearest(Vector3 place, out float aside, out float floor, out float width)
        {
            if (Along(place) > Along(Face))
            {
                aside = Mathf.Abs(Across(place));
                floor = Opening.Floor.y;
                width = Opening.Width;
                return;
            }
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
