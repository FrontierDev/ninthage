using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The shape of one of a cave's mouths, worked out from its way out and the ground as the export left it. Every mouth is the way
    /// out's own air coming out through the land as it is: nothing is built onto the land and nothing is dug out of it.
    /// - A hole (<see cref="InGround"/>), on flat or gently sloping ground: the way comes up through the ground, which is opened over
    ///   it upright to its full width (CaveField), so no lip of land overhangs it.
    /// - A walked-in mouth, on a hillside or cliff: the way runs out through the land's face. Where its roof lies under the land the
    ///   land arches over it; where its roof comes up past the land, the land is open over it, a notch in the slope.
    /// Either way the terrain is cut only where the way's air comes through the land (CaveBake.Holes), the cliff meshes are kept off
    /// there, and the cave's shell carries the land's own surface over the cut and a little under the terrain round it, so the
    /// opening is one surface with the hill and the cut's stepped edge never shows. Only the way out's own air opens the land
    /// (<see cref="Air"/>), never a chamber or another passage near it.
    /// A cave has as many mouths as it has nodes at the ground (CaveMouths).
    /// </summary>
    internal sealed class CaveMouth
    {
        internal const float SKIN = 0.05f;        // metres under the terrain that the land's own surface lies in the cave's field
        internal const float STEEP_SKIN = 0.25f;   // metres under the land, square to it, of the land's skin on a steep face, where the 1.5 m shell strays most from the 1 m terrain
        internal const float SKIRT = 1f;          // metres round the cut that the land's skin is kept under the terrain, so its edge never shows (on a steep face one metre of plan is metres of height)
        private const float STEP = 1f;            // metres between the approach's sections
        private const float LONGEST = 90f;        // the longest approach looked for
        private const float FACE_COVER = 1f;      // metres the land stands over the way's roof where its face is: the way runs under the hill from there
        private const float FLARE = 0.6f;         // how much wider than the passage a road may end beside the approach (times the width)
        internal const float FACE_SLOPE = 30f;    // degrees the land must rise into the hill at a mouth for it to be walked in through a face, not a hole
        private const float FACE_RUN = 4f;        // metres either side of the mouth over which that is measured
        private const float AIR_DEPTH = 3f;       // metres under the ground the way out's roof may lie and still be part of the way out (more than ROOF_LEAST)
        private const float OUTDOORS = 4f;        // metres out on the land past the lip, or past a hole's rim, where the walk is checked from
        private const float RIM_CLEAR = 2f;       // metres past a hole's way that its cut and the wall's bumps may reach
        private const float TAKE_REACH = 8f;      // metres past the lip, the face or a hole's rim within which a road's end belongs to the mouth
        private const float TAKE_SIDE = 4f;       // metres beside the approach within which it does
        private const float RIM = 6f;             // metres more round a mouth's way out that its mouth may open the land
        private const float OPENING_LONGEST = 12f; // metres of way a mouth through a face opens at most: past that a way drawn along
                                                   // or above the land keeps its roof under the ground, as the bake's notes say
        internal const float PROUD = 0.5f;        // metres the collar of rock round an opening through a face stands out of the land
        internal const float COLLAR_DEEP = 0.3f;  // metres deeper than the land's skin that the collar's skin lies past its edge
        internal const float COLLAR_TUCK = 1.5f;  // metres, at the collar's edge, over which it sinks back under the land
        private const float HOLE_COLLAR = 3f;                        // metres out from a hole's rim its collar reaches: past the cut grown a cell
        private const float COLLAR_LEAST = 4f, COLLAR_MOST = 7.5f;   // metres out from the opening's smooth shape the collar reaches, by how steep
                                                                     // the land is: past the walls' bumps (up to about 1.5 m out of it) and 2.5 m on
        private const float COLLAR_PER_RISE = 1.2f;                  // collar metres for each metre the land rises per metre at the mouth: a 1 m
                                                                     // terrain cell on a face spans that much height, and its cut must lie inside
        private const float OPENING_OUT = 4f;     // metres a mouth's opening runs on out of the land for the cliff meshes: past their buttresses
        private const float SKIN_OVER = 1f;       // metres over the highest land round a mouth that the cave's field reaches, past the collar's PROUD
        private const float SKIN_UNDER = 3f;      // metres under the lowest land round a mouth that the cave's field reaches, under the skin's tuck
        private const float SKIN_RISE = 20f;      // metres over the way's roof that the land's skin may have to reach, up a cliff's face

        /// <summary>The way out's floor, from the lip in to the face, about every metre.</summary>
        internal readonly List<CaveSection> Approach = new();
        /// <summary>The lip's floor, where the way out meets the land, and the level way out of the cave.</summary>
        internal Vector3 Lip;
        internal Vector3 Outward;
        /// <summary>Whether the mouth is a hole in the ground, not an opening walked into.</summary>
        internal bool InGround;
        /// <summary>The node the mouth opens at.</summary>
        internal int Node;
        /// <summary>Whether a hole's way down has a drop too steep to walk: the bake puts a NavMesh link down it, from <see cref="Outdoors"/> to <see cref="Inside"/>.</summary>
        internal bool Drops;
        private readonly List<Vector3> _way = new();   // the way out's line where it comes near the ground
        private readonly CavePassage _air = new();     // the way out's sections there
        private Vector3 _inside;
        private float _width;
        private float _faceAlong;
        private float _lowest, _skinTop;
        private Rect _region;

        /// <summary>The ground the mouth may open: x = X, y = Z.</summary>
        internal Rect Region => _region;
        /// <summary>The face's floor point, where the way out goes in under the land.</summary>
        internal Vector3 Face => Approach[Approach.Count - 1].Floor;
        /// <summary>
        /// Where the node handed to the land outside goes: on the land just past the cut in front of a walked-in mouth, or just past
        /// a hole's rim, on its outward side.
        /// </summary>
        internal Vector3 Outside => InGround ? Lip + Outward * RimRadius : Lip + Outward * (RIM_CLEAR + 1f);
        /// <summary>How far from a hole's entrance point its rim is, with room to stand: past its way's half width and RIM_CLEAR.</summary>
        internal float RimRadius => _width * 0.5f + RIM_CLEAR + 1f;

        /// <summary>
        /// Whether a road that ends at a place (x = X, y = Z) was drawn up to this mouth: anywhere along a walked-in mouth's
        /// approach, from TAKE_REACH metres out past its lip to its face and up to TAKE_SIDE metres beside it, or within TAKE_REACH
        /// of a hole's rim.
        /// </summary>
        internal bool Takes(Vector2 end)
        {
            if (InGround) return (end - new Vector2(Lip.x, Lip.z)).magnitude <= RimRadius + TAKE_REACH;
            var place = new Vector3(end.x, 0f, end.y);
            var along = Along(place);
            return along >= -(OUTDOORS + TAKE_REACH) && along <= _faceAlong + 1f && Mathf.Abs(Across(place)) <= _width * 0.5f * (1f + FLARE) + TAKE_SIDE;
        }

        /// <summary>
        /// Where a road coming from a place (x = X, y = Z) ends at the mouth: on the land just outside a walked-in mouth, so its
        /// level meets the cave's floor at the lip; or on a hole's rim on the road's side.
        /// </summary>
        internal Vector2 Doorstep(Vector2 from)
        {
            if (!InGround) return new Vector2(Outside.x, Outside.z);
            var middle = new Vector2(Lip.x, Lip.z);
            var away = from - middle;
            if (away.sqrMagnitude < 1e-4f) away = new Vector2(Outward.x, Outward.z);
            return middle + away.normalized * RimRadius;
        }

        /// <summary>A place on the cave's own floor just inside the mouth, where a stream or path leaves the cave.</summary>
        internal Vector3 Inside => InGround ? _inside : Face - Outward * 2f;

        /// <summary>
        /// A place on the land outside the mouth, where a player coming from the open world stands: OUTDOORS metres out past the
        /// lip of a walked-in mouth, or past the rim of a hole. Its height is the land's.
        /// </summary>
        internal Vector3 Outdoors(GroundAt ground)
        {
            var place = Lip + Outward * (OUTDOORS + (InGround ? _width * 0.5f + RIM_CLEAR : 0f));
            if (ground != null && ground(place.x, place.z, out var height)) place.y = height;
            return place;
        }

        /// <summary>
        /// The mouth at the end of one of a cave's ways out, on this ground, or null when no ground was exported there. The mouth is
        /// a hole in the ground unless the land at the mouth is a hillside or cliff (steeper than <see cref="FACE_SLOPE"/> degrees,
        /// rising into the hill) and the way is gentle enough to walk: then it is walked into through the land's face. The mouth
        /// node's <see cref="CaveNode.Mouth"/> can choose either kind instead.
        /// </summary>
        internal static CaveMouth Find(Cave cave, CaveEntrance entrance, GroundAt ground)
        {
            if (ground == null || entrance.Sections.Count < 2) return null;
            var mouth = entrance.Mouth;
            if (!ground(mouth.Floor.x, mouth.Floor.z, out _)) return null;
            var kind = entrance.Node >= 0 && entrance.Node < cave.Nodes.Count ? cave.Nodes[entrance.Node].Mouth : CaveMouthKind.Auto;
            var hole = kind == CaveMouthKind.Hole
                || kind == CaveMouthKind.Auto && (entrance.Angle > CaveDocument.WALK_ANGLE || !Hillside(mouth.Floor, entrance.Outward, ground));
            return Build(entrance, ground, hole);
        }

        // Whether the land at a mouth rises into the hill more steeply than FACE_SLOPE, over FACE_RUN metres either side of it.
        private static bool Hillside(Vector3 mouth, Vector3 outward, GroundAt ground)
        {
            if (!ground(mouth.x - outward.x * FACE_RUN, mouth.z - outward.z * FACE_RUN, out var behind)
                || !ground(mouth.x + outward.x * FACE_RUN, mouth.z + outward.z * FACE_RUN, out var before)) return false;
            return behind - before > 2f * FACE_RUN * Mathf.Tan(FACE_SLOPE * Mathf.Deg2Rad);
        }

        // The mouth: the way out's line and sections where it comes near the ground, the region round them, the hold on the detail,
        // the approach (lip to face) and, for a hole, the walk checked from the foot of any part too steep to walk.
        private static CaveMouth Build(CaveEntrance entrance, GroundAt ground, bool hole)
        {
            var sections = entrance.Sections;
            var mouth = entrance.Mouth;
            var foot = sections.Count - 1;
            if (hole)
                while (foot > 0 && Steep(sections[foot - 1].Floor, sections[foot].Floor)) foot--;
            var found = new CaveMouth
            {
                Lip = mouth.Floor, Outward = entrance.Outward, Node = entrance.Node, InGround = hole, _inside = sections[foot].Floor,
                _width = mouth.Width, Drops = foot < sections.Count - 1, _lowest = float.MaxValue, _skinTop = float.MinValue,
            };
            var walkedOut = 0f;    // metres along the way out from the mouth
            var breaking = true;   // the way out is still near the ground: its roof is no deeper than AIR_DEPTH under it (FACE_COVER through a face)
            for (var i = sections.Count - 1; i >= 0; i--)
            {
                var known = ground(sections[i].Floor.x, sections[i].Floor.z, out var height);
                found._way.Add(sections[i].Floor);
                if (breaking)
                {
                    found._air.Sections.Insert(0, sections[i]);
                    found._lowest = Mathf.Min(found._lowest, sections[i].Floor.y);
                    found._skinTop = Mathf.Max(found._skinTop, sections[i].Floor.y + sections[i].Height + SKIN_RISE);
                }
                // Through a face the opening ends at the first section the land covers: past it the way is inside the hill, and a way that runs on
                // along a face just under it keeps its roof under the ground like the rest of the cave, not opening the face.
                if (i < sections.Count - 1) walkedOut += (sections[i].Floor - sections[i + 1].Floor).magnitude;
                breaking &= !known || height - (sections[i].Floor.y + sections[i].Height) < (hole ? AIR_DEPTH : FACE_COVER);
                breaking &= hole || walkedOut < OPENING_LONGEST;   // a way drawn on along the land opens only its first metres
                if (known && height - sections[i].Floor.y > 2f * sections[i].Height + RIM) break;
            }

            // The approach: from the lip in, about every metre, to where the land first stands FACE_COVER over the way's roof.
            var walked = 0f;
            var faced = false;
            found.Approach.Add(mouth);
            for (var i = sections.Count - 1; i > 0 && walked < LONGEST && !faced && !hole; i--)
            {
                CaveSection a = sections[i], b = sections[i - 1];
                var length = (b.Floor - a.Floor).magnitude;
                for (var s = STEP; s <= length && walked < LONGEST && !faced; s += STEP, walked += STEP)
                {
                    var t = s / Mathf.Max(length, 1e-3f);
                    var section = new CaveSection { Floor = Vector3.Lerp(a.Floor, b.Floor, t), Width = Mathf.Lerp(a.Width, b.Width, t), Height = Mathf.Lerp(a.Height, b.Height, t) };
                    found.Approach.Add(section);
                    faced = ground(section.Floor.x, section.Floor.z, out var height) && height - (section.Floor.y + section.Height) >= FACE_COVER;
                }
            }
            found._faceAlong = found.Along(found.Face);
            var rise = 0f;
            if (ground(mouth.Floor.x - entrance.Outward.x * 2f, mouth.Floor.z - entrance.Outward.z * 2f, out var behind)
                && ground(mouth.Floor.x + entrance.Outward.x * 2f, mouth.Floor.z + entrance.Outward.z * 2f, out var before))
                rise = Mathf.Max(0f, (behind - before) / 4f);
            if (hole)
            {
                // A hole in a slope: its collar widens with the slope's steepness, as through a face, to cover the taller steps of
                // the cut and keep the cliff mesh calm round it.
                rise = 0f;
                if (ground(mouth.Floor.x + 2f, mouth.Floor.z, out var east) && ground(mouth.Floor.x - 2f, mouth.Floor.z, out var west)
                    && ground(mouth.Floor.x, mouth.Floor.z + 2f, out var north) && ground(mouth.Floor.x, mouth.Floor.z - 2f, out var south))
                    rise = new Vector2((east - west) / 4f, (north - south) / 4f).magnitude;
                found.Collar = Mathf.Clamp(HOLE_COLLAR + COLLAR_PER_RISE * rise, HOLE_COLLAR, COLLAR_MOST);
            }
            else found.Collar = Mathf.Clamp(COLLAR_LEAST + COLLAR_PER_RISE * rise, COLLAR_LEAST, COLLAR_MOST);

            var low = new Vector2(float.MaxValue, float.MaxValue);
            var high = new Vector2(float.MinValue, float.MinValue);
            foreach (var point in found._way)
            {
                low = Vector2.Min(low, new Vector2(point.x, point.z));
                high = Vector2.Max(high, new Vector2(point.x, point.z));
            }
            var reach = mouth.Width + mouth.Height + RIM;
            found._region = Rect.MinMaxRect(low.x - reach, low.y - reach, high.x + reach, high.y + reach);
            // The land's skin must reach over all the land round the mouth: through a steep face a cut cell is a strip of terrain
            // from its lowest corner to its highest, which may be far up the face over the opening, and round a hole the collar runs
            // out over the land metres past the rim. Where the cave's field stopped short of either, its skin ended in a straight edge.
            var area = found._region;
            float landLow = float.MaxValue, landHigh = float.MinValue;
            for (var z = Mathf.FloorToInt(area.yMin); z <= Mathf.CeilToInt(area.yMax); z++)
                for (var x = Mathf.FloorToInt(area.xMin); x <= Mathf.CeilToInt(area.xMax); x++)
                    if (ground(x, z, out var height))
                    {
                        landLow = Mathf.Min(landLow, height);
                        landHigh = Mathf.Max(landHigh, height);
                    }
            if (landLow <= landHigh)
            {
                found._lowest = Mathf.Min(found._lowest, landLow - SKIN_UNDER);
                found._skinTop = Mathf.Max(found._skinTop, landHigh + SKIN_OVER);
            }
            return found;
        }

        // Whether the floor from a to b is too steep to walk.
        private static bool Steep(Vector3 a, Vector3 b)
        {
            var run = new Vector2(b.x - a.x, b.z - a.z).magnitude;
            return Mathf.Abs(b.y - a.y) > run * Mathf.Tan(CaveDocument.WALK_SLOPE * Mathf.Deg2Rad);
        }

        /// <summary>
        /// The distance at a place to the way out's own open air near the ground, without the walls' noise; below 0 in it. Only that
        /// opens the land, so a chamber or another passage just under the ground there keeps its roof.
        /// </summary>
        /// <summary>
        /// The way out's sections near the ground, for the cliff meshes to stay calm round (CaveHoles.Opening): through a face run
        /// on OPENING_OUT metres out of the land; over a hole run on straight up OPENING_OUT metres past the land at its top.
        /// </summary>
        internal CavePassage Opening
        {
            get
            {
                if (_air.Sections.Count == 0) return null;
                var opening = new CavePassage();
                opening.Sections.AddRange(_air.Sections);
                if (InGround)
                {
                    var top = _air.Sections[_air.Sections.Count - 1];   // the section at the mouth, at the ground
                    opening.Sections.Add(new CaveSection { Floor = top.Floor + Vector3.up * (top.Height + OPENING_OUT), Width = top.Width, Height = top.Height, Round = top.Round, Lean = top.Lean });
                    return opening;
                }
                var last = _air.Sections[_air.Sections.Count - 1];
                var outward = new Vector3(Outward.x, 0f, Outward.z).normalized;
                opening.Sections.Add(new CaveSection { Floor = last.Floor + outward * OPENING_OUT, Width = last.Width, Height = last.Height, Round = last.Round, Lean = last.Lean });
                return opening;
            }
        }

        /// <summary>
        /// For a mouth through a face: metres out from its opening (its way's smooth air) that the collar of rock round it reaches. The
        /// cave's land skin stands PROUD out of the land there, so the terrain's and the cliff mesh's cut edges, a staircase of tall
        /// steps on a face, lie behind it, and sinks back under the land over the collar's last COLLAR_TUCK metres, along a smooth line.
        /// </summary>
        internal float Collar { get; private set; }

        /// <summary>The height of the highest roof of a mouth's opening: the terrain over it is never filled in as part of its cut.</summary>
        internal float OpeningTop
        {
            get
            {
                var top = float.MinValue;
                foreach (var section in _air.Sections) top = Mathf.Max(top, section.Floor.y + section.Height);
                return top;
            }
        }

        internal float Air(Vector3 place) => _air.Sections.Count > 1 ? CaveShape.Passage(_air, place) : CaveField.ROCK;

        internal bool InRegion(Vector3 place) => _region.Contains(new Vector2(place.x, place.z));

        /// <summary>
        /// The box the land's skin round a mouth may need: over all the land in its region, up a face over an opening or out over a hole's collar.
        /// </summary>
        internal Bounds SkinBounds()
        {
            if (_lowest > _skinTop) return new Bounds(Lip, Vector3.zero);
            var bounds = new Bounds(new Vector3(_region.center.x, (_lowest + _skinTop) * 0.5f, _region.center.y), Vector3.zero);
            bounds.Encapsulate(new Vector3(_region.xMin, _lowest - 3f, _region.yMin));
            bounds.Encapsulate(new Vector3(_region.xMax, _skinTop, _region.yMax));
            return bounds;
        }

        // How far in from the lip a place is, along the way in.
        private float Along(Vector3 place) => -((place.x - Lip.x) * Outward.x + (place.z - Lip.z) * Outward.z);
        // How far to the side of the way in, measured from the face's middle.
        private float Across(Vector3 place) => (place.x - Face.x) * -Outward.z + (place.z - Face.z) * Outward.x;

        /// <summary>
        /// The land's height at a place: always its height as it was (<paramref name="before"/>). The mouth changes no ground and
        /// holds none: the export's detail is deterministic, so the land the cave was baked on is the land the terrain keeps, and a
        /// hold only kept stale heights (from before a re-export) in a patch round the way. hold is always 0.
        /// </summary>
        internal float Ground(float x, float z, float before, out float hold)
        {
            hold = 0f;
            return before;
        }
    }
}
