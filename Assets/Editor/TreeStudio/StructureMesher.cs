using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>Builds a building's block-out mesh from a plan: walls with recessed openings, roofs, trim. No detail the shader draws.</summary>
    internal static partial class StructureMesher
    {
        internal enum OpeningKind { Window, Door, Blind, Passage, Hole }   // Hole: an empty opening right through (a ruin's window)

        /// <summary>A hole or recess in a wall, in the wall's own metres from its bottom left corner. High is to the top of the arch.</summary>
        internal readonly struct Opening
        {
            internal readonly float X, Y, Wide, High, Deep;
            internal readonly OpeningKind Kind;
            internal readonly int Arch;              // the head's shape: a WindowShape
            internal readonly bool Gold;             // the recess is lined with gold trim (blind arcades)
            internal readonly WindowFrame Frame;     // what dresses it on the wall's face

            internal Opening(float x, float y, float wide, float high, float deep, OpeningKind kind, int arch = 0, bool gold = false, WindowFrame frame = WindowFrame.None)
            {
                X = x; Y = y; Wide = wide; High = high; Deep = deep; Kind = kind; Arch = arch; Gold = gold; Frame = frame;
            }

            internal bool IsDoor => Kind == OpeningKind.Door;
        }

        internal static float Tan(float degrees) => Mathf.Sin(degrees * Mathf.Deg2Rad) / Mathf.Cos(degrees * Mathf.Deg2Rad);

        internal static StructureSurface Surface(int layer, float seed) => StructureSurface.Of(layer, seed);

        #region Walls

        /// <summary>
        /// An upright wall of width w and height h whose bottom left corner (seen from outside) is origin, running along the unit vector
        /// along. Its units are measured from the world's floor, so courses meet those of the next wall. Openings are cut into it; arched
        /// ones leave the corners above the arch filled.
        /// </summary>
        internal static void Wall(StructureMeshData d, Vector3 origin, Vector3 along, float w, float h, StructureSurface s, StructureSurface inside, List<Opening> openings)
        {
            var up = Vector3.up;
            var normal = Vector3.Cross(up, along).normalized;
            var uvOrigin = new Vector3(origin.x, 0f, origin.z);
            Vector3 At(float x, float y) => origin + along * x + up * y;
            void Piece(float x0, float x1, float y0, float y1)
            {
                if (x1 - x0 < 1e-4f || y1 - y0 < 1e-4f) return;
                d.Polygon(new[] { At(x0, y0), At(x1, y0), At(x1, y1), At(x0, y1) }, normal, uvOrigin, along, up, s);
            }

            var cuts = new SortedSet<float> { 0f, w };
            foreach (var o in openings)
            {
                cuts.Add(o.X);
                cuts.Add(o.X + o.Wide);
            }

            var xs = new List<float>(cuts);
            for (var i = 0; i + 1 < xs.Count; i++)
            {
                float x0 = xs[i], x1 = xs[i + 1], mid = 0.5f * (x0 + x1);
                var spans = new List<Opening>();
                foreach (var o in openings)
                    if (mid > o.X && mid < o.X + o.Wide) spans.Add(o);
                spans.Sort((a, b) => a.Y.CompareTo(b.Y));
                var y = 0f;
                foreach (var o in spans)
                {
                    Piece(x0, x1, y, o.Y);
                    y = Mathf.Max(y, o.Y + o.High);   // openings that overlap leave no wall between them
                }

                Piece(x0, x1, y, h);
            }

            foreach (var o in openings) Reveal(d, origin, along, normal, o, s, inside, uvOrigin);
        }

        /// <summary>
        /// The right half of an opening's outline, from the sill up to the top, as (offset from the opening's middle, height above its
        /// sill), for a half width hw and a height h. Heads that end on the middle line close there; others close with a flat top.
        /// </summary>
        internal static List<Vector2> RightHalf(int shape, float hw, float h)
        {
            var pts = new List<Vector2>();
            const int N = 6;
            switch ((WindowShape)shape)
            {
                case WindowShape.Pointed:
                case WindowShape.Round:
                case WindowShape.Segmental:
                case WindowShape.Triangle:
                case WindowShape.Ogee:
                {
                    var w = (WindowShape)shape;
                    var rise = w == WindowShape.Pointed ? hw * 1.732f : w == WindowShape.Round ? hw : w == WindowShape.Segmental ? hw * 0.42f
                        : w == WindowShape.Triangle ? hw * 1.1f : hw * 1.6f;
                    var squash = rise > h * 0.62f ? h * 0.62f / rise : 1f;
                    var spring = h - rise * squash;
                    pts.Add(new Vector2(hw, 0f));
                    pts.Add(new Vector2(hw, spring));
                    var segR = (hw * hw + rise * rise) / (2f * rise);
                    for (var i = 1; i <= N; i++)
                    {
                        var t = i / (float)N;
                        float x, y;
                        switch (w)
                        {
                            case WindowShape.Pointed:
                                var ang = t * Mathf.PI / 3f;                      // an equilateral arch: arcs of radius 2hw
                                x = -hw + 2f * hw * Mathf.Cos(ang); y = 2f * hw * Mathf.Sin(ang); break;
                            case WindowShape.Round:
                                x = hw * Mathf.Cos(t * Mathf.PI * 0.5f); y = hw * Mathf.Sin(t * Mathf.PI * 0.5f); break;
                            case WindowShape.Segmental:
                                x = hw * (1f - t); y = rise - segR + Mathf.Sqrt(Mathf.Max(0f, segR * segR - x * x)); break;
                            case WindowShape.Triangle:
                                x = hw * (1f - t); y = rise * t; break;
                            default:                                                // ogee: out, then in, to a point
                                x = hw * (0.5f + 0.5f * Mathf.Cos(Mathf.PI * t)); y = rise * t; break;
                        }

                        pts.Add(new Vector2(Mathf.Max(0f, x), spring + y * squash));
                    }

                    break;
                }
                case WindowShape.Horseshoe:
                {
                    var jamb = hw / 1.18f;
                    var r = hw;
                    var cy = Mathf.Max(h - r, Mathf.Sqrt(r * r - jamb * jamb) + 0.05f);
                    var yj = cy - Mathf.Sqrt(r * r - jamb * jamb);
                    var a0 = Mathf.Atan2(yj - cy, jamb);
                    pts.Add(new Vector2(jamb, 0f));
                    pts.Add(new Vector2(jamb, yj));
                    for (var i = 1; i <= N + 2; i++)
                    {
                        var ang = a0 + (Mathf.PI * 0.5f - a0) * i / (N + 2);
                        pts.Add(new Vector2(Mathf.Max(0f, r * Mathf.Cos(ang)), Mathf.Min(h, cy + r * Mathf.Sin(ang))));
                    }

                    break;
                }
                case WindowShape.Stepped:
                {
                    var rise = Mathf.Min(h * 0.5f, hw * 1.6f);
                    var spring = h - rise;
                    pts.Add(new Vector2(hw, 0f));
                    pts.Add(new Vector2(hw, spring));
                    const int STEPS = 4;
                    for (var k = 1; k <= STEPS; k++)
                    {
                        var x = hw * (1f - 0.8f * k / STEPS);
                        pts.Add(new Vector2(x, spring + rise * (k - 1) / STEPS));
                        pts.Add(new Vector2(x, spring + rise * k / STEPS));
                    }

                    break;
                }
                case WindowShape.Tapered:
                    pts.Add(new Vector2(hw, 0f));
                    pts.Add(new Vector2(hw * 0.72f, h));
                    break;
                case WindowShape.Shouldered:
                {
                    var c = Mathf.Min(hw * 0.45f, h * 0.2f);
                    pts.Add(new Vector2(hw, 0f));
                    pts.Add(new Vector2(hw, h - c));
                    for (var i = 1; i <= 4; i++)
                    {
                        var ang = -Mathf.PI * 0.5f - Mathf.PI * 0.5f * i / 4f;
                        pts.Add(new Vector2(hw + c * Mathf.Cos(ang), h + c * Mathf.Sin(ang)));
                    }

                    break;
                }
                case WindowShape.Circle:
                {
                    // a round window sits at the top of its height, where the head of a tall window would be
                    var r = Mathf.Min(hw, h * 0.5f);
                    var low = h - 2f * r;
                    for (var i = 0; i <= 2 * N; i++)
                    {
                        var ang = -Mathf.PI * 0.5f + Mathf.PI * i / (2 * N);
                        pts.Add(new Vector2(i == 0 || i == 2 * N ? 0f : Mathf.Max(0f, r * Mathf.Cos(ang)), low + r + r * Mathf.Sin(ang)));
                    }

                    break;
                }
                case WindowShape.Lozenge:
                    pts.Add(new Vector2(0f, 0f));
                    pts.Add(new Vector2(hw, h * 0.5f));
                    pts.Add(new Vector2(0f, h));
                    break;
                case WindowShape.Leaf:
                    for (var i = 0; i <= 2 * N; i++)
                    {
                        var t = i / (2f * N);
                        pts.Add(new Vector2(i == 2 * N ? 0f : hw * Mathf.Pow(Mathf.Max(0f, Mathf.Sin(Mathf.PI * t)), 0.7f), h * t));
                    }

                    break;
                default:
                    pts.Add(new Vector2(hw, 0f));
                    pts.Add(new Vector2(hw, h));
                    break;
            }

            // drop repeated points
            for (var i = pts.Count - 1; i > 0; i--)
                if ((pts[i] - pts[i - 1]).magnitude < 1e-4f) pts.RemoveAt(i);
            return pts;
        }

        // Whether a head has a flat bottom a sill can sit under.
        private static bool HasSill(int shape) => shape != (int)WindowShape.Circle && shape != (int)WindowShape.Lozenge && shape != (int)WindowShape.Leaf;

        // The whole outline of an opening in the wall's (x, y), running round it with its inside on the left: along the sill, up the
        // right side, over the head and down the left.
        private static List<Vector2> Outline(Opening o, List<Vector2> right)
        {
            var cx = o.X + o.Wide * 0.5f;
            var list = new List<Vector2>();
            void Add(Vector2 q)
            {
                if (list.Count == 0 || (q - list[list.Count - 1]).magnitude > 1e-4f) list.Add(q);
            }

            Add(new Vector2(cx - right[0].x, o.Y + right[0].y));
            foreach (var q in right) Add(new Vector2(cx + q.x, o.Y + q.y));
            for (var i = right.Count - 1; i >= 0; i--) Add(new Vector2(cx - right[i].x, o.Y + right[i].y));
            if (list.Count > 1 && (list[list.Count - 1] - list[0]).magnitude < 1e-4f) list.RemoveAt(list.Count - 1);
            return list;
        }

        // The recess of one opening: the wall filled in round its head (between its outline and the cut), a back (glass, a door, the wall
        // itself for a blind arch, nothing for a passage), its sides, a sill or lintel, and its frame.
        private static void Reveal(StructureMeshData d, Vector3 origin, Vector3 along, Vector3 normal, Opening o, StructureSurface s, StructureSurface inside, Vector3 uvOrigin,
            bool dressingOnly = false)
        {
            var up = Vector3.up;
            Vector3 At(Vector2 p, float deep) => origin + along * p.x + up * p.y - normal * deep;
            var right = RightHalf(o.Arch, o.Wide * 0.5f, o.High);
            var outline = Outline(o, right);
            var cx = o.X + o.Wide * 0.5f;
            Vector2 R(int i) => new Vector2(cx + right[i].x, o.Y + right[i].y);
            Vector2 L(int i) => new Vector2(cx - right[i].x, o.Y + right[i].y);

            // the wall between the cut's sides and the outline, in level strips, both halves
            for (var i = 0; i + 1 < right.Count && !dressingOnly; i++)
            {
                Vector2 p0 = R(i), p1 = R(i + 1);
                if (p1.y - p0.y < 1e-4f) continue;
                var edge = o.X + o.Wide;
                if (edge - p0.x > 1e-4f || edge - p1.x > 1e-4f)
                    d.Polygon(new[] { At(p0, 0f), At(new Vector2(edge, p0.y), 0f), At(new Vector2(edge, p1.y), 0f), At(p1, 0f) }, normal, uvOrigin, along, up, s);
                Vector2 q0 = L(i), q1 = L(i + 1);
                if (q0.x - o.X > 1e-4f || q1.x - o.X > 1e-4f)
                    d.Polygon(new[] { At(new Vector2(o.X, q0.y), 0f), At(q0, 0f), At(q1, 0f), At(new Vector2(o.X, q1.y), 0f) }, normal, uvOrigin, along, up, s);
            }

            if (right[0].y > 1e-4f && !dressingOnly)
                d.Polygon(new[] { At(new Vector2(o.X, o.Y), 0f), At(new Vector2(o.X + o.Wide, o.Y), 0f), At(new Vector2(o.X + o.Wide, o.Y + right[0].y), 0f), At(new Vector2(o.X, o.Y + right[0].y), 0f) },
                    normal, uvOrigin, along, up, s);

            var last = right[right.Count - 1];
            if (last.y < o.High - 1e-4f && !dressingOnly)
                d.Polygon(new[] { At(new Vector2(o.X, o.Y + last.y), 0f), At(new Vector2(o.X + o.Wide, o.Y + last.y), 0f), At(new Vector2(o.X + o.Wide, o.Y + o.High), 0f), At(new Vector2(o.X, o.Y + o.High), 0f) },
                    normal, uvOrigin, along, up, s);

            if (o.Deep < 1e-3f) return;
            var lining = o.Gold ? Surface(StructureLayer.TRIM, s.Seed) : s;
            var fitted = o.Kind == OpeningKind.Window || o.Kind == OpeningKind.Door || o.Kind == OpeningKind.Passage;
            if (!dressingOnly)
                for (var i = 0; i < outline.Count; i++)
                {
                    var p = outline[i];
                    var q = outline[(i + 1) % outline.Count];
                    var e = q - p;
                    if (e.magnitude < 1e-4f) continue;
                    if (o.Kind == OpeningKind.Passage && i == 0 && HasSill(o.Arch)) continue;   // no sill under a passage
                    var faceNormal = along * (-e.y) + up * e.x;
                    var edge = (along * e.x + up * e.y).normalized;
                    d.Polygon(new[] { At(p, 0f), At(q, 0f), At(q, o.Deep), At(p, o.Deep) }, faceNormal, At(p, 0f), -normal, edge, lining, 0.6f);
                }

            // a shell leaves its windows, doors and gates empty and marks where their parts go
            if (fitted && d.Shell)
            {
                d.Sockets.Add(new StructureSocket
                {
                    Kind = o.Kind == OpeningKind.Window ? StructurePartKind.Window : o.Kind == OpeningKind.Door ? StructurePartKind.Door : StructurePartKind.Gate,
                    Position = At(new Vector2(cx, o.Y), 0f), Forward = normal, Width = o.Wide, Height = o.High, Depth = o.Deep, Shape = (WindowShape)o.Arch,
                    Frame = o.Frame, Seed = s.Seed,
                });
                return;
            }

            if (o.Kind != OpeningKind.Passage && o.Kind != OpeningKind.Hole)
            {
                var back = o.Kind == OpeningKind.Door ? inside : o.Kind == OpeningKind.Blind ? s : Surface(StructureLayer.GLASS, s.Seed);
                for (var i = 0; i + 1 < right.Count; i++)
                {
                    if (right[i + 1].y - right[i].y < 1e-4f) continue;
                    if (right[i].x < 1e-4f && right[i + 1].x < 1e-4f) continue;
                    d.Polygon(new[] { At(L(i), o.Deep), At(R(i), o.Deep), At(R(i + 1), o.Deep), At(L(i + 1), o.Deep) }, normal, uvOrigin, along, up, back,
                        o.Kind == OpeningKind.Blind ? 0.8f : 0.35f);
                }
            }

            if (o.Kind == OpeningKind.Passage)
            {
                Frame(d, o, outline, along, normal, At, s);
                GateDressing(d, At(new Vector2(cx, o.Y), 0f), along, normal, o.Wide, o.High, o.Deep, s.Seed);
            }

            if (o.Kind != OpeningKind.Window && o.Kind != OpeningKind.Door) return;
            var topY = o.Y + o.High;
            var trim = Surface(StructureLayer.TRIM, s.Seed);
            var stone = Surface(StructureLayer.STONE, s.Seed);
            var sticking = normal * 0.07f;
            if (o.Kind == OpeningKind.Window && HasSill(o.Arch))
            {
                var lip = o.Frame == WindowFrame.Surround ? 0.2f : 0.08f;
                Slab(d, At(new Vector2(o.X - lip, o.Y - 0.07f), 0f), At(new Vector2(o.X + o.Wide + lip, o.Y), 0f) + sticking * (o.Frame == WindowFrame.Surround ? 1.4f : 1f), stone);
            }
            else if (o.Kind == OpeningKind.Door && o.Arch == 0 && o.Frame == WindowFrame.None)
                Slab(d, At(new Vector2(o.X - 0.12f, topY), 0f), At(new Vector2(o.X + o.Wide + 0.12f, topY + 0.18f), 0f) + sticking, trim);
            Frame(d, o, outline, along, normal, At, s);
        }

        /// <summary>
        /// The part that fills an opening, in the part's own space: the sill's middle at the origin on the wall's face, +z out of the wall,
        /// x to the right seen from outside. Glass or a door leaf at the back of the recess, a sill or lintel, the frame; for a gate the
        /// voussoirs, portcullis and leaves. The wall and the recess's sides belong to the shell.
        /// </summary>
        internal static void OpeningPart(StructureMeshData d, OpeningKind kind, WindowShape shape, WindowFrame frame, float wide, float high, float deep, StructureSurface wall, StructureSurface leaf)
        {
            var o = new Opening(-wide * 0.5f, 0f, wide, high, deep, kind, (int)shape, false, frame);
            Reveal(d, Vector3.zero, Vector3.left, Vector3.forward, o, wall, leaf, Vector3.zero, true);
        }

        // A gate's ironwork and timber: a portcullis half raised in the arch, and the two leaves standing open against the passage's sides.
        private static void GateDressing(StructureMeshData d, Vector3 mid, Vector3 along, Vector3 outward, float wide, float high, float thick, float seed)
        {
            var iron = Surface(StructureLayer.IRON, seed + 2f);
            var plank = Surface(StructureLayer.PLANK, seed + 3f);
            var spring = high - wide * 0.87f;
            const float DEPTH = 0.55f;
            var bars = Mathf.Max(3, (int)Mathf.Round(wide / 0.42f));
            for (var i = 1; i < bars; i++)
            {
                var x = -wide * 0.5f + wide * i / bars;
                var h = ArchHeightAt(wide, high, wide * 0.5f - Mathf.Abs(x));
                StructureParts.Beam(d, mid + along * x + Vector3.up * (spring - 0.55f) - outward * DEPTH, mid + along * x + Vector3.up * (h - 0.02f) - outward * DEPTH, 0.09f, 0.09f, outward, iron, true);
            }

            for (var y = spring - 0.2f; y < high - 0.4f; y += 0.55f)
            {
                var half = HalfWidthAt(wide, high, y);
                if (half < 0.2f) break;
                StructureParts.Beam(d, mid - along * (half - 0.02f) + Vector3.up * y - outward * (DEPTH - 0.05f), mid + along * (half - 0.02f) + Vector3.up * y - outward * (DEPTH - 0.05f), 0.08f, 0.06f, outward, iron, true);
            }

            var leafW = Mathf.Min(wide * 0.5f - 0.05f, thick - 1.3f);
            if (leafW < 0.4f) return;
            foreach (var side in new[] { -1f, 1f })
            {
                var at = mid + along * (side * (wide * 0.5f - 0.08f)) - outward * (1.1f + leafW * 0.5f);
                StructureParts.Beam(d, at, at + Vector3.up * (spring + 0.2f), leafW, 0.1f, along * -side, plank, true);
            }
        }

        // The dressing round an opening on the wall's face: a raised stone surround following the outline, a drip mould over the head, or
        // a pair of open plank shutters.
        private static void Frame(StructureMeshData d, Opening o, List<Vector2> outline, Vector3 along, Vector3 normal, Func<Vector2, float, Vector3> at, StructureSurface s)
        {
            if (o.Frame == WindowFrame.None) return;
            var stone = Surface(StructureLayer.ASHLAR, s.Seed + 3f);
            var cx = o.X + o.Wide * 0.5f;
            const float W = 0.13f, D = 0.06f;
            switch (o.Frame)
            {
                case WindowFrame.Surround:
                case WindowFrame.GoldSurround:
                {
                    var gold = o.Frame == WindowFrame.GoldSurround;
                    if (o.Kind == OpeningKind.Door || o.Kind == OpeningKind.Passage)
                    {
                        Archivolt(d, o, outline, along, normal, at, stone, gold ? Surface(StructureLayer.TRIM, s.Seed + 5f) : (StructureSurface?)null);
                        break;
                    }

                    // a band whose inner edge is the outline itself, so it never reaches over the opening, even at the inward corners
                    // of stepped or ogee heads; gold on Eldani stonework
                    Band(d, outline, Offsets(outline, 0f), Offsets(outline, W), D, 0f, at, normal, along, gold ? Surface(StructureLayer.TRIM, s.Seed + 5f) : stone, true);
                    break;
                }
                case WindowFrame.Hood:
                {
                    var top = o.Y + o.High + 0.14f;
                    var half = o.Wide * 0.5f + 0.16f;
                    StructureParts.Beam(d, at(new Vector2(cx - half - 0.05f, top), 0f), at(new Vector2(cx + half + 0.05f, top), 0f), 0.14f, 0.09f, normal, stone);
                    foreach (var side in new[] { -1f, 1f })
                        StructureParts.Beam(d, at(new Vector2(cx + side * half, top - 0.07f), 0f), at(new Vector2(cx + side * half, top - 0.42f), 0f), 0.12f, 0.08f, normal, stone);
                    break;
                }
                case WindowFrame.Shutters:
                {
                    if (o.Kind != OpeningKind.Window || !HasSill(o.Arch)) break;   // no shutters beside round, lozenge or leaf windows
                    var plank = Surface(StructureLayer.PLANK, s.Seed + 6f);
                    var leaf = o.Wide * 0.5f;
                    var h = o.High * 0.92f;
                    foreach (var side in new[] { -1f, 1f })
                    {
                        var x0 = side < 0f ? o.X - 0.04f - leaf : o.X + o.Wide + 0.04f;
                        StructureParts.Prism(d, at(new Vector2(x0, 0f), 0f), normal, along, leaf,
                            new[] { new Vector2(0f, o.Y), new Vector2(0.05f, o.Y), new Vector2(0.05f, o.Y + h), new Vector2(0f, o.Y + h) }, plank);
                    }

                    break;
                }
            }
        }

        // Points out from each corner of a closed outline by a distance measured square to its edges (mitred, with a limit).
        private static Vector2[] Offsets(List<Vector2> outline, float dist)
        {
            var n = outline.Count;
            var off = new Vector2[n];
            for (var i = 0; i < n; i++)
            {
                var p = outline[i];
                var n0 = Outward(p - outline[(i + n - 1) % n]);
                var n1 = Outward(outline[(i + 1) % n] - p);
                var mid = n0 + n1;
                mid = mid.sqrMagnitude < 1e-6f ? n1 : mid.normalized;
                off[i] = p + mid * (dist / Mathf.Max(0.4f, Vector2.Dot(mid, n1)));
            }

            return off;
        }

        // The band between two offset rings of an outline, standing out by depth: a front and both edges for each outline edge.
        // gap leaves joints between the pieces (voussoirs); only edges for which keep says so are drawn.
        private static void Band(StructureMeshData d, List<Vector2> outline, Vector2[] inner, Vector2[] outer, float depth, float gap,
            Func<Vector2, float, Vector3> at, Vector3 normal, Vector3 along, StructureSurface s, bool closed, Func<int, bool> keep = null)
        {
            var n = outline.Count;
            var up = Vector3.up;
            for (var i = 0; i < (closed ? n : n - 1); i++)
            {
                if (keep != null && !keep(i)) continue;
                var j = (i + 1) % n;
                if ((outline[j] - outline[i]).magnitude < 1e-4f) continue;
                Vector2 a0 = inner[i], a1 = inner[j], b0 = outer[i], b1 = outer[j];
                if (gap > 0f)
                {
                    var t0 = Mathf.Min(0.3f, gap / Mathf.Max(1e-3f, (a1 - a0).magnitude));
                    var u0 = Mathf.Min(0.3f, gap / Mathf.Max(1e-3f, (b1 - b0).magnitude));
                    Vector2 a0n = Vector2.Lerp(a0, a1, t0), a1n = Vector2.Lerp(a1, a0, t0), b0n = Vector2.Lerp(b0, b1, u0), b1n = Vector2.Lerp(b1, b0, u0);
                    a0 = a0n; a1 = a1n; b0 = b0n; b1 = b1n;
                }

                d.Polygon(new[] { at(a0, -depth), at(a1, -depth), at(b1, -depth), at(b0, -depth) }, normal, at(a0, 0f), along, up, s);
                var e = a1 - a0;
                var inward = (along * (-e.y) + up * e.x).normalized;
                d.Polygon(new[] { at(a0, 0f), at(a1, 0f), at(a1, -depth), at(a0, -depth) }, inward, at(a0, 0f), normal, (along * e.x + up * e.y).normalized, s);
                var eo = b1 - b0;
                if (eo.magnitude > 1e-4f)
                    d.Polygon(new[] { at(b1, 0f), at(b0, 0f), at(b0, -depth), at(b1, -depth) }, (along * eo.y - up * eo.x).normalized, at(b0, 0f), normal, -(along * eo.x + up * eo.y).normalized, s);
                if (gap > 0f || (keep != null && (!keep((i + n - 1) % n) || !keep(j))))
                {
                    // the ends of a piece
                    d.Polygon(new[] { at(b0, 0f), at(a0, 0f), at(a0, -depth), at(b0, -depth) }, SideNormal(a0, b0, along, up, true), at(a0, 0f), normal, up, s);
                    d.Polygon(new[] { at(a1, 0f), at(b1, 0f), at(b1, -depth), at(a1, -depth) }, SideNormal(a1, b1, along, up, false), at(a1, 0f), normal, up, s);
                }
            }
        }

        private static Vector3 SideNormal(Vector2 inner, Vector2 outer, Vector3 along, Vector3 up, bool start)
        {
            var r = outer - inner;
            var n = start ? new Vector2(-r.y, r.x) : new Vector2(r.y, -r.x);
            return (along * n.x + up * n.y).normalized;
        }

        // The arch of a doorway or gate: a ring of wedge stones (voussoirs) round the head, plain jambs below with impost blocks at the
        // springing for a gate, stones down the jambs for a door, and on gold work a gold moulding outside the ring and a gold keystone.
        private static void Archivolt(StructureMeshData d, Opening o, List<Vector2> outline, Vector3 along, Vector3 normal, Func<Vector2, float, Vector3> at,
            StructureSurface stone, StructureSurface? gold)
        {
            var gate = o.Kind == OpeningKind.Passage;
            var ring = gate ? Mathf.Clamp(o.Wide * 0.16f, 0.4f, 0.65f) : 0.3f;
            var depth = gate ? 0.12f : 0.08f;
            var left = o.X;
            var right = o.X + o.Wide;
            var spring = o.Y;
            foreach (var q in outline)
                if (Mathf.Abs(q.x - left) < 1e-3f || Mathf.Abs(q.x - right) < 1e-3f) spring = Mathf.Max(spring, q.y);
            var n = outline.Count;
            bool IsBottom(int i) => Mathf.Abs(outline[i].y - o.Y) < 1e-3f && Mathf.Abs(outline[(i + 1) % n].y - o.Y) < 1e-3f;
            bool IsJamb(int i) => outline[i].y < spring - 1e-3f || outline[(i + 1) % n].y < spring - 1e-3f;
            bool Head(int i) => !IsBottom(i) && !IsJamb(i);
            var inner = Offsets(outline, 0f);
            var outer = Offsets(outline, ring);
            Band(d, outline, inner, outer, depth, 0.012f, at, normal, along, stone, true, Head);
            if (!gate)
                Band(d, outline, inner, Offsets(outline, ring * 0.8f), depth * 0.8f, 0.012f, at, normal, along, stone, true, i => !IsBottom(i) && IsJamb(i));
            else
                foreach (var side in new[] { -1f, 1f })
                {
                    var x0 = side < 0f ? left - ring - 0.12f : right - 0.02f;
                    Slab(d, at(new Vector2(x0, spring - 0.28f), 0f), at(new Vector2(x0 + ring + 0.14f, spring), -depth - 0.03f), stone);
                }

            if (gold == null) return;
            var g = gold.Value;
            Band(d, outline, Offsets(outline, ring), Offsets(outline, ring + 0.09f), depth + 0.03f, 0f, at, normal, along, g, true, Head);
            if (!gate) return;
            // the keystone: a gold lozenge over the apex
            var apex = new Vector2(o.X + o.Wide * 0.5f, o.Y + o.High + ring * 0.5f);
            var hw = ring * 0.42f;
            var hh = ring * 0.95f;
            var pts = new[] { apex + new Vector2(0f, -hh * 0.8f), apex + new Vector2(hw, 0f), apex + new Vector2(0f, hh), apex + new Vector2(-hw, 0f) };
            StructureParts.Prism(d, at(Vector2.zero, 0f), along, -normal * -1f, depth + 0.1f, pts, g);
        }

        private static Vector2 Outward(Vector2 e)
        {
            var m = e.magnitude;
            return m < 1e-6f ? Vector2.zero : new Vector2(e.y / m, -e.x / m);
        }

        // A box from two opposite corners given in any order.
        internal static void Slab(StructureMeshData d, Vector3 a, Vector3 b, StructureSurface s)
        {
            d.Box(Vector3.Min(a, b), Vector3.Max(a, b), s, s);
        }

        #endregion
    }
}
