using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    internal sealed class Branch
    {
        public readonly List<Vector3> Points = new List<Vector3>();
        public readonly List<float> Radii = new List<float>();
        public float Tone;
        public bool Main;    // trunk and heavy limbs: these stay at every distance
        public bool Trunk;   // one of the trunks of an invented tree; the first branch always is one
        public int Level;    // 0 for wood that grows from the trunk, one more for each fork
        public bool SnappedStart, SnappedEnd;   // splintered there

        public float Thickest
        {
            get
            {
                float most = 0f;
                foreach (float radius in Radii) most = Mathf.Max(most, radius);
                return most;
            }
        }
    }

    /// <summary>One rounded mass of leaves. Crowns are built from a few dozen of these with gaps between them.</summary>
    internal struct Clump
    {
        public Vector3 Center;
        public Vector3 Radii;
        public float Tone;   // 0..1, shifts the whole clump a little lighter or darker
        public int Id;
    }

    /// <summary>One conifer bough: a drooping card that overlaps the bough below it like a roof shingle.</summary>
    internal struct Bough
    {
        public Vector3 Root;
        public Vector3 Out;  // horizontal, away from the trunk
        public float Length;
        public float Width;
        public float Drop;   // metres the tip hangs below the root
        public float Tone;
        public int Id;
    }

    /// <summary>Branches and foliage masses built from a recipe. No meshes yet.</summary>
    internal sealed partial class TreeSkeleton
    {
        internal const float GOLDEN_ANGLE = 2.39996f;   // radians; steps of it never line up
        private const int MAX_CLUMPS = 72;

        public readonly List<Branch> Branches = new List<Branch>();
        public readonly List<Branch> Roots = new List<Branch>();   // Main: grows from the trunk. The others fork off one.
        public readonly List<Clump> Clumps = new List<Clump>();
        public readonly List<Bough> Boughs = new List<Bough>();
        public readonly List<Clump> Cores = new List<Clump>();   // dark solid bodies behind conifer boughs
        public readonly List<Clump> ShadowMasses = new List<Clump>();
        public Vector3 CrownCenter;
        public Vector3 CrownRadii;
        public float Height;
        public int Seed;
        public float Sway = 1f;                                    // how far the wind moves it, against a grown tree
        public TreeForm Form;
        public float TrunkRadius;
        public float FlareTop;                                     // height up to which the trunk swells toward its roots
        public TreeSkeleton Stump;                                 // of a fallen tree that snapped
        public bool Uprooted;

        public bool Bare => Form == TreeForm.Dead || Form == TreeForm.Fallen;

        // How a fallen tree lies: along +X, from the height CutAt of the standing tree.
        public float CutAt, LiesFrom, LiesTo, LieLength;           // LiesFrom, LiesTo: heights of its middle at the two ends

        public static TreeSkeleton Build(TreeRecipe r)
        {
            float sway = r.Form == TreeForm.Grown ? 1f : r.Form == TreeForm.Sapling ? 0.4f : r.Form == TreeForm.Dead ? 0.3f : 0f;
            TreeSkeleton s = new TreeSkeleton { Height = r.Height, Seed = r.Seed, Sway = sway, Form = r.Form, TrunkRadius = r.TrunkRadius };
            TreeRng rng = new TreeRng(r.Seed);
            if (r.Archetype == TreeArchetype.Invented)
            {
                s.GrowWild(r, rng);
                if (r.Form == TreeForm.Grown || r.Form == TreeForm.Sapling) s.FlareTop = s.Branches[0].Points[s.Branches[0].Points.Count - 1].y;
                return s;
            }
            if (r.Form == TreeForm.Dead || r.Form == TreeForm.Fallen)
            {
                s.GrowDead(r, rng);
                return s;
            }
            if (r.Form == TreeForm.Sapling)
            {
                s.GrowSapling(r, rng);
                s.FlareTop = s.Branches[0].Points[s.Branches[0].Points.Count - 1].y;
                return s;
            }
            switch (r.Archetype)
            {
                case TreeArchetype.TieredFir: s.GrowFir(r, rng); break;
                case TreeArchetype.TallPine: s.GrowPine(r, rng); break;
                default: s.GrowBroadleaf(r, rng); break;
            }
            s.FlareTop = s.Branches[0].Points[s.Branches[0].Points.Count - 1].y;
            s.GrowRoots(r);
            return s;
        }

        /// <summary>0 at the crown core, 1 at its outline.</summary>
        public float Shell(Vector3 p)
        {
            Vector3 q = p - CrownCenter;
            return Mathf.Clamp01(new Vector3(q.x / CrownRadii.x, q.y / CrownRadii.y, q.z / CrownRadii.z).magnitude);
        }

        /// <summary>Direction out of the crown, used to light the crown as one mass.</summary>
        public Vector3 Outward(Vector3 p)
        {
            Vector3 q = p - CrownCenter;
            Vector3 e = new Vector3(q.x / (CrownRadii.x * CrownRadii.x), q.y / (CrownRadii.y * CrownRadii.y), q.z / (CrownRadii.z * CrownRadii.z));
            return e.sqrMagnitude < 1e-8f ? Vector3.up : e.normalized;
        }

        private void AddClump(Vector3 c, float radius, float flatten, TreeRng rng)
        {
            Vector3 radii = new Vector3(radius * rng.Range(0.88f, 1.15f), radius * flatten, radius * rng.Range(0.88f, 1.15f));
            Clump k = new Clump { Center = c, Radii = radii, Tone = rng.Value(), Id = Clumps.Count };
            Clumps.Add(k);
            ShadowMasses.Add(k);
        }

        private Branch AddTrunk(float height, float radius, float topShare, float bow, TreeRng rng)
        {
            Branch t = new Branch { Tone = rng.Value(), Main = true };
            float a = rng.Range(0f, 6.283f), b = rng.Range(0f, 6.283f), phase = rng.Range(0f, 6.283f);
            const int RINGS = 10;
            for (int i = 0; i <= RINGS; i++)
            {
                // Rings are packed near the ground, where the roots spread. The first one is buried so slopes never show a gap.
                float u = i == 0 ? 0f : Mathf.Pow((i - 1f) / (RINGS - 1f), 1.7f);
                float s1 = bow * u * u, s2 = bow * 0.35f * (Mathf.Sin(u * 5f + phase) - Mathf.Sin(phase)) * u;
                t.Points.Add(new Vector3(Mathf.Cos(a) * s1 + Mathf.Cos(b) * s2, i == 0 ? Mathf.Min(-1.2f * radius, -0.2f) : u * height, Mathf.Sin(a) * s1 + Mathf.Sin(b) * s2));
                t.Radii.Add(radius * Mathf.Lerp(1f, topShare, u));
            }
            Branches.Add(t);
            return t;
        }

        private static Vector3 PointAt(Branch b, float y)
        {
            for (int i = 1; i < b.Points.Count; i++)
                if (b.Points[i].y >= y)
                    return Vector3.Lerp(b.Points[i - 1], b.Points[i], Mathf.InverseLerp(b.Points[i - 1].y, b.Points[i].y, y));
            return b.Points[b.Points.Count - 1];
        }

        // Closest point on the trunk and heavy limbs (the first branches), preferring points below the target so limbs grow upward.
        private Vector3 NearestOn(int count, Vector3 target)
        {
            Vector3 best = Vector3.zero;
            float bestScore = float.MaxValue;
            for (int i = 0; i < count; i++)
                for (int k = 1; k < Branches[i].Points.Count; k++)
                {
                    Vector3 p = Branches[i].Points[k];
                    float score = (target - p).magnitude + Mathf.Max(0f, p.y - target.y) * 2f;
                    if (score < bestScore) { bestScore = score; best = p; }
                }
            return best;
        }

        // A limb that leaves along the trunk side and bends toward its clump.
        private void AddLimb(Vector3 from, Vector3 to, float radius, float lift, TreeRng rng, bool main = false)
        {
            Branch b = new Branch { Tone = rng.Value(), Main = main };
            Vector3 flat = new Vector3(to.x - from.x, 0f, to.z - from.z);
            Vector3 mid = from + flat * 0.5f + Vector3.up * ((to.y - from.y) * lift) + rng.OnSphere() * (flat.magnitude * 0.08f);
            const int SEGMENTS = 4;
            for (int i = 0; i <= SEGMENTS; i++)
            {
                float u = i / (float)SEGMENTS;
                b.Points.Add(Vector3.Lerp(Vector3.Lerp(from, mid, u), Vector3.Lerp(mid, to, u), u));
                b.Radii.Add(Mathf.Lerp(radius, radius * 0.3f, u));
            }
            Branches.Add(b);
        }

        // ---------------------------------------------------------------- roots
        // Heights are measured from flat ground at 0; the roots are laid along the real slope when the tree is placed. They draw
        // from their own random numbers, so changing them leaves the rest of the tree as it was.
        private void GrowRoots(TreeRecipe r)
        {
            TreeRng rng = new TreeRng(r.Seed * 13 + 7);
            float spin = rng.Range(0f, 6.283f);
            for (int i = 0; i < r.RootCount; i++)
            {
                float heading = spin + (i + rng.Range(-0.24f, 0.24f)) * 6.283f / r.RootCount;
                float share = rng.Range(0.6f, 1.12f);                                    // long roots are also the thick ones
                Vector3 start = new Vector3(Mathf.Cos(heading), 0f, Mathf.Sin(heading)) * (r.TrunkRadius * 0.4f);
                Branch main = GrowRoot(start, heading, r.TrunkRadius * r.RootReach * share, r.TrunkRadius * Mathf.Lerp(0.3f, 0.46f, share), r.TrunkRadius, 13, rng);
                main.Main = true;
                float side = rng.Chance(0.5f) ? 1f : -1f;
                Fork(main, 5 + (int)(rng.Value() * 2f), side, 0.72f, rng);
                if (rng.Chance(0.7f)) Fork(main, 8, -side, 0.7f, rng);
            }
        }

        private void Fork(Branch from, int at, float side, float share, TreeRng rng)
        {
            Vector3 before = from.Points[at - 1], start = from.Points[at], end = from.Points[from.Points.Count - 1];
            float heading = Mathf.Atan2(start.z - before.z, start.x - before.x) + side * rng.Range(0.45f, 0.85f);
            float left = new Vector3(end.x - start.x, 0f, end.z - start.z).magnitude;
            GrowRoot(new Vector3(start.x, 0f, start.z), heading, left * rng.Range(0.65f, 1f), from.Radii[at] * share, 0f, 7, rng);
        }

        // Walks outward over the ground. A root from the trunk comes down its flank first (trunkRadius > 0). Further out it winds,
        // rises and dips under the soil in places, and at the end goes down for good.
        private Branch GrowRoot(Vector3 start, float heading, float length, float radius, float trunkRadius, int points, TreeRng rng)
        {
            Branch b = new Branch { Tone = rng.Value() };
            float wave = rng.Range(0f, 6.283f), turn = 0f, step = 0f, climb = trunkRadius * rng.Range(1.5f, 2.4f);
            Vector3 p = start;
            for (int i = 0; i < points; i++)
            {
                float t = i / (points - 1f), next = Mathf.Pow(t, 1.3f) * length;         // short steps near the trunk, where it bends most
                float loose = trunkRadius > 0f ? Mathf.Clamp01(next / (trunkRadius * 2f) - 0.5f) : 1f;
                turn = turn * 0.75f + rng.Range(-0.42f, 0.42f) * loose;
                p += new Vector3(Mathf.Cos(heading + turn), 0f, Mathf.Sin(heading + turn)) * (next - step);
                step = next;
                float thick = radius * Mathf.Pow(1f - t * 0.92f, 0.8f) * rng.Range(0.88f, 1.14f);
                if (trunkRadius > 0f) thick *= Mathf.Lerp(0.3f, 1f, Mathf.Clamp01(next / (trunkRadius * 0.55f)));   // the top end stays hidden inside the trunk
                float flank = trunkRadius > 0f ? climb * Mathf.Exp(-next / (0.62f * trunkRadius)) : 0f;
                float dip = thick * (0.12f + 0.75f * Mathf.Sin(wave + next * 2.6f) * loose);
                b.Points.Add(new Vector3(p.x, flank + dip - t * t * t * (radius * 0.55f + 0.05f), p.z));
                b.Radii.Add(thick);
            }
            Roots.Add(b);
            return b;
        }

        // ---------------------------------------------------------------- round broadleaf
        private void GrowBroadleaf(TreeRecipe r, TreeRng rng)
        {
            float bare = r.Height * r.TrunkFraction;
            float half = (r.Height - bare) * 0.5f;
            CrownCenter = new Vector3(0f, bare + half, 0f);
            CrownRadii = new Vector3(r.CrownRadius, half, r.CrownRadius);
            // The trunk runs on through the crown as its own leader, so there is no joint where it divides.
            float fork = bare * 1.05f;
            Branch trunk = AddTrunk(CrownCenter.y + half * 0.62f, r.TrunkRadius, 0.3f, r.CrownRadius * 0.16f, rng);
            int mains = rng.Chance(0.5f) ? 3 : 4;
            float spin = rng.Range(0f, 6.283f);
            for (int i = 0; i < mains; i++)
            {
                float a = spin + (i + rng.Range(-0.2f, 0.2f)) * 6.283f / mains;
                float reach = rng.Range(0.5f, 0.66f);
                Vector3 end = CrownCenter + new Vector3(Mathf.Cos(a) * CrownRadii.x * reach, CrownRadii.y * rng.Range(0.02f, 0.35f), Mathf.Sin(a) * CrownRadii.z * reach);
                AddLimb(PointAt(trunk, fork + r.TrunkRadius * rng.Range(-0.6f, 0.9f)), end, r.TrunkRadius * rng.Range(0.5f, 0.62f), 0.58f, rng, true);
            }

            // Clumps sit on a golden-angle spiral over the crown so they cover it evenly, then get pushed about.
            // The smaller they are beside the crown, the more it takes to cover it.
            int count = Mathf.Clamp(Mathf.RoundToInt(4.65f * r.Density * r.CrownRadius * half / (r.ClumpSize * r.ClumpSize)), 12, MAX_CLUMPS);
            float roll = rng.Range(0f, 6.283f);
            for (int i = 0; i < count; i++)
            {
                float y = Mathf.Lerp(-0.62f, 0.97f, (i + 0.5f) / count);
                float ring = Mathf.Sqrt(1f - y * y);
                float a = roll + i * GOLDEN_ANGLE + rng.Range(-0.35f, 0.35f);
                float k = rng.Range(0.62f, 0.86f);
                Vector3 d = new Vector3(Mathf.Cos(a) * ring, y, Mathf.Sin(a) * ring);
                Vector3 c = CrownCenter + Vector3.Scale(d, CrownRadii) * k;
                float size = r.ClumpSize * rng.Range(0.72f, 1.2f) * (y > 0.7f ? 0.85f : 1f);
                AddClump(c, size, rng.Range(0.62f, 0.78f), rng);
                if (i % 2 == 0) AddLimb(NearestOn(mains + 1, c), c, r.TrunkRadius * rng.Range(0.16f, 0.26f), 0.35f, rng);
            }
        }

        // ---------------------------------------------------------------- tall pine
        private void GrowPine(TreeRecipe r, TreeRng rng)
        {
            float bare = r.Height * r.TrunkFraction;
            float half = (r.Height - bare) * 0.5f;
            CrownCenter = new Vector3(0f, bare + half, 0f);
            CrownRadii = new Vector3(r.CrownRadius, half * 1.05f, r.CrownRadius);
            Branch trunk = AddTrunk(r.Height * 0.95f, r.TrunkRadius, 0.3f, r.CrownRadius * 0.3f, rng);

            // Few limbs with flat clouds of foliage at their ends: the gaps between the clouds are what makes it a pine.
            int limbs = Mathf.Clamp(Mathf.RoundToInt(3.15f * r.Density * Mathf.Pow(r.CrownRadius / r.ClumpSize, 1.5f)), 6, MAX_CLUMPS / 2);
            float roll = rng.Range(0f, 6.283f);
            for (int i = 0; i < limbs; i++)
            {
                float u = (i + rng.Range(0.1f, 0.9f)) / limbs;
                float a = roll + i * GOLDEN_ANGLE + rng.Range(-0.4f, 0.4f);
                float reach = r.CrownRadius * Mathf.Lerp(0.78f, 0.3f, u * u) * rng.Range(0.7f, 1.12f);
                Vector3 h = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                Vector3 from = PointAt(trunk, Mathf.Lerp(bare, r.Height * 0.9f, u));
                Vector3 tip = from + h * reach + Vector3.up * (reach * rng.Range(0.12f, 0.45f));
                AddLimb(from, tip, r.TrunkRadius * Mathf.Lerp(0.42f, 0.2f, u), 0.15f, rng, i % 2 == 0);
                float size = r.ClumpSize * Mathf.Lerp(1.05f, 0.8f, u) * rng.Range(0.85f, 1.15f);
                AddClump(tip + Vector3.up * size * 0.2f, size, 0.5f, rng);
                Vector3 side = new Vector3(-h.z, 0f, h.x) * (rng.Chance(0.5f) ? 1f : -1f);
                AddClump(Vector3.Lerp(from, tip, rng.Range(0.5f, 0.7f)) + side * size * 0.75f + Vector3.up * size * rng.Range(0.15f, 0.45f), size * 0.74f, 0.52f, rng);
            }
            Vector3 top = trunk.Points[trunk.Points.Count - 1];
            AddClump(top + Vector3.up * 0.1f, r.ClumpSize * 0.85f, 0.6f, rng);
            AddClump(top + (rng.OnSphere() * 0.45f - Vector3.up * 0.6f) * r.ClumpSize, r.ClumpSize * 0.9f, 0.55f, rng);
        }

        // ---------------------------------------------------------------- tiered fir
        private void GrowFir(TreeRecipe r, TreeRng rng)
        {
            float bare = r.Height * r.TrunkFraction;
            CrownCenter = new Vector3(0f, bare + (r.Height - bare) * 0.35f, 0f);
            CrownRadii = new Vector3(r.CrownRadius, (r.Height - bare) * 0.75f, r.CrownRadius);
            Branch trunk = AddTrunk(r.Height * 0.97f, r.TrunkRadius, 0.06f, r.Height * 0.022f, rng);

            float y = bare, roll = rng.Range(0f, 6.283f);
            int tier = 0;
            // A tall fir has longer boughs, further apart, but also more of them.
            float grown = Mathf.Sqrt(r.Height / 16f);
            // A few long boughs and thin patches on one side or another keep it from being a clean cone.
            float lean = rng.Range(0f, 6.283f);
            while (y < r.Height - 0.3f * grown)
            {
                float u = (y - bare) / (r.Height - bare);
                float cone = r.CrownRadius * Mathf.Pow(1f - u, 0.86f) * Mathf.Lerp(0.78f, 1f, Mathf.Clamp01(u * 7f)) + 0.2f * grown;
                float step = Mathf.Lerp(0.62f, 0.34f, u) * grown;
                int n = Mathf.RoundToInt(Mathf.Lerp(9f * grown, 5f, u) * Mathf.Lerp(0.85f, 1f, r.Density));
                Vector3 axis = PointAt(trunk, y);
                for (int k = 0; k < n; k++)
                {
                    float a = roll + (k + rng.Range(-0.32f, 0.32f)) * 6.283f / n;
                    float side = 1f + 0.14f * Mathf.Cos(a - lean + u * 5f);
                    float len = cone * side * (rng.Chance(0.16f) ? rng.Range(1.1f, 1.3f) : rng.Range(0.62f, 1.05f));
                    // Every bough leaves the trunk at its own height, so no level rings show.
                    float at = Mathf.Min(y + rng.Range(-0.75f, 0.75f) * step, r.Height - 0.3f * grown);
                    Boughs.Add(new Bough
                    {
                        Root = PointAt(trunk, at),
                        Out = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)),
                        Length = len,
                        Width = Mathf.Clamp(6.283f * cone / n * 1.2f, 0.55f * grown, 2.2f * grown) * rng.Range(0.8f, 1.15f),
                        Drop = len * Mathf.Lerp(0.55f, 0.32f, u) * rng.Range(0.7f, 1.25f),
                        Tone = rng.Value(),
                        Id = Boughs.Count
                    });
                    if (tier % 3 == 0 && k % 3 == 0 && u < 0.8f)
                        AddLimb(axis, axis + new Vector3(Mathf.Cos(a), -0.3f, Mathf.Sin(a)) * len * 0.75f, r.TrunkRadius * 0.16f, 0.2f, rng);
                }
                if (tier % 2 == 0)
                {
                    ShadowMasses.Add(new Clump { Center = axis - Vector3.up * cone * 0.28f, Radii = new Vector3(cone * 0.92f, Mathf.Max(0.5f * grown, step * 1.4f), cone * 0.92f), Tone = 0.5f, Id = tier });
                    Cores.Add(new Clump { Center = axis - Vector3.up * cone * 0.12f, Radii = new Vector3(cone * 0.5f, step * 2f, cone * 0.5f), Tone = 0.2f, Id = tier });
                }
                roll += GOLDEN_ANGLE;
                y += step * rng.Range(0.85f, 1.15f);
                tier++;
            }
        }
    }
}
