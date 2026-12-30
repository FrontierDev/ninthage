using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The shape of one of a cave's mouths, worked out from its way out and the ground as it was before the cave. Going in from the
    /// mouth: the lip, where the floor meets open ground; the approach, a cut open to the sky that sinks as it goes in, with steep
    /// walls that round over into banks; the face, where the land stands up over the opening; then the passage. The approach, and the
    /// crag that rises round the face where the ground does not stand <see cref="LINTEL"/> metres over the opening by itself (up to
    /// the cave's MouthCrag), are the terrain's own: <see cref="Ground"/> gives the land's new heights, which CaveGround writes into
    /// the tiles' smooth field before the export's detail is run over them again, so the cut and the crag are eroded, painted and
    /// given cliff meshes like any other ground. Only the portal, a slab of rock standing out from the face with the opening through
    /// it and a brow over it, is the cave's own shell, because a heightmap cannot hold an opening in a wall.
    /// A steep mouth (<see cref="InGround"/>) is a hole in the ground instead: the way out comes up through the land, which the
    /// terrain's holes and the land's skin round them can show as they are, so it has no approach, no crag and no portal. Only the
    /// way out's own air opens the ground there (<see cref="Air"/>), never a chamber or another passage near it.
    /// A cave has as many mouths as it has nodes at the ground (CaveMouths).
    /// </summary>
    internal sealed class CaveMouth
    {
        internal const float LINTEL = 4f;         // metres of rock the face keeps over the top of the opening
        internal const float SKIN = 0.05f;        // metres under the terrain that the land's own surface lies in the cave's field
        internal const float PORTAL_SKIN = 0.5f;  // metres under the terrain the portal's walls reach, so no gap shows at their foot
        internal const float SKIRT = 2f;          // metres round a hole that the land's skin is kept under the terrain, so its edge never shows
        private const float STEP = 1f;            // metres between the approach's sections
        private const float LONGEST = 90f;        // the longest approach looked for
        private const float SHORTEST = 5f;        // the shortest: the face never stands right at the lip
        private const float LEAST_CUT = 2.5f;     // metres the approach is sunk at the face, at least, crag or not
        private const float FLARE = 0.6f;         // how much wider than the passage the approach is at the lip (times the width)
        private const float BANK = 4f;            // metres over which the approach's walls round over into the land
        private const float WALL_STEEP = 0.9f;    // metres up for each metre out, of the approach's walls when they do not lean: 42
                                                  // degrees, under the cliff meshes' slope, so the walls stay smooth painted rock
        private const float WALL_HOLD = 6f;       // metres beyond the approach's floor that the export's detail is held off its walls
        private const float FRONT_STEEP = 20f;    // the same for the land behind the face and the crag's front: one step of the heightmap
        private const float SIDE_STEEP = 5f;      // the crag's sides
        private const float BACK_STEEP = 2f;      // the crag's back, where it falls into the hill
        private const float OUTLINE_NOISE = 0.4f; // metres the outlines of the approach and the crag wander in and out
        private const float CRAG_SIDE = 5f;       // metres the crag reaches past the opening on each side, at its foot
        private const float CRAG_DEPTH = 9f;      // metres the crag reaches back from the face, at least
        private const float CRAG_ROUND = 2f;      // metres round its outline's corners
        private const float BROW = 2.2f;          // metres the brow stands out from the face
        private const float JAMB = 1.4f;          // metres the portal's sides of the opening stand out from it
        private const float PORTAL_SIDE = 3f;     // metres the portal reaches past the opening on each side
        private const float PORTAL_DEPTH = 3f;    // metres it reaches back into the land behind the face
        private const float PORTAL_CAP = 0.5f;    // metres its top stands over the land it covers, which is kept that far under it
        private const float PORTAL_NOISE = 0.4f;  // metres its rock is pushed in and out; less than JAMB - 1, so the land's step never shows in front
        private const float TIER = 2.2f;          // metres between the beds of the portal's rock
        private const float HOLD_EDGE = 1.5f;     // metres over which the floor's hold fades at its edges
        internal const float FACE_SLOPE = 30f;    // degrees the land must rise into the hill at a mouth for it to be walked in through a face, not a hole
        private const float FACE_RUN = 4f;        // metres either side of the mouth over which that is measured
        private const float AIR_DEPTH = 3f;       // metres under the ground the way out's roof may lie and still be part of a hole's way (more than ROOF_LEAST)
        private const float OUTDOORS = 4f;        // metres out on the land past the lip, or past a hole's rim, where the walk is checked from
        private const float RIM_CLEAR = 2f;       // metres past a hole's way that its cut and the wall's bumps may reach
        private const float TAKE_REACH = 8f;      // metres past the lip, the face or a hole's rim within which a road's end belongs to the mouth
        private const float TAKE_SIDE = 4f;       // metres beside the approach within which it does
        private const float RIM = 6f;             // metres more round a hole's entrance that its mouth may open the land

        /// <summary>The approach's sections, from the lip in to the face, about every metre.</summary>
        internal readonly List<CaveSection> Approach = new();
        /// <summary>The lip's floor, and the level way out of the cave.</summary>
        internal Vector3 Lip;
        internal Vector3 Outward;
        /// <summary>How high the crag stands over the ground at the face: 0 for none.</summary>
        internal float Crag;
        /// <summary>Whether the mouth is a hole in the ground, not an opening walked into.</summary>
        internal bool InGround;
        /// <summary>The node the mouth opens at.</summary>
        internal int Node;
        /// <summary>Whether a hole's way down has a drop too steep to walk: the bake puts a NavMesh link down it, from <see cref="Outdoors"/> to <see cref="Inside"/>.</summary>
        internal bool Drops;
        private readonly List<Vector3> _way = new();   // over a hole: the way out's line where it comes near the ground
        private readonly CavePassage _air = new();     // over a hole: the way out's sections there
        private Vector3 _inside;
        private float _width;
        private float _holdReach;
        private float _lean;
        private float _length;
        private float _faceAlong;
        private float _cragTop;
        private float _portalTop;
        private uint _seed;
        private Rect _region;

        /// <summary>The ground the mouth changes, with the portal: x = X, y = Z.</summary>
        internal Rect Region => _region;
        /// <summary>The face's floor point, where the open cut becomes a passage under rock.</summary>
        internal Vector3 Face => Approach[Approach.Count - 1].Floor;
        /// <summary>
        /// Where the node handed to the land outside goes: on the floor just outside the portal, or on the land just past a hole's
        /// rim, on its outward side.
        /// </summary>
        internal Vector3 Outside => InGround ? Lip + Outward * RimRadius : Face + Outward * JAMB;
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
        /// Where a road coming from a place (x = X, y = Z) ends at the mouth: just outside the portal, on the approach's floor, so
        /// its level meets the cave's; or on a hole's rim on the road's side.
        /// </summary>
        internal Vector2 Doorstep(Vector2 from)
        {
            if (!InGround) return new Vector2(Outside.x, Outside.z);
            var middle = new Vector2(Lip.x, Lip.z);
            var away = from - middle;
            if (away.sqrMagnitude < 1e-4f) away = new Vector2(Outward.x, Outward.z);
            return middle + away.normalized * RimRadius;
        }
        /// <summary>A place on the cave's own floor just inside the portal, where a stream or path leaves the cave.</summary>
        internal Vector3 Inside => InGround ? _inside : Face - Outward * 2f;
        /// <summary>
        /// A place on the land outside the mouth, where a player coming from the open world stands: OUTDOORS metres out past the
        /// lip of a walked-in mouth, or past the rim of a hole. Its height is the land's, as the bake leaves it.
        /// </summary>
        internal Vector3 Outdoors(GroundAt ground)
        {
            var place = Lip + Outward * (OUTDOORS + (InGround ? _width * 0.5f + RIM_CLEAR : 0f));
            if (ground != null && ground(place.x, place.z, out var height)) place.y = height;
            return place;
        }

        /// <summary>The highest the land under the portal is left, world Y: LINTEL and a metre over the opening.</summary>
        internal float PortalTop => _portalTop;
        private CaveSection Opening => Approach[Approach.Count - 1];
        private float CragDepth => CRAG_DEPTH + Crag * 0.6f;

        /// <summary>
        /// The mouth at the end of one of a cave's ways out, on this ground (as it was before the cave shaped it), or null when no
        /// ground was exported there. The mouth is a hole in the ground, cut where the way out meets it, unless the land at the
        /// mouth is a hillside or cliff (steeper than <see cref="FACE_SLOPE"/> degrees, rising into the hill) and the way is gentle
        /// enough to walk: only then is it walked into through the land's face, with an approach, a crag if needed and a portal,
        /// because a heightmap cannot hold an opening in a steep face. On flat or gently sloping ground it is always a hole. The mouth
        /// node's <see cref="CaveNode.Mouth"/> can choose either kind instead.
        /// </summary>
        internal static CaveMouth Find(Cave cave, CaveEntrance entrance, GroundAt ground)
        {
            if (ground == null || entrance.Sections.Count < 2) return null;
            var mouth = entrance.Mouth;
            var outward = entrance.Outward;
            if (!ground(mouth.Floor.x, mouth.Floor.z, out _)) return null;
            var kind = entrance.Node >= 0 && entrance.Node < cave.Nodes.Count ? cave.Nodes[entrance.Node].Mouth : CaveMouthKind.Auto;
            if (kind == CaveMouthKind.Hole
                || kind == CaveMouthKind.Auto && (entrance.Angle > CaveDocument.WALK_ANGLE || !Hillside(mouth.Floor, outward, ground)))
                return Hole(entrance, ground);
            var sections = entrance.Sections;
            var crag = Mathf.Clamp(cave.MouthCrag, 0f, CaveDocument.MOST_CRAG);
            var found = new CaveMouth
            {
                Lip = mouth.Floor, Outward = outward, Node = entrance.Node, _lean = Mathf.Clamp(cave.MouthLean, 0f, 0.8f), _width = mouth.Width,
                _seed = (uint)cave.Seed * 2246822519u + 13u + (uint)entrance.Node * 101u,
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
                    if (walked < SHORTEST || !ground(section.Floor.x, section.Floor.z, out var height)) continue;
                    var sunk = height - section.Floor.y;
                    faced = sunk >= LEAST_CUT && sunk + crag >= section.Height + LINTEL;
                }
            }
            if (found.Approach.Count == 0) found.Approach.Add(mouth);
            found._faceAlong = found.Along(found.Face);
            found._length = Mathf.Max(1f, found._faceAlong);

            // The crag: whatever the ground lacks over the opening, plus a metre, so its top is never level with the lintel.
            var opening = found.Opening;
            ground(opening.Floor.x, opening.Floor.z, out var faceGround);
            var need = opening.Floor.y + opening.Height + LINTEL + 1f;
            found.Crag = need > faceGround ? Mathf.Min(need - faceGround, crag + 1f) : 0f;
            found._cragTop = faceGround + found.Crag;
            found._portalTop = need;

            // The region: the approach with its banks, the crag with its slopes, and the portal.
            var low = new Vector2(float.MaxValue, float.MaxValue);
            var high = new Vector2(float.MinValue, float.MinValue);
            void Grow(Vector3 place, float reach)
            {
                low = Vector2.Min(low, new Vector2(place.x - reach, place.z - reach));
                high = Vector2.Max(high, new Vector2(place.x + reach, place.z + reach));
            }
            var steep = 1f / (found._lean + 1f / WALL_STEEP);
            foreach (var section in found.Approach)
            {
                ground(section.Floor.x, section.Floor.z, out var height);
                var depth = Mathf.Max(0f, height - section.Floor.y);
                Grow(section.Floor, section.Width * 0.5f * (1f + FLARE) + (depth + BANK) / steep + OUTLINE_NOISE + 3f);
            }
            if (found.Crag > 0f)
            {
                var reach = opening.Width * 0.5f + CRAG_SIDE + found.Crag / SIDE_STEEP + OUTLINE_NOISE + 2f;
                Grow(opening.Floor, reach);
                Grow(opening.Floor - outward * (found.CragDepth + found.Crag / BACK_STEEP + OUTLINE_NOISE + 2f), reach);
            }
            Grow(opening.Floor + outward * (BROW + SKIRT + 1f), opening.Width * 0.5f + PORTAL_SIDE + SKIRT + 1f);
            Grow(opening.Floor - outward * (PORTAL_DEPTH + SKIRT + 1f), opening.Width * 0.5f + PORTAL_SIDE + SKIRT + 1f);
            found._region = Rect.MinMaxRect(low.x, low.y, high.x, high.y);
            return found;
        }

        // Whether the land at a mouth rises into the hill more steeply than FACE_SLOPE, over FACE_RUN metres either side of it.
        private static bool Hillside(Vector3 mouth, Vector3 outward, GroundAt ground)
        {
            if (!ground(mouth.x - outward.x * FACE_RUN, mouth.z - outward.z * FACE_RUN, out var behind)
                || !ground(mouth.x + outward.x * FACE_RUN, mouth.z + outward.z * FACE_RUN, out var before)) return false;
            return behind - before > 2f * FACE_RUN * Mathf.Tan(FACE_SLOPE * Mathf.Deg2Rad);
        }

        // A mouth that is a hole in the ground: the region round the way out's line where it comes near the ground, the ground held
        // round it, and the walk checked from the foot of any part too steep to walk.
        private static CaveMouth Hole(CaveEntrance entrance, GroundAt ground)
        {
            var sections = entrance.Sections;
            var mouth = entrance.Mouth;
            var foot = sections.Count - 1;
            while (foot > 0 && Steep(sections[foot - 1].Floor, sections[foot].Floor)) foot--;
            var found = new CaveMouth
            {
                Lip = mouth.Floor, Outward = entrance.Outward, Node = entrance.Node, InGround = true, _inside = sections[foot].Floor, _width = mouth.Width,
                Drops = foot < sections.Count - 1,
            };
            found.Approach.Add(mouth);
            var breaking = true;   // the way out is still near the ground: its roof is no deeper than AIR_DEPTH under it
            for (var i = sections.Count - 1; i >= 0; i--)
            {
                var known = ground(sections[i].Floor.x, sections[i].Floor.z, out var height);
                found._way.Add(sections[i].Floor);
                if (breaking) found._air.Sections.Insert(0, sections[i]);
                breaking &= !known || height - (sections[i].Floor.y + sections[i].Height) <= AIR_DEPTH;
                if (known && height - sections[i].Floor.y > 2f * sections[i].Height + RIM) break;
            }
            found._holdReach = mouth.Width * 0.5f + mouth.Height + SKIRT + 1f;
            var low = new Vector2(float.MaxValue, float.MaxValue);
            var high = new Vector2(float.MinValue, float.MinValue);
            foreach (var point in found._way)
            {
                low = Vector2.Min(low, new Vector2(point.x, point.z));
                high = Vector2.Max(high, new Vector2(point.x, point.z));
            }
            var reach = mouth.Width + mouth.Height + RIM;
            found._region = Rect.MinMaxRect(low.x - reach, low.y - reach, high.x + reach, high.y + reach);
            return found;
        }

        // Whether the floor from a to b is too steep to walk.
        private static bool Steep(Vector3 a, Vector3 b)
        {
            var run = new Vector2(b.x - a.x, b.z - a.z).magnitude;
            return Mathf.Abs(b.y - a.y) > run * Mathf.Tan(CaveDocument.WALK_SLOPE * Mathf.Deg2Rad);
        }

        /// <summary>
        /// Over a hole: the distance at a place to the way out's own open air near the ground, without the walls' noise; below 0 in
        /// it. Only that opens the ground, so a chamber or another passage just under the ground there keeps its roof.
        /// </summary>
        internal float Air(Vector3 place) => _air.Sections.Count > 1 ? CaveShape.Passage(_air, place) : CaveField.ROCK;

        // How far a place is from the way out's line near the ground, seen from above.
        private float FromWay(float x, float z)
        {
            var p = new Vector2(x, z);
            var best = float.MaxValue;
            for (var i = 0; i < _way.Count; i++)
            {
                var a = new Vector2(_way[i].x, _way[i].z);
                var ab = new Vector2(_way[Mathf.Min(i + 1, _way.Count - 1)].x, _way[Mathf.Min(i + 1, _way.Count - 1)].z) - a;
                var t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
                best = Mathf.Min(best, (p - (a + ab * t)).magnitude);
            }
            return best;
        }

        internal bool InRegion(Vector3 place) => _region.Contains(new Vector2(place.x, place.z));

        /// <summary>The box the portal stands in, with room round it.</summary>
        internal Bounds PortalBounds()
        {
            if (InGround) return new Bounds(Lip, Vector3.zero);
            var opening = Opening;
            var side = new Vector3(-Outward.z, 0f, Outward.x) * (opening.Width * 0.5f + PORTAL_SIDE + SKIRT + 1f);
            var bounds = new Bounds(opening.Floor, Vector3.zero);
            foreach (var along in new[] { BROW + SKIRT + 1f, -(PORTAL_DEPTH + SKIRT + 1f) })
            {
                bounds.Encapsulate(opening.Floor + Outward * along + side + Vector3.up * (_portalTop - opening.Floor.y + 1f));
                bounds.Encapsulate(opening.Floor + Outward * along - side - Vector3.up * 4f);
            }
            return bounds;
        }

        // How far in from the lip a place is, along the way in.
        private float Along(Vector3 place) => -((place.x - Lip.x) * Outward.x + (place.z - Lip.z) * Outward.z);
        // How far to the side of the way in, measured from the opening's middle.
        private float Across(Vector3 place) => (place.x - Face.x) * -Outward.z + (place.z - Face.z) * Outward.x;

        /// <summary>
        /// The land's height at a place, with the approach and the crag, from its height there before the cave
        /// (<paramref name="before"/>). hold, 0 to 1, is how much of the export's detail is kept off the place: all of it on the
        /// approach's floor, so the floor stays as level as the cave's and meets it, and under the portal, so the land stays where
        /// the portal hides it.
        /// </summary>
        internal float Ground(float x, float z, float before, out float hold)
        {
            hold = 0f;
            var place = new Vector3(x, 0f, z);
            if (!InRegion(place)) return before;
            if (InGround)
            {
                // The land stays as it was, and the detail pass is held off the hole and the skirt round it, so the terrain
                // stays where the cave's skin under its edges lies.
                hold = Mathf.Clamp01((_holdReach - FromWay(x, z)) / HOLD_EDGE);
                return before;
            }
            Nearest(place, out var aside, out var floor, out var width);
            var along = Along(place);
            var fromFace = along - _faceAlong;
            var wander = OUTLINE_NOISE * CaveField.Noise(new Vector3(x / 7f, 0.5f, z / 7f), _seed);

            // The approach: a floor that sinks from the lip to the face between steep walls, which round over into banks where they
            // meet the land; behind the face the land stands up in a single step. No rounding where the land is level with the
            // floor, so the floor never dips at the lip.
            var open = 1f - Mathf.Clamp01(along / _length);
            var half = width * 0.5f * (1f + FLARE * open * open) + 0.5f * wander;
            var steep = 1f / (_lean + 1f / WALL_STEEP);
            var height = before;
            if (before > floor)
            {
                var rise = Mathf.Max(Mathf.Max(0f, aside - half) * steep, fromFace * FRONT_STEEP);
                height = SoftMin(before, floor + Mathf.Max(0f, rise), BANK * Mathf.Clamp01((before - floor) / BANK));
            }

            // The crag: a block of the hill standing up behind the face, its top falling away behind and to the sides, its sides
            // steep, its back falling into the hill.
            var across = Mathf.Abs(Across(place));
            var opening = Opening;
            if (Crag > 0f)
            {
                // Its outline is a box with rounded corners, from the face back into the hill. Its front stands straight up across
                // the portal and leans back like its sides beyond, so the land beside the portal is a slope the cliff meshes cover.
                var side = opening.Width * 0.5f + CRAG_SIDE + wander;
                var depth = CragDepth + wander;
                var top = _cragTop - 0.25f * Mathf.Max(0f, fromFace) - 0.45f * Mathf.Max(0f, across - opening.Width * 0.5f - 1f);
                var outSide = across - (side - CRAG_ROUND);
                var outEnd = Mathf.Abs(fromFace - depth * 0.5f) - (depth * 0.5f - CRAG_ROUND);
                var outside = new Vector2(Mathf.Max(0f, outSide), Mathf.Max(0f, outEnd)).magnitude + Mathf.Min(0f, Mathf.Max(outSide, outEnd)) - CRAG_ROUND;
                var fall = fromFace > depth * 0.5f ? BACK_STEEP
                    : Mathf.Lerp(FRONT_STEEP, SIDE_STEEP, Mathf.Clamp01((across - opening.Width * 0.5f - PORTAL_SIDE + 1f) / 1.5f));
                height = Mathf.Max(height, top - fall * Mathf.Max(0f, outside));
            }

            // Under the portal the land stays below its top, so the portal closes in the land's step behind the face, holes and all.
            if (UnderPortal(x, z)) height = Mathf.Min(height, _portalTop - PORTAL_CAP);

            // The hold: the approach's floor and its walls, from the lip to the face, so the export's erosion and strata never
            // make them jagged, and the ground under the portal.
            var onFloor = Mathf.Clamp01((half + WALL_HOLD - aside) / HOLD_EDGE + 0.5f) * Mathf.Clamp01((along + HOLD_EDGE) / HOLD_EDGE)
                * Mathf.Clamp01(1f - fromFace / HOLD_EDGE);
            var underPortal = Mathf.Clamp01((opening.Width * 0.5f + PORTAL_SIDE + 1f - across) / HOLD_EDGE)
                * Mathf.Clamp01((fromFace + BROW + 1f) / HOLD_EDGE) * Mathf.Clamp01((PORTAL_DEPTH + 1f - fromFace) / HOLD_EDGE);
            hold = Mathf.Max(onFloor, underPortal);
            return height;
        }

        /// <summary>
        /// The portal's distance at a place, in about metres: below 0 in its rock. It stands JAMB out from the face beside the
        /// opening and BROW over it, and reaches PORTAL_SIDE past the opening on each side and PORTAL_DEPTH back into the land. Its
        /// top is level, PORTAL_CAP over <see cref="PortalTop"/>, and the land under it is kept below that (<see cref="Ground"/>), so
        /// every hole the passage cuts in the land there is closed in by its rock. The opening itself is the passage's.
        /// </summary>
        internal float Portal(Vector3 place)
        {
            if (InGround) return CaveField.ROCK;
            var opening = Opening;
            var fromFace = Along(place) - _faceAlong;
            var across = Mathf.Abs(Across(place));
            var above = place.y - (opening.Floor.y + opening.Height);
            var reach = JAMB + (BROW - JAMB) * Mathf.Clamp01((above + 0.5f) / 1.5f);   // the brow stands out further over the opening
            var front = -fromFace - reach;
            var back = fromFace - PORTAL_DEPTH;
            var side = across - (opening.Width * 0.5f + PORTAL_SIDE);
            var top = place.y - (_portalTop + PORTAL_CAP);
            var bottom = opening.Floor.y - 3f - place.y;
            return Mathf.Max(Mathf.Max(front, back), Mathf.Max(side, Mathf.Max(top, bottom))) + PORTAL_NOISE * Bedded(place);
        }

        /// <summary>Whether a place lies under the portal, seen from above.</summary>
        internal bool UnderPortal(float x, float z)
        {
            if (InGround) return false;
            var place = new Vector3(x, 0f, z);
            var fromFace = Along(place) - _faceAlong;
            return fromFace >= -BROW && fromFace <= PORTAL_DEPTH && Mathf.Abs(Across(place)) <= Opening.Width * 0.5f + PORTAL_SIDE;
        }

        /// <summary>Whether a place lies out in front of the portal, where nothing of the cave reaches: the approach is the land's.</summary>
        internal bool InFront(Vector3 place) => !InGround && Along(place) - _faceAlong < -(BROW + 0.5f);

        // Noise in beds, -1 to 1: each bed of rock, TIER metres thick, stands out or is set back by its own amount, as bedded,
        // jointed stone does, with smaller bumps over it.
        private float Bedded(Vector3 place)
        {
            var bed = Mathf.Floor(place.y / TIER);
            return 0.6f * CaveField.Noise(new Vector3(place.x / 6f, bed * 1.7f, place.z / 6f), _seed)
                + 0.25f * CaveField.Noise(new Vector3(place.x / 9f, place.y / 2.2f, place.z / 9f), _seed + 1u)
                + 0.15f * CaveField.Noise(new Vector3(place.x / 2.5f, place.y / 1.2f, place.z / 2.5f), _seed + 2u);
        }

        // The smaller of a and b, rounded over k where they are within k of each other.
        private static float SoftMin(float a, float b, float k)
        {
            if (k < 1e-4f) return Mathf.Min(a, b);
            var h = Mathf.Clamp01(0.5f + 0.5f * (b - a) / k);
            return Mathf.Lerp(b, a, h) - k * h * (1f - h);
        }

        // The approach's floor level and width nearest a place, seen from above, and how far from its middle the place is. Past
        // the face the cut does not go on, so there it is measured straight across from the face's section.
        private void Nearest(Vector3 place, out float aside, out float floor, out float width)
        {
            if (Along(place) > _faceAlong)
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
