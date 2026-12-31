using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Grows a patch of water plants straight into a mesh, for one distance level. The mesh is of the same make as that of flowers
    /// (see <see cref="FlowerMesher"/>) and is drawn by the same shader. Leaves and stems wear the leaf and stem colours; plumes,
    /// corals and tubes those of petals; clubs, bulbs and the inside of tubes those of the heart, which can glow.
    /// </summary>
    internal sealed class WaterMesher
    {
        public const int LEVELS = 3;
        private const int MOST_BLADES = 90, MOST_STEMS = 60, MOST_WEEDS = 40, MOST_CORALS = 12;   // so that no setting gives a mesh too large to draw
        private const float LEAF = FlowerMesher.LEAF, STEM = FlowerMesher.STEM, PETAL = FlowerMesher.PETAL, HEART = FlowerMesher.HEART;
        private const float FLUTTER = 0.4f, FOOT = 0.05f;   // FOOT: metres that stems reach into the ground
        private const int POINTS = 25;

        private readonly TreeMeshData _mesh = new TreeMeshData();
        private readonly WaterRecipe _r;
        private readonly int _level;
        private readonly int _stems;
        private float _phase, _tone;     // of the stem that is growing

        private WaterMesher(WaterRecipe r, int level)
        {
            _r = r;
            _level = level;
            _stems = Mathf.Min(r.Stems, r.Form == WaterForm.Fan ? MOST_CORALS : r.Form == WaterForm.Whorls ? MOST_WEEDS : r.Form == WaterForm.Blades ? MOST_BLADES : MOST_STEMS);
        }

        private struct Spot
        {
            public Vector3 At, Way;
        }

        public static TreeMeshData Build(WaterRecipe r, int level)
        {
            WaterMesher m = new WaterMesher(r, level);
            float roll = new TreeRng(r.Seed).Range(0f, 6.283f);
            // Far off, many thin leaves are drawn as fewer and wider ones.
            int every = r.Form == WaterForm.Blades && level > 0 && r.Stems > 12 ? level + 1 : 1;
            for (int i = 0; i < m._stems; i += every) m.GrowStem(i, roll, every, new TreeRng(r.Seed * 31 + i));
            return m._mesh;
        }

        private void GrowStem(int index, float roll, float wider, TreeRng rng)
        {
            // 0 in the middle of the patch .. 1 at its edge
            float share = Mathf.Sqrt((index + 0.3f) / _stems), turn = roll + index * TreeSkeleton.GOLDEN_ANGLE + rng.Range(-0.4f, 0.4f);
            _phase = rng.Value();
            _tone = rng.Value();
            float height = _r.Height * rng.Range(0.72f, 1.06f) * Mathf.Lerp(1f, 0.85f, share), away = turn + rng.Range(-0.7f, 0.7f);
            bool top = _r.Top != WaterTop.None && rng.Value() < _r.TopShare;
            Vector3 foot = Toward(Vector3.up, turn, 1.571f) * (_r.Spread * share);
            if (_r.Form == WaterForm.Pads)
            {
                AddPad(foot, away, height, share, top, rng);
                return;
            }
            Spot[] line = Line(foot, away, height, _r.Lean * (0.35f + share) * rng.Range(0.6f, 1.3f), rng);
            switch (_r.Form)
            {
                case WaterForm.Blades:
                    Ribbon(line, _r.LeafWidth * wider * rng.Range(0.8f, 1.2f), away, Steps(8, 4, 2), LEAF);
                    break;
                case WaterForm.Stalks:
                    Tube(line, Steps(6, 3, 2), _r.StemRadius);
                    AddLeaves(line, rng);
                    break;
                case WaterForm.Whorls:
                    if (_level < 2) Tube(line, Steps(9, 5, 0), _r.StemRadius);
                    AddWhorls(line, away, rng);
                    break;
                case WaterForm.Fan:
                    AddFan(foot, turn, height, top, rng);
                    return;
                default:
                    AddPipe(line, _r.LeafWidth * rng.Range(0.75f, 1.2f));
                    return;
            }
            if (top) AddTop(line[POINTS - 1], away, rng);
        }

        private int Steps(int near, int middle, int far) => _level == 0 ? near : _level == 1 ? middle : far;

        // The line of a stem: it leans more and more, hangs over at its end, winds, and gives way to the current.
        private Spot[] Line(Vector3 foot, float away, float height, float lean, TreeRng rng)
        {
            Spot[] line = new Spot[POINTS];
            float length = (height + FOOT) * (1f + _r.Stream * 2.2f), step = length / (POINTS - 1f), swing = rng.Range(0f, 6.283f), highest = 0.01f;
            Vector3 at = foot + Vector3.down * FOOT;
            for (int i = 0; i < POINTS; i++)
            {
                float u = i / (POINTS - 1f);
                Vector3 way = Toward(Vector3.up, away, lean * 0.9f * u + _r.Droop * 2.1f * u * u * u);
                way += Toward(Vector3.up, away + 1.571f, 1.571f) * (_r.Wave * 0.75f * Mathf.Sin(swing + u * 8f) * Mathf.Min(1f, u * 3f));
                if (_r.Stream > 0f)
                {
                    Vector3 carried = new Vector3(1f, Mathf.Lerp(0.5f, -0.02f, u), _r.Wave * 0.5f * Mathf.Sin(swing + u * 7f));
                    way = Vector3.Lerp(way, carried, _r.Stream * Mathf.Clamp01(u * 5f));
                }
                way = way.normalized;
                line[i] = new Spot { At = at, Way = way };
                highest = Mathf.Max(highest, at.y);
                at += way * step;
            }
            // Laid along the current it still rises as high as it should.
            for (int i = 0; _r.Stream > 0f && i < POINTS; i++)
                if (line[i].At.y > 0f) line[i].At.y *= height / highest;
            return line;
        }

        #region Leaves

        private void AddLeaves(Spot[] stem, TreeRng rng)
        {
            int count = _level == 2 ? (_r.LeafCount + 1) / 2 : _r.LeafCount;
            float roll = rng.Range(0f, 6.283f);
            for (int i = 0; i < count; i++)
            {
                float u = Mathf.Lerp(0.04f, 0.78f, count == 1 ? 0f : i / (count - 1f)), around = roll + i * 2.6f + rng.Range(-0.3f, 0.3f);
                AddLeaf(On(stem, u).At, around, rng.Range(0.15f, 0.4f), rng.Range(0.6f, 1.5f), _r.LeafLength * rng.Range(0.75f, 1.15f) * Mathf.Lerp(1f, 0.7f, u), _r.LeafWidth * (_level == 2 ? 2f : 1f), Steps(4, 2, 1));
            }
        }

        // A long leaf: it starts at an angle from upright and bends on as it goes.
        private void AddLeaf(Vector3 at, float around, float tilt, float bend, float length, float wide, int steps)
        {
            Spot[] line = new Spot[POINTS];
            for (int i = 0; i < POINTS; i++)
            {
                float u = i / (POINTS - 1f);
                Vector3 way = Toward(Vector3.up, around, tilt + bend * u);
                line[i] = new Spot { At = at, Way = way };
                at += way * (length / (POINTS - 1f));
            }
            Ribbon(line, wide, around, steps, LEAF);
        }

        // A flat leaf along a line, widest below its middle and pointed at the end. Its face looks away from the way it leans.
        private void Ribbon(Spot[] line, float wide, float around, int steps, float part)
        {
            float tone = Mathf.Repeat(_tone + around, 1f);
            Vector3 across = Toward(Vector3.up, around + 1.571f, 1.571f);
            int before = -1;
            for (int i = 0; i <= steps; i++)
            {
                float u = i / (float)steps;
                Spot on = On(line, u);
                across = (across - on.Way * Vector3.Dot(across, on.Way)).normalized;
                // It turns a little about itself, so that a tuft catches the light in different ways.
                Vector3 side = Quaternion.AngleAxis((_phase - 0.5f) * 140f * u, on.Way) * across, face = Vector3.Cross(side, on.Way);
                float half = wide * 0.5f * Mathf.Max(i == steps ? 0.08f : 0.35f, Mathf.Sin(3.1416f * Mathf.Pow(Mathf.Lerp(0.14f, 1f, u), 0.8f)));
                Vector3 normal = (face * (face.y < 0f ? -0.5f : 0.5f) + Vector3.up * 0.7f).normalized;
                int left = Vertex(on.At - side * half, normal, part, 1f, Sky(on.At.y), u, tone);
                Vertex(on.At + side * half, normal, part, 0f, Sky(on.At.y), u, tone);
                if (i > 0) _mesh.AddQuad(before, before + 1, left + 1, left);
                before = left;
            }
        }

        // Rings of small leaves up a soft stem. Far off the whole stem is one ragged ribbon.
        private void AddWhorls(Spot[] line, float around, TreeRng rng)
        {
            if (_level == 2)
            {
                Ribbon(line, _r.LeafLength * 1.1f, around, 3, LEAF);
                return;
            }
            int rings = _level == 0 ? _r.LeafCount : (_r.LeafCount + 1) / 2, each = _level == 0 ? 5 : 4;
            float wide = _r.LeafWidth * (_level == 0 ? 1f : 1.7f);
            for (int i = 0; i < rings; i++)
            {
                float u = (i + 0.7f) / rings, roll = rng.Range(0f, 6.283f), length = _r.LeafLength * Mathf.Lerp(1f, 0.45f, u * u);
                Spot on = On(line, u);
                for (int k = 0; k < each; k++)
                {
                    Vector3 way = Toward(on.Way, roll + k * 6.283f / each, rng.Range(0.6f, 1.1f)), side = Vector3.Cross(way, on.Way).normalized * (wide * 0.5f);
                    Vector3 normal = (Vector3.up + way * 0.4f).normalized, middle = on.At + way * (length * 0.55f);
                    float sky = Mathf.Lerp(0.45f, 1f, u), tone = rng.Value();
                    int a = Vertex(on.At, normal, LEAF, 0.5f, sky * 0.7f, 0f, tone);
                    Vertex(middle - side, normal, LEAF, 1f, sky, 0.5f, tone);
                    Vertex(on.At + way * length, normal, LEAF, 0.5f, sky, 1f, tone);
                    Vertex(middle + side, normal, LEAF, 0f, sky, 0.5f, tone);
                    _mesh.AddQuad(a, a + 1, a + 2, a + 3);
                }
            }
        }

        // A round leaf with a cleft on a stalk of its own. Stalks of leaves that float hang down from the surface instead.
        private void AddPad(Vector3 foot, float away, float height, float share, bool top, TreeRng rng)
        {
            bool floats = _r.Hang > 0f;
            float radius = _r.LeafLength * rng.Range(0.65f, 1.12f);
            Vector3 middle, up;
            if (floats)
            {
                // Each lies a hair higher than the last, so that leaves that overlap do not flicker.
                middle = foot + Vector3.up * (_r.Height * (0.5f + share));
                up = Vector3.up;
                Vector3 root = new Vector3(foot.x * 0.35f, -_r.Hang, foot.z * 0.35f);
                if (_level < 2) Strip(root, middle, _r.StemRadius);
            }
            else
            {
                Spot[] line = Line(foot, away, height, _r.Lean * (0.35f + share) * rng.Range(0.6f, 1.3f), rng);
                Tube(line, Steps(5, 3, 1), _r.StemRadius);
                middle = line[POINTS - 1].At;
                up = (Vector3.up + line[POINTS - 1].Way * 0.4f + Toward(Vector3.up, away, 1.571f) * 0.25f).normalized;
            }
            int sides = _level == 0 ? 14 : _level == 1 ? 8 : 5, rings = _level == 0 ? 2 : 1;
            float cleft = 0.32f, turn = rng.Range(0f, 6.283f), rise = _r.Cup * radius * 0.75f;
            int heart = Vertex(middle, up, LEAF, 0.2f, 0.8f, 0f, _tone);
            int before = -1;
            for (int ring = 1; ring <= rings; ring++)
            {
                float out01 = ring / (float)rings, reach = radius * out01;
                int first = _mesh.VertexCount;
                for (int k = 0; k <= sides; k++)
                {
                    float a = turn + cleft * 0.5f + (6.283f - cleft) * k / sides;
                    Vector3 side = Toward(up, a, 1.571f);
                    // Rims are a little wavy; a high cup stands up steeply at its rim, as giant water lilies do.
                    float wave = ring == rings ? Mathf.Sin(k * 2.3f + _phase * 6.283f) * 0.04f : 0f, lift = rise * (floats ? Mathf.Pow(out01, 6f) : out01 * out01) + (floats ? 0f : wave * radius * 0.7f);
                    Vector3 normal = (up - side * (_r.Cup * 0.6f * out01) + Vector3.up * 0.2f).normalized;
                    Vertex(middle + side * (reach * (1f + wave) * (floats && ring == rings ? 1f : 1f - 0.3f * Mathf.Abs(_r.Cup))) + up * lift, normal, LEAF, k % 2, 0.75f + 0.25f * out01, 0.35f + 0.65f * out01, _tone);
                }
                for (int k = 0; k < sides; k++)
                {
                    if (ring == 1) _mesh.AddTriangle(heart, first + k + 1, first + k);
                    else _mesh.AddQuad(before + k, before + k + 1, first + k + 1, first + k);
                }
                before = first;
            }
            if (!top) return;
            if (_r.Top != WaterTop.Bloom)
            {
                AddTop(new Spot { At = middle + up * (_r.StemRadius * 0.5f), Way = up }, away, rng);
                return;
            }
            // Blooms stand beside their leaf, on stalks of their own.
            Vector3 at = middle + Toward(Vector3.up, away, 1.571f) * (radius * 0.75f) + Vector3.up * (_r.TopRise * rng.Range(0.7f, 1.2f) + Mathf.Max(0f, rise));
            Strip(floats ? new Vector3(at.x, -0.1f, at.z) : foot, at, _r.StemRadius);
            AddTop(new Spot { At = at, Way = (Vector3.up + Toward(Vector3.up, away, 1.571f) * 0.25f).normalized }, away, rng);
        }

        #endregion

        #region Corals and sponges

        // A flat coral that forks and forks again, all in one upright plane.
        private void AddFan(Vector3 foot, float turn, float height, bool beads, TreeRng rng)
        {
            Vector3 across = Toward(Vector3.up, turn + rng.Range(-0.5f, 0.5f), 1.571f), face = Vector3.Cross(across, Vector3.up);
            int forks = Mathf.Clamp(_level == 0 ? _r.LeafCount : _r.LeafCount - _level, 2, 6);
            // Each length is this share of the one before; together they reach the height.
            const float SHORTER = 0.78f;
            float first = height * (1f - SHORTER) / (1f - Mathf.Pow(SHORTER, forks + 1)) * 1.08f;
            Branch(foot + Vector3.down * FOOT, 0f, first, 0);

            void Branch(Vector3 from, float tilt, float length, int depth)
            {
                Vector3 way = Vector3.up * Mathf.Cos(tilt) + across * Mathf.Sin(tilt) + face * rng.Range(-0.12f, 0.12f) * (1f + _r.Wave);
                Vector3 to = from + way * length;
                float thick = _r.StemRadius * Mathf.Pow(0.72f, depth) * (1f + _level * 0.5f), along = depth / (forks + 1f);
                Limb(from, to, thick, thick * 0.72f, along, along + 1f / (forks + 1f));
                if (depth >= forks)
                {
                    if (beads && _level < 2) Lathe(to, way.normalized, 5, new[] { 0.7f, 1f }, new[] { 0f, 0.6f }, _r.TopSize * 1.8f, _r.TopSize, HEART);
                    return;
                }
                float spread = Mathf.Lerp(0.5f, 0.36f, along) * rng.Range(0.75f, 1.25f), sway = rng.Range(-0.12f, 0.12f) + _r.Wave * 0.2f * Mathf.Sin(depth * 2f + _phase * 6.283f);
                Branch(to, tilt * 0.9f + spread + sway, length * SHORTER * rng.Range(0.85f, 1.12f), depth + 1);
                Branch(to, tilt * 0.9f - spread + sway, length * SHORTER * rng.Range(0.85f, 1.12f), depth + 1);
            }
        }

        // One piece of a coral: three sides close by, a flat strip farther off.
        private void Limb(Vector3 from, Vector3 to, float thick, float thin, float along, float on)
        {
            Vector3 way = (to - from).normalized;
            int sides = _level == 0 ? 3 : 2, a = _mesh.VertexCount;
            for (int end = 0; end < 2; end++)
                for (int k = 0; k < sides; k++)
                {
                    Vector3 side = Toward(way, _phase * 6.283f + k * 6.283f / sides, 1.571f), at = end == 0 ? from : to;
                    Vertex(at + side * (end == 0 ? thick : thin), (side + Vector3.up * 0.4f).normalized, PETAL, 0.6f, Sky(at.y), end == 0 ? along : on, _tone);
                }
            for (int k = 0; k < (sides == 2 ? 1 : sides); k++) _mesh.AddQuad(a + k, a + (k + 1) % sides, a + sides + (k + 1) % sides, a + sides + k);
        }

        // A hollow tube with a rounded lip, dark or glowing inside.
        private void AddPipe(Spot[] line, float radius)
        {
            int sides = _level == 0 ? 8 : _level == 1 ? 6 : 4, rings = Steps(5, 3, 1), before = -1;
            Vector3 start = Toward(line[0].Way, _phase * 6.283f, 1.571f);
            int Ring(Spot on, float wide, float part, float along, float sky, bool inside)
            {
                start = (start - on.Way * Vector3.Dot(start, on.Way)).normalized;
                Vector3 beside = Vector3.Cross(on.Way, start);
                int first = _mesh.VertexCount;
                for (int k = 0; k < sides; k++)
                {
                    float a = k * 6.283f / sides;
                    Vector3 side = start * Mathf.Cos(a) + beside * Mathf.Sin(a);
                    float lump = 1f + 0.1f * Mathf.Sin(k * 2.4f + along * 7f + _phase * 6.283f);
                    Vertex(on.At + side * (wide * lump), ((inside ? -side : side) + Vector3.up * 0.4f).normalized, part, 0.7f, sky, along, _tone);
                }
                return first;
            }
            void Join(int a, int b)
            {
                for (int k = 0; k < sides; k++) _mesh.AddQuad(a + k, a + (k + 1) % sides, b + (k + 1) % sides, b + k);
            }
            for (int i = 0; i <= rings; i++)
            {
                float u = i / (float)rings;
                Spot on = On(line, u);
                int ring = Ring(on, radius * Mathf.Lerp(0.8f, 1f + _r.Cup * 0.5f, u * u), PETAL, u, Sky(on.At.y), false);
                if (i > 0) Join(before, ring);
                before = ring;
            }
            Spot end = line[POINTS - 1];
            float mouth = radius * (1f + _r.Cup * 0.5f) * 0.68f;
            int lip = Ring(new Spot { At = end.At + end.Way * (radius * 0.12f), Way = end.Way }, mouth, PETAL, 1f, 0.9f, false);
            Join(before, lip);
            int rim = Ring(end, mouth * 0.96f, HEART, 0.6f, 0.7f, true);
            int deep = Ring(On(line, 0.72f), mouth * 0.7f, HEART, 0f, 0.15f, true);
            Join(rim, deep);
            int floor = Vertex(On(line, 0.68f).At, Vector3.up, HEART, 0f, 0.1f, 0f, _tone);
            for (int k = 0; k < sides; k++) _mesh.AddTriangle(deep + k, deep + (k + 1) % sides, floor);
        }

        #endregion

        #region Tops

        private void AddTop(Spot end, float away, TreeRng rng)
        {
            float size = _r.TopSize * rng.Range(0.8f, 1.15f);
            switch (_r.Top)
            {
                case WaterTop.Plume:
                    AddPlume(end, away, size, rng);
                    break;
                case WaterTop.Club:
                    // A brown club with a thin spike that goes on above it.
                    Lathe(end.At, end.Way, _level == 0 ? 7 : _level == 1 ? 5 : 3, new[] { 0.35f, 1f, 1f, 0.5f }, new[] { 0f, 0.08f, 0.9f, 1f }, size, Mathf.Max(size * 0.1f, _r.StemRadius * 1.6f), HEART);
                    if (_level < 2) Strip(end.At + end.Way * size, end.At + end.Way * (size * 1.7f), _r.StemRadius * 0.45f);
                    break;
                case WaterTop.Bulb:
                    // A drop that hangs on in the way the stem ends.
                    int sides = size < 0.03f || _level == 2 ? 4 : _level == 1 ? 5 : 8;
                    Lathe(end.At - end.Way * (size * 0.15f), end.Way, sides, sides < 6 ? new[] { 0.45f, 1f } : new[] { 0.4f, 0.9f, 1f, 0.6f }, sides < 6 ? new[] { 0f, 0.55f } : new[] { 0f, 0.3f, 0.6f, 0.88f }, size * 2f, size * 0.8f, HEART);
                    break;
                case WaterTop.Bloom:
                    FlowerMesher.AddHead(_mesh, _r.Head, _level, end.At, end.Way, size, rng.Range(0.75f, 1.05f), Mathf.RoundToInt(_r.Stems * _r.TopShare), Mathf.Max(0.1f, _r.Height), _phase, rng);
                    break;
            }
        }

        // A feathery head that hangs over to one side: a few soft strands off the last of the stem.
        private void AddPlume(Spot end, float away, float size, TreeRng rng)
        {
            int strands = Steps(9, 5, 2);
            for (int i = 0; i < strands; i++)
            {
                float u = (i + 0.5f) / strands, bend = rng.Range(0.7f, 1.3f);
                Vector3 at = end.At + end.Way * (size * (u * 0.75f - 0.25f));
                float length = size * Mathf.Lerp(0.75f, 0.45f, u), around = away + rng.Range(-1.1f, 1.1f), wide = size * (_level == 0 ? 0.13f : _level == 1 ? 0.22f : 0.4f), tone = rng.Value();
                int before = -1, steps = Steps(3, 2, 1);
                for (int k = 0; k <= steps; k++)
                {
                    float v = k / (float)steps;
                    Vector3 way = Toward(Vector3.up, around, Mathf.Lerp(0.25f, 0.25f + bend * 1.2f, v)), side = Toward(Vector3.up, around + 1.571f, 1.571f);
                    float half = wide * 0.5f * (k == steps ? 0.12f : k == 0 ? 0.5f : 1f);
                    Vector3 normal = (Vector3.up + way * 0.5f).normalized;
                    int left = Vertex(at - side * half, normal, PETAL, 1f, 0.7f + 0.3f * v, v, tone);
                    Vertex(at + side * half, normal, PETAL, 0.3f, 0.7f + 0.3f * v, v, tone);
                    if (k > 0) _mesh.AddQuad(before, before + 1, left + 1, left);
                    before = left;
                    at += way * (length / steps);
                }
            }
        }

        // Something round turned about an axis and closed by a point: rings of these radii and heights, as shares of its own.
        private void Lathe(Vector3 at, Vector3 axis, int sides, float[] radii, float[] heights, float tall, float radius, float part)
        {
            int before = -1;
            for (int i = 0; i < radii.Length; i++)
            {
                int first = _mesh.VertexCount;
                for (int k = 0; k < sides; k++)
                {
                    Vector3 side = Toward(axis, k * 6.283f / sides, 1.571f);
                    Vertex(at + side * (radius * radii[i]) + axis * (tall * heights[i]), (side + axis * (heights[i] - 0.4f) + Vector3.up * 0.3f).normalized, part, 0.5f, 0.65f + 0.35f * heights[i], heights[i], _tone);
                }
                for (int k = 0; i > 0 && k < sides; k++) _mesh.AddQuad(before + k, before + (k + 1) % sides, first + (k + 1) % sides, first + k);
                before = first;
            }
            int tip = Vertex(at + axis * tall, axis, part, 0.5f, 1f, 1f, _tone);
            for (int k = 0; k < sides; k++) _mesh.AddTriangle(before + k, before + (k + 1) % sides, tip);
        }

        #endregion

        #region Stems

        // A round stem close by. Farther off, a flat strip that is a little too wide, so that it does not break up into dots.
        private void Tube(Spot[] line, int steps, float radius)
        {
            int sides = _level == 0 ? 3 : 2, before = -1;
            Vector3 start = Toward(line[0].Way, _phase * 6.283f, 1.571f);
            for (int i = 0; i <= steps; i++)
            {
                float u = i / (float)steps;
                Spot on = On(line, u);
                start = (start - on.Way * Vector3.Dot(start, on.Way)).normalized;
                Vector3 beside = Vector3.Cross(on.Way, start);
                float thick = radius * Mathf.Lerp(1.15f, 0.7f, u) * (_level == 0 ? 1f : _level == 1 ? 1.5f : 2.2f);
                int first = _mesh.VertexCount;
                for (int k = 0; k < sides; k++)
                {
                    float a = k * 6.283f / sides;
                    Vector3 side = start * Mathf.Cos(a) + beside * Mathf.Sin(a);
                    Vertex(on.At + side * thick, (side + Vector3.up * 0.4f).normalized, STEM, 0f, Sky(on.At.y), u, _tone);
                }
                for (int k = 0; i > 0 && k < (sides == 2 ? 1 : sides); k++) _mesh.AddQuad(before + k, before + (k + 1) % sides, first + (k + 1) % sides, first + k);
                before = first;
            }
        }

        private void Strip(Vector3 from, Vector3 to, float radius)
        {
            Vector3 way = (to - from).normalized, side = Toward(way, _phase * 6.283f, 1.571f) * (radius * (_level == 0 ? 1f : 1.6f));
            int a = Vertex(from - side, Vector3.up, STEM, 0f, 0.5f, 0f, _tone);
            Vertex(from + side, Vector3.up, STEM, 0f, 0.5f, 0f, _tone);
            Vertex(to + side, Vector3.up, STEM, 0f, 0.8f, 1f, _tone);
            Vertex(to - side, Vector3.up, STEM, 0f, 0.8f, 1f, _tone);
            _mesh.AddQuad(a, a + 1, a + 2, a + 3);
        }

        #endregion

        private int Vertex(Vector3 at, Vector3 normal, float part, float across, float sky, float along, float tone) =>
            _mesh.AddVertex(at, normal, new Vector2(part, across), new Vector2(_phase, FLUTTER), new Vector4(sky, along, Weight(at.y), tone));

        // Deep inside a tuft less of the sky is seen.
        private float Sky(float y) => Mathf.Lerp(0.35f, 1f, Mathf.Clamp01(y / Mathf.Max(0.05f, _r.Height)));

        // How far wind or water moves something at this height. Corals and tubes are stiff, and what floats lies still.
        private float Weight(float y)
        {
            if (_r.Hang > 0f || _r.Form == WaterForm.Pipes) return 0f;
            float h = Mathf.Clamp01(y / Mathf.Max(0.05f, _r.Height * 1.1f));
            return Mathf.Pow(h, 1.5f) * Mathf.Min(0.7f, 0.1f + 0.4f * _r.Height) * (_r.Form == WaterForm.Fan ? 0.12f : 1f);
        }

        private static Spot On(Spot[] line, float u)
        {
            float at = Mathf.Clamp01(u) * (line.Length - 1);
            int i = Mathf.Min((int)at, line.Length - 2);
            return new Spot { At = Vector3.Lerp(line[i].At, line[i + 1].At, at - i), Way = Vector3.Lerp(line[i].Way, line[i + 1].Way, at - i).normalized };
        }

        private static Vector3 Toward(Vector3 axis, float around, float tilt) => FlowerMesher.Toward(axis, around, tilt);
    }
}
