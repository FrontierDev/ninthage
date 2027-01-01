using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>The tops of blocks: pitched, hipped and pointed roofs, battlements, balustrades, belvederes, lean-tos, dormers and chimneys.</summary>
    internal static partial class StructureMesher
    {
        private static void Top(StructureMeshData d, StructurePlan plan, List<Placed> all, int index, StructureSurface stone, StructureSurface plaster,
            StructureSurface timber, StructureSurface roof, StructureSurface gold, List<Vector2> fpTop)
        {
            var p = all[index];
            var b = p.B;
            var eave = p.WallTop;
            var tan = Tan(b.Pitch);
            var wooden = b.Upper == WallFinish.Timbered || b.Lower == WallFinish.Timbered || b.Upper == WallFinish.Plaster;
            var boards = wooden ? timber : gold;
            var gableFace = b.Upper == WallFinish.Timbered || b.Upper == WallFinish.Plaster ? plaster : b.Upper == WallFinish.Rubble ? Surface(StructureLayer.STONE, stone.Seed) : stone;
            var top = b.Top;
            if (b.Shape == BlockShape.Polygon && (top == BlockTop.Gable || top == BlockTop.Hip)) top = BlockTop.Spire;

            switch (top)
            {
                case BlockTop.Gable:
                case BlockTop.Hip:
                {
                    float hx = 0f, hz = 0f;
                    foreach (var q in fpTop) { hx = Mathf.Max(hx, Mathf.Abs(q.x)); hz = Mathf.Max(hz, Mathf.Abs(q.y)); }
                    var across = b.RidgeAcross;
                    var ridge = across ? p.Z : p.X;
                    var halfLen = across ? hz : hx;
                    var halfSpan = across ? hx : hz;
                    var centre = p.P(0f, eave, 0f);
                    var attached = b.Attach == Attach.Face && b.Shape == BlockShape.Box;
                    var parent = b.Parent >= 0 ? all[b.Parent] : null;
                    var backGable = !attached || parent == null || p.RidgeTop > parent.RidgeTop - 0.05f;
                    float rise;
                    if (top == BlockTop.Gable)
                    {
                        var feature = b.FeatureGable && across;
                        var startGable = !feature;
                        var endGable = across ? backGable : true;
                        rise = GableRoof(d, centre, ridge, halfLen, halfSpan, b.Pitch, b.Overhang, 0.35f, 0.14f, roof, boards, gableFace, startGable, endGable);
                        if (feature) FeatureGable(d, plan, p, hx, hz, eave, rise, gableFace, timber);
                        var timberGables = b.Upper == WallFinish.Timbered && b.LowerStoreys < b.Storeys;
                        if (timberGables && !feature) GableTimber(d, centre - ridge * halfLen, -ridge, halfSpan, rise, timber);
                        if (timberGables && endGable) GableTimber(d, centre + ridge * halfLen, ridge, halfSpan, rise, timber);
                        if (b.Finials)
                        {
                            Finial(d, centre - ridge * (halfLen + 0.42f) + Vector3.up * (rise + 0.05f), -ridge, 0.6f, gold);
                            if (endGable) Finial(d, centre + ridge * (halfLen + 0.42f) + Vector3.up * (rise + 0.05f), ridge, 0.6f, gold);
                        }
                    }
                    else
                    {
                        rise = halfSpan * tan;
                        var run = Mathf.Max(0f, halfLen - halfSpan);
                        var r0 = centre - ridge * run + Vector3.up * rise;
                        var r1 = centre + ridge * run + Vector3.up * rise;
                        PolyRoof(d, p.WorldOf(fpTop), eave, r0, r1, tan, b.Overhang, 0.45f, roof, boards, b.Finials ? gold : (StructureSurface?)null);
                        if (b.Finials)
                        {
                            Finial(d, r0 + Vector3.up * 0.04f, p.X, 0.55f, gold);
                            if (run > 0.01f) Finial(d, r1 + Vector3.up * 0.04f, p.X, 0.55f, gold);
                        }
                    }

                    if (!across && b.Dormers > 0) Dormers(d, plan, all, index, hx, hz, eave, tan, wooden ? plaster : stone, timber, roof, gold);
                    if (b.Chimneys > 0) Chimneys(d, p, across, halfLen, eave + rise, eave, Surface(StructureLayer.STONE, stone.Seed + 8f));
                    break;
                }
                case BlockTop.Spire:
                {
                    var apex = p.P(0f, eave + Mathf.Min(p.Hx, p.Hz) * tan, 0f);
                    var run = b.Shape == BlockShape.Box ? Mathf.Max(0f, Mathf.Abs(p.Hx - p.Hz)) : 0f;
                    var dir = p.Hx >= p.Hz ? p.X : p.Z;
                    PolyRoof(d, p.WorldOf(fpTop), eave, apex - dir * run, apex + dir * run, tan, b.Overhang, 0.4f, roof, boards, b.Finials ? gold : (StructureSurface?)null);
                    if (b.Finials) Finial(d, apex + Vector3.up * 0.04f, p.X, 0.8f, gold);
                    break;
                }
                case BlockTop.Battlement:
                    Battlement(d, p, stone, gold);
                    if (b.Spire)
                    {
                        var inner = new List<Vector2>();
                        for (var i = 0; i < p.World.Count; i++) inner.Add(StructureParts.Offset(p.World, i, -0.35f));
                        var h = Mathf.Min(p.Hx, p.Hz) - 0.35f;
                        var t = Tan(Mathf.Max(b.Pitch, 58f));
                        var apex = p.P(0f, eave + 0.2f + h * t, 0f);
                        var run = b.Shape == BlockShape.Box ? Mathf.Abs(p.Hx - p.Hz) : 0f;
                        var dir = p.Hx >= p.Hz ? p.X : p.Z;
                        PolyRoof(d, inner, eave + 0.2f, apex - dir * run, apex + dir * run, t, 0.12f, 0.3f, roof, gold, (StructureSurface?)null);
                        if (b.Finials) Finial(d, apex + Vector3.up * 0.04f, p.X, 0.7f, gold);
                    }
                    break;
                case BlockTop.Balustrade:
                    StructureParts.RingTop(d, p.World, 0f, eave, stone);
                    Balustrade(d, p, eave, stone, gold);
                    break;
                case BlockTop.Belvedere:
                    Battlement(d, p, stone, gold);
                    Belvedere(d, p, eave + 0.2f, timber, roof, gold);
                    break;
                case BlockTop.LeanTo:
                    LeanTo(d, p, eave, tan, roof, timber, b.Open ? (StructureSurface?)null : gableFace);
                    break;
                default:
                    StructureParts.RingTop(d, p.World, 0f, eave, stone);
                    break;
            }
        }

        /// <summary>
        /// A roof over a convex footprint (world x-z, at eave height) rising to a ridge from r0 to r1, or to a point when they meet. Faces
        /// along the ridge are trapezoids, the rest triangles. The eaves kick out flatter by overhang; ribs (if given) run up every hip.
        /// </summary>
        private static void PolyRoof(StructureMeshData d, List<Vector2> fp, float eave, Vector3 r0, Vector3 r1, float tan, float overhang, float kick,
            StructureSurface roof, StructureSurface boards, StructureSurface? ribs)
        {
            var n = fp.Count;
            var up = Vector3.up;
            var drop = overhang * tan * kick;
            var ring = new Vector3[n];
            var outer = new Vector3[n];
            for (var i = 0; i < n; i++)
            {
                ring[i] = new Vector3(fp[i].x, eave, fp[i].y);
                var o = StructureParts.Offset(fp, i, overhang);
                outer[i] = new Vector3(o.x, eave - drop, o.y);
            }

            var point = (r1 - r0).sqrMagnitude < 1e-6f;
            var rd = point ? Vector3.zero : (r1 - r0).normalized;
            Vector3 Nearest(Vector3 q) => (q - r0).sqrMagnitude <= (q - r1).sqrMagnitude ? r0 : r1;
            var t = new Vector3(0f, -0.14f, 0f);
            for (var i = 0; i < n; i++)
            {
                var j = (i + 1) % n;
                Vector3 a = ring[i], c = ring[j];
                var dir = (c - a).normalized;
                var outward = Vector3.Cross(up, dir);
                List<Vector3> face;
                if (point) face = new List<Vector3> { a, c, r0 };
                else
                {
                    var dot = Vector3.Dot(dir, rd);
                    if (Mathf.Abs(dot) > 0.7f) face = dot > 0f ? new List<Vector3> { a, c, r1, r0 } : new List<Vector3> { a, c, r0, r1 };
                    else face = new List<Vector3> { a, c, Nearest((a + c) * 0.5f) };
                }

                var toTop = face[2] - a;
                var slope = (toTop - dir * Vector3.Dot(toTop, dir)).normalized;
                d.Polygon(face, Vector3.Cross(slope, dir), a, dir, slope, roof);
                Vector3 oa = outer[i], oc = outer[j];
                var toWall = a - oa;
                var slope2 = (toWall - dir * Vector3.Dot(toWall, dir)).normalized;
                d.Polygon(new[] { oa, oc, c, a }, Vector3.Cross(slope2, dir), oa, dir, slope2, roof);
                d.Polygon(new[] { oa, oc, oc + t, oa + t }, outward, oa, dir, up, boards, 0.6f);
                d.Polygon(new[] { oa + t, oc + t, c + t, a + t }, -up, oa, dir, outward, boards, 0.5f);
            }

            if (ribs == null) return;
            var rib = ribs.Value;
            for (var i = 0; i < n; i++)
            {
                var hip = Nearest(ring[i]);
                var facing = (new Vector3(ring[i].x, 0f, ring[i].z) - new Vector3((r0.x + r1.x) * 0.5f, 0f, (r0.z + r1.z) * 0.5f)).normalized + up;
                StructureParts.Beam(d, outer[i] + up * 0.02f, ring[i] + up * 0.02f, 0.13f, 0.08f, facing, rib);
                StructureParts.Beam(d, ring[i] + up * 0.02f, hip + up * 0.02f, 0.13f, 0.08f, facing, rib);
            }

            if (!point) StructureParts.Beam(d, r0 + up * 0.02f, r1 + up * 0.02f, 0.16f, 0.08f, up, rib);
        }

        // The front gable of a cross wing, with a group of three tall lancets in its middle.
        private static void FeatureGable(StructureMeshData d, StructurePlan plan, Placed p, float hx, float hz, float eave, float rise, StructureSurface face, StructureSurface timber)
        {
            var wc = Mathf.Min(2.4f, hx * 1.3f);
            var hc = rise * (1f - wc / (2f * hx));
            // the windows stand clear of a door hood below the gable
            var sill = 0.35f;
            if (p.B.Door == DoorKind.Hood && p.B.DoorFace == 0) sill = Mathf.Max(sill, p.Floor0 + Mathf.Clamp(p.WallTop - p.Floor0 - 0.2f, 2.75f, 3.05f) + 1.3f - eave);
            Vector3 G(float x, float y) => p.P(x, eave + y, -hz);
            var n = -p.Z;
            var uvo = new Vector3(G(0f, 0f).x, 0f, G(0f, 0f).z);
            var ok = hc - sill > 1.05f;
            if (!ok)
            {
                d.Polygon(new[] { G(-hx, 0f), G(hx, 0f), G(0f, rise) }, n, uvo, p.X, Vector3.up, face);
                return;
            }

            d.Polygon(new[] { G(-hx, 0f), G(-wc * 0.5f, 0f), G(-wc * 0.5f, hc) }, n, uvo, p.X, Vector3.up, face);
            d.Polygon(new[] { G(wc * 0.5f, 0f), G(hx, 0f), G(wc * 0.5f, hc) }, n, uvo, p.X, Vector3.up, face);
            d.Polygon(new[] { G(-wc * 0.5f, hc), G(wc * 0.5f, hc), G(0f, rise) }, n, uvo, p.X, Vector3.up, face);
            var win = new List<Opening>();
            Lancets(win, wc * 0.5f, sill, WindowForm.Triple, Mathf.Min(hc - sill - 0.25f, 2.3f), 0.25f, (int)(p.B.UpperDiffers ? p.B.UpperHead : p.B.WindowHead), p.B.WindowWidth, p.B.Frame);
            Wall(d, G(-wc * 0.5f, 0f), p.X, wc, hc, face, timber, win);
            if (p.B.Upper == WallFinish.Timbered) CarvedBraces(d, G, n, hx, rise, wc, hc, timber);
        }

        // The carved timber in a feature gable's apex: a king post from the windows' head to the ridge, and on each side two curved
        // braces branching from it up to the rafters, like the limbs of a tree.
        private static void CarvedBraces(StructureMeshData d, System.Func<float, float, Vector3> g, Vector3 n, float hx, float rise, float wc, float hc, StructureSurface timber)
        {
            const float B = 0.16f, D = 0.08f;
            var lift = n * 0.005f;
            StructureParts.Beam(d, g(-wc * 0.5f - 0.1f, hc + 0.08f) + lift, g(wc * 0.5f + 0.1f, hc + 0.08f) + lift, 0.18f, D, n, timber);
            StructureParts.Beam(d, g(0f, hc + 0.1f) + lift, g(0f, rise - 0.25f) + lift, 0.2f, D, n, timber);
            var span = rise - hc;
            if (span < 1.2f) return;
            foreach (var side in new[] { -1f, 1f })
                foreach (var (from, to) in new[] { (0.12f, 0.45f), (0.42f, 0.75f) })
                {
                    var y0 = hc + span * from;
                    var y2 = hc + span * to;
                    var x2 = side * (hx * (1f - y2 / rise) - 0.22f);
                    if (Mathf.Abs(x2) < 0.35f) continue;
                    var c = new Vector2(side * 0.15f, y2 - 0.1f * span);
                    var prev = new Vector2(side * 0.08f, y0);
                    const int STEPS = 5;
                    for (var k = 1; k <= STEPS; k++)
                    {
                        var u = k / (float)STEPS;
                        var a = new Vector2(side * 0.08f, y0);
                        var q = (1 - u) * (1 - u) * a + 2f * u * (1 - u) * c + u * u * new Vector2(x2, y2);
                        StructureParts.Beam(d, g(prev.x, prev.y) + lift, g(q.x, q.y) + lift, B, D, n, timber);
                        prev = q;
                    }
                }
        }

        // A corbelled parapet round the block's top, a gold line, the walk, and capped merlons (only on the front of a curtain wall).
        private static void Battlement(StructureMeshData d, Placed p, StructureSurface stone, StructureSurface gold)
        {
            var b = p.B;
            var top = p.WallTop;
            var fp = p.World;
            var n = fp.Count;
            var isWall = b.Shape == BlockShape.Box && b.Depth < 3.2f && b.Width > 5f && b.Attach != Attach.Face;
            var hidden = b.Attach == Attach.Face && b.Shape == BlockShape.Box;
            StructureParts.Ring(d, fp, new[]
            {
                new Vector2(0f, top - 0.2f), new Vector2(CORBEL_OUT, top), new Vector2(CORBEL_OUT, top + PARAPET_HIGH), new Vector2(-0.12f, top + PARAPET_HIGH), new Vector2(-0.12f, top + 0.2f),
            }, new[] { stone, stone, stone, stone });
            StructureParts.Ring(d, fp, new[]
            {
                new Vector2(CORBEL_OUT - 0.01f, top + 0.08f), new Vector2(CORBEL_OUT + 0.04f, top + 0.08f), new Vector2(CORBEL_OUT + 0.04f, top + 0.2f), new Vector2(CORBEL_OUT - 0.01f, top + 0.2f),
            }, new[] { gold, gold, gold });
            StructureParts.RingTop(d, fp, -0.12f, top + 0.2f, stone);
            for (var i = 0; i < n; i++)
            {
                if (hidden && i == 2) continue;
                var a = fp[i];
                var c = fp[(i + 1) % n];
                var len = (c - a).magnitude;
                var along = Flat((c - a) / len);
                var outward = Vector3.Cross(Vector3.up, along);
                var corbels = Mathf.Max(1, (int)Mathf.Round(len / 1.05f));
                for (var k = 0; k < corbels; k++) Corbel(d, Flat(a) + along * (len * (k + 0.5f) / corbels - 0.13f), outward, along, 0.26f, top, stone);
                if (isWall && i != 0) continue;
                var oa = StructureParts.Offset(fp, i, CORBEL_OUT);
                var oc = StructureParts.Offset(fp, (i + 1) % n, CORBEL_OUT);
                var olen = (oc - oa).magnitude;
                var count = Mathf.Max(1, (int)Mathf.Round(olen / 1.6f));
                for (var k = 0; k < count; k++)
                {
                    var wide = Mathf.Min(0.75f, olen / count * 0.5f);
                    Merlon(d, Flat(oa) + along * (olen * (k + 0.5f) / count - wide * 0.5f), outward, along, wide, 0.5f, top + PARAPET_HIGH, MERLON_HIGH, stone);
                }
            }
        }

        // A stone balustrade along the top's edge: a base, square balusters, a rail, and newels at a box's corners.
        private static void Balustrade(StructureMeshData d, Placed p, float y, StructureSurface stone, StructureSurface gold)
        {
            var b = p.B;
            var fp = p.World;
            var n = fp.Count;
            var hidden = b.Attach == Attach.Face && b.Shape == BlockShape.Box;
            for (var i = 0; i < n; i++)
            {
                if (hidden && i == 2) continue;
                var a = fp[i];
                var c = fp[(i + 1) % n];
                var len = (c - a).magnitude;
                var along = Flat((c - a) / len);
                var outward = Vector3.Cross(Vector3.up, along);
                var o = Flat(a, 0f);
                StructureParts.Prism(d, o, outward, along, len, new[] { new Vector2(0.04f, y), new Vector2(-0.32f, y), new Vector2(-0.32f, y + 0.16f), new Vector2(0.04f, y + 0.16f) }, stone);
                var count = Mathf.Max(2, (int)Mathf.Floor(len / 0.3f));
                for (var k = 0; k < count; k++)
                {
                    var x = len * (k + 0.5f) / count;
                    if (x < 0.3f || x > len - 0.3f) continue;
                    StructureParts.Prism(d, o + along * (x - 0.055f), outward, along, 0.11f, new[] { new Vector2(-0.09f, y + 0.16f), new Vector2(-0.2f, y + 0.16f), new Vector2(-0.2f, y + 0.78f), new Vector2(-0.09f, y + 0.78f) }, stone, false, false);
                }

                StructureParts.Prism(d, o, outward, along, len, new[] { new Vector2(0.03f, y + 0.78f), new Vector2(-0.33f, y + 0.78f), new Vector2(-0.33f, y + 0.92f), new Vector2(0.03f, y + 0.92f) }, stone);
                // a newel at the start of every face, with a gold point
                StructureParts.Prism(d, o - along * 0.02f, outward, along, 0.38f, new[] { new Vector2(0.04f, y), new Vector2(-0.36f, y), new Vector2(-0.36f, y + 1.05f), new Vector2(0.04f, y + 1.05f) }, stone);
                StructureParts.Prism(d, o + along * 0.11f, outward, along, 0.14f, new[] { new Vector2(-0.09f, y + 1.05f), new Vector2(-0.23f, y + 1.05f), new Vector2(-0.16f, y + 1.32f) }, gold);
            }
        }

        // An open timber pavilion on a tower's walk: posts, arched braces, a pyramid roof with a small gable over each face.
        private static void Belvedere(StructureMeshData d, Placed p, float walk, StructureSurface timber, StructureSurface roof, StructureSurface gold)
        {
            var b = p.B;
            var inset = 0.55f;
            var fp = new List<Vector2>();
            for (var i = 0; i < p.World.Count; i++) fp.Add(StructureParts.Offset(p.World, i, -inset));
            var n = fp.Count;
            var h = 2.7f;
            var eave = walk + h;
            var posts = new List<Vector3>();
            for (var i = 0; i < n; i++)
            {
                var a = fp[i];
                var c = fp[(i + 1) % n];
                posts.Add(Flat(a, walk));
                if ((c - a).magnitude > 3.4f) posts.Add(Flat((a + c) * 0.5f, walk));
            }

            var centre = new Vector3(p.O.x, walk, p.O.z);
            for (var i = 0; i < posts.Count; i++)
            {
                var q = posts[i];
                var q2 = posts[(i + 1) % posts.Count];
                var facing = (q - centre).normalized;
                StructureParts.Beam(d, q + Vector3.up * -0.05f, q + Vector3.up * h, 0.24f, 0.24f, facing, timber, true);
                var along = (q2 - q).normalized;
                var outward = Vector3.Cross(Vector3.up, along);
                StructureParts.Beam(d, q + Vector3.up * (h - 0.12f), q2 + Vector3.up * (h - 0.12f), 0.24f, 0.26f, outward, timber, true);
                var span = (q2 - q).magnitude;
                var reach = Mathf.Min(0.8f, span * 0.3f);
                StructureParts.Beam(d, q + along * 0.1f + Vector3.up * (h - 1.0f), q + along * reach + Vector3.up * (h - 0.2f), 0.16f, 0.14f, outward, timber);
                StructureParts.Beam(d, q2 - along * 0.1f + Vector3.up * (h - 1.0f), q2 - along * reach + Vector3.up * (h - 0.2f), 0.16f, 0.14f, outward, timber);
                StructureParts.Beam(d, q + Vector3.up * 0.95f, q2 + Vector3.up * 0.95f, 0.12f, 0.12f, outward, timber);
            }

            var half = Mathf.Min(p.Hx, p.Hz) - inset;
            var pitch = Mathf.Clamp(b.Pitch, 30f, 45f);
            var tan = Tan(pitch);
            var run = b.Shape == BlockShape.Box ? Mathf.Abs(p.Hx - p.Hz) : 0f;
            var dir = p.Hx >= p.Hz ? p.X : p.Z;
            var apex = new Vector3(p.O.x, eave + half * tan, p.O.z);
            PolyRoof(d, fp, eave, apex - dir * run, apex + dir * run, tan, 0.6f, 0.5f, roof, gold, gold);
            Finial(d, apex + Vector3.up * 0.05f, p.X, 0.9f, gold);
            var boards = Surface(StructureLayer.PLANK, timber.Seed + 1f);
            for (var i = 0; i < n; i++)
            {
                var a = fp[i];
                var c = fp[(i + 1) % n];
                var len = (c - a).magnitude;
                if (len < 1.6f) continue;
                var along = Flat((c - a) / len);
                var outward = Vector3.Cross(Vector3.up, along);
                var hs = Mathf.Min(1.1f, len * 0.3f);
                var buried = hs / tan + 0.1f;
                var mid = Flat((a + c) * 0.5f, eave) + outward * ((0.45f - buried) * 0.5f);
                var gr = GableRoof(d, mid, outward, (0.45f + buried) * 0.5f, hs, 48f, 0.12f, 0.12f, 0.1f, roof, gold, boards, false, true);
                Finial(d, Flat((a + c) * 0.5f, eave + gr + 0.03f) + outward * 0.6f, outward, 0.45f, gold);
            }
        }

        // A single slope from the block's back (against its parent) down over the front, with side boards; gable walls if not open.
        private static void LeanTo(StructureMeshData d, Placed p, float eave, float tan, StructureSurface roof, StructureSurface boards, StructureSurface? sides)
        {
            var b = p.B;
            var oh = b.Overhang;
            var hx = p.Hx;
            var hz = p.Hz;
            var hi = eave + 2f * hz * tan;
            Vector3 A = p.P(-hx - oh, eave - oh * tan, -hz - oh), B = p.P(hx + oh, eave - oh * tan, -hz - oh), C = p.P(hx + oh, hi, hz), D = p.P(-hx - oh, hi, hz);
            var slope = (D - A).normalized;
            d.Polygon(new[] { A, B, C, D }, Vector3.Cross(slope, p.X), A, p.X, slope, roof);
            var t = new Vector3(0f, -0.12f, 0f);
            d.Polygon(new[] { A + t, B + t, C + t, D + t }, -Vector3.Cross(slope, p.X), A, p.X, slope, boards, 0.5f);
            d.Polygon(new[] { A, B, B + t, A + t }, -p.Z, A, p.X, Vector3.up, boards, 0.6f);
            d.Polygon(new[] { A, D, D + t, A + t }, -p.X, A, slope, Vector3.up, boards, 0.6f);
            d.Polygon(new[] { B, C, C + t, B + t }, p.X, B, slope, Vector3.up, boards, 0.6f);
            if (sides == null) return;
            var side = sides.Value;
            var uvo = new Vector3(p.O.x, 0f, p.O.z);
            d.Polygon(new[] { p.P(-hx, eave, -hz), p.P(-hx, eave, hz), p.P(-hx, hi - 0.02f, hz) }, -p.X, uvo, p.Z, Vector3.up, side);
            d.Polygon(new[] { p.P(hx, eave, -hz), p.P(hx, hi - 0.02f, hz), p.P(hx, eave, hz) }, p.X, uvo, p.Z, Vector3.up, side);
        }

        // Dormers on the front slope, evenly over the stretches of the face no block stands in front of.
        private static void Dormers(StructureMeshData d, StructurePlan plan, List<Placed> all, int index, float hx, float hz, float eave, float tan,
            StructureSurface wall, StructureSurface timber, StructureSurface roof, StructureSurface gold)
        {
            var p = all[index];
            var b = p.B;
            var zones = ChildZones(plan, all, index, 0, 2f * p.Hx);
            var spots = new List<float>();
            var count = b.Dormers;
            for (var tries = count; tries <= count * 3 && spots.Count < count; tries++)
            {
                spots.Clear();
                for (var i = 0; i < tries && spots.Count < count; i++)
                {
                    var x = -hx + 2f * hx * (i + 1) / (tries + 1);
                    var u = x + p.Hx;
                    var free = u > 1.3f && u < 2f * p.Hx - 1.3f;
                    foreach (var z in zones)
                        if (u > z.x - 1.2f && u < z.y + 1.2f && z.z > eave) free = false;
                    if (free) spots.Add(x);
                }
            }

            // Eldani dormers are big: a tall lancet under a steep gable with gold bargeboards
            const float S = 1.35f;
            const float DW = 1.3f * S, DH = 1.9f * S, DD = 1.2f * S;
            foreach (var x in spots)
            {
                var z = -hz + 0.9f;
                var baseY = eave + 0.9f * tan;
                // a part: the foot of its front wall's middle, facing out of the roof
                d.Sockets.Add(new StructureSocket
                {
                    Kind = StructurePartKind.Dormer, Position = p.P(x, baseY - 0.6f * S, z), Forward = -p.Z, Width = DW, Height = DH, Depth = DD,
                    Shape = b.UpperDiffers ? b.UpperHead : b.WindowHead, Gold = b.Finials, Seed = wall.Seed, Wooden = wall.Layer == StructureLayer.PLASTER, Roof = roof.Layer,
                });
            }
        }

        // Capped stone chimneys near the ridge's ends.
        private static void Chimneys(StructureMeshData d, Placed p, bool across, float halfLen, float ridgeY, float eave, StructureSurface chim)
        {
            var count = Mathf.Min(2, p.B.Chimneys);
            for (var k = 0; k < count; k++)
            {
                var end = k == 0 ? 1f : -1f;
                var along = end * (halfLen - 1.0f);
                const float OFF = 0.6f;
                var cx = across ? OFF : along;
                var cz = across ? along : OFF;
                var foot = eave - 1f;
                // a part: the stack stands on the middle of its foot, inside the roof
                d.Sockets.Add(new StructureSocket { Kind = StructurePartKind.Chimney, Position = p.P(cx, foot, cz), Forward = -p.Z, Width = 0.9f, Height = ridgeY + 1.2f - foot, Seed = chim.Seed });
            }
        }
    }
}
