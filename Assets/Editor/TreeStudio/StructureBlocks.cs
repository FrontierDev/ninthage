using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Builds a StructurePlan: each block's walls, storeys, openings, stonework and top, in the plan's style. Blocks are placed first
    /// (attached ones follow their parent), then built one by one into the same mesh.
    /// </summary>
    internal static partial class StructureMesher
    {
        /// <summary>A block placed in the world: its frame (x to its right, z to its back), footprint and heights.</summary>
        private sealed class Placed
        {
            internal StructureBlock B;
            internal StructurePlan Plan;
            internal bool Skip;
            internal Vector3 O, X, Z;
            internal float Hx, Hz;                          // half sizes of a box; a polygon's apothem in both
            internal List<Vector2> Local = new List<Vector2>();
            internal List<Vector2> World = new List<Vector2>();
            internal float Foot, Floor0, WallTop, RidgeTop;
            internal float At;                              // a Face block's middle, in metres along the parent's face

            internal Vector3 P(float x, float y, float z) => O + X * x + Vector3.up * y + Z * z;
            internal Vector3 D(float x, float z) => X * x + Z * z;
            internal Vector2 W2(Vector2 l) { var v = O + X * l.x + Z * l.y; return new Vector2(v.x, v.z); }
            internal Vector3 W3(Vector2 l, float y) => P(l.x, y, l.y);

            internal List<Vector2> WorldOf(List<Vector2> local)
            {
                var list = new List<Vector2>(local.Count);
                foreach (var l in local) list.Add(W2(l));
                return list;
            }
        }

        internal static StructureMeshData Build(StructurePlan plan)
        {
            var d = new StructureMeshData();
            var ruined = plan.Condition == StructureCondition.Ruined;
            if (ruined) plan = Ruins(plan);
            else if (plan.Condition == StructureCondition.Damaged) plan = Damage(plan);
            var placed = new List<Placed>();
            for (var i = 0; i < plan.Blocks.Count; i++) placed.Add(Place(plan, i, placed));
            for (var i = 0; i < placed.Count; i++)
                if (!placed[i].Skip)
                {
                    if (ruined) RuinBlock(d, plan, placed, i);
                    else Block(d, plan, placed, i);
                }

            Decay(d, plan, placed);
            return d;
        }

        #region Placing

        private static Placed Place(StructurePlan plan, int index, List<Placed> done)
        {
            var b = plan.Blocks[index];
            var p = new Placed { B = b, Plan = plan };
            var parent = b.Parent >= 0 && b.Parent < index ? done[b.Parent] : null;
            p.Skip = b.Storeys <= 0 || (b.Attach != Attach.Free && (parent == null || parent.Skip));
            if (p.Skip) return p;

            var sides = b.Shape == BlockShape.Box ? 4 : Mathf.Clamp(b.Sides, 4, 16);
            var radius = b.Width * 0.5f;
            var apothem = radius * Mathf.Cos(Mathf.PI / sides);
            p.Hx = b.Shape == BlockShape.Box ? b.Width * 0.5f : apothem;
            p.Hz = b.Shape == BlockShape.Box ? b.Depth * 0.5f : apothem;

            switch (b.Attach)
            {
                case Attach.Face:
                {
                    var n = parent.World.Count;
                    var f = ((b.Face % n) + n) % n;
                    var a = parent.World[f];
                    var c = parent.World[(f + 1) % n];
                    var len = (c - a).magnitude;
                    var along = new Vector3(c.x - a.x, 0f, c.y - a.y) / len;
                    var outward = Vector3.Cross(Vector3.up, along);
                    p.X = along;
                    p.Z = -outward;
                    // a box reaches back into its parent (to the parent's middle unless told), a polygon stands Out in front of the face
                    if (b.Shape == BlockShape.Box)
                    {
                        p.Hx = Mathf.Min(p.Hx, len * 0.5f - 0.6f);
                        var most = ParentHalf(parent, f) - 0.35f;
                        var into = b.Into >= 0f ? b.Into : most;
                        if (b.Into < 0f && b.Top == BlockTop.Gable && b.RidgeAcross)
                        {
                            // reach back only as far as needed for the ridge to run in under the parent's roof
                            var ridgeY = parent.Foot + b.Floor + b.Plinth + b.Storeys * b.StoreyHeight + (p.Hx + b.Jetty) * Tan(b.Pitch) + 0.15f;
                            var atFace = new Vector3(a.x, 0f, a.y) + along * Mathf.Clamp(len * b.Along + b.Centre.x, p.Hx, len - p.Hx);
                            for (var t = 0.6f; t < most; t += 0.2f)
                                if (RoofHeightAt(parent, atFace - outward * t) >= ridgeY) { into = t + 0.2f; break; }
                        }

                        p.Hz = Mathf.Max(0.3f, (b.Out + Mathf.Min(into, Mathf.Max(most, 0.3f))) * 0.5f);
                    }

                    var halfW = b.Shape == BlockShape.Box ? p.Hx : 0f;
                    var at = Mathf.Clamp(len * b.Along + b.Centre.x, Mathf.Min(halfW + 0.6f, len * 0.5f), Mathf.Max(len - halfW - 0.6f, len * 0.5f));
                    p.At = at;
                    var face = new Vector3(a.x, 0f, a.y) + along * at;
                    var centreOut = b.Out - p.Hz + b.Centre.y;
                    p.O = face + outward * centreOut + Vector3.up * (parent.Foot + b.Floor);
                    break;
                }
                case Attach.Corner:
                {
                    var n = parent.World.Count;
                    var k = ((b.Face % n) + n) % n;
                    var corner = parent.World[k];
                    var mid = new Vector2(parent.O.x, parent.O.z);
                    var diag = (corner - mid).normalized;
                    p.X = parent.X;
                    p.Z = parent.Z;
                    var at = corner + diag * b.Out + new Vector2(b.Centre.x, b.Centre.y);
                    p.O = new Vector3(at.x, parent.Foot + b.Floor, at.y);
                    break;
                }
                case Attach.Top:
                    p.X = parent.X;
                    p.Z = parent.Z;
                    p.O = parent.P(b.Centre.x, 0f, b.Centre.y);
                    p.O.y = parent.WallTop + 0.2f + b.Floor;
                    break;
                default:
                {
                    var yaw = b.Yaw * Mathf.Deg2Rad;
                    p.X = new Vector3(Mathf.Cos(yaw), 0f, -Mathf.Sin(yaw));
                    p.Z = new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw));
                    p.O = new Vector3(b.Centre.x, b.Floor, b.Centre.y);
                    break;
                }
            }

            p.Foot = p.O.y;
            p.O.y = 0f;                                      // heights are given whole, from the ground
            p.Local = b.Shape == BlockShape.Box ? Rectangle(-p.Hx, -p.Hz, p.Hx, p.Hz) : Polygon(sides, radius);
            p.World = p.WorldOf(p.Local);
            p.Floor0 = p.Foot + b.Plinth;
            p.WallTop = p.Floor0 + b.Storeys * b.StoreyHeight;
            var halfSpan = b.Shape == BlockShape.Box ? ((b.RidgeAcross ? p.Hx : p.Hz) + b.Jetty) : apothem;
            var tan = Tan(b.Pitch);
            switch (b.Top)
            {
                case BlockTop.Gable:
                case BlockTop.Hip:
                case BlockTop.Spire: p.RidgeTop = p.WallTop + halfSpan * tan; break;
                case BlockTop.Battlement: p.RidgeTop = p.WallTop + PARAPET_HIGH + MERLON_HIGH + (b.Spire ? apothem * 1.7f : 0f); break;
                case BlockTop.Belvedere: p.RidgeTop = p.WallTop + 3.2f + halfSpan; break;
                case BlockTop.LeanTo: p.RidgeTop = p.WallTop + 2f * p.Hz * tan + 0.2f; break;
                case BlockTop.Balustrade: p.RidgeTop = p.WallTop + 1f; break;
                default: p.RidgeTop = p.WallTop + 1f; break;
            }

            return p;
        }

        // The height of a block's roof (or flat top) over a world point; below its eaves outside it.
        private static float RoofHeightAt(Placed p, Vector3 world)
        {
            var b = p.B;
            var v = world - p.O;
            var x = Mathf.Abs(Vector3.Dot(v, p.X));
            var z = Mathf.Abs(Vector3.Dot(v, p.Z));
            var tan = Tan(b.Pitch);
            var jz = p.Hz + (b.Upper == WallFinish.Timbered && b.LowerStoreys > 0 && b.LowerStoreys < b.Storeys ? b.Jetty : 0f);
            switch (b.Top)
            {
                case BlockTop.Gable:
                case BlockTop.Hip:
                    if (b.Shape != BlockShape.Box) goto case BlockTop.Spire;
                    var span = b.RidgeAcross ? p.Hx - x : jz - z;
                    var h = p.WallTop + tan * span;
                    if (b.Top == BlockTop.Hip) h = Mathf.Min(h, p.WallTop + tan * (b.RidgeAcross ? jz - z : p.Hx - x));
                    return h;
                case BlockTop.Spire:
                    return p.WallTop + tan * (Mathf.Min(p.Hx, p.Hz) - Mathf.Max(x, z));
                case BlockTop.Battlement:
                case BlockTop.Belvedere:
                    return x < p.Hx && z < p.Hz ? p.WallTop + 0.2f : p.WallTop - 5f;
                default:
                    return x < p.Hx && z < p.Hz ? p.WallTop : p.WallTop - 5f;
            }
        }

        // How far a parent reaches back from its face f: half its depth or width, or a polygon's apothem.
        private static float ParentHalf(Placed parent, int f)
        {
            if (parent.B.Shape != BlockShape.Box) return parent.Hz;
            return f % 2 == 0 ? parent.Hz : parent.Hx;
        }

        #endregion

        #region Blocks

        private static void Block(StructureMeshData d, StructurePlan plan, List<Placed> all, int index)
        {
            var p = all[index];
            var b = p.B;
            var seed = (float)((plan.Seed * 31 + index * 7) % 97);
            var ashlar = Surface(StructureLayer.ASHLAR, seed);
            var rubble = Surface(StructureLayer.STONE, seed);
            var plaster = Surface(StructureLayer.PLASTER, seed + 1f);
            var timber = Surface(StructureLayer.PLANK, seed + 2f);
            var roof = Surface(b.Roof, seed + 3f);
            var gold = plan.GoldTrim > 0.5f ? Surface(StructureLayer.TRIM, seed + 4f) : ashlar;
            StructureSurface Finish(WallFinish f) => f == WallFinish.Ashlar ? ashlar : f == WallFinish.Rubble ? rubble : plaster;
            var stone = b.Lower == WallFinish.Rubble ? rubble : ashlar;

            var n = p.Local.Count;
            var sh = b.StoreyHeight;
            var sink = p.Foot <= 0.01f ? 0.5f : 0.1f;
            var batterH = Mathf.Min(b.Batter, p.WallTop - p.Foot - 1.5f);
            var batter = batterH > 0.6f;
            var lowerN = Mathf.Clamp(b.LowerStoreys, 0, b.Storeys);
            var split = lowerN == 0 ? p.Floor0 : p.Floor0 + lowerN * sh;
            var hasUpper = lowerN < b.Storeys;
            var timbered = b.Upper == WallFinish.Timbered;
            var jetty = b.Shape == BlockShape.Box && hasUpper && timbered && lowerN > 0 ? b.Jetty : 0f;
            var wallFoot = batter ? p.Foot + batterH - 0.3f : p.Foot - sink;
            var isWall = b.Shape == BlockShape.Box && b.Depth < 3.2f && b.Width > 5f && b.Attach != Attach.Face;
            var backHidden = b.Shape == BlockShape.Box && b.Attach == Attach.Face;

            if (b.Open)
            {
                OpenBlock(d, plan, p, all, index, stone, timber, roof, gold, seed);
                return;
            }

            // ---- walls, face by face
            var lowerOpenings = new List<Opening>[4];
            var fpUpper = jetty > 0f ? Rectangle(-p.Hx, -p.Hz - jetty, p.Hx, p.Hz + jetty) : p.Local;
            for (var f = 0; f < n; f++)
            {
                if (backHidden && f == 2) continue;
                if (b.Door == DoorKind.Passage && b.DoorFace >= 0 && f == (b.DoorFace + 2) % n) continue;   // Passage() builds the back wall with its arch
                var a = p.Local[f];
                var c = p.Local[(f + 1) % n];
                var len = (c - a).magnitude;
                var along = p.D((c.x - a.x) / len, (c.y - a.y) / len);
                var shortFace = len < 2.2f;

                // door
                var doorX = -10f;
                const float DOOR_W = 1.25f;
                var doorHere = b.DoorFace == f && b.Door != DoorKind.None;
                if (doorHere) doorX = Mathf.Clamp(b.DoorAlong * len, DOOR_W * 0.5f + 0.3f, len - DOOR_W * 0.5f - 0.3f);
                var face = new FaceSpot { All = all, Index = index, Origin = p.W3(a, 0f), Along = along, Out = Vector3.Cross(Vector3.up, along), Len = len,
                    Keep = KeepOut(p, f, len, doorHere ? doorX : -10f, isWall) };

                // lower band
                var lowTop = hasUpper ? split : p.WallTop;
                var openings = new List<Opening>();
                for (var k = 0; k < lowerN; k++)
                {
                    var floorY = p.Floor0 + k * sh;
                    var sill = floorY + b.WindowSill;
                    if (batter && sill < p.Foot + batterH + 0.2f) continue;
                    var high = WindowHigh(b, p, k, sill, Mathf.Min(sh * b.WindowHeight, 2.4f));
                    Windows(openings, b, face, f, k, sill, wallFoot, high, doorHere && k == 0 ? doorX : -10f, shortFace, (int)b.WindowHead);
                }

                if (doorHere && b.Door != DoorKind.Passage)
                    openings.Add(new Opening(doorX - DOOR_W * 0.5f, p.Floor0 - wallFoot, DOOR_W, 2.55f, 0.3f, OpeningKind.Door, (int)b.DoorHead, false, DoorFrame(b)));
                if (doorHere && b.Door == DoorKind.Passage)
                    openings.Add(PassageOpening(b, p, doorX, wallFoot));
                if (b.Arcade && !hasUpper && len > 2.5f) Arcade(openings, b, p, len, wallFoot, isWall);

                Wall(d, p.P(a.x, wallFoot, a.y), along, len, lowTop - wallFoot, Finish(b.Lower), timber, openings);
                if (f == 0 || f == 2) lowerOpenings[f] = Absolute(openings, wallFoot);
                if (doorHere) DoorDressing(d, plan, p, f, a, along, len, doorX, stone, timber, roof, gold);

                // upper band
                if (!hasUpper) continue;
                var ua = fpUpper[f];
                var uc = fpUpper[(f + 1) % n];
                var ulen = (uc - ua).magnitude;
                var up = new List<Opening>();
                var upFace = new FaceSpot { All = all, Index = index, Origin = p.W3(ua, 0f), Along = along, Out = Vector3.Cross(Vector3.up, along), Len = ulen,
                    Keep = KeepOut(p, f, ulen, doorHere ? doorX + (f % 2 == 1 ? jetty : 0f) : -10f, isWall) };
                for (var k = lowerN; k < b.Storeys; k++)
                {
                    var floorY = p.Floor0 + k * sh;
                    var sill = floorY + b.WindowSill * 0.9f;
                    var high = WindowHigh(b, p, k, sill, timbered ? Mathf.Min(sh * b.WindowHeight * 0.85f, 1.7f) : Mathf.Min(sh * b.WindowHeight, 2.3f));
                    Windows(up, b, upFace, f, k, sill, split, high, -10f, ulen < 2.2f, (int)(b.UpperDiffers ? b.UpperHead : b.WindowHead));
                }

                if (b.Arcade && len > 2.5f && !timbered) Arcade(up, b, p, ulen, split, isWall);
                if (timbered) TimberWall(d, p.P(ua.x, split, ua.y), along, ulen, p.WallTop - split, plaster, timber, up);
                else Wall(d, p.P(ua.x, split, ua.y), along, ulen, p.WallTop - split, Finish(b.Upper), timber, up);
            }

            // ---- the jetty's floor beam and brackets
            if (jetty > 0f)
            {
                OBox(d, p, -p.Hx - 0.05f, split - 0.2f, -p.Hz - jetty - 0.05f, p.Hx + 0.05f, split + 0.02f, p.Hz + jetty + 0.05f, timber);
                foreach (var side in new[] { -1f, 1f })
                    for (var x = -p.Hx + 0.4f; x <= p.Hx - 0.3f; x += 0.5f)
                    {
                        if (backHidden && side > 0f) break;
                        // a bracket every 1.5 m or so, moved along to miss the windows and doors under the jetty
                        var fi = side < 0f ? 0 : 2;
                        var u = side < 0f ? x + p.Hx : p.Hx - x;
                        var clash = false;
                        if (lowerOpenings[fi] != null)
                            foreach (var o in lowerOpenings[fi])
                                if (u > o.X - 0.2f && u < o.X + o.Wide + 0.2f && o.Y + o.High > split - 1.0f) clash = true;
                        if (clash) continue;
                        StructureParts.Prism(d, p.P(x, 0f, side * p.Hz), p.D(0f, side), p.X, 0.18f, new[]
                        {
                            new Vector2(-0.05f, split - 0.9f), new Vector2(0.05f, split - 0.9f), new Vector2(jetty + 0.02f, split - 0.2f), new Vector2(-0.05f, split - 0.2f),
                        }, timber);
                        x += 1.05f;
                    }
            }

            // ---- stonework round the whole block
            if (batter)
                StructureParts.Ring(d, p.World, new[] { new Vector2(b.BatterOut, p.Foot - sink), new Vector2(b.BatterOut, p.Foot + 0.45f), new Vector2(0f, p.Foot + batterH) }, new[] { stone, stone });
            else if (b.Plinth > 0.15f && b.Lower != WallFinish.Plaster)
                StructureParts.Ring(d, p.World, new[] { new Vector2(0.12f, p.Foot - sink), new Vector2(0.12f, p.Floor0 - 0.08f), new Vector2(0f, p.Floor0 + 0.04f) }, new[] { stone, stone });

            if (b.Courses && b.Lower != WallFinish.Plaster)
            {
                var courseTop = hasUpper ? lowerN : b.Storeys;
                for (var k = 1; k < courseTop; k++) Course(d, p.World, p.Floor0 + k * sh - 0.05f, 0.13f, 0.28f, stone);
                if (hasUpper && jetty <= 0f && lowerN > 0) Course(d, p.World, split - 0.05f, 0.13f, 0.28f, stone);
                if (b.GoldBand && b.Storeys > 1)
                {
                    var y = p.Floor0 + Mathf.Max(1, courseTop / 2) * sh - 0.24f;
                    StructureParts.Ring(d, p.World, new[] { new Vector2(0f, y), new Vector2(0.05f, y), new Vector2(0.05f, y + 0.06f), new Vector2(0f, y + 0.06f) }, new[] { gold, gold, gold });
                }
            }

            if (b.Buttresses) Buttresses(d, b, p, isWall, stone, gold);

            // ---- the top
            Top(d, plan, all, index, stone, plaster, timber, roof, gold, fpUpper);
        }

        // Where the blocks hung on this face stand, as (from, to) along it, with the height up to which they hide it.
        private static List<Vector3> ChildZones(StructurePlan plan, List<Placed> all, int index, int face, float len)
        {
            var list = new List<Vector3>();
            for (var j = index + 1; j < all.Count; j++)
            {
                var c = all[j];
                if (c.Skip || c.B.Parent != index || c.B.Attach != Attach.Face || c.B.Face != face) continue;
                var mid = c.At;
                var half = c.B.Shape == BlockShape.Box ? c.Hx : c.B.Width * 0.5f;
                list.Add(new Vector3(mid - half - 0.25f, mid + half + 0.25f, c.RidgeTop));
            }

            return list;
        }

        private static float GroupWidth(WindowForm f, float scale) => (f == WindowForm.Twin ? 1.1f : f == WindowForm.Triple ? 1.76f : 0.66f) * scale;

        /// <summary>One face of a block while its windows are placed: where it is, and what its own features keep clear.</summary>
        private sealed class FaceSpot
        {
            internal List<Placed> All;
            internal int Index;
            internal Vector3 Origin, Along, Out;
            internal float Len;
            internal List<Vector4> Keep;       // (x from, x to, y from, y to) in metres along the face and heights from the ground
        }

        // Window tops stay under the storey's course, the eaves, or the parapet's corbels.
        private static float WindowHigh(StructureBlock b, Placed p, int storey, float sill, float wanted)
        {
            var cap = p.Floor0 + (storey + 1) * b.StoreyHeight - 0.35f;
            if (storey == b.Storeys - 1)
            {
                var under = b.Top == BlockTop.Battlement || b.Top == BlockTop.Belvedere ? 0.9f : 0.3f;
                // a pitched roof runs on down past the wall top by its overhang: keep the window's top under the eaves
                if (b.Top == BlockTop.Gable || b.Top == BlockTop.Hip || b.Top == BlockTop.LeanTo) under = Mathf.Max(under, b.Overhang * Tan(b.Pitch) + 0.25f);
                cap = Mathf.Min(cap, p.WallTop - under);
            }
            return Mathf.Min(wanted, cap - sill);
        }

        private static List<Opening> Absolute(List<Opening> list, float foot)
        {
            var moved = new List<Opening>(list.Count);
            foreach (var o in list) moved.Add(new Opening(o.X, o.Y + foot, o.Wide, o.High, o.Deep, o.Kind, o.Arch, o.Gold, o.Frame));
            return moved;
        }

        // What a block's own features cover on one face: door hoods, porches and stairs, and buttresses.
        private static List<Vector4> KeepOut(Placed p, int face, float len, float doorX, bool isWall)
        {
            var b = p.B;
            var list = new List<Vector4>();
            if (doorX > -5f)
            {
                if (b.Door == DoorKind.Hood) list.Add(new Vector4(doorX - 1.25f, doorX + 1.25f, p.Floor0 + 1.9f, p.Floor0 + 4.4f));
                if (b.Door == DoorKind.Porch) list.Add(new Vector4(doorX - 1.45f, doorX + 1.45f, p.Foot - 0.5f, p.Floor0 + 5.0f));
                if (b.GrandStair) list.Add(new Vector4(doorX - 2.3f, doorX + 2.3f, p.Foot - 0.5f, p.Floor0 + 1.6f));
            }

            // string courses: no window may straddle one
            if (b.Courses && b.Lower != WallFinish.Plaster)
                for (var k = 1; k < b.Storeys; k++)
                {
                    var y = p.Floor0 + k * b.StoreyHeight;
                    list.Add(new Vector4(-1f, len + 1f, y - 0.15f, y + 0.3f));
                }

            if (!b.Buttresses) return list;
            var top = p.WallTop + 2f;
            if (isWall)
            {
                if (face != 0) return list;
                var bays = Mathf.Max(1, (int)Mathf.Round(b.Width / 5f));
                for (var k = 0; k <= bays; k++) list.Add(new Vector4(k * b.Width / bays - 0.75f, k * b.Width / bays + 0.75f, p.Foot - 0.5f, top));
                return list;
            }

            // a corner buttress spreads wide only over its splayed foot; above that it is a narrow pier at the corner
            var slopeTop = p.Foot + Mathf.Max(Mathf.Min(b.Batter, p.WallTop - p.Foot - 1.5f), 1.2f) + 0.7f;
            list.Add(new Vector4(-1f, 1.2f, p.Foot - 0.5f, slopeTop + 0.2f));
            list.Add(new Vector4(len - 1.2f, len + 1f, p.Foot - 0.5f, slopeTop + 0.2f));
            list.Add(new Vector4(-1f, 0.5f, p.Foot - 0.5f, top));
            list.Add(new Vector4(len - 0.5f, len + 1f, p.Foot - 0.5f, top));
            return list;
        }

        // Nothing of the block's own, and no other block, may stand in front of a window.
        private static bool Clear(FaceSpot f, float x0, float x1, float y0, float y1)
        {
            foreach (var k in f.Keep)
                if (x0 - 0.12f < k.y && x1 + 0.12f > k.x && y0 - 0.1f < k.w && y1 + 0.1f > k.z) return false;
            for (var j = 0; j < f.All.Count; j++)
            {
                var q = f.All[j];
                if (j == f.Index || q.Skip) continue;
                var pitched = q.B.Top == BlockTop.Gable || q.B.Top == BlockTop.Hip || q.B.Top == BlockTop.Spire || q.B.Top == BlockTop.LeanTo;
                var eaves = pitched ? q.B.Overhang + 0.15f : 0.05f;
                var margin = Mathf.Max(0.3f + (q.B.Batter > 0.05f ? q.B.BatterOut : 0f) + (q.B.Buttresses ? 0.45f : 0f), eaves);
                foreach (var dist in new[] { -0.3f, 0.05f, 0.35f, 1.0f, 1.8f })
                    foreach (var u in new[] { x0, (x0 + x1) * 0.5f, x1 })
                    {
                        // points out in front of the window, and in its recess (where another block's wall or eaves may run)
                        var pt = f.Origin + f.Along * u + f.Out * dist;
                        var p2 = new Vector2(pt.x, pt.z);
                        if (DoorFeatureAt(q, p2, y0, y1)) return false;
                        if (!Inside(q.World, p2, dist < 0.1f ? eaves : margin)) continue;
                        float top;
                        switch (q.B.Top)
                        {
                            case BlockTop.Balustrade: top = q.WallTop + 0.2f; break;
                            case BlockTop.Battlement:
                            case BlockTop.Belvedere:
                            case BlockTop.LeanTo: top = q.RidgeTop; break;
                            case BlockTop.None: top = q.WallTop + 0.1f; break;
                            default: top = Mathf.Max(q.WallTop + 0.3f, RoofHeightAt(q, pt) + 0.3f); break;
                        }

                        if (y1 > q.Foot - 0.5f && y0 < top) return false;
                    }
            }

            return true;
        }

        // Whether a point at heights y0..y1 is inside another block's door hood, porch or stair.
        private static bool DoorFeatureAt(Placed q, Vector2 pt, float y0, float y1)
        {
            var b = q.B;
            if (b.DoorFace < 0 || b.Door == DoorKind.None || b.Door == DoorKind.Passage || b.Open) return false;
            var n = q.World.Count;
            var f = b.DoorFace % n;
            var a = q.World[f];
            var c = q.World[(f + 1) % n];
            var len = (c - a).magnitude;
            var along = (c - a) / len;
            var outward = new Vector2(along.y, -along.x);
            var doorX = Mathf.Clamp(b.DoorAlong * len, 0.95f, len - 0.95f);
            var u = (pt.x - a.x) * along.x + (pt.y - a.y) * along.y - doorX;
            var v = (pt.x - a.x) * outward.x + (pt.y - a.y) * outward.y;
            bool In(float half, float reach, float lo, float hi) => Mathf.Abs(u) < half && v > -2f && v < reach && y1 > lo && y0 < hi;
            if (b.Door == DoorKind.Hood && In(1.25f, 1.4f, q.Floor0 + 1.9f, q.Floor0 + 4.4f)) return true;
            if (b.Door == DoorKind.Porch && In(1.45f, (b.Batter > 0.05f ? b.BatterOut : 0f) + 1.4f, q.Foot - 0.5f, q.Floor0 + 5f)) return true;
            var rise = q.Floor0 - q.Foot;
            if (b.GrandStair && In(2.3f, Mathf.Ceil(rise / 0.17f) * 0.34f + 0.5f, q.Foot - 0.5f, q.Floor0 + 1.6f)) return true;
            return false;
        }

        // Whether a point lies within margin of a convex footprint (corners in the order footprints run).
        private static bool Inside(List<Vector2> fp, Vector2 pt, float margin)
        {
            var n = fp.Count;
            for (var i = 0; i < n; i++)
            {
                var a = fp[i];
                var e = fp[(i + 1) % n] - a;
                var m = e.magnitude;
                if (m < 1e-5f) continue;
                var outward = new Vector2(e.y / m, -e.x / m);
                if ((pt.x - a.x) * outward.x + (pt.y - a.y) * outward.y > margin) return false;
            }

            return true;
        }

        // Groups of lancets along one storey of one face: evenly spaced between the end margins, slid by the offset, clear of the door,
        // of the block's own hoods, porches, stairs and buttresses, and of every other block standing in front.
        private static void Windows(List<Opening> list, StructureBlock b, FaceSpot face, int faceIndex, int storey, float sill, float wallFoot, float high,
            float doorX, bool shortFace, int arch)
        {
            // a sill set low enough to sit on a string course is lifted clear of it
            foreach (var k in face.Keep)
                if (k.x < 0f && k.y > face.Len && sill >= k.z && sill < k.w)
                {
                    high -= k.w + 0.02f - sill;
                    sill = k.w + 0.02f;
                }

            if (b.Windows == WindowForm.None || high < 0.6f) return;
            if ((b.WindowFaces & (1 << (faceIndex & 31))) == 0 || (b.WindowStoreys & (1 << (storey & 31))) == 0) return;
            var len = face.Len;
            var form = shortFace ? WindowForm.Single : b.Windows;
            if (shortFace && ((faceIndex + storey) % 2 != 0 || len < 0.9f)) return;
            var scale = Mathf.Clamp(b.WindowWidth, 0.5f, 2f);
            var gw = GroupWidth(form, scale);
            var frame = shortFace && b.Frame == WindowFrame.Shutters ? WindowFrame.None : b.Frame;
            if (b.Frame == WindowFrame.Shutters && form == WindowForm.Single) gw = gw * 2f + 0.1f;
            if (b.Frame == WindowFrame.Surround || b.Frame == WindowFrame.GoldSurround || b.Frame == WindowFrame.Hood) gw += 0.35f;
            var margin = b.Shape == BlockShape.Polygon ? Mathf.Max(0.35f, Mathf.Min(b.WindowMargin, len * 0.2f)) : Mathf.Max(0.3f, b.WindowMargin);
            var span = len - 2f * margin;
            var piers = b.Shape == BlockShape.Polygon && b.Buttresses;   // corner piers take 0.5 m at each end, plus 0.12 clear
            if ((span < gw + 0.2f || (piers && gw > len - 1.25f)) && form == WindowForm.Single)
            {
                // a narrow face (a many-sided tower): no frame, then a slimmer window, rather than none
                var bare = GroupWidth(form, scale);
                gw = bare;
                frame = WindowFrame.None;
                var avail = piers ? Mathf.Min(span - 0.21f, len - 1.26f) : span - 0.21f;
                var fit = Mathf.Min(scale, scale * avail / bare);
                if (fit >= 0.55f)
                {
                    gw = GroupWidth(form, fit);
                    scale = fit;
                    span = Mathf.Max(span, gw + 0.2f);
                }
            }

            if (span < gw + 0.2f) return;
            var spacing = Mathf.Max(gw + 0.45f, b.WindowSpacing);
            var count = Mathf.Max(1, (int)(b.Buttresses ? Mathf.Round(span / spacing) : Mathf.Floor(span / spacing)));
            while (count > 1 && span / count < gw + 0.45f) count--;
            var deep = b.Lower == WallFinish.Ashlar || b.Lower == WallFinish.Rubble ? 0.28f : 0.16f;
            for (var i = 0; i < count; i++)
            {
                var cx = margin + span * (i + 0.5f) / count + b.WindowOffset * spacing;
                cx = Mathf.Clamp(cx, margin + gw * 0.5f, len - margin - gw * 0.5f);
                if (doorX > -5f && Mathf.Abs(cx - doorX) < gw * 0.5f + 1.35f) continue;
                // something in the way (a buttress, a hood, another block): slide along up to a third of the spacing to find room
                var room = Clear(face, cx - gw * 0.5f, cx + gw * 0.5f, sill, sill + high);
                for (var step = 1; !room && step <= 6; step++)
                    foreach (var sign in new[] { 1f, -1f })
                    {
                        var x = cx + sign * step * spacing / 18f;
                        if (x < margin + gw * 0.5f || x > len - margin - gw * 0.5f || (doorX > -5f && Mathf.Abs(x - doorX) < gw * 0.5f + 1.35f)) continue;
                        if (!Clear(face, x - gw * 0.5f, x + gw * 0.5f, sill, sill + high)) continue;
                        cx = x;
                        room = true;
                        break;
                    }

                if (!room) continue;
                Lancets(list, cx, sill - wallFoot, form, high, deep, arch, scale, frame);
            }
        }

        private static void Lancets(List<Opening> list, float cx, float y, WindowForm form, float high, float deep, int arch, float w = 1f, WindowFrame frame = WindowFrame.None)
        {
            // a frame (surround, drip mould or shutters) only round a single light: in a group it would cross the next light
            switch (form)
            {
                case WindowForm.Twin:
                    list.Add(new Opening(cx - 0.55f * w, y, Q5(0.46f * w), Q5(high), deep, OpeningKind.Window, arch, false, form == WindowForm.Single ? frame : WindowFrame.None));
                    list.Add(new Opening(cx + 0.09f * w, y, Q5(0.46f * w), Q5(high), deep, OpeningKind.Window, arch, false, form == WindowForm.Single ? frame : WindowFrame.None));
                    break;
                case WindowForm.Triple:
                    list.Add(new Opening(cx - 0.88f * w, y, Q5(0.44f * w), Q5(high * 0.8f), deep, OpeningKind.Window, arch, false, form == WindowForm.Single ? frame : WindowFrame.None));
                    list.Add(new Opening(cx - 0.29f * w, y, Q5(0.58f * w), Q5(high), deep, OpeningKind.Window, arch, false, form == WindowForm.Single ? frame : WindowFrame.None));
                    list.Add(new Opening(cx + 0.44f * w, y, Q5(0.44f * w), Q5(high * 0.8f), deep, OpeningKind.Window, arch, false, form == WindowForm.Single ? frame : WindowFrame.None));
                    break;
                default:
                    list.Add(new Opening(cx - 0.33f * w, y, Q5(0.66f * w), Q5(high), deep, OpeningKind.Window, arch, false, form == WindowForm.Single ? frame : WindowFrame.None));
                    break;
            }
        }

        // Blind pointed arches lined with gold: a row of small ones under the middle course and big ones under the top, clear of windows.
        private static void Arcade(List<Opening> list, StructureBlock b, Placed p, float len, float wallFoot, bool isWall)
        {
            var extra = new List<Opening>();
            var top = p.WallTop - wallFoot;
            if (b.Storeys > 1)
            {
                var fy = p.Floor0 + Mathf.Floor(b.Storeys * 0.5f) * b.StoreyHeight - 0.05f - wallFoot;
                var count = Mathf.Max(2, (int)Mathf.Round((len - 0.8f) / 0.62f));
                var w = (len - 0.8f) / count;
                for (var j = 0; j < count; j++) extra.Add(new Opening(0.4f + j * w + w * 0.1f, fy - 0.62f, w * 0.8f, 0.5f, 0.04f, OpeningKind.Blind, ArcadeHead(b), true));
            }

            var big = Mathf.Max(1, (int)Mathf.Round(len / (isWall ? 2.8f : 3.4f)));
            var bw = len / big;
            for (var j = 0; j < big; j++) extra.Add(new Opening(j * bw + 0.3f, top - 1.55f, bw - 0.6f, 1.1f, 0.08f, OpeningKind.Blind, ArcadeHead(b), true));
            extra.RemoveAll(o => list.Exists(e => o.X < e.X + e.Wide + 0.15f && o.X + o.Wide > e.X - 0.15f && o.Y < e.Y + e.High + 0.15f && o.Y + o.High > e.Y - 0.15f));
            list.AddRange(extra);
        }

        // Opening sizes go in 5 cm steps, so the parts that fill them can be shared between openings and buildings.
        private static float Q5(float v) => Mathf.Round(v * 20f) / 20f;

        // Doors and gates in stone walls get a ring of voussoirs (gold-edged on gold work); timber and plaster walls leave them plain.
        private static WindowFrame DoorFrame(StructureBlock b)
        {
            if (b.Lower == WallFinish.Plaster || b.Lower == WallFinish.Timbered) return WindowFrame.None;
            return b.Frame == WindowFrame.GoldSurround ? WindowFrame.GoldSurround : WindowFrame.Surround;
        }

        // Blind arcades and porticos take the window's head, or a round one under flat-headed windows.
        private static int ArcadeHead(StructureBlock b)
        {
            var h = b.WindowHead;
            return h == WindowShape.Flat || h == WindowShape.Circle || h == WindowShape.Lozenge || h == WindowShape.Leaf || h == WindowShape.Tapered || h == WindowShape.Shouldered
                ? (int)WindowShape.Round : (int)h;
        }

        private static Opening PassageOpening(StructureBlock b, Placed p, float doorX, float wallFoot)
        {
            // a great gate: wide, and tall enough to leave room only for the voussoirs and the arcade above it
            var wide = Q5(Mathf.Clamp(b.Width * 0.56f, 2.6f, 5.2f));
            var high = Q5(Mathf.Min(p.WallTop - p.Floor0 - 1.3f, wide * 1.35f));
            return new Opening(doorX - wide * 0.5f, p.Floor0 - wallFoot, wide, high, p.Hz * 2f, OpeningKind.Passage, 1, false, DoorFrame(b));
        }

        /// <summary>A plastered wall with its timber frame: posts at the ends and beside openings, rails, and V braces in empty panels.</summary>
        private static void TimberWall(StructureMeshData d, Vector3 origin, Vector3 along, float w, float h, StructureSurface plaster, StructureSurface timber, List<Opening> openings)
        {
            Wall(d, origin, along, w, h, plaster, timber, openings);
            var outward = Vector3.Cross(Vector3.up, along);
            const float B = 0.2f, D = 0.07f;
            Vector3 P(float x, float y) => origin + along * x + Vector3.up * y;
            // posts at the ends and either side of each group of openings (openings closer than half a metre count as one group)
            var spans = new List<Vector2>();
            var sorted = new List<Opening>(openings);
            sorted.Sort((p0, p1) => p0.X.CompareTo(p1.X));
            foreach (var o in sorted)
            {
                if (spans.Count > 0 && o.X - spans[spans.Count - 1].y < 0.5f) spans[spans.Count - 1] = new Vector2(spans[spans.Count - 1].x, Mathf.Max(spans[spans.Count - 1].y, o.X + o.Wide));
                else spans.Add(new Vector2(o.X, o.X + o.Wide));
            }

            var posts = new SortedSet<float> { B * 0.5f, w - B * 0.5f };
            foreach (var g in spans)
            {
                if (g.x - B * 0.5f - 0.04f > B * 0.5f) posts.Add(g.x - B * 0.5f - 0.04f);
                if (g.y + B * 0.5f + 0.04f < w - B * 0.5f) posts.Add(g.y + B * 0.5f + 0.04f);
            }

            var list = new List<float>();
            foreach (var x in posts)
                if (list.Count == 0 || x - list[list.Count - 1] > B) list.Add(x);
            foreach (var x in list) StructureParts.Beam(d, P(x, 0f), P(x, h), B, D, outward, timber);
            // rails, broken where they would cross an opening
            void Rail(float y, float wide, float depth)
            {
                var from = 0f;
                var cuts = new List<Opening>(openings);
                cuts.Sort((p0, p1) => p0.X.CompareTo(p1.X));
                foreach (var o in cuts)
                {
                    if (o.Y > y + wide * 0.5f || o.Y + o.High < y - wide * 0.5f) continue;
                    if (o.X - from > 0.05f) StructureParts.Beam(d, P(from, y), P(o.X, y), wide, depth, outward, timber);
                    from = Mathf.Max(from, o.X + o.Wide);
                }

                if (w - from > 0.05f) StructureParts.Beam(d, P(from, y), P(w, y), wide, depth, outward, timber);
            }

            Rail(B * 0.5f, B, D + 0.01f);
            Rail(h - B * 0.5f, B, D + 0.01f);
            Rail(0.62f, B * 0.75f, D);
            for (var i = 0; i + 1 < list.Count; i++)
            {
                float a = list[i] + B * 0.5f, c = list[i + 1] - B * 0.5f;
                if (c - a < 0.9f) continue;
                var busy = false;
                foreach (var o in openings)
                    if (o.X < c && o.X + o.Wide > a) busy = true;
                if (busy) continue;
                var mid = 0.5f * (a + c);
                StructureParts.Beam(d, P(mid, 0.66f), P(a + 0.05f, h - B), B * 0.75f, D, outward, timber);
                StructureParts.Beam(d, P(mid, 0.66f), P(c - 0.05f, h - B), B * 0.75f, D, outward, timber);
            }
        }

        // A box in a block's own frame, from (x0, y0, z0) to (x1, y1, z1).
        private static void OBox(StructureMeshData d, Placed p, float x0, float y0, float z0, float x1, float y1, float z1, StructureSurface s)
        {
            StructureParts.Prism(d, p.P(x0, 0f, z1), -p.Z, p.X, x1 - x0, new[] { new Vector2(0f, y0), new Vector2(z1 - z0, y0), new Vector2(z1 - z0, y1), new Vector2(0f, y1) }, s);
        }

        private static void Buttresses(StructureMeshData d, StructureBlock b, Placed p, bool isWall, StructureSurface stone, StructureSurface gold)
        {
            var top = b.Top == BlockTop.Battlement || b.Top == BlockTop.Belvedere ? p.WallTop - 0.25f : p.Floor0 + Mathf.Clamp(b.LowerStoreys, 1, b.Storeys) * b.StoreyHeight - 0.3f;
            var foot = p.Foot - (p.Foot <= 0.01f ? 0.5f : 0.1f);
            var splay = b.Batter > 0.05f ? b.BatterOut : 0.3f;
            var slopeTop = Mathf.Min(p.Foot + Mathf.Max(Mathf.Min(b.Batter, p.WallTop - p.Foot - 1.5f), 1.2f) + 0.7f, top - 0.3f);
            if (slopeTop < p.Foot + 0.9f) return;
            if (isWall)
            {
                var bays = Mathf.Max(1, (int)Mathf.Round(b.Width / 5f));
                var bay = b.Width / bays;
                for (var k = 0; k <= bays; k++)
                {
                    var x = -p.Hx + k * bay;
                    var w = 1.15f;
                    StructureParts.Prism(d, p.P(x - w * 0.5f, 0f, -p.Hz), -p.Z, p.X, w, new[]
                    {
                        new Vector2(-0.2f, foot), new Vector2(splay + 0.55f, foot), new Vector2(splay + 0.55f, p.Foot + 0.7f), new Vector2(0.62f, slopeTop),
                        new Vector2(0.62f, p.WallTop + PARAPET_HIGH), new Vector2(-0.2f, p.WallTop + PARAPET_HIGH),
                    }, stone);
                    Merlon(d, p.P(x - 0.5f, 0f, -p.Hz) - p.Z * 0.66f, -p.Z, p.X, 1.0f, 0.9f, p.WallTop + PARAPET_HIGH, MERLON_HIGH + 0.35f, stone);
                    CourseAlong(d, p.P(x - w * 0.5f - 0.04f, 0f, -p.Hz) - p.Z * 0.6f, -p.Z, p.X, w + 0.08f, p.WallTop - 0.6f, 0.08f, 0.2f, gold);
                    Pilaster(d, p.P(x, 0f, -p.Hz) - p.Z * 0.62f, -p.Z, p.X, w, slopeTop, p.WallTop - 0.6f, gold);
                }

                return;
            }

            var centre = new Vector2(p.O.x, p.O.z);
            for (var i = 0; i < p.World.Count; i++)
            {
                if (b.Attach == Attach.Face && b.Shape == BlockShape.Box && (i == 2 || i == 3)) continue;   // the back corners are inside the parent
                var c = p.World[i];
                var outward = Flat((c - centre).normalized);
                var along = -Vector3.Cross(outward, Vector3.up);
                var w = 0.62f;
                StructureParts.Prism(d, Flat(c) - along * (w * 0.5f), outward, along, w, new[]
                {
                    new Vector2(-0.3f, foot), new Vector2(splay + 0.45f, foot), new Vector2(splay + 0.45f, p.Foot + 0.6f), new Vector2(0.42f, slopeTop),
                    new Vector2(0.42f, top), new Vector2(-0.3f, top),
                }, stone);
                Pilaster(d, Flat(c) + outward * 0.42f, outward, along, w, slopeTop, top - 0.35f, gold);
            }
        }

        // The face of a pilaster: a gold inlaid line up its middle and a gold chevron where the splayed foot meets it (Eldani work).
        private static void Pilaster(StructureMeshData d, Vector3 face, Vector3 outward, Vector3 along, float w, float from, float to, StructureSurface gold)
        {
            if (gold.Layer != StructureLayer.TRIM || to - from < 1.2f) return;
            var a = face + Vector3.up * (from + 0.35f);
            StructureParts.Beam(d, a, face + Vector3.up * to, 0.07f, 0.025f, outward, gold);
            foreach (var side in new[] { -1f, 1f })
                StructureParts.Beam(d, a + along * (side * (w * 0.5f - 0.08f)) - Vector3.up * 0.25f, a + Vector3.up * 0.02f, 0.06f, 0.025f, outward, gold);
        }

        #endregion

        #region Doors

        private static void DoorDressing(StructureMeshData d, StructurePlan plan, Placed p, int face, Vector2 a, Vector3 along, float len, float doorX,
            StructureSurface stone, StructureSurface timber, StructureSurface roof, StructureSurface gold)
        {
            var b = p.B;
            var outward = Vector3.Cross(Vector3.up, along);
            var foot = p.W3(a, p.Floor0) + along * doorX;        // middle of the doorway's sill
            var ground = p.Foot;

            if (b.Door == DoorKind.Passage)
            {
                Passage(d, plan, p, face, a, along, len, doorX, stone);
                return;
            }

            // a stone surround: two jambs and a lintel standing proud of the wall
            var surround = Surface(StructureLayer.ASHLAR, stone.Seed + 7f);
            var h = 2.55f;
            foreach (var side in new[] { -1f, 1f })
                StructureParts.Prism(d, foot + along * (side * 0.78f - 0.15f) + Vector3.up * -0.02f, outward, along, 0.3f, new[]
                {
                    new Vector2(-0.02f, 0f), new Vector2(0.12f, 0f), new Vector2(0.12f, h * 0.62f), new Vector2(-0.02f, h * 0.62f),
                }, surround);

            var rise = p.Floor0 - ground;
            if (b.GrandStair && rise > 0.3f) GrandStair(d, foot, outward, along, rise, stone, gold);
            else if (rise > 0.1f) Steps(d, foot + Vector3.up * -0.5f, outward, along, 1.9f, Mathf.Max(1, (int)Mathf.Ceil(rise / 0.17f)), rise / Mathf.Max(1, (int)Mathf.Ceil(rise / 0.17f)), 0.3f, stone);

            if (b.Door == DoorKind.Hood)
            {
                // the hood sits over the door and under the block's own eaves
                var y = p.Floor0 + Mathf.Clamp(p.WallTop - p.Floor0 - 0.2f, 2.75f, 3.05f);
                var c = foot + outward * 0.55f;
                var pr = GableRoof(d, new Vector3(c.x, y, c.z), outward, 0.55f, 0.95f, 48f, 0.18f, 0f, 0.1f, roof, timber, timber, false, true);
                foreach (var side in new[] { -1f, 1f })
                    StructureParts.Prism(d, foot + along * (side * 0.85f - 0.08f) + Vector3.up * -p.Floor0, outward, along, 0.16f, new[]
                    {
                        new Vector2(-0.02f, y - 1.0f), new Vector2(0.1f, y - 1.0f), new Vector2(1.1f, y - 0.05f), new Vector2(-0.02f, y - 0.05f),
                    }, timber);
                if (b.Finials) Finial(d, new Vector3(c.x, y + pr + 0.02f, c.z) + outward * 0.57f, outward, 0.4f, gold);
            }
            else if (b.Door == DoorKind.Porch)
            {
                // a stone porch with its own pointed doorway and a small slate gable
                var wide = Mathf.Min(2.4f, len * 0.9f);
                var deep = (b.Batter > 0.05f ? b.BatterOut : 0f) + 0.9f;
                var high = 3.1f;
                var mid = foot + Vector3.up * -(p.Floor0 - ground);
                var plank = Surface(StructureLayer.PLANK, stone.Seed + 5f);
                Wall(d, mid - along * (wide * 0.5f) + outward * deep + Vector3.up * -0.5f, along, wide, high + 0.5f + rise, stone, plank,
                    new List<Opening> { new Opening(wide * 0.5f - 0.62f, 0.5f + rise, 1.24f, 2.55f, 0.28f, OpeningKind.Door, (int)b.DoorHead) });
                Wall(d, mid - along * (wide * 0.5f) + Vector3.up * -0.5f, outward, deep, high + 0.5f + rise, stone, stone, new List<Opening>());
                Wall(d, mid + along * (wide * 0.5f) + outward * deep + Vector3.up * -0.5f, -outward, deep, high + 0.5f + rise, stone, stone, new List<Opening>());
                var centre = mid + outward * (deep * 0.5f) + Vector3.up * (high + rise);
                var r = GableRoof(d, centre + outward * 0.05f, outward, deep * 0.5f + 0.05f, wide * 0.5f, 50f, 0.22f, 0.22f, 0.12f, roof, gold, stone, false, true, 0.5f);
                if (b.Finials) Finial(d, centre + outward * (deep * 0.5f + 0.32f) + Vector3.up * (r + 0.02f), outward, 0.5f, gold);
            }
        }

        // A wide flight of steps with solid sloping balustrades and capped newels at the foot.
        private static void GrandStair(StructureMeshData d, Vector3 doorFoot, Vector3 outward, Vector3 along, float rise, StructureSurface stone, StructureSurface gold)
        {
            var count = Mathf.Max(2, (int)Mathf.Ceil(rise / 0.17f));
            var step = rise / count;
            const float TREAD = 0.34f, WIDE = 3.2f;
            Steps(d, doorFoot + Vector3.up * -0.5f, outward, along, WIDE, count, step, TREAD, stone);
            var reach = count * TREAD;
            foreach (var side in new[] { -1f, 1f })
            {
                var o = doorFoot + along * (side * (WIDE * 0.5f + 0.2f) - 0.2f) + Vector3.up * -rise;
                StructureParts.Prism(d, o, outward, along, 0.4f, new[]
                {
                    new Vector2(-0.05f, -0.5f), new Vector2(reach + 0.2f, -0.5f), new Vector2(reach + 0.2f, 0.95f), new Vector2(0.35f, rise + 0.95f), new Vector2(-0.05f, rise + 0.95f),
                }, stone);
                var post = o + outward * (reach + 0.2f) + along * 0.2f;
                StructureParts.Prism(d, post - along * 0.27f, outward, along, 0.54f, new[] { new Vector2(-0.5f, -0.5f), new Vector2(0.04f, -0.5f), new Vector2(0.04f, 1.25f), new Vector2(-0.5f, 1.25f) }, stone);
                StructureParts.Prism(d, post - along * 0.33f, outward, along, 0.66f, new[] { new Vector2(-0.56f, 1.25f), new Vector2(0.1f, 1.25f), new Vector2(0.1f, 1.4f), new Vector2(-0.56f, 1.4f) }, stone);
                StructureParts.Prism(d, post - along * 0.1f, outward, along, 0.2f, new[] { new Vector2(-0.33f, 1.4f), new Vector2(-0.13f, 1.4f), new Vector2(-0.23f, 1.75f) }, gold);
            }
        }

        // A gate passage through a wall block: the same arch at the back, a raised iron portcullis and two open doors.
        private static void Passage(StructureMeshData d, StructurePlan plan, Placed p, int face, Vector2 a, Vector3 along, float len, float doorX, StructureSurface stone)
        {
            // the gate's ironwork and leaves are its part (a Gate socket); the shell has the passage and this back arch
            var b = p.B;
            var o = PassageOpening(b, p, doorX, 0f);
            var wide = o.Wide;
            // the same arch in the back face, with no reveal of its own (the passage's sides are the front one's)
            var n = p.Local.Count;
            var back = (face + 2) % n;
            var ba = p.Local[back];
            Wall(d, p.W3(ba, p.Foot - 0.5f), -along, len, 0.001f, stone, stone, new List<Opening>());
            var backOpen = new Opening(len - doorX - wide * 0.5f, p.Floor0 - (p.Foot - 0.5f), wide, o.High, 0f, OpeningKind.Passage, 1);
            Wall(d, p.W3(ba, p.Foot - 0.5f), -along, len, p.WallTop - (p.Foot - 0.5f), stone, stone, new List<Opening> { backOpen });
        }

        #endregion

        #region Open blocks

        // Porticos (stone arcades with a floor and a balcony over them) and sheds (timber posts under a roof).
        private static void OpenBlock(StructureMeshData d, StructurePlan plan, Placed p, List<Placed> all, int index, StructureSurface stone, StructureSurface timber,
            StructureSurface roof, StructureSurface gold, float seed)
        {
            var b = p.B;
            var n = p.Local.Count;
            var attached = b.Attach == Attach.Face && b.Shape == BlockShape.Box;
            if (b.Lower == WallFinish.Timbered || b.Lower == WallFinish.Plaster)
            {
                // posts and braces
                var top = p.WallTop;
                var xs = new List<float>();
                var bays = Mathf.Max(1, (int)Mathf.Round(b.Width / 2.6f));
                for (var k = 0; k <= bays; k++) xs.Add(-p.Hx + 0.12f + (b.Width - 0.24f) * k / bays);
                foreach (var z in new[] { -p.Hz + 0.12f, p.Hz - 0.12f })
                    foreach (var x in xs)
                    {
                        if (z > 0f && attached) continue;
                        if (z > 0f && x != xs[0] && x != xs[xs.Count - 1]) continue;
                        StructureParts.Beam(d, p.P(x, p.Foot - 0.3f, z) - p.X * 0.0f, p.P(x, top, z), 0.24f, 0.24f, -p.Z, timber, true);
                        if (z < 0f)
                            foreach (var s in new[] { -1f, 1f })
                                if ((s < 0f && x > xs[0]) || (s > 0f && x < xs[xs.Count - 1]))
                                    StructureParts.Beam(d, p.P(x, top - 0.95f, z), p.P(x + s * 0.8f, top - 0.1f, z), 0.16f, 0.12f, -p.Z, timber);
                    }

                StructureParts.Beam(d, p.P(-p.Hx, top - 0.1f, -p.Hz + 0.12f), p.P(p.Hx, top - 0.1f, -p.Hz + 0.12f), 0.24f, 0.26f, -p.Z, timber, true);
                Top(d, plan, all, index, stone, stone, timber, roof, gold, p.Local);
                return;
            }

            // stone arcade: each free face is a wall of arches, with its inner face too
            var foot = p.Foot - (p.Foot <= 0.01f ? 0.5f : 0.1f);
            const float T = 0.5f;
            for (var f = 0; f < n; f++)
            {
                if (attached && f == 2) continue;
                var a = p.Local[f];
                var c = p.Local[(f + 1) % n];
                var len = (c - a).magnitude;
                var along = p.D((c.x - a.x) / len, (c.y - a.y) / len);
                var outward = Vector3.Cross(Vector3.up, along);
                var bays = Mathf.Max(1, (int)Mathf.Round(len / 2.8f));
                var bay = len / bays;
                var arches = new List<Opening>();
                var inner = new List<Opening>();
                var high = Mathf.Min(p.WallTop - p.Floor0 - 0.6f, (bay - 0.6f) * 1.9f);
                for (var k = 0; k < bays; k++)
                {
                    var o = new Opening(k * bay + 0.3f, p.Floor0 - foot, bay - 0.6f, high, T, OpeningKind.Passage, ArcadeHead(b));
                    arches.Add(o);
                    inner.Add(new Opening(len - o.X - o.Wide, o.Y, o.Wide, o.High, 0f, OpeningKind.Passage, o.Arch));
                }

                if (b.GrandStair && b.DoorFace == f) { }   // the flight climbs through the middle arch
                Wall(d, p.W3(a, foot), along, len, p.WallTop - foot, stone, stone, arches);
                Wall(d, p.W3(c, foot) - outward * T, -along, len, p.WallTop - foot, stone, stone, inner);
                if (b.DoorFace == f && b.GrandStair)
                {
                    var rise = p.Floor0 - p.Foot;
                    if (rise > 0.3f) GrandStair(d, p.W3(a, p.Floor0) + along * (len * 0.5f), outward, along, rise, stone, gold);
                }
            }

            // the floor and the ceiling (the balcony's floor above)
            var fp = p.World;
            StructureParts.Ring(d, fp, new[] { new Vector2(0.02f, foot), new Vector2(0.02f, p.Floor0) }, new[] { stone });
            StructureParts.RingTop(d, fp, -T, p.Floor0, stone);
            var under = new List<Vector3>();
            for (var i = fp.Count - 1; i >= 0; i--)
            {
                var q = StructureParts.Offset(fp, i, -T + 0.01f);
                under.Add(new Vector3(q.x, p.WallTop - 0.4f, q.y));
            }

            d.Polygon(under, Vector3.down, Vector3.zero, Vector3.right, Vector3.forward, stone);
            Course(d, fp, p.WallTop - 0.3f, 0.14f, 0.3f, stone);
            Top(d, plan, all, index, stone, stone, timber, roof, gold, p.Local);
        }

        #endregion
    }
}
