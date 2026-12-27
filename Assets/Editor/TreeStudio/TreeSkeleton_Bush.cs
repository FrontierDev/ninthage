using UnityEngine;

namespace Game.Editor.TreeStudio
{
    // Bushes: many thin stems from one foot, and masses of leaves down to the ground or nearly so. They are meshed and lit as trees are.
    internal sealed partial class TreeSkeleton
    {
        private const float BUSH_SWAY = 0.3f;

        private float _bumpPhase, _bumpDepth;   // the uneven outline

        public static TreeSkeleton Build(BushRecipe r)
        {
            TreeSkeleton s = new TreeSkeleton { Height = r.Height, Seed = r.Seed, Sway = BUSH_SWAY, TrunkRadius = r.StemRadius };
            TreeRng rng = new TreeRng(r.Seed);
            if (r.Archetype == BushArchetype.Invented)
            {
                s.GrowWildBush(r, rng);
                s.FlareTop = s.Branches[0].Points[s.Branches[0].Points.Count - 1].y;
                return s;
            }
            s._bumpPhase = rng.Range(0f, 6.283f);
            s._bumpDepth = r.Ragged;
            float foot = r.Height * r.Openness, half = (r.Height - foot) * 0.5f;
            // Shaded as one mass whose middle lies low, so the top and the flanks are light and the foot is dark.
            s.CrownCenter = new Vector3(0f, foot + half * 0.7f, 0f);
            s.CrownRadii = new Vector3(r.Radius, half * 1.3f, r.Radius);
            if (r.Archetype == BushArchetype.Thicket) s.GrowThicket(r, foot, rng);
            else s.GrowMound(r, foot, rng);
            s.FlareTop = s.Branches[0].Points[s.Branches[0].Points.Count - 1].y;
            return s;
        }

        // How far out the bush reaches in a direction: two or three broad lobes, never a circle.
        private float Reach(float angle) =>
            1f - _bumpDepth * (0.35f + 0.4f * Mathf.Sin(angle * 2f + _bumpPhase) + 0.25f * Mathf.Sin(angle * 3f + _bumpPhase * 2.3f));

        // Shrub and scrub: a dome of leaves that sits on the ground.
        private void GrowMound(BushRecipe r, float foot, TreeRng rng)
        {
            bool low = r.Archetype == BushArchetype.Scrub;
            float tall = r.Height - foot;
            int count = Mathf.Clamp(Mathf.RoundToInt((low ? 2.6f : 3.4f) * r.Density * r.Radius * (r.Radius + tall) * 0.5f / (r.ClumpSize * r.ClumpSize)), 7, MAX_CLUMPS);
            float roll = rng.Range(0f, 6.283f);
            for (int i = 0; i < count; i++)
            {
                // Even steps over the dome from its top (0) to its foot (1).
                float down = (i + 0.5f) / count, a = roll + i * GOLDEN_ANGLE + rng.Range(-0.3f, 0.3f);
                float ring = Mathf.Sqrt(1f - (1f - down) * (1f - down)), rise = low ? Mathf.Pow(1f - down, 0.6f) : 1f - down * 0.94f;
                float size = r.ClumpSize * rng.Range(0.7f, 1.2f), squat = low ? 0.62f : 0.76f;
                float spread = Mathf.Max(0f, r.Radius * ring * Reach(a) - size * 0.55f);
                float top = Mathf.Max(size * squat, foot + tall * rise * (1f - r.Ragged * rng.Range(0f, 0.45f)));
                Vector3 c = new Vector3(Mathf.Cos(a) * spread, Mathf.Max(size * squat * 0.55f, top - size * squat), Mathf.Sin(a) * spread);
                AddClump(c, size, squat * rng.Range(0.88f, 1.12f), rng);
            }
            GrowStems(r, rng);
        }

        // Thicket: stems that rise and lean apart, leafy from the knee up, with ground showing between their feet.
        private void GrowThicket(BushRecipe r, float foot, TreeRng rng)
        {
            float roll = rng.Range(0f, 6.283f);
            int perStem = Mathf.Max(2, Mathf.RoundToInt(3.6f * r.Density * (r.Height / 4.4f) * (0.72f / r.ClumpSize)));
            for (int i = 0; i < r.StemCount; i++)
            {
                float a = roll + i * GOLDEN_ANGLE + rng.Range(-0.3f, 0.3f), out1 = Mathf.Sqrt((i + 0.4f) / r.StemCount);
                float reach = r.Radius * out1 * Reach(a), tall = r.Height * Mathf.Lerp(1f, 0.62f, out1) * rng.Range(0.86f, 1f);
                Vector3 way = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                // The stem ends inside its top mass of leaves.
                float end = Mathf.Max(tall * 0.4f, tall - r.ClumpSize * 0.8f);
                Branch stem = AddStem(way * (r.Radius * 0.22f * out1), way, reach, end, r.StemRadius * rng.Range(0.7f, 1.1f), rng);
                for (int k = 0; k < perStem; k++)
                {
                    float u = (k + rng.Range(0.3f, 0.7f)) / perStem;
                    float size = r.ClumpSize * Mathf.Lerp(1.1f, 0.8f, u) * rng.Range(0.75f, 1.2f);
                    bool top = k == perStem - 1;
                    Vector3 at = PointAt(stem, top ? end : Mathf.Lerp(Mathf.Min(foot + size * 0.5f, end), end, u));
                    Vector3 off = rng.OnSphere() * (size * (top ? 0.2f : 0.55f));
                    AddClump(at + new Vector3(off.x, off.y * 0.4f, off.z), size, rng.Range(0.75f, 0.95f), rng);
                }
            }
        }

        // The few stems of a mound, which show where the leaves are thin.
        private void GrowStems(BushRecipe r, TreeRng rng)
        {
            bool low = r.Archetype == BushArchetype.Scrub;
            float roll = rng.Range(0f, 6.283f);
            for (int i = 0; i < Mathf.Max(1, r.StemCount); i++)
            {
                float a = roll + i * GOLDEN_ANGLE;
                Vector3 way = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                AddStem(way * (r.StemRadius * 2f), way, r.Radius * rng.Range(0.35f, 0.65f), r.Height * (low ? 0.3f : rng.Range(0.45f, 0.68f)), r.StemRadius * rng.Range(0.7f, 1.1f), rng);
            }
        }

        // Leaves the ground nearly upright and leans out more and more.
        private Branch AddStem(Vector3 foot, Vector3 way, float reach, float tall, float radius, TreeRng rng)
        {
            const int POINTS = 6;
            Branch b = new Branch { Tone = rng.Value(), Main = true };
            Vector3 aside = new Vector3(-way.z, 0f, way.x) * (reach * rng.Range(-0.2f, 0.2f));
            for (int i = 0; i < POINTS; i++)
            {
                float u = i == 0 ? 0f : (i - 1f) / (POINTS - 2f);
                Vector3 p = foot + way * (Mathf.Max(0f, reach - foot.magnitude) * Mathf.Pow(u, 1.5f)) + aside * Mathf.Sin(u * 3f);
                p.y = i == 0 ? -0.25f : tall * u;
                b.Points.Add(p);
                b.Radii.Add(Mathf.Max(0.012f, radius * Mathf.Lerp(1f, 0.35f, u)));
            }
            Branches.Add(b);
            return b;
        }
    }
}
