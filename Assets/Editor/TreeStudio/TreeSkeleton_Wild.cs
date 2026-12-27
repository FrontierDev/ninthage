using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>A long leaf or a strand of leaves: a strip along a line of points.</summary>
    internal struct Frond
    {
        public Vector3[] Points;
        public float Width;
        public bool Strand;   // hangs and repeats its picture; a plume shows its picture once from foot to tip
        public float Tone;
        public int Id;
    }

    /// <summary>A mushroom's cap.</summary>
    internal struct Cap
    {
        public Vector3 Rim;    // the middle of its lower edge
        public Vector3 Axis;
        public float Radius, Tall, Tone;
        public int Id;
    }

    /// <summary>A crystal.</summary>
    internal struct Shard
    {
        public Vector3 Foot, Along;   // Along: to its tip
        public float Radius, Tone;
        public int Id;
    }

    // Plants that exist nowhere: any trunk, any limbs and any crown a WildShape describes, dead and fallen ones too.
    internal sealed partial class TreeSkeleton
    {
        private const float ROLLS_UP = 1.5f;     // limbs that bend more than this have short steps at their ends, like a young fern
        private const int MAX_TIPS = 48, MAX_FRONDS = 420, MAX_SHARDS = 220;
        private const float ROOTED = 0.12f;      // bushes whose stems show less than this have none: plumes and shards come out of the ground

        public WildShape Wild;                   // null for known plants
        public Vector4 LeafTile = new Vector4(TreeMesher.LEAF_U0, TreeMesher.LEAF_U1, 0.001f, 0.999f);   // of clumps, in the leaf texture: left, right, bottom, top
        public readonly List<Frond> Fronds = new List<Frond>();
        public readonly List<Cap> Caps = new List<Cap>();
        public readonly List<Shard> Shards = new List<Shard>();
        public readonly List<Clump> Pods = new List<Clump>();

        // Where a limb ends and part of the crown grows.
        private struct Tip
        {
            public Vector3 At, Along;
            public float Size;    // of the crown's part here, metres
            public float Share;   // of the density, less where several grow close together
        }

        private readonly List<Tip> _tips = new List<Tip>();

        private void UseWild(WildShape w)
        {
            Wild = w;
            LeafTile = WildAtlas.Tile(w.Leaf == WildLeaf.Blades ? 1 : 0, 0);
        }

        // ---------------------------------------------------------------- trees
        private void GrowWild(TreeRecipe r, TreeRng rng)
        {
            bool fallen = r.Form == TreeForm.Fallen;
            WildShape w = r.Form == TreeForm.Sapling ? r.Wild.Young() : r.Wild;
            UseWild(w);
            float above = r.ClumpSize * (w.Crown == WildCrown.Plumes ? 0.6f : w.Crown == WildCrown.Shards ? 1.2f : w.Flatten);
            float whole = Mathf.Max(r.Height * 0.6f, r.Height - above), top = Bare ? whole * r.Broken : whole;
            float spin = rng.Range(0f, 6.283f), calm = fallen ? 0.35f : 1f;   // a trunk that lies has to be nearly straight
            int trunks = Mathf.Clamp(w.Trunks, 1, 5);
            for (int t = 0; t < trunks; t++) AddWildTrunk(r, w, t, trunks, spin, whole, top, calm, rng);
            FlareTop = top;
            Uprooted = fallen && r.Uprooted;

            float bare = Mathf.Clamp01(r.TrunkFraction * r.Height / whole), snap = fallen ? 0.6f : Bare ? 0.3f : 0f, roll = rng.Range(0f, 6.283f);
            int limbs = Mathf.Clamp(w.Limbs, 0, MAX_TIPS >> Mathf.Clamp(w.Forks, 0, 3));
            for (int i = 0; i < limbs; i++)
            {
                float climb = Mathf.Lerp((i + rng.Range(0.1f, 0.9f)) / limbs, 1f, Mathf.Clamp01(w.Gather)), u = Mathf.Lerp(bare, 0.99f, climb);
                float outline = Mathf.Lerp(1f, Mathf.Lerp(0.3f, 1f, w.Outline > 0f ? climb : 1f - climb), Mathf.Abs(w.Outline));
                float reach = Mathf.Max(r.CrownRadius * 0.15f, r.CrownRadius - r.ClumpSize * 0.7f) * outline * rng.Range(0.78f, 1.1f);
                float a = roll + i * GOLDEN_ANGLE + rng.Range(-0.3f, 0.3f), thick = r.TrunkRadius * Mathf.Lerp(0.42f, 0.24f, climb) * rng.Range(0.85f, 1.15f);
                if (Bare && u * whole > top * 0.97f) continue;   // it went with the top
                Vector3 from = PointAt(Branches[i % trunks], u * whole);
                AddWildLimb(from, a, Mathf.Atan(w.Rise) + rng.Range(-0.12f, 0.12f), reach, thick, r.ClumpSize * rng.Range(0.8f, 1.15f), Mathf.Clamp(w.Forks, 0, 3), 0, snap, w, rng);
            }
            if (Bare)
            {
                CrownCenter = Vector3.up * (r.Height * 0.6f);
                CrownRadii = new Vector3(r.CrownRadius, r.Height * 0.4f, r.CrownRadius);
                FinishBare(r, Branches[0], trunks, rng);
                return;
            }
            // The trunks end in the crown too, unless a ring of limbs starts there.
            if (w.Gather < 0.8f || limbs == 0)
                for (int t = 0; t < trunks; t++)
                {
                    List<Vector3> p = Branches[t].Points;
                    _tips.Add(new Tip { At = p[p.Count - 1], Along = (p[p.Count - 1] - p[p.Count - 2]).normalized, Size = r.ClumpSize * (limbs == 0 ? 1f : 1.1f), Share = 1f });
                }
            foreach (Tip tip in _tips) GrowCrown(tip, r.Density * tip.Share, r.Height, w, rng);
            MeasureCrown();
            HangPods(w, rng);
            if (r.Form == TreeForm.Grown) GrowRoots(r);
        }

        private void AddWildTrunk(TreeRecipe r, WildShape w, int index, int count, float spin, float whole, float top, float calm, TreeRng rng)
        {
            Branch b = new Branch { Tone = rng.Value(), Main = true, Trunk = true, SnappedEnd = top < whole * 0.87f };
            int rings = 11 + Mathf.RoundToInt(Mathf.Clamp(w.Coil * w.Turns * 9f, 0f, 16f));
            float phase = spin + index * 6.283f / count, over = spin * 2.7f, radius = r.TrunkRadius * (count == 1 ? 1f : 0.62f);
            float foot = count == 1 ? 0f : r.TrunkRadius * 0.62f, winds = w.Coil * r.CrownRadius * 0.32f * calm;
            for (int i = 0; i <= rings; i++)
            {
                float v = i == 0 ? 0f : Mathf.Pow((i - 1f) / (rings - 1f), 1.35f), y = v * top, u = y / whole;
                float turn = phase + w.Turns * 6.283f * u, wide = foot + winds * Mathf.Clamp01(u * 3f) * (1f - 0.45f * u);
                Vector3 p = Flat(turn) * wide + Flat(phase) * (w.Spread * r.CrownRadius * 0.6f * calm * Mathf.Pow(u, 1.4f)) + Flat(over) * ((w.Lean * 0.9f + 0.06f) * r.CrownRadius * calm * u * u);
                p.y = i == 0 ? Mathf.Min(-1.2f * r.TrunkRadius, -0.2f) : y;
                float belly = (u - 0.26f) / 0.2f;
                b.Points.Add(p);
                b.Radii.Add(radius * Mathf.Lerp(1f, w.Taper, u) * (1f + w.Swell * Mathf.Exp(-belly * belly)));
            }
            Branches.Add(b);
        }

        private static Vector3 Flat(float angle) => new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));

        // The line of a limb that starts at a pitch and bends on its way, one unit long, in the plane of its heading.
        private static Vector2[] BendLine(float pitch, float curl)
        {
            bool rolls = Mathf.Abs(curl) > ROLLS_UP;
            int steps = rolls ? 13 : 6;
            Vector2[] line = new Vector2[steps + 1];
            for (int i = 1; i <= steps; i++)
            {
                float t = i / (float)steps, step = (rolls ? Mathf.Lerp(2f, 0.35f, Mathf.Sqrt(t)) : 1f) / steps;
                pitch += curl * (rolls ? 6f * t * t : 1.7f) / steps;
                line[i] = line[i - 1] + new Vector2(Mathf.Cos(pitch), Mathf.Sin(pitch)) * step;
            }
            return line;
        }

        private void AddWildLimb(Vector3 from, float heading, float pitch, float reach, float radius, float size, int forks, int level, float snap, WildShape w, TreeRng rng)
        {
            float curl = level == 0 ? w.Curl : w.Curl * 0.5f;
            Branch b = new Branch { Tone = rng.Value(), Main = level == 0, Level = level, SnappedEnd = rng.Chance(snap) };
            Vector2[] line = BendLine(pitch, curl);
            float widest = 0.3f;
            foreach (Vector2 p in line) widest = Mathf.Max(widest, p.x);
            float length = Mathf.Min(reach / widest, reach * 1.7f), aside = rng.Range(-0.1f, 0.1f) * reach;
            int last = b.SnappedEnd ? Mathf.Max(2, line.Length / 2) : line.Length - 1;
            Vector3 way = Flat(heading), across = Flat(heading + 1.571f);
            for (int i = 0; i <= last; i++)
            {
                float t = i / (line.Length - 1f);
                Vector3 p = from + way * (line[i].x * length) + across * (aside * t * t);
                p.y = Mathf.Max(from.y + line[i].y * length, Mathf.Min(from.y, size * 0.4f));   // never into the ground
                b.Points.Add(p);
                b.Radii.Add(Mathf.Max(MIN_TWIG, radius * Mathf.Lerp(1f, 0.38f, t)));
            }
            Branches.Add(b);
            if (b.SnappedEnd) return;
            Vector3 end = b.Points[last], along = (end - b.Points[last - 1]).normalized;
            if (forks == 0)
            {
                if (Bare) return;
                if (Mathf.Abs(curl) <= ROLLS_UP) _tips.Add(new Tip { At = end, Along = along, Size = size, Share = 1f });
                else
                    // A limb that rolls up carries small pieces round its outside, so that the roll shows.
                    for (int i = 5; i <= last && _tips.Count < MAX_TIPS; i += 2)
                    {
                        Vector3 ahead = (b.Points[i] - b.Points[i - 1]).normalized, away = Vector3.Cross(across, ahead) * -Mathf.Sign(curl);
                        _tips.Add(new Tip { At = b.Points[i] + away * (b.Radii[i] * 0.5f), Along = away, Size = size * Mathf.Lerp(0.85f, 0.42f, i / (float)last), Share = 0.55f });
                    }
                return;
            }
            // Both go on nearly the way the limb went, a little back toward the way it started.
            float on = Mathf.Lerp(Mathf.Atan2(along.y, new Vector2(along.x, along.z).magnitude), Mathf.Atan(w.Rise), 0.35f);
            for (int side = -1; side <= 1; side += 2)
                AddWildLimb(end, heading + side * rng.Range(0.4f, 0.75f), on + rng.Range(-0.15f, 0.25f), reach * 0.55f, b.Radii[last], size * 0.82f, forks - 1, level + 1, snap, w, rng);
        }

        // What dead and fallen ones share with those of the known trees.
        private void FinishBare(TreeRecipe r, Branch trunk, int trunks, TreeRng rng)
        {
            if (Form == TreeForm.Dead)
            {
                GrowRoots(r);
                return;
            }
            if (Uprooted)
            {
                GrowRoots(r.With(r.RootReach * 0.62f));
                for (int t = 0; t < trunks; t++) Branches[t].Points[0] = Branches[t].Points[1] - Vector3.up * (0.1f * r.TrunkRadius);
            }
            else
            {
                CutOff(r, trunk, rng);
                Stump.Wild = Wild;
                for (int t = 1; t < trunks; t++) CutTwin(Branches[t]);
            }
            Lie(r, trunk);
        }

        // The other trunks break where the first one does.
        private void CutTwin(Branch b)
        {
            Vector3 cut = PointAt(b, CutAt);
            Branch foot = new Branch { Tone = b.Tone, Main = true, Trunk = true, SnappedEnd = true };
            while (b.Points.Count > 2 && b.Points[0].y < CutAt)
            {
                foot.Points.Add(b.Points[0]);
                foot.Radii.Add(b.Radii[0]);
                b.Points.RemoveAt(0);
                b.Radii.RemoveAt(0);
            }
            foot.Points.Add(cut);
            foot.Radii.Add(b.Radii[0]);
            b.Points.Insert(0, cut);
            b.Radii.Insert(0, b.Radii[0]);
            b.SnappedStart = true;
            Stump.Branches.Add(foot);
        }

        // ---------------------------------------------------------------- bushes
        private void GrowWildBush(BushRecipe r, TreeRng rng)
        {
            WildShape w = r.Wild;
            UseWild(w);
            bool rooted = r.Openness < ROOTED && (w.Crown == WildCrown.Plumes || w.Crown == WildCrown.Shards);
            int count = Mathf.Clamp(Mathf.RoundToInt(r.StemCount * (rooted ? 2.4f * r.Density : 1f)), 1, rooted ? 60 : MAX_TIPS);
            float roll = rng.Range(0f, 6.283f), widest = 0.001f, tallest = 0.001f;
            List<Branch> stems = new List<Branch>();
            for (int i = 0; i < count; i++)
            {
                float out1 = Mathf.Sqrt((i + 0.4f) / count), a = roll + i * GOLDEN_ANGLE + rng.Range(-0.3f, 0.3f), length = Mathf.Lerp(1f, 0.72f, out1) * rng.Range(0.8f, 1.05f);
                // Those in the middle stand up, those outside do what the shape says.
                Vector2[] line = BendLine(Mathf.Lerp(1.5f, Mathf.Atan(w.Rise), Mathf.Lerp(0.25f, 1f, out1)), w.Curl * Mathf.Lerp(0.6f, 1f, out1));
                Branch b = new Branch { Tone = rng.Value(), Main = true };
                float wave = rng.Range(0f, 6.283f);
                for (int k = 0; k < line.Length; k++)
                {
                    float t = k / (line.Length - 1f), aside = w.Coil * 0.16f * (Mathf.Sin(wave + t * w.Turns * 6.283f) - Mathf.Sin(wave)) * t;
                    Vector3 p = Flat(a) * (0.05f + 0.1f * out1 + line[k].x * length) + Flat(a + 1.571f) * aside + Vector3.up * (line[k].y * length);
                    b.Points.Add(p);
                    widest = Mathf.Max(widest, new Vector2(p.x, p.z).magnitude);
                    tallest = Mathf.Max(tallest, p.y);
                }
                stems.Add(b);
            }
            // Stretched to the size the recipe gives, with room for what grows at the ends.
            float room = rooted ? 0f : r.ClumpSize, over = room * (w.Crown == WildCrown.Caps ? w.Flatten : 0.6f);
            Vector3 stretch = new Vector3(Mathf.Max(r.Radius * 0.25f, r.Radius - room * 0.8f) / widest, Mathf.Max(r.Height * 0.4f, r.Height - over) / tallest, 0f);
            foreach (Branch b in stems)
            {
                for (int k = 0; k < b.Points.Count; k++)
                {
                    Vector3 p = b.Points[k];
                    b.Points[k] = new Vector3(p.x * stretch.x, Mathf.Max(p.y * stretch.y, k == 0 ? 0f : 0.06f), p.z * stretch.x);
                    b.Radii.Add(Mathf.Max(0.012f, r.StemRadius * Mathf.Lerp(1f, 0.4f, k / (b.Points.Count - 1f))));
                }
                int last = b.Points.Count - 1;
                if (rooted && w.Crown == WildCrown.Plumes) AddFrond(b.Points.ToArray(), r.ClumpSize, false, rng);
                else if (rooted) AddShard(b.Points[0] - Vector3.up * 0.15f, (b.Points[last] - b.Points[0]) * (Mathf.Lerp(1.4f, 0.6f, Mathf.Sqrt((b.Points[last] - Vector3.up * b.Points[last].y).magnitude / r.Radius)) * rng.Range(0.65f, 1.1f)), r.ClumpSize * rng.Range(0.24f, 0.46f), rng);
                else
                {
                    b.Points[0] -= Vector3.up * 0.25f;
                    Branches.Add(b);
                    void Grow(int k, float size, float share) => _tips.Add(new Tip { At = b.Points[k], Along = (b.Points[k] - b.Points[k - 1]).normalized, Size = r.ClumpSize * size, Share = share });
                    Grow(last, rng.Range(0.7f, 1.15f), 1f);
                    // Leaves grow along the stems too, a single mass at a time.
                    if (w.Crown == WildCrown.Clouds)
                        for (int k = last / 2; k < last && _tips.Count < MAX_TIPS; k++) Grow(k, rng.Range(0.45f, 0.75f), 0.34f);
                }
            }
            if (Branches.Count == 0) Branches.Add(new Branch { Points = { Vector3.up * -0.3f, Vector3.up * 0.1f }, Radii = { r.StemRadius, r.StemRadius }, Main = true });
            foreach (Tip tip in _tips) GrowCrown(tip, r.Density * tip.Share, r.Height, w, rng);
            if (rooted) ShadowMasses.Add(new Clump { Center = Vector3.up * (r.Height * 0.36f), Radii = new Vector3(r.Radius * 0.62f, r.Height * 0.42f, r.Radius * 0.62f) });
            MeasureCrown();
            HangPods(w, rng);
        }

        // ---------------------------------------------------------------- crowns
        private void GrowCrown(Tip tip, float density, float height, WildShape w, TreeRng rng)
        {
            float size = tip.Size;
            Vector3 at = tip.At;
            switch (w.Crown)
            {
                case WildCrown.Discs:
                    AddClump(at, size * 1.35f, w.Flatten, rng);
                    if (rng.Chance(0.7f * density)) AddClump(at + Vector3.up * (size * (0.35f + w.Flatten)) + rng.OnSphere() * (size * 0.25f), size * 0.8f, w.Flatten, rng);
                    break;
                case WildCrown.Plumes:
                    int plumes = Mathf.RoundToInt(13f * density);
                    float roll = rng.Range(0f, 6.283f);
                    for (int i = 0; i < plumes; i++)
                    {
                        // From nearly upright in the middle to level outside, each bending down under its own weight.
                        float t = (i + 0.5f) / plumes, length = size * 1.8f * Mathf.Lerp(0.72f, 1f, t) * rng.Range(0.85f, 1.12f);
                        Vector2[] line = BendLine(Mathf.Lerp(1.35f, 0.1f, t), -0.95f);
                        Vector3 way = Flat(roll + i * GOLDEN_ANGLE);
                        Vector3[] points = new Vector3[5];
                        for (int k = 0; k < points.Length; k++)
                        {
                            Vector2 p = Vector2.Lerp(line[Mathf.FloorToInt(k * 1.5f)], line[Mathf.CeilToInt(k * 1.5f)], 0.5f) * length;
                            points[k] = at + way * p.x + Vector3.up * p.y;
                        }
                        AddFrond(points, length * 0.34f, false, rng);
                    }
                    AddMass(at + Vector3.up * (size * 0.1f), new Vector3(size * 1.25f, size * 0.45f, size * 1.25f));
                    break;
                case WildCrown.Veils:
                    AddClump(at + Vector3.up * (size * 0.1f), size, Mathf.Min(w.Flatten, 0.6f), rng);
                    int strands = Mathf.RoundToInt(9f * density);
                    float turn = rng.Range(0f, 6.283f);
                    for (int i = 0; i < strands; i++)
                    {
                        float a = turn + i * 6.283f / strands + rng.Range(-0.2f, 0.2f), length = Mathf.Min(w.Drop * height * rng.Range(0.55f, 1.15f), at.y - 0.15f);
                        Vector3 from = at + Flat(a) * (size * rng.Range(0.55f, 0.92f)), swing = Flat(a) * (length * rng.Range(-0.02f, 0.07f));
                        if (length < 0.2f) continue;
                        Vector3[] points = new Vector3[5];
                        for (int k = 0; k < points.Length; k++) points[k] = from + swing * Mathf.Sin(k * 0.8f) - Vector3.up * (length * k / (points.Length - 1f));
                        AddFrond(points, size * 0.62f * rng.Range(0.8f, 1.15f), true, rng);
                    }
                    AddMass(at - Vector3.up * (w.Drop * height * 0.3f), new Vector3(size * 0.75f, w.Drop * height * 0.34f, size * 0.75f));
                    break;
                case WildCrown.Caps:
                    Vector3 axis = (tip.Along * 0.35f + Vector3.up + rng.OnSphere() * 0.12f).normalized;
                    float tall = size * 1.2f * w.Flatten;
                    Caps.Add(new Cap { Rim = at - axis * (tall * 0.45f), Axis = axis, Radius = size * 1.2f, Tall = tall, Tone = rng.Value(), Id = Caps.Count });
                    AddMass(at + axis * (tall * 0.1f), new Vector3(size * 1.15f, tall * 0.5f, size * 1.15f));
                    break;
                case WildCrown.Shards:
                    int shards = Mathf.Max(1, Mathf.RoundToInt(6f * density));
                    for (int i = 0; i < shards; i++)
                    {
                        Vector3 along = (tip.Along + Vector3.up * 0.3f + rng.OnSphere() * (i == 0 ? 0.1f : 0.85f)).normalized;
                        float length = size * (i == 0 ? 1.9f : rng.Range(0.8f, 1.45f));
                        AddShard(at - along * (length * 0.12f), along * length, length * rng.Range(0.12f, 0.17f), rng);
                    }
                    AddMass(at + tip.Along * (size * 0.4f), Vector3.one * (size * 0.7f));
                    break;
                default:
                    int clouds = Mathf.Max(1, Mathf.RoundToInt(3f * density));
                    AddClump(at, size, w.Flatten, rng);
                    for (int i = 1; i < clouds; i++)
                    {
                        float a = i * GOLDEN_ANGLE + rng.Range(0f, 1.5f);
                        AddClump(at + Flat(a) * (size * rng.Range(0.7f, 1f)) + Vector3.up * (size * rng.Range(-0.25f, 0.45f)), size * rng.Range(0.6f, 0.85f), w.Flatten, rng);
                    }
                    break;
            }
        }

        private void AddMass(Vector3 center, Vector3 radii) => ShadowMasses.Add(new Clump { Center = center, Radii = radii, Id = ShadowMasses.Count });

        private void AddFrond(Vector3[] points, float width, bool strand, TreeRng rng)
        {
            if (Fronds.Count < MAX_FRONDS) Fronds.Add(new Frond { Points = points, Width = width, Strand = strand, Tone = rng.Value(), Id = Fronds.Count });
        }

        private void AddShard(Vector3 foot, Vector3 along, float radius, TreeRng rng)
        {
            if (Shards.Count < MAX_SHARDS) Shards.Add(new Shard { Foot = foot, Along = along, Radius = radius, Tone = rng.Value(), Id = Shards.Count });
        }

        // Under the crown's parts, or under the ends of its fronds.
        private void HangPods(WildShape w, TreeRng rng)
        {
            for (int i = 0; i < w.Pods; i++)
            {
                Vector3 at;
                if (_tips.Count > 0)
                {
                    Tip tip = _tips[(int)(rng.Value() * _tips.Count)];
                    float below = w.Crown == WildCrown.Veils ? w.Drop * Height * rng.Range(0.3f, 0.8f) : w.Crown == WildCrown.Caps ? tip.Size * w.Flatten * 0.5f : tip.Size * Mathf.Min(w.Flatten, 0.9f);
                    at = tip.At + Flat(rng.Range(0f, 6.283f)) * (tip.Size * rng.Range(0.2f, 0.75f)) - Vector3.up * (below + w.PodSize * 0.4f);
                }
                else
                {
                    Vector3 way = Flat(rng.Range(0f, 6.283f));
                    at = CrownCenter + Vector3.Scale(way, CrownRadii) * rng.Range(0.3f, 0.7f);
                }
                at.y = Mathf.Max(at.y, w.PodSize * 0.7f);
                Pods.Add(new Clump { Center = at, Radii = new Vector3(0.85f, 1.15f, 0.85f) * (w.PodSize * rng.Range(0.7f, 1.15f)), Tone = rng.Value(), Id = i });
            }
        }

        // The box round everything that grows, which light and wind are worked out in.
        private void MeasureCrown()
        {
            Vector3 low = Vector3.one * float.MaxValue, high = -low;
            void Take(Vector3 p, Vector3 radii)
            {
                low = Vector3.Min(low, p - radii);
                high = Vector3.Max(high, p + radii);
            }
            foreach (Clump c in ShadowMasses) Take(c.Center, c.Radii);
            foreach (Shard s in Shards) Take(s.Foot + s.Along, Vector3.zero);
            CrownCenter = (low + high) * 0.5f;
            CrownRadii = Vector3.Max((high - low) * 0.5f, Vector3.one * 0.1f);
        }
    }
}
