using UnityEngine;

namespace Game.Editor.TreeStudio
{
    // Young trees: a whip of a stem with a few shoots. Not small copies of the grown ones, which would look like toys.
    internal sealed partial class TreeSkeleton
    {
        private void GrowSapling(TreeRecipe r, TreeRng rng)
        {
            bool fir = r.Archetype == TreeArchetype.TieredFir, pine = r.Archetype == TreeArchetype.TallPine;
            float bare = r.Height * r.TrunkFraction, half = (r.Height - bare) * 0.5f;
            CrownCenter = new Vector3(0f, bare + half, 0f);
            CrownRadii = new Vector3(r.CrownRadius, half, r.CrownRadius);
            Branch stem = AddTrunk(r.Height * 0.95f, r.TrunkRadius, 0.25f, r.Height * (fir ? 0.02f : 0.07f), rng);
            float roll = rng.Range(0f, 6.283f);
            if (fir) GrowYoungBoughs(r, stem, bare, roll, rng);
            else if (pine) GrowWhorls(r, stem, bare, roll, rng);
            else GrowShoots(r, stem, bare, roll, rng);
        }

        // Broadleaf: shoots one after the other up the stem, reaching for the light, each with a spray of leaves at its end.
        private void GrowShoots(TreeRecipe r, Branch stem, float bare, float roll, TreeRng rng)
        {
            const int SHOOTS = 15;
            for (int i = 0; i < SHOOTS; i++)
            {
                float u = (i + rng.Range(0.1f, 0.7f)) / SHOOTS, a = roll + i * GOLDEN_ANGLE + rng.Range(-0.4f, 0.4f);
                Vector3 from = PointAt(stem, Mathf.Lerp(bare, r.Height * 0.85f, u));
                float reach = r.CrownRadius * Mathf.Lerp(0.95f, 0.35f, u) * rng.Range(0.65f, 1.1f);
                Vector3 tip = from + new Vector3(Mathf.Cos(a) * reach, reach * rng.Range(0.6f, 1.1f), Mathf.Sin(a) * reach);
                AddLimb(from, tip, r.TrunkRadius * 0.45f, 0.3f, rng);
                AddClump(tip, r.ClumpSize * Mathf.Lerp(1.1f, 0.8f, u) * rng.Range(0.75f, 1.2f), 0.7f, rng);
                if (i % 2 == 0) AddClump(Vector3.Lerp(from, tip, 0.5f), r.ClumpSize * 0.6f, 0.7f, rng);
            }
            AddClump(stem.Points[stem.Points.Count - 1], r.ClumpSize * 0.75f, 1.15f, rng);
        }

        // Pine: one ring of shoots for each year, bare stem between them, a tuft at each end.
        private void GrowWhorls(TreeRecipe r, Branch stem, float bare, float roll, TreeRng rng)
        {
            const int YEARS = 5, SHOOTS = 5;
            for (int year = 0; year < YEARS; year++)
            {
                float u = year / (YEARS - 1f);
                Vector3 from = PointAt(stem, Mathf.Lerp(bare, r.Height * 0.78f, u));
                for (int i = 0; i < SHOOTS; i++)
                {
                    float a = roll + year * 0.8f + (i + rng.Range(-0.2f, 0.2f)) * 6.283f / SHOOTS;
                    float reach = r.CrownRadius * Mathf.Lerp(0.95f, 0.45f, u) * rng.Range(0.7f, 1.1f);
                    Vector3 tip = from + new Vector3(Mathf.Cos(a) * reach, reach * rng.Range(0.4f, 0.8f), Mathf.Sin(a) * reach);
                    AddLimb(from, tip, r.TrunkRadius * 0.45f, 0.15f, rng);
                    AddClump(tip, r.ClumpSize * Mathf.Lerp(1f, 0.75f, u) * rng.Range(0.85f, 1.15f), 0.85f, rng);
                }
            }
            AddClump(stem.Points[stem.Points.Count - 1], r.ClumpSize * 0.7f, 1.6f, rng);
        }

        // Fir: thin tiers with the stem showing between them, and a bare leader.
        private void GrowYoungBoughs(TreeRecipe r, Branch stem, float bare, float roll, TreeRng rng)
        {
            const int TIERS = 14, BOUGHS = 7;
            for (int tier = 0; tier < TIERS; tier++)
            {
                float u = tier / (TIERS - 1f), y = Mathf.Lerp(bare, r.Height * 0.9f, Mathf.Pow(u, 0.85f));
                for (int i = 0; i < BOUGHS; i++)
                {
                    float a = roll + tier * 0.52f + (i + rng.Range(-0.2f, 0.2f)) * 6.283f / BOUGHS;
                    float length = r.CrownRadius * Mathf.Lerp(1.1f, 0.3f, u) * rng.Range(0.75f, 1.12f);
                    Boughs.Add(new Bough
                    {
                        Root = PointAt(stem, y) + Vector3.up * (r.Height * rng.Range(-0.02f, 0.02f)), Out = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)),
                        Length = length, Width = length * 0.8f, Drop = length * Mathf.Lerp(0.6f, 1f, u), Tone = rng.Value(), Id = Boughs.Count
                    });
                }
                ShadowMasses.Add(new Clump { Center = PointAt(stem, y), Radii = new Vector3(1f, 0.35f, 1f) * (r.CrownRadius * Mathf.Lerp(0.8f, 0.2f, u)), Id = tier });
            }
        }
    }
}
