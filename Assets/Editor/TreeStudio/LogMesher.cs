using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Builds logs, stumps and piles from very few triangles. The mesh is only the outline; furrows, checks, rings and moss are drawn by
    /// the shader. Every log is a tube with two ends, sawn flat or splintered.
    /// </summary>
    internal static class LogMesher
    {
        internal const int LEVELS = 3;
        private const float PICTURE = 1.6f;                  // about so many metres of bark in one picture, made to fit round the log
        private static readonly int[] SIDES = { 12, 8, 6 }, STUMP_SIDES = { 18, 12, 8 }, PILE_SIDES = { 8, 6, 5 }, RINGS = { 6, 3, 2 };

        // A line through the middle of a log, with what stands across it there.
        private struct Ring
        {
            public Vector3 Middle, Along, Side, Up;
            public float Radius, Run;                        // metres from the start
        }

        // One log as the others in a pile see it.
        private struct Rod
        {
            public Vector3 From, To;
            public float Radius;
        }

        internal static LogMeshData[] Build(LogRecipe recipe, LogForm form)
        {
            LogMeshData[] levels = new LogMeshData[LEVELS];
            for (int level = 0; level < LEVELS; level++)
            {
                LogMeshData data = levels[level] = new LogMeshData();
                TreeRng rng = new TreeRng(recipe.Seed * 31 + 5);
                if (form == LogForm.Stump) Stump(data, recipe, level, rng);
                else if (form == LogForm.Pile) Pile(data, recipe, level, rng);
                else Lying(data, recipe, form, level, rng);
                data.Finish();
            }
            return levels;
        }

        #region Forms

        private static void Lying(LogMeshData data, LogRecipe r, LogForm form, int level, TreeRng rng)
        {
            int rings = RINGS[level] + Mathf.RoundToInt(r.Coil * (level == 0 ? 14f : level == 1 ? 9f : 5f));
            Ring[] axis = Axis(r, rings, new TreeRng(r.Seed + 77));
            float sunk = r.Sunk(form);
            for (int i = 0; i < axis.Length; i++) axis[i].Middle.y += axis[i].Radius - sunk;
            int sides = r.Faceted ? 6 : SIDES[level];
            Func<float, float, float> shape = Shape(r, r.Seed);
            float bore = form == LogForm.Hollow ? r.Bore : 0f;
            Tube(data, axis, sides, r, shape, bore, r.Ragged * (form == LogForm.Hollow ? 0.6f : 1f), new TreeRng(r.Seed + 13));
            if (level < 2)
            {
                for (int i = 0; i < r.Stubs; i++) Stub(data, axis, r, level, new TreeRng(r.Seed * 3 + i * 101));
                Fungi(data, r, level, rng, (share, angle) => OnSkin(axis, shape, share, angle));
            }
        }

        private static void Pile(LogMeshData data, LogRecipe r, int level, TreeRng rng)
        {
            // Rows of logs, each lying in the groove between two of the row below.
            int bottom = 1;
            while (bottom * (bottom + 1) / 2 < r.Stacked) bottom++;
            List<Vector3> placed = new List<Vector3>();      // across, height, radius
            int left = r.Stacked, below = 0;
            for (int row = 0; left > 0; row++)
            {
                int count = Mathf.Min(left, bottom - row), first = placed.Count;
                for (int i = 0; i < count; i++)
                {
                    float radius = r.Thickness * 0.5f * rng.Range(0.8f, 1.15f);
                    if (row > 0) placed.Add(Rest(placed[below + i], placed[below + i + 1], radius));
                    else placed.Add(new Vector3(i == 0 ? 0f : placed[i - 1].x + placed[i - 1].z + radius * 1.02f, radius - r.Sunk(LogForm.Pile), radius));
                }
                below = first;
                left -= count;
            }
            float middle = (placed[0].x + placed[bottom - 1].x) * 0.5f;
            Ring[][] logs = new Ring[placed.Count][];
            Rod[] rods = new Rod[placed.Count];
            for (int i = 0; i < logs.Length; i++)
            {
                LogRecipe one = r;
                one.Thickness = placed[i].z * 2f;
                one.Taper = r.Taper * 0.5f;
                one.Length = r.Length * rng.Range(0.92f, 1.08f);
                logs[i] = Axis(one, 1, new TreeRng(r.Seed + i));
                Vector3 shift = new Vector3(rng.Range(-0.05f, 0.05f) * r.Length, placed[i].y, placed[i].x - middle);
                bool turned = rng.Chance(0.5f);              // thick end the other way
                for (int k = 0; k < logs[i].Length; k++)
                {
                    logs[i][k].Middle += shift;
                    if (turned) logs[i][k].Radius = one.Thickness * 0.5f * (1f - one.Taper * (1f - (float)k / (logs[i].Length - 1)));
                }
                rods[i] = new Rod { From = logs[i][0].Middle, To = logs[i][logs[i].Length - 1].Middle, Radius = placed[i].z };
            }
            for (int i = 0; i < logs.Length; i++)
            {
                int start = data.VertexCount;
                LogRecipe one = r;
                one.Thickness = placed[i].z * 2f;
                Tube(data, logs[i], r.Faceted ? 6 : PILE_SIDES[level], one, Shape(one, r.Seed + i * 17), 0f, 0f, new TreeRng(r.Seed + i * 5));
                Shade(data, start, rods, i);
            }
            if (level < 2 && r.Fungi > 0)
            {
                Ring[] top = logs[logs.Length - 1];
                Func<float, float, float> plain = Shape(r, r.Seed);
                Fungi(data, r, level, rng, (share, angle) => OnSkin(top, plain, share, angle));
            }
        }

        // Where a log of this radius comes to rest on two others.
        private static Vector3 Rest(Vector3 a, Vector3 b, float radius)
        {
            float dx = b.x - a.x, dy = b.y - a.y, apart = Mathf.Sqrt(dx * dx + dy * dy), ra = a.z + radius, rb = b.z + radius;
            float along = (apart * apart + ra * ra - rb * rb) / (2f * apart), up = Mathf.Sqrt(Mathf.Max(0f, ra * ra - along * along));
            return new Vector3(a.x + (dx * along - dy * up) / apart, a.y + (dy * along + dx * up) / apart, radius);
        }

        private static void Stump(LogMeshData data, LogRecipe r, int level, TreeRng rng)
        {
            float radius = r.Thickness * 0.5f, height = Mathf.Max(0.05f, r.StumpHeight * r.Thickness), foot = r.StumpFoot;
            float[] heights = level == 0 ? new[] { -foot, 0f, 0.12f * height, 0.32f * height, 0.62f * height, height }
                : level == 1 ? new[] { -foot, 0f, 0.25f * height, height } : new[] { -foot, 0.12f * height, height };
            Ring[] axis = new Ring[heights.Length];
            float lean = rng.Range(-0.12f, 0.12f), turn = rng.Range(0f, 6.28f);
            for (int i = 0; i < axis.Length; i++)
                axis[i] = new Ring { Middle = new Vector3(heights[i] * lean, heights[i], 0f), Along = Vector3.up, Side = Vector3.forward, Up = Vector3.right, Radius = radius, Run = heights[i] + foot };
            Func<float, float, float> plain = Shape(r, r.Seed);
            float full = height + foot;
            // Roots are ridges that run out into the ground.
            float Spread(float angle, float share)
            {
                float above = Mathf.Max(0f, share * full - foot) / r.Thickness, under = Mathf.Max(0f, foot - share * full) / r.Thickness;
                float ridge = 0.5f + 0.5f * Mathf.Cos(r.Roots * angle + turn + 0.6f * Mathf.Sin(angle + turn));
                return plain(angle, share) * (1f - 0.1f * above) * (1f + r.Flare * (0.2f + 1.1f * ridge * ridge) * (Mathf.Exp(-3.6f * above) + 1.6f * under));
            }
            Tube(data, axis, r.Faceted ? 6 : STUMP_SIDES[level], r, Spread, 0f, r.Ragged, new TreeRng(r.Seed + 13), true);
            if (level < 2) Fungi(data, r, level, rng, (share, angle) => OnSkin(axis, Spread, (foot + height * (0.2f + 0.65f * share)) / full, angle * 2.6f));
        }

        #endregion

        #region Parts

        // The middle line of a lying log, its lowest side at no height.
        private static Ring[] Axis(LogRecipe r, int rings, TreeRng rng)
        {
            Ring[] axis = new Ring[rings + 1];
            float bow = r.Bend * r.Length * 0.22f * (rng.Chance(0.5f) ? 1f : -1f), wave = r.Bend * r.Length * rng.Range(-0.05f, 0.05f);
            float turns = Mathf.Max(1f, r.Length / (r.Thickness * 5f)) * 2f * Mathf.PI, start = rng.Range(0f, 6.28f), wide = r.Coil * r.Thickness * 0.75f;
            Vector3 At(float t)
            {
                float coil = start + turns * t;
                return new Vector3((t - 0.5f) * r.Length, wide * (1f + Mathf.Cos(coil)), bow * (4f * t * (1f - t) - 0.6f) + wave * Mathf.Sin(6.28f * t) + wide * Mathf.Sin(coil));
            }
            float run = 0f;
            for (int i = 0; i <= rings; i++)
            {
                float t = (float)i / rings;
                Vector3 along = (At(t + 0.01f) - At(t - 0.01f)).normalized, side = Vector3.Cross(Vector3.up, along).normalized;
                if (i > 0) run += (At(t) - axis[i - 1].Middle).magnitude;
                axis[i] = new Ring { Middle = At(t), Along = along, Side = side, Up = Vector3.Cross(along, side), Radius = r.Thickness * 0.5f * (1f - r.Taper * t), Run = run };
            }
            return axis;
        }

        // How far the skin is from the middle, in radii, by the angle from the top and the share of the length.
        private static Func<float, float, float> Shape(LogRecipe r, int seed)
        {
            float a = TreeRng.Hash01(seed * 3 + 1) * 6.28f, b = TreeRng.Hash01(seed * 3 + 2) * 6.28f, c = TreeRng.Hash01(seed * 3 + 3) * 6.28f;
            return (angle, share) => 1f
                + r.Lumpy * (0.14f * Mathf.Sin(2f * angle + a + 3f * share) + 0.12f * Mathf.Sin(3f * angle - b + 7f * share) + 0.14f * Mathf.Sin(9f * share + c))
                + r.Ridged * 0.22f * (Mathf.Cos(4f * angle) - 0.3f);
        }

        // A place on the skin: x round the log from its top, and the way out from there.
        private static (Vector3 Place, Vector3 Out, Vector3 Along) OnSkin(Ring[] axis, Func<float, float, float> shape, float share, float angle)
        {
            float full = axis[axis.Length - 1].Run, run = share * full;
            int i = 0;
            while (i < axis.Length - 2 && axis[i + 1].Run < run) i++;
            float t = Mathf.InverseLerp(axis[i].Run, axis[i + 1].Run, run);
            Vector3 out_ = (Vector3.Lerp(axis[i].Up, axis[i + 1].Up, t) * Mathf.Cos(angle) + Vector3.Lerp(axis[i].Side, axis[i + 1].Side, t) * Mathf.Sin(angle)).normalized;
            float radius = Mathf.Lerp(axis[i].Radius, axis[i + 1].Radius, t) * shape(angle, share);
            return (Vector3.Lerp(axis[i].Middle, axis[i + 1].Middle, t) + out_ * radius, out_, axis[i].Along);
        }

        // A log: its skin, the bore when it has one, and an end on each side. A stump has no lower end.
        private static void Tube(LogMeshData data, Ring[] axis, int sides, LogRecipe r, Func<float, float, float> shape, float bore, float ragged, TreeRng rng, bool stump = false)
        {
            int last = axis.Length - 1;
            float around = 2f * Mathf.PI * axis[0].Radius, full = Mathf.Max(1e-3f, axis[last].Run);
            int pictures = Mathf.Clamp(Mathf.RoundToInt(around / PICTURE), 1, 12);
            float metres = Mathf.Min(LogMeshData.MOST_METRES, Mathf.Max(around / pictures, full / (LogMeshData.MOST_PICTURES - 1.5f)));
            float from = rng.Value();                        // no two logs start at the same place of the picture
            float[] low = Splinters(sides, ragged, rng), high = Splinters(sides, ragged, rng);
            Vector3[,] skin = new Vector3[last + 1, sides + 1], hole = new Vector3[last + 1, sides + 1];
            for (int i = 0; i <= last; i++)
                for (int k = 0; k <= sides; k++)
                {
                    Ring ring = axis[i];
                    float share = ring.Run / full, plain = 2f * Mathf.PI * (k % sides) / sides, angle = plain + r.Twist * 3f * share;
                    Vector3 out_ = ring.Up * Mathf.Cos(angle) + ring.Side * Mathf.Sin(angle);
                    float jut = i == last ? high[k % sides] : i == 0 && !stump ? -low[k % sides] : 0f;
                    skin[i, k] = ring.Middle + out_ * (ring.Radius * shape(plain, share)) + ring.Along * (jut * ring.Radius);
                    hole[i, k] = ring.Middle + out_ * (ring.Radius * bore) + ring.Along * (jut * ring.Radius * 0.6f);
                }
            Vector2 Place(int i, int k) => new Vector2((float)k / sides * pictures, from + axis[i].Run / metres);
            // Bark goes first where the log broke.
            float Lost(int i) => ragged > 0f && (i == last || i == 0 && !stump) ? 0.55f : 0f;
            Sheet(data, skin, axis, r.Faceted, false, Place, i => Lost(i), LogPart.Bark, metres);
            if (bore > 0f) Sheet(data, hole, axis, r.Faceted, true, Place, i => 0f, LogPart.Wood, metres);
            for (int end = stump ? 1 : 0; end < 2; end++)
            {
                int i = end == 0 ? 0 : last;
                Vector3 facing = axis[i].Along * (end == 0 ? -1f : 1f);
                if (ragged > 0f) BrokenEnd(data, axis[i], skin, hole, i, sides, bore, facing, ragged, metres, pictures, rng, sides >= SIDES[0]);
                else SawnEnd(data, axis[i], skin, hole, i, sides, bore, facing);
            }
        }

        // How far each side sticks out past the end, in radii.
        private static float[] Splinters(int sides, float ragged, TreeRng rng)
        {
            float[] juts = new float[sides];
            float phase = rng.Range(0f, 6.28f);
            for (int k = 0; k < sides; k++)
            {
                // One side tore off longer than the other, and here and there a splinter stands alone.
                float slope = 0.45f * Mathf.Cos(2f * Mathf.PI * k / sides + phase);
                juts[k] = ragged * (slope + rng.Range(-0.25f, 0.35f) + (rng.Chance(0.25f) ? rng.Range(0.4f, 0.9f) : 0f));
            }
            return juts;
        }

        // A skin of quads over a grid of places, ring by ring.
        private static void Sheet(LogMeshData data, Vector3[,] grid, Ring[] axis, bool faceted, bool inward, Func<int, int, Vector2> place, Func<int, float> lost, LogPart part, float metres)
        {
            int last = grid.GetLength(0) - 1, sides = grid.GetLength(1) - 1;
            float full = axis[last].Run, wide = axis[0].Radius * 2f;
            // The way that is square to both the length and the round of the log, on the side that shows.
            Vector3 Normal(Vector3 along, Vector3 round, Vector3 out_)
            {
                Vector3 normal = Unit(Vector3.Cross(along, round), out_);
                return Vector3.Dot(normal, out_) < 0f == inward ? normal : -normal;
            }
            Vector3 Along(int i, int k) => grid[Mathf.Min(i + 1, last), k] - grid[Mathf.Max(i - 1, 0), k];
            Vector4 Baked(int i, Vector3 normal)
            {
                // Light falls into a bore from both ends only.
                float open = inward ? 0.12f + 0.75f * Mathf.Exp(-Mathf.Min(axis[i].Run, full - axis[i].Run) / (0.9f * wide)) : Openness(normal);
                return new Vector4(open, lost(i), (int)part / 3f, metres / LogMeshData.MOST_METRES);
            }
            if (!faceted)
            {
                int start = data.VertexCount;
                for (int i = 0; i <= last; i++)
                    for (int k = 0; k <= sides; k++)
                    {
                        Vector3 normal = Normal(Along(i, k), grid[i, (k + 1) % sides] - grid[i, (k + sides - 1) % sides], grid[i, k] - axis[i].Middle);
                        data.Add(grid[i, k], normal, place(i, k), Baked(i, normal));
                    }
                for (int i = 0; i < last; i++)
                    for (int k = 0; k < sides; k++) Quad(data, start + i * (sides + 1) + k, sides + 1);
                return;
            }
            for (int k = 0; k < sides; k++)
            {
                int start = data.VertexCount;
                for (int i = 0; i <= last; i++)
                {
                    Vector3 normal = Normal(Along(i, k), grid[i, k + 1] - grid[i, k], (grid[i, k] + grid[i, k + 1]) * 0.5f - axis[i].Middle);
                    for (int side = 0; side < 2; side++) data.Add(grid[i, k + side], normal, place(i, k + side), Baked(i, normal));
                }
                for (int i = 0; i < last; i++) Quad(data, start + i * 2, 2);
            }
        }

        private static void Quad(LogMeshData data, int a, int row)
        {
            data.Triangle(a, a + 1, a + row + 1);
            data.Triangle(a, a + row + 1, a + row);
        }

        // Flat, with the picture of rings laid over all of it.
        private static void SawnEnd(LogMeshData data, Ring ring, Vector3[,] skin, Vector3[,] hole, int i, int sides, float bore, Vector3 facing)
        {
            float wide = 0f;
            for (int k = 0; k < sides; k++) wide += (skin[i, k] - ring.Middle).magnitude / sides;
            Vector4 baked = new Vector4(0.8f, 0f, (int)LogPart.End / 3f, Mathf.Min(1f, 2f * wide / LogMeshData.MOST_METRES));
            Vector3 across = Vector3.Cross(facing, ring.Up);
            // The rings follow the outline, so the edge of the picture is the edge of the wood all round.
            int At(int k, float share)
            {
                Vector3 way = Unit(skin[i, k] - ring.Middle, ring.Up) * (0.4999f * share);
                return data.Add(share < 1f ? hole[i, k] : skin[i, k], facing, new Vector2(0.5f + Vector3.Dot(way, across), 0.5f + Vector3.Dot(way, ring.Up)), baked);
            }
            int start = data.VertexCount;
            for (int k = 0; k < sides; k++) At(k, 1f);
            if (bore <= 0f)
            {
                int heart = data.Add(ring.Middle, facing, new Vector2(0.5f, 0.5f), baked);
                for (int k = 0; k < sides; k++) data.Triangle(heart, start + k, start + (k + 1) % sides);
                return;
            }
            for (int k = 0; k < sides; k++) At(k, bore);
            for (int k = 0; k < sides; k++)
            {
                int next = (k + 1) % sides;
                data.Triangle(start + k, start + next, start + sides + next);
                data.Triangle(start + k, start + sides + next, start + sides + k);
            }
        }

        // Splinters and torn wood, with the grain running out of the log.
        private static void BrokenEnd(LogMeshData data, Ring ring, Vector3[,] skin, Vector3[,] hole, int i, int sides, float bore, Vector3 facing, float ragged, float metres, int pictures, TreeRng rng, bool fine)
        {
            int start = data.VertexCount;
            Vector4 baked = new Vector4(0.75f, 0f, (int)LogPart.Wood / 3f, metres / LogMeshData.MOST_METRES);
            void At(Vector3 p, int k)
            {
                Vector3 from = p - ring.Middle;
                float out_ = Vector3.Dot(from, facing);
                data.Add(p, facing, new Vector2((float)k / sides * pictures, 2f + (out_ + ring.Radius - (from - facing * out_).magnitude) / metres), baked);
            }
            for (int k = 0; k <= sides; k++) At(skin[i, k % sides], k);
            int bands = 1;
            if (bore > 0f)
            {
                for (int k = 0; k <= sides; k++) At(hole[i, k % sides], k);
            }
            else
            {
                Vector3 heart = ring.Middle + facing * (ring.Radius * ragged * rng.Range(-0.55f, 0.15f));
                if (fine)
                {
                    bands = 2;
                    float[] torn = new float[sides];
                    for (int k = 0; k < sides; k++) torn[k] = ragged * (rng.Range(-0.4f, 0.2f) + (rng.Chance(0.35f) ? rng.Range(0.3f, 0.8f) : 0f));
                    for (int k = 0; k <= sides; k++)
                    {
                        Vector3 from = skin[i, k % sides] - ring.Middle, flat = from - facing * Vector3.Dot(from, facing);
                        At(ring.Middle + flat * 0.55f + facing * (torn[k % sides] * ring.Radius), k);
                    }
                }
                for (int k = 0; k <= sides; k++) At(heart, k);
            }
            for (int band = 0; band < bands; band++)
                for (int k = 0; k < sides; k++) Quad(data, start + band * (sides + 1) + k, sides + 1);
            Smooth(data, start, facing);
        }

        // Normals from the faces that were added since, for something torn.
        private static void Smooth(LogMeshData data, int start, Vector3 facing)
        {
            Vector3[] sums = new Vector3[data.VertexCount - start];
            for (int i = 0; i < data.Indices.Count; i += 3)
            {
                int a = data.Indices[i], b = data.Indices[i + 1], c = data.Indices[i + 2];
                if (a < start) continue;
                Vector3 face = Vector3.Cross(data.Positions[b] - data.Positions[a], data.Positions[c] - data.Positions[a]);
                sums[a - start] += face;
                sums[b - start] += face;
                sums[c - start] += face;
            }
            for (int i = 0; i < sums.Length; i++) data.Normals[start + i] = Unit(sums[i], facing);
        }

        // What is left of a branch.
        private static void Stub(LogMeshData data, Ring[] axis, LogRecipe r, int level, TreeRng rng)
        {
            Ring at = axis[Mathf.Clamp(Mathf.RoundToInt(rng.Range(0.12f, 0.88f) * (axis.Length - 1)), 0, axis.Length - 1)];
            float share = rng.Range(0.15f, 0.85f), angle = rng.Range(-1.9f, 1.9f), length = r.Thickness * r.StubLength * rng.Range(0.5f, 1.4f);
            (Vector3 place, Vector3 out_, Vector3 along) = OnSkin(axis, (a, s) => 1f, share, angle);
            Vector3 way = (out_ + along * rng.Range(0.2f, 0.9f)).normalized, side = Unit(Vector3.Cross(Vector3.up, way), at.Side);
            float radius = at.Radius * rng.Range(0.2f, 0.36f);
            Ring[] stub = new Ring[2];
            for (int i = 0; i < 2; i++)
                stub[i] = new Ring { Middle = place - out_ * (radius * 0.9f) + way * (i * (length + radius)), Along = way, Side = side, Up = Vector3.Cross(way, side), Radius = radius * (1f - 0.35f * i), Run = i * (length + radius) };
            LogRecipe one = r;
            one.Twist = 0f;
            Tube(data, stub, level == 0 ? 6 : 4, one, (a, s) => 1f, 0f, Mathf.Max(0.3f, r.Ragged) * 1.2f, rng, true);
        }

        // Shelves of fungus, a few close to each other.
        private static void Fungi(LogMeshData data, LogRecipe r, int level, TreeRng rng, Func<float, float, (Vector3 Place, Vector3 Out, Vector3 Along)> skin)
        {
            int points = level == 0 ? 5 : 3;
            float share = 0f, side = 0f;
            for (int n = 0; n < r.Fungi; n++)
            {
                if (n % 3 == 0)
                {
                    share = rng.Range(0.12f, 0.88f);
                    side = rng.Chance(0.5f) ? 1f : -1f;
                }
                float size = r.FungusSize * rng.Range(0.6f, 1.25f);
                (Vector3 place, Vector3 out_, Vector3 along) = skin(Mathf.Clamp(share + rng.Range(-0.05f, 0.05f), 0.05f, 0.95f), side * rng.Range(0.9f, 1.45f));
                Vector3 flat = Unit(new Vector3(out_.x, 0f, out_.z), Vector3.right), across = Vector3.Cross(Vector3.up, flat), foot = place - flat * (size * 0.25f);
                for (int half = 0; half < 2; half++)
                {
                    Vector3 facing = (half == 0 ? Vector3.up : Vector3.down) + flat * 0.25f;
                    Vector4 baked = new Vector4(half == 0 ? 0.95f : 0.3f, half == 0 ? 1f : 0f, 1f, size / LogMeshData.MOST_METRES);
                    int start = data.VertexCount;
                    void At(Vector3 p, Vector3 normal, Vector2 uv) => data.Add(p, normal, uv, baked);
                    At(foot + Vector3.up * (half == 0 ? size * 0.34f : -size * 0.2f), facing.normalized, new Vector2(0f, 0f));
                    for (int i = 0; i <= points; i++)
                    {
                        float a = Mathf.PI * ((float)i / points - 0.5f) * 1.15f;
                        Vector3 rim = flat * Mathf.Cos(a) + across * Mathf.Sin(a);
                        At(foot + rim * size, (facing + rim * 0.7f).normalized, new Vector2(1f, (float)i / points));
                    }
                    for (int i = 0; i < points; i++) data.Triangle(start, start + 1 + i, start + 2 + i);
                }
            }
        }

        #endregion

        #region Light

        // How much of the sky a place on a single log sees.
        private static float Openness(Vector3 normal) => Mathf.Clamp01(0.68f + 0.42f * normal.y);

        // Darkens a log where others of its pile stand between it and the sky.
        private static void Shade(LogMeshData data, int start, Rod[] rods, int own)
        {
            const int WAYS = 32;
            for (int v = start; v < data.VertexCount; v++)
            {
                float seen = 0f, all = 0f;
                for (int w = 0; w < WAYS; w++)
                {
                    float up = 1f - 1.3f * (w + 0.5f) / WAYS, a = w * TreeSkeleton.GOLDEN_ANGLE, flat = Mathf.Sqrt(1f - up * up);
                    Vector3 way = new Vector3(Mathf.Cos(a) * flat, up, Mathf.Sin(a) * flat);
                    float share = Vector3.Dot(way, data.Normals[v]);
                    if (share <= 0.05f) continue;
                    all += share;
                    bool hidden = false;
                    for (int i = 0; i < rods.Length && !hidden; i++) hidden = i != own && Blocks(rods[i], data.Positions[v] + data.Normals[v] * 0.02f, way);
                    if (!hidden) seen += share;
                }
                Vector4 baked = data.Colors[v];
                baked.x *= all > 0f ? 0.15f + 0.85f * seen / all : 0.15f;
                data.Colors[v] = baked;
            }
        }

        private static bool Blocks(Rod rod, Vector3 from, Vector3 way)
        {
            Vector3 along = rod.To - rod.From, start = from - rod.From;
            float full = Vector3.Dot(along, along), wa = Vector3.Dot(way, along), sa = Vector3.Dot(start, along);
            Vector3 w = way - along * (wa / full), s = start - along * (sa / full);
            float a = Vector3.Dot(w, w), b = Vector3.Dot(w, s), c = Vector3.Dot(s, s) - rod.Radius * rod.Radius, root = b * b - a * c;
            if (a < 1e-6f || root <= 0f) return false;
            float far = (-b + Mathf.Sqrt(root)) / a, share = (sa + wa * Mathf.Max(0f, (-b - Mathf.Sqrt(root)) / a)) / full;
            return far > 0f && share > 0f && share < 1f;
        }

        #endregion

        private static Vector3 Unit(Vector3 v, Vector3 otherwise)
        {
            float length = v.magnitude;
            return length > 1e-9f ? v / length : otherwise.normalized;
        }
    }
}
