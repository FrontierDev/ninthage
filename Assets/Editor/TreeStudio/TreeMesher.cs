using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>How much detail one LOD level keeps.</summary>
    internal struct LodSettings
    {
        public int CardsPerClump;
        public float CardScale;       // cards grow as fewer are used, so the crown keeps its volume
        public bool SolidCores;       // dark solid body inside each clump, so no sky shows through the leaves
        public int BoughSegments;     // bends along a conifer bough
        public float BoughKeep;       // share of the boughs that stay
        public int TrunkSides;
        public int RootSides;         // across the visible top of a root; 0 leaves the roots out
        public bool RootForks;
        public int LimbSides;         // 0 leaves the limbs out
        public bool MainLimbsOnly;    // drops the small limbs but keeps the crown joined to its trunk

        public int Forks;             // of dead wood: how many times a limb is followed as it divides

        /// <summary>The settings of a distance level: 0 near, 1 middle, 2 far.</summary>
        public static LodSettings Of(TreeForm form, int level)
        {
            LodSettings lod = level == 0 ? Near : level == 1 ? Mid : Far;
            lod.Forks = 2 - level;
            if (form == TreeForm.Sapling)
            {
                lod.CardsPerClump = level == 0 ? 9 : level == 1 ? 5 : 2;
                lod.CardScale = level == 0 ? 1.7f : level == 1 ? 2.1f : 3f;
                lod.SolidCores = false;
                lod.TrunkSides = level == 0 ? 6 : 3;
                lod.LimbSides = level == 0 ? 4 : 3;
                lod.BoughSegments = level == 0 ? 2 : 1;
            }
            else if (form != TreeForm.Grown)
            {
                if (level == 0) lod.LimbSides = 6;
                if (level == 2) lod.TrunkSides = 6;
            }
            return lod;
        }

        /// <summary>The same for a bush.</summary>
        public static LodSettings OfBush(int level) => new LodSettings
        {
            BoughSegments = level == 0 ? 3 : 1,
            BoughKeep = level == 0 ? 1f : level == 1 ? 0.72f : 0.4f,
            CardsPerClump = level == 0 ? 16 : level == 1 ? 9 : 4,
            CardScale = level == 0 ? 1.25f : level == 1 ? 1.75f : 2.3f,
            SolidCores = level == 0,
            TrunkSides = level == 0 ? 6 : 3,
            LimbSides = level == 0 ? 6 : level == 1 ? 3 : 0
        };

        public static LodSettings Near => new LodSettings { CardsPerClump = 30, CardScale = 1f, SolidCores = true, BoughSegments = 3, BoughKeep = 1f, TrunkSides = 20, LimbSides = 7, RootSides = 6, RootForks = true };
        public static LodSettings Mid => new LodSettings { CardsPerClump = 11, CardScale = 1.4f, SolidCores = true, BoughSegments = 1, BoughKeep = 0.72f, TrunkSides = 10, LimbSides = 3, RootSides = 3 };
        public static LodSettings Far => new LodSettings { CardsPerClump = 4, CardScale = 2.05f, SolidCores = false, BoughSegments = 1, BoughKeep = 0.34f, TrunkSides = 4, LimbSides = 3, MainLimbsOnly = true };
    }

    internal static partial class TreeMesher
    {
        // Half a texel in from each tile edge.
        internal const float LEAF_U0 = 0.001f, LEAF_U1 = 0.499f;
        private const float BOUGH_U0 = 0.501f, BOUGH_U1 = 0.999f;

        private static float Wind(TreeSkeleton s, Vector3 p)
        {
            float h = Mathf.Clamp01(p.y / s.Height);
            return s.Sway * Mathf.Clamp01(h * h * 0.6f + 0.4f * h * Mathf.Sqrt(p.x * p.x + p.z * p.z) / Mathf.Max(0.1f, s.CrownRadii.x));
        }

        // ------------------------------------------------------------------ wood
        public static TreeMeshData BuildWood(TreeSkeleton s, LodSettings lod)
        {
            TreeMeshData m = new TreeMeshData();
            for (int bi = 0; bi < s.Branches.Count; bi++)
            {
                Branch b = s.Branches[bi];
                int sides = bi == 0 || b.Trunk ? lod.TrunkSides : lod.LimbSides;   // the trunk is always the first branch
                if (sides < 3 || (lod.MainLimbsOnly && !b.Main) || (s.Bare && b.Level > lod.Forks)) continue;
                int first = m.VertexCount, last = b.Points.Count - 1;
                float run = 0f;
                int tiles = Mathf.Max(1, Mathf.RoundToInt(b.Radii[0] * 6.283f / 1.6f));
                // Bark goes once round a thin stem at least, so there it has to be shorter as well.
                Vector3 carried = Vector3.zero;
                float bark = s.Form == TreeForm.Grown ? 2.4f : 2.4f * Mathf.Clamp(b.Radii[0] * 6.283f / 1.6f, 0.12f, 1f);
                for (int i = 0; i <= last; i++)
                {
                    Vector3 along = (b.Points[Mathf.Min(i + 1, last)] - b.Points[Mathf.Max(i - 1, 0)]).normalized;
                    Vector3 side = Vector3.Cross(along, Mathf.Abs(along.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
                    if (s.Wild != null)
                    {
                        // Winding wood carries its frame along, or it would be wrung where the frame turns over.
                        if (i > 0) side = (carried - along * Vector3.Dot(carried, along)).normalized;
                        carried = side;
                    }
                    Vector3 other = Vector3.Cross(side, along);
                    if (i > 0) run += (b.Points[i] - b.Points[i - 1]).magnitude;
                    for (int k = 0; k <= sides; k++)
                    {
                        float a = k * Mathf.PI * 2f / sides;
                        Vector3 n = side * Mathf.Cos(a) + other * Mathf.Sin(a);
                        float radius = b.Radii[i];
                        if (bi == 0)
                        {
                            // The trunk swells toward each of its roots.
                            // It dies out before the fork, however short the trunk is.
                            float up = Mathf.Max(0f, b.Points[i].y);
                            float low = Mathf.Exp(-up / (1.5f * s.TrunkRadius)) * Mathf.Clamp01(1f - up / s.FlareTop);
                            radius *= 1f + low * (0.16f + 0.62f * RootSwell(s, Mathf.Atan2(n.z, n.x)));
                            n = (n + Vector3.up * (low * 0.55f)).normalized;
                        }
                        Vector3 p = b.Points[i] + (side * Mathf.Cos(a) + other * Mathf.Sin(a)) * radius;
                        // R: open sky reaching the bark. Wood inside the crown and right at the ground is in shade.
                        float open = (s.Bare ? 1f : Mathf.Lerp(1f, 0.4f, Mathf.InverseLerp(s.CrownCenter.y - s.CrownRadii.y, s.CrownCenter.y, p.y)))
                            * Mathf.Lerp(0.5f, 1f, Mathf.Clamp01(p.y / 0.7f));
                        m.AddVertex(p, n, new Vector2(k / (float)sides * tiles, run / bark), new Vector2(0f, 0f), new Vector4(open, Mathf.Clamp01(p.y / s.Height), Wind(s, b.Points[i]), b.Tone));
                    }
                }
                for (int i = 0; i < last; i++)
                    for (int k = 0; k < sides; k++)
                    {
                        int a = first + i * (sides + 1) + k, c = a + sides + 1;
                        m.AddTriangle(a, c + 1, a + 1);
                        m.AddTriangle(a, c, c + 1);
                    }
                if (b.SnappedEnd) AddBreak(m, first + last * (sides + 1), sides, (b.Points[last] - b.Points[last - 1]).normalized, bi + 1);
                if (b.SnappedStart) AddBreak(m, first, sides, (b.Points[0] - b.Points[1]).normalized, bi + 77);
            }
            if (s.Uprooted) AddRootPlate(m, s, lod);
            if (s.Form == TreeForm.Fallen) Lay(m, s);
            return m;
        }

        // 1 in the direction of a main root, 0 between two.
        private static float RootSwell(TreeSkeleton s, float angle)
        {
            float most = 0f;
            foreach (Branch root in s.Roots)
            {
                if (!root.Main) continue;
                float off = Mathf.Abs(angle - Mathf.Atan2(root.Points[0].z, root.Points[0].x));
                if (off > Mathf.PI) off = Mathf.Abs(off - 2f * Mathf.PI);
                most = Mathf.Max(most, Mathf.Exp(-off * off / 0.14f) * Mathf.Clamp01(root.Thickest / (0.4f * s.TrunkRadius)));
            }
            return most;
        }

        /// <summary>
        /// The roots, as their own mesh so they can be laid along sloping ground while the trunk stays upright. Only the top and
        /// sides are made; the underside is always in the soil.
        /// </summary>
        public static TreeMeshData BuildRoots(TreeSkeleton s, LodSettings lod)
        {
            const float ARC = 2.2f;   // radians from the top down each side
            TreeMeshData m = new TreeMeshData();
            if (s.Form == TreeForm.Fallen) return s.Stump != null ? BuildStump(s.Stump, lod) : m;
            AddRoots(m, s, lod, ARC);
            return m;
        }

        private static void AddRoots(TreeMeshData m, TreeSkeleton s, LodSettings lod, float arc)
        {
            float trunk = s.TrunkRadius;
            foreach (Branch b in s.Roots)
            {
                if (lod.RootSides == 0 || (!b.Main && !lod.RootForks)) continue;
                int sides = b.Main ? lod.RootSides : lod.RootSides - 2;
                float girth = b.Thickest;
                int stride = lod.RootForks ? 1 : 2, first = m.VertexCount, last = b.Points.Count - 1, rows = 0;
                float run = 0f;
                for (int i = 0; i <= last; i += stride, rows++)
                {
                    Vector3 along = (b.Points[Mathf.Min(i + 1, last)] - b.Points[Mathf.Max(i - 1, 0)]).normalized;
                    Vector3 side = Vector3.Cross(Vector3.up, along).normalized;
                    Vector3 top = Vector3.Cross(along, side);
                    if (i > 0) run += (b.Points[i] - b.Points[i - stride]).magnitude;
                    // Deep and narrow against the trunk, like a buttress, and round further out.
                    float out1 = new Vector3(b.Points[i].x, 0f, b.Points[i].z).magnitude;
                    float deep = b.Main ? 1f + 0.9f * Mathf.Exp(-Mathf.Max(0f, out1 - trunk) / trunk) : 1f;
                    for (int k = 0; k <= sides; k++)
                    {
                        float a = Mathf.Lerp(-arc, arc, k / (float)sides);
                        float knot = 1f + 0.12f * Mathf.Sin(a * 3f + b.Tone * 20f + run * 3f);
                        Vector3 p = b.Points[i] + (side * Mathf.Sin(a) + top * (Mathf.Cos(a) * deep)) * (b.Radii[i] * knot);
                        Vector3 n = (side * (Mathf.Sin(a) * deep) + top * Mathf.Cos(a)).normalized;
                        // Shaded like the trunk where the two meet, so no line shows between them.
                        if (!s.Uprooted) n = Vector3.Lerp(n, new Vector3(p.x, 0f, p.z).normalized, 0.7f * Mathf.Clamp01(2.2f - 1.4f * out1 / trunk)).normalized;
                        // Darkest in the corner where the root meets the ground.
                        float open = Mathf.Lerp(0.4f, 1f, Mathf.Clamp01(p.y / 0.3f + 0.15f)) * Mathf.Lerp(0.75f, 1f, Mathf.Clamp01(out1 / trunk - 1f));
                        m.AddVertex(p, n, new Vector2(k / (float)sides * arc * 2f * girth / 1.6f, run / 2.4f), new Vector2(0f, 0f),
                            new Vector4(open, 0f, 0f, b.Tone));
                    }
                }
                for (int i = 0; i < rows - 1; i++)
                    for (int k = 0; k < sides; k++)
                    {
                        int a = first + i * (sides + 1) + k, c = a + sides + 1;
                        m.AddTriangle(a, c, c + 1);
                        m.AddTriangle(a, c + 1, a + 1);
                    }
            }
        }

        // ------------------------------------------------------------------ foliage
        public static TreeMeshData BuildFoliage(TreeSkeleton s, LodSettings lod)
        {
            TreeMeshData m = new TreeMeshData();
            foreach (Clump c in s.Clumps) AddClump(m, s, c, lod);
            if (lod.SolidCores)
                foreach (Clump c in s.Cores) AddEllipsoid(m, s, c, 1f, TreeRng.Hash01(c.Id), true);
            foreach (Bough b in s.Boughs)
                if (TreeRng.Hash01(b.Id * 13 + 5) <= lod.BoughKeep * Mathf.Lerp(1f, 2.4f, b.Root.y / s.Height)) AddBough(m, s, b, lod);
            if (s.Wild != null) AddWild(m, s, lod);
            return m;
        }

        // Lit partly as its own ball and partly as a piece of the whole crown: that is what makes the crown read as soft masses.
        private static Vector3 ClumpNormal(TreeSkeleton s, Clump c, Vector3 p)
        {
            Vector3 q = p - c.Center;
            Vector3 own = new Vector3(q.x / (c.Radii.x * c.Radii.x), q.y / (c.Radii.y * c.Radii.y), q.z / (c.Radii.z * c.Radii.z)).normalized;
            return (own * 0.62f + s.Outward(p) * 0.42f + Vector3.up * 0.22f).normalized;
        }

        // How exposed a leaf is: tops of clumps near the crown's outline are 1, undersides and the core are 0.
        private static float ClumpExposure(TreeSkeleton s, Clump c, Vector3 p)
        {
            float up = Mathf.Clamp01(0.5f + 0.42f * (p.y - c.Center.y) / c.Radii.y);
            float shell = s.Shell(p);
            return Mathf.Clamp01(0.55f * up + 0.45f * shell * shell);
        }

        private static void AddClump(TreeMeshData m, TreeSkeleton s, Clump c, LodSettings lod)
        {
            TreeRng rng = new TreeRng(s.Seed * 31 + c.Id);
            float phase = rng.Value();
            float mean = (c.Radii.x + c.Radii.y + c.Radii.z) / 3f;
            if (lod.SolidCores) AddEllipsoid(m, s, c, 0.7f, phase, true);
            for (int i = 0; i < lod.CardsPerClump; i++)
            {
                float y = Mathf.Lerp(-0.72f, 1f, (i + 0.5f) / lod.CardsPerClump);
                float ring = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
                float a = phase * 6.283f + i * TreeSkeleton.GOLDEN_ANGLE + rng.Range(-0.3f, 0.3f);
                Vector3 d = new Vector3(Mathf.Cos(a) * ring, y, Mathf.Sin(a) * ring);
                Vector3 p = c.Center + Vector3.Scale(d, c.Radii) * rng.Range(0.62f, 0.9f);
                Vector3 n = (d + rng.OnSphere() * 0.5f).normalized;
                Vector3 right = Vector3.Cross(n, rng.OnSphere()).normalized, up = Vector3.Cross(n, right);
                float half = mean * 0.47f * lod.CardScale * rng.Range(0.8f, 1.15f);
                float tone = Mathf.Clamp01(c.Tone * 0.6f + rng.Value() * 0.4f);
                int v = m.VertexCount;
                for (int k = 0; k < 4; k++)
                {
                    float sx = k == 0 || k == 3 ? -1f : 1f, sy = k < 2 ? -1f : 1f;
                    Vector3 q = p + right * (half * sx) + up * (half * sy);
                    m.AddVertex(q, ClumpNormal(s, c, q), new Vector2(sx < 0 ? s.LeafTile.x : s.LeafTile.y, sy < 0 ? s.LeafTile.z : s.LeafTile.w), new Vector2(phase, 1f),
                        new Vector4(ClumpExposure(s, c, q), Mathf.Clamp01(q.y / s.Height), Wind(s, q), tone));
                }
                m.AddQuad(v, v + 1, v + 2, v + 3);
            }
        }

        private static void AddBough(TreeMeshData m, TreeSkeleton s, Bough b, LodSettings lod)
        {
            float phase = TreeRng.Hash01(b.Id * 3 + 1);
            float grow = lod.BoughKeep > 0.9f ? 1f : Mathf.Lerp(1.55f, 1.15f, lod.BoughKeep);
            Vector3 side = new Vector3(-b.Out.z, 0f, b.Out.x) * (b.Width * 0.5f * grow);
            int first = m.VertexCount, rows = lod.BoughSegments;
            for (int i = 0; i <= rows; i++)
            {
                float u = i / (float)rows;
                // Leaves the trunk almost level, falls, then lifts a little at the tip.
                Vector3 spine = b.Root + b.Out * (b.Length * (0.06f + 0.94f * u)) - Vector3.up * (b.Drop * (1.35f * u * u - 0.35f * u * u * u * u));
                for (int k = -1; k <= 1; k += 2)
                {
                    // The sides hang below the spine like a shallow roof, so the card never shows edge-on from the ground.
                    Vector3 p = spine + side * k - Vector3.up * (b.Width * 0.2f * Mathf.Lerp(0.5f, 1f, u));
                    Vector3 h = new Vector3(p.x, 0f, p.z).normalized;
                    Vector3 n = (h * 0.8f + Vector3.up * Mathf.Lerp(0.15f, 0.65f, u) + side.normalized * (k * 0.35f)).normalized;
                    float height = Mathf.Clamp01(p.y / s.Height);
                    m.AddVertex(p, n, new Vector2(k < 0 ? BOUGH_U0 : BOUGH_U1, Mathf.Lerp(0.001f, 0.999f, u)), new Vector2(phase, 1f),
                        new Vector4(Mathf.Clamp01(0.04f + 0.8f * u + 0.1f * height), height, Wind(s, p), b.Tone));
                }
            }
            for (int i = 0; i < rows; i++)
            {
                int v = first + i * 2;
                m.AddQuad(v, v + 1, v + 3, v + 2);
            }
        }

        // ------------------------------------------------------------------ solid bodies
        private const float GOLDEN = 1.618034f;
        private static readonly Vector3[] ICO_POINTS =
        {
            new Vector3(-1, GOLDEN, 0), new Vector3(1, GOLDEN, 0), new Vector3(-1, -GOLDEN, 0), new Vector3(1, -GOLDEN, 0),
            new Vector3(0, -1, GOLDEN), new Vector3(0, 1, GOLDEN), new Vector3(0, -1, -GOLDEN), new Vector3(0, 1, -GOLDEN),
            new Vector3(GOLDEN, 0, -1), new Vector3(GOLDEN, 0, 1), new Vector3(-GOLDEN, 0, -1), new Vector3(-GOLDEN, 0, 1)
        };
        private static readonly int[] ICO_FACES =
        {
            0,11,5, 0,5,1, 0,1,7, 0,7,10, 0,10,11, 1,5,9, 5,11,4, 11,10,2, 10,7,6, 7,1,8,
            3,9,4, 3,4,2, 3,2,6, 3,6,8, 3,8,9, 4,9,5, 2,4,11, 6,2,10, 8,6,7, 9,8,1
        };

        private static void AddEllipsoid(TreeMeshData m, TreeSkeleton s, Clump c, float scale, float phase, bool core)
        {
            int first = m.VertexCount;
            foreach (Vector3 v in ICO_POINTS)
            {
                Vector3 p = c.Center + Vector3.Scale(v.normalized, c.Radii) * scale;
                float exposure = core ? ClumpExposure(s, c, p) * 0.5f : 0.5f;
                m.AddVertex(p, ClumpNormal(s, c, p), Vector2.zero, new Vector2(phase, 0f),
                    new Vector4(exposure, Mathf.Clamp01(p.y / s.Height), Wind(s, p), 0.2f));
            }
            for (int i = 0; i < ICO_FACES.Length; i += 3) m.AddTriangle(first + ICO_FACES[i], first + ICO_FACES[i + 1], first + ICO_FACES[i + 2]);
        }

        /// <summary>The hidden mesh that casts the tree's shadow: one low ellipsoid per foliage mass plus a thin trunk.</summary>
        public static TreeMeshData BuildShadowProxy(TreeSkeleton s)
        {
            if (s.Bare)
            {
                LodSettings simple = new LodSettings { TrunkSides = 6, LimbSides = 3, Forks = 1 };
                TreeMeshData wood = BuildWood(s, simple);
                if (s.Stump != null) wood.Append(BuildStump(s.Stump, simple));
                return wood;
            }
            TreeMeshData m = BuildWood(s, new LodSettings { TrunkSides = 4, LimbSides = 0 });
            foreach (Clump c in s.ShadowMasses) AddEllipsoid(m, s, c, 0.86f, TreeRng.Hash01(c.Id), false);
            return m;
        }
    }
}
