using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    // Trees that have died: bare wood, some of it broken off, standing or lying on the ground.
    internal sealed partial class TreeSkeleton
    {
        private const float SUNK = 0.35f;   // metres below the ground at which the underside of a fallen tree ends
        private const float MIN_TWIG = 0.03f;   // metres; anything thinner breaks up into dots a little way off

        private void GrowDead(TreeRecipe r, TreeRng rng)
        {
            bool fallen = r.Form == TreeForm.Fallen, fir = r.Archetype == TreeArchetype.TieredFir, pine = r.Archetype == TreeArchetype.TallPine;
            float bare = r.Height * r.TrunkFraction, whole = r.Height * (fir ? 0.97f : pine ? 0.95f : 0.86f), top = whole * r.Broken;
            CrownCenter = new Vector3(0f, bare + (r.Height - bare) * 0.5f, 0f);
            CrownRadii = new Vector3(r.CrownRadius, (r.Height - bare) * 0.5f, r.CrownRadius);
            float bow = (fir ? r.Height * 0.022f : r.CrownRadius * (pine ? 0.3f : 0.16f)) * (fallen ? 0.35f : 1f);
            Branch trunk = AddTrunk(top, r.TrunkRadius, Mathf.Lerp(1f, fir ? 0.06f : 0.24f, r.Broken), bow, rng);
            trunk.SnappedEnd = r.Broken < 0.87f;
            FlareTop = top;
            Uprooted = fallen && r.Uprooted;

            // Dead wood loses its ends, and a fall breaks most of what is left.
            float snap = fallen ? 0.6f : 0.3f;
            if (fir) GrowBareBoughs(r, trunk, bare, top, snap, rng);
            else GrowBareLimbs(r, trunk, pine, bare, top, snap, rng);

            if (!fallen)
            {
                GrowRoots(r);
                return;
            }
            if (Uprooted)
            {
                TreeRecipe torn = r.With(r.RootReach * 0.62f);
                GrowRoots(torn);
                trunk.Points[0] = Vector3.up * (-0.1f * r.TrunkRadius);   // nothing of the trunk shows below the roots
            }
            else CutOff(r, trunk, rng);
            Lie(r, trunk);
        }

        // Crooked limbs that fork twice.
        private void GrowBareLimbs(TreeRecipe r, Branch trunk, bool pine, float bare, float top, float snap, TreeRng rng)
        {
            int limbs = pine ? 11 : 7;
            float roll = rng.Range(0f, 6.283f);
            for (int i = 0; i < limbs; i++)
            {
                float u = (i + rng.Range(0.1f, 0.8f)) / limbs;
                float y = Mathf.Lerp(bare, r.Height * (pine ? 0.9f : 0.7f), u);
                if (y > top * 0.96f) continue;
                float a = roll + i * GOLDEN_ANGLE + rng.Range(-0.35f, 0.35f);
                float rise = pine ? rng.Range(0.05f, 0.4f) : Mathf.Lerp(0.55f, 1.5f, u) * rng.Range(0.8f, 1.2f);
                float length = r.CrownRadius * (pine ? Mathf.Lerp(0.85f, 0.35f, u * u) : Mathf.Lerp(0.95f, 0.7f, u)) * rng.Range(0.75f, 1.1f);
                float radius = r.TrunkRadius * (pine ? Mathf.Lerp(0.3f, 0.16f, u) : Mathf.Lerp(0.52f, 0.3f, u));
                AddBareLimb(PointAt(trunk, y), new Vector3(Mathf.Cos(a), rise, Mathf.Sin(a)).normalized, length, radius, 0, pine ? 1 : 2, snap, rng);
            }
        }

        // The thin drooping sticks that a dead fir keeps.
        private void GrowBareBoughs(TreeRecipe r, Branch trunk, float bare, float top, float snap, TreeRng rng)
        {
            const int STICKS = 42;
            float roll = rng.Range(0f, 6.283f);
            for (int i = 0; i < STICKS; i++)
            {
                float u = (i + rng.Range(0f, 0.9f)) / STICKS, y = Mathf.Lerp(bare + r.Height * 0.05f, r.Height * 0.95f, u);
                if (y > top * 0.97f) continue;
                float a = roll + i * GOLDEN_ANGLE + rng.Range(-0.4f, 0.4f);
                float length = r.CrownRadius * Mathf.Pow(1f - u, 0.8f) * rng.Range(0.45f, 0.95f) + 0.3f;
                AddBareLimb(PointAt(trunk, y), new Vector3(Mathf.Cos(a), rng.Range(-0.35f, 0.05f), Mathf.Sin(a)).normalized, length,
                    r.TrunkRadius * Mathf.Lerp(0.15f, 0.07f, u), i % 3 == 0 ? 0 : 1, 1, snap, rng);
            }
        }

        private void AddBareLimb(Vector3 from, Vector3 heading, float length, float radius, int level, int deepest, float snap, TreeRng rng)
        {
            Branch b = new Branch { Tone = rng.Value(), Main = level == 0, Level = level, SnappedEnd = rng.Chance(snap) };
            int points = level == 0 ? 6 : 4;
            if (b.SnappedEnd) length *= rng.Range(0.3f, 0.7f);
            float thin = b.SnappedEnd ? 0.55f : 0.12f;
            Vector3 p = from, turn = Vector3.zero;
            for (int i = 0; i < points; i++)
            {
                b.Points.Add(p);
                b.Radii.Add(Mathf.Max(MIN_TWIG, radius * Mathf.Lerp(1f, thin, i / (points - 1f))));
                turn = turn * 0.4f + rng.OnSphere() * 0.3f;
                heading = (heading + turn + Vector3.up * 0.05f).normalized;
                p += heading * (length / (points - 1f));
            }
            Branches.Add(b);
            if (level >= deepest) return;
            int forks = level == 0 ? 3 : 2;
            for (int i = 0; i < forks; i++)
            {
                int at = Mathf.Min(points - 1, 2 + i * (points - 2) / forks);
                Vector3 along = (b.Points[at] - b.Points[at - 1]).normalized;
                Vector3 aside = Vector3.Cross(along, rng.OnSphere()).normalized;
                AddBareLimb(b.Points[at], (along + aside * rng.Range(0.6f, 1.1f) + Vector3.up * 0.15f).normalized, length * rng.Range(0.4f, 0.65f), b.Radii[at] * 0.68f, level + 1, deepest, snap, rng);
            }
        }

        // Leaves the foot of the trunk standing with its roots, and starts the fallen part where it broke.
        private void CutOff(TreeRecipe r, Branch trunk, TreeRng rng)
        {
            CutAt = r.TrunkRadius * rng.Range(0.9f, 1.7f);
            Vector3 cut = PointAt(trunk, CutAt);
            Stump = new TreeSkeleton { Height = r.Height, Sway = 0.3f, Form = TreeForm.Dead, TrunkRadius = r.TrunkRadius, FlareTop = FlareTop, CrownCenter = CrownCenter, CrownRadii = CrownRadii };
            Branch foot = new Branch { Tone = trunk.Tone, Main = true, SnappedEnd = true };
            const int RINGS = 5;
            for (int i = 0; i <= RINGS; i++)
            {
                float y = i == 0 ? trunk.Points[0].y : CutAt * (i - 1f) / (RINGS - 1f);
                Vector3 p = i == 0 ? trunk.Points[0] : PointAt(trunk, y);
                foot.Points.Add(p);
                foot.Radii.Add(r.TrunkRadius);
            }
            Stump.Branches.Add(foot);
            Stump.GrowRoots(r);
            Roots.AddRange(Stump.Roots);   // the fallen part has the same ridges where it broke

            while (trunk.Points.Count > 2 && trunk.Points[0].y < CutAt)
            {
                trunk.Points.RemoveAt(0);
                trunk.Radii.RemoveAt(0);
            }
            trunk.Points.Insert(0, cut);
            trunk.Radii.Insert(0, r.TrunkRadius);
            trunk.SnappedStart = true;
        }

        private void Lie(TreeRecipe r, Branch trunk)
        {
            int last = trunk.Points.Count - 1;
            LieLength = trunk.Points[last].y - CutAt;
            LiesFrom = r.TrunkRadius * (Uprooted ? 1.4f : 0.95f);
            LiesTo = trunk.Radii[last] * 0.6f;
            // What would lie under the ground is left out.
            foreach (List<Branch> wood in new[] { Branches, Roots })
                for (int i = wood.Count - 1; i >= (wood == Branches ? 1 : 0); i--)
                {
                    Branch b = wood[i];
                    if (wood == Roots && !Uprooted) break;
                    int keep = 0;
                    while (keep < b.Points.Count && Laid(b.Points[keep]).y > -SUNK) keep++;
                    if (keep == b.Points.Count) continue;
                    keep++;   // the last piece goes into the ground
                    b.SnappedEnd = false;
                    if (keep < 3) wood.RemoveAt(i);
                    else
                    {
                        b.Points.RemoveRange(keep, b.Points.Count - keep);
                        b.Radii.RemoveRange(keep, b.Radii.Count - keep);
                    }
                }
        }

        /// <summary>The middle of a fallen trunk and its radius there, from 0 at its thick end to 1 at its thin one.</summary>
        public Vector3 LogAt(float share, out float radius)
        {
            Branch trunk = Branches[0];
            int last = trunk.Points.Count - 1;
            float y = Mathf.Lerp(CutAt, trunk.Points[last].y, share);
            int i = 1;
            while (i < last && trunk.Points[i].y < y) i++;
            float between = Mathf.InverseLerp(trunk.Points[i - 1].y, trunk.Points[i].y, y);
            radius = Mathf.Lerp(trunk.Radii[i - 1], trunk.Radii[i], between);
            return Laid(Vector3.Lerp(trunk.Points[i - 1], trunk.Points[i], between));
        }

        /// <summary>Where a point of the standing tree comes to lie.</summary>
        public Vector3 Laid(Vector3 p) => new Vector3(0f, LiesFrom, 0f) + LaidDirection(p - Vector3.up * CutAt) + Vector3.right * (Stump != null ? LiesFrom * 2.3f : 0f);

        public Vector3 LaidDirection(Vector3 d)
        {
            float down = (LiesFrom - LiesTo) / LieLength, level = Mathf.Sqrt(1f - down * down);
            return new Vector3(d.y * level - d.x * down, -d.y * down - d.x * level, d.z);
        }
    }
}
