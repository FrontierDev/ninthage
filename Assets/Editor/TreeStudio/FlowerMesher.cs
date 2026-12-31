using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Grows a patch of flowers straight into a mesh, for one distance level. It is all solid geometry, without cut-out cards, and
    /// is drawn from both sides. Vertex colour: R open sky, G how far along a petal or leaf, B wind weight, A tone. UV0.x says what
    /// a face belongs to (see the constants), UV0.y runs from the middle of a petal (0) to its edge (1).
    /// </summary>
    internal sealed class FlowerMesher
    {
        public const int LEVELS = 3;
        internal const float LEAF = 0f, STEM = 1f, PETAL = 2f, HEART = 3f;   // the shader knows these numbers
        private const float FLUTTER = 0.5f;
        private const int STEM_POINTS = 25;
        private const int MOST_VERTICES = 50000;   // of all heads together: a mesh holds 65535

        private readonly TreeMeshData _mesh;
        private readonly FlowerRecipe _r;
        private readonly int _level;
        private readonly int _heads;     // on each stem, fewer than asked for when they would not fit into a mesh
        private readonly int _crowd;     // petals in the whole patch: the more there are, the plainer each one is
        private float _phase, _tone;     // of the stem that is growing

        private FlowerMesher(TreeMeshData mesh, FlowerRecipe r, int level)
        {
            _mesh = mesh;
            _r = r;
            _level = level;
            int each = r.Petals * r.Layers * 6 + r.Threads * 10 + 12;
            _heads = r.Growth == FlowerGrowth.Single ? 1 : Mathf.Clamp(MOST_VERTICES / (r.Stems * each), 1, r.Heads);
            _crowd = r.Stems * _heads * r.Petals * r.Layers;
        }

        // Where something grows from, and the way it points.
        private struct Spot
        {
            public Vector3 At, Way;
        }

        public static TreeMeshData Build(FlowerRecipe r, int level)
        {
            FlowerMesher m = new FlowerMesher(new TreeMeshData(), r, level);
            TreeRng rng = new TreeRng(r.Seed);
            float roll = rng.Range(0f, 6.283f);
            for (int i = 0; i < r.Stems; i++) m.GrowStem(i, roll, new TreeRng(r.Seed * 31 + i));
            return m._mesh;
        }

        /// <summary>
        /// Adds one head with the petals of a recipe to the mesh of another plant, which is <paramref name="tall"/> metres high.
        /// <paramref name="blown"/> is how far it has opened, against the recipe, and <paramref name="heads"/> how many the patch has
        /// in all: the more there are, the plainer each one is.
        /// </summary>
        internal static void AddHead(TreeMeshData mesh, FlowerRecipe r, int level, Vector3 at, Vector3 way, float size, float blown, int heads, float tall, float phase, TreeRng rng)
        {
            FlowerRecipe one = r.Variant(0, 0f);
            (one.Growth, one.Stems, one.Height) = (FlowerGrowth.Single, Mathf.Max(1, heads), tall);
            FlowerMesher m = new FlowerMesher(mesh, one, level) { _phase = phase, _tone = rng.Value() };
            m.AddHead(new Spot { At = at, Way = way }, size, blown, rng);
        }

        private void GrowStem(int index, float roll, TreeRng rng)
        {
            // 0 in the middle of the patch .. 1 at its edge
            float share = Mathf.Sqrt((index + 0.3f) / _r.Stems), a = roll + index * TreeSkeleton.GOLDEN_ANGLE + rng.Range(-0.4f, 0.4f);
            _phase = rng.Value();
            _tone = rng.Value();
            float height = _r.Height * rng.Range(0.78f, 1.08f) * Mathf.Lerp(1f, 0.85f, share);
            Vector3 foot = Toward(Vector3.up, a, 1.571f) * (_r.Spread * share);
            Spot[] stem = StemLine(foot, a + rng.Range(-0.7f, 0.7f), height, _r.Lean * (0.35f + share) * rng.Range(0.6f, 1.3f));

            bool winds = _r.Coil > 0.05f || _r.Nod > 0.3f;
            int steps = _level == 0 ? (winds ? 12 : 6) : _level == 1 ? (winds ? 6 : 3) : winds ? 4 : 2;
            Tube(stem, steps, _r.StemRadius);
            AddLeaves(stem, rng);

            Spot end = stem[STEM_POINTS - 1];
            if (_r.Growth == FlowerGrowth.Single) AddHead(end, _r.HeadSize * rng.Range(0.85f, 1.12f), 1f, rng);
            else if (_r.Growth == FlowerGrowth.Spike) AddSpike(stem, rng);
            else AddUmbel(end, height, rng);
        }

        // The line of a stem: it leans more and more, may wind, and may hang its head at the end.
        private Spot[] StemLine(Vector3 foot, float away, float height, float lean)
        {
            Spot[] line = new Spot[STEM_POINTS];
            Vector3 at = foot + Vector3.down * 0.03f;
            float step = (height + 0.03f) / (STEM_POINTS - 1f);
            for (int i = 0; i < STEM_POINTS; i++)
            {
                float u = i / (STEM_POINTS - 1f), hang = Mathf.Clamp01((u - 0.62f) / 0.38f);
                float tilt = lean * 0.9f * u + _r.Nod * 2.7f * hang * hang * (3f - 2f * hang);
                Vector3 way = Toward(Vector3.up, away, tilt);
                if (_r.Coil > 0f) way = (way + Toward(Vector3.up, away + u * 15f, 1.571f) * (_r.Coil * 1.1f * Mathf.Sin(u * 3.1416f))).normalized;
                line[i] = new Spot { At = at, Way = way };
                at += way * step;
            }
            return line;
        }

        #region Heads

        // Many heads up the side of the stem, the youngest and smallest at the top.
        private void AddSpike(Spot[] stem, TreeRng rng)
        {
            int count = Mathf.Max(1, _level == 0 ? _heads : _level == 1 ? Mathf.CeilToInt(_heads * 0.6f) : Mathf.CeilToInt(_heads * 0.35f));
            float grow = Mathf.Sqrt(_heads / (float)count), roll = rng.Range(0f, 6.283f);
            for (int i = 0; i < count; i++)
            {
                float u = (i + 0.5f) / count;
                Spot on = On(stem, Mathf.Lerp(0.42f, 1f, Mathf.Pow(u, 0.9f)));
                Vector3 side = Toward(Vector3.up, roll + i * TreeSkeleton.GOLDEN_ANGLE, 1.571f);
                Vector3 way = (side + on.Way * Mathf.Lerp(0.25f, 0.9f, u) + Vector3.down * (_r.Nod * 2.4f)).normalized;
                float size = _r.HeadSize * Mathf.Lerp(1.1f, 0.5f, u * u) * grow;
                AddHead(new Spot { At = on.At + side * (size * 0.3f), Way = way }, size, Mathf.Lerp(1f, 0.55f, u), rng);
            }
        }

        // Rays from the end of the stem that hold their heads up in one shallow dome.
        private void AddUmbel(Spot end, float height, TreeRng rng)
        {
            int count = Mathf.Max(1, _level == 0 ? _heads : _level == 1 ? Mathf.CeilToInt(_heads * 0.6f) : Mathf.CeilToInt(_heads * 0.3f));
            float grow = Mathf.Sqrt(_heads / (float)count), roll = rng.Range(0f, 6.283f);
            float ray = _r.HeadSize * 0.85f * Mathf.Sqrt(_heads) + height * 0.04f;
            for (int i = 0; i < count; i++)
            {
                float share = Mathf.Sqrt((i + 0.3f) / count);
                Vector3 way = Toward(end.Way, roll + i * TreeSkeleton.GOLDEN_ANGLE, share * 1.05f);
                Vector3 at = end.At + way * (ray * rng.Range(0.92f, 1.06f));
                if (_level < 2) Strip(end.At, at, _r.StemRadius * 0.7f);
                AddHead(new Spot { At = at, Way = (way + end.Way + Vector3.up * 0.5f).normalized }, _r.HeadSize * rng.Range(0.85f, 1.1f) * grow, 1f, rng);
            }
        }

        // One head: rings of petals round a heart. blown is how far it has opened, against the recipe.
        private void AddHead(Spot spot, float size, float blown, TreeRng rng)
        {
            float tone = Mathf.Clamp01(_tone * 0.6f + rng.Value() * 0.4f), weight = Weight(spot.At.y), roll = rng.Range(0f, 6.283f);
            float heart = size * _r.HeartSize;
            int layers = _level == 2 ? 1 : _r.Layers;
            int petals = _level == 0 ? _r.Petals : _level == 1 ? Mathf.Min(_r.Petals, 8) : Mathf.Min(_r.Petals, 5);
            float wide = _r.PetalWidth * _r.Petals / petals * (_level == 2 ? 1.15f : 1f);
            bool small = size < 0.06f || _crowd > 300;
            int steps = _level == 0 ? (small ? 2 : _r.Curl * _r.Curl > 0.1f && _crowd < 120 ? 5 : 3) : _level == 1 ? (small ? 1 : 2) : 1;
            for (int layer = 0; layer < layers; layer++)
            {
                float inner = layer / (float)Mathf.Max(1, _r.Layers), length = size * (1f - inner * 0.42f);
                for (int k = 0; k < petals; k++)
                {
                    float a = roll + (k + layer * 0.5f) * 6.283f / petals + rng.Range(-0.08f, 0.08f);
                    float open = _r.Open * blown * (1f - inner * 0.55f) + rng.Range(-0.05f, 0.05f);
                    AddPetal(spot, a, length * rng.Range(0.92f, 1.06f), Mathf.Min(1.3f, wide), open, heart * 1.05f, steps, tone, weight);
                }
            }
            if (_r.HeartSize > 0.01f) AddHeart(spot, heart, small, tone, weight);
            if (_level < 2) AddThreads(spot, size, heart, tone, weight, rng);
        }

        private void AddPetal(Spot spot, float around, float length, float wide, float open, float from, int steps, float tone, float weight)
        {
            bool creased = _level == 0 && steps > 2 && (_r.Fold > 0.05f || length > 0.1f);
            Vector3 at = spot.At + Toward(spot.Way, around, 1.571f) * from;
            int before = -1;
            for (int i = 0; i <= steps; i++)
            {
                float u = i / (float)steps, a = around + _r.Twist * 1.5f * u;
                float tilt = open * 1.571f + _r.Curl * 2.2f * u * u;
                Vector3 way = Toward(spot.Way, a, tilt), face = Toward(spot.Way, a, tilt - 1.571f), across = Vector3.Cross(way, face);
                // The feet of the petals close round the heart.
                float half = Mathf.Max(length * wide * 0.5f * Profile(u, steps), from * 3.4f / _r.Petals * (1f - u * 2f));
                // Lit as part of one soft cup, not each petal for itself.
                Vector3 normal = (face * 0.55f + spot.Way * 0.25f + Vector3.up * 0.35f).normalized;
                float sky = Mathf.Lerp(0.45f, 1f, u);
                int first = creased ? Vertex(at - face * (half * _r.Fold), normal, PETAL, 0f, sky, u, weight, tone) : -1;
                int left = Vertex(at - across * half, (normal - across * 0.25f).normalized, PETAL, 1f, sky, u, weight, tone);
                int right = Vertex(at + across * half, (normal + across * 0.25f).normalized, PETAL, creased ? 1f : 0.35f, sky, u, weight, tone);
                if (i > 0 && creased)
                {
                    _mesh.AddQuad(before, before + 1, left, first);
                    _mesh.AddQuad(before + 2, before, first, right);
                }
                else if (i > 0) _mesh.AddQuad(before + 1, before, left, right);
                before = creased ? first : left;
                at += way * (length / steps);
            }
        }

        // Width of a petal along its length: a narrow foot, widest past the middle, and a round or pointed end.
        private float Profile(float u, int steps)
        {
            if (steps == 1) return u < 0.5f ? 0.45f : Mathf.Lerp(0.9f, 0.25f, _r.Point);
            float body = Mathf.Pow(Mathf.Max(0f, Mathf.Sin(3.1416f * Mathf.Pow(u, Mathf.Lerp(1.35f, 0.7f, _r.Point)))), 0.7f);
            return Mathf.Max(body, Mathf.Max(0.3f * (1f - u), 0.55f * (1f - _r.Point) * u));
        }

        private void AddHeart(Spot spot, float radius, bool small, float tone, float weight)
        {
            int sides = _level == 2 ? 3 : _level == 1 || small ? 5 : 8, rings = _level > 0 || small ? 1 : 3, before = -1;
            float height = radius * _r.HeartHeight;
            for (int i = 0; i < rings; i++)
            {
                float u = i / (float)rings, ring = radius * 0.84f * Mathf.Sqrt(1f - u * u);
                int first = _mesh.VertexCount;
                for (int k = 0; k < sides; k++)
                {
                    Vector3 side = Toward(spot.Way, k * 6.283f / sides + i * 0.4f, 1.571f);
                    Vertex(spot.At + side * ring + spot.Way * (height * u), (side + spot.Way * (0.4f + u)).normalized, HEART, 1f - u, 0.6f + 0.4f * u, u, weight, tone);
                }
                if (i > 0)
                    for (int k = 0; k < sides; k++) _mesh.AddQuad(before + k, before + (k + 1) % sides, first + (k + 1) % sides, first + k);
                before = first;
            }
            int top = Vertex(spot.At + spot.Way * height, spot.Way, HEART, 0f, 1f, 1f, weight, tone);
            for (int k = 0; k < sides; k++) _mesh.AddTriangle(before + k, before + (k + 1) % sides, top);
        }

        private void AddThreads(Spot spot, float size, float heart, float tone, float weight, TreeRng rng)
        {
            int count = _level == 0 ? _r.Threads : _r.Threads / 2, steps = _level == 0 ? 4 : 2;
            float roll = rng.Range(0f, 6.283f), length = size * _r.ThreadLength;
            for (int k = 0; k < count; k++)
            {
                float a = roll + k * 6.283f / count, bend = rng.Range(0.2f, 0.9f), reach = length * rng.Range(0.8f, 1.15f);
                Vector3 at = spot.At + spot.Way * (heart * _r.HeartHeight * 0.6f) + Toward(spot.Way, a, 1.571f) * (heart * 0.5f);
                int before = -1;
                for (int i = 0; i <= steps; i++)
                {
                    float u = i / (float)steps;
                    Vector3 way = Toward(spot.Way, a, bend * (0.3f + u));
                    Vector3 across = Toward(spot.Way, a + 1.571f, 1.571f);
                    // A bead at the end, so that threads still show from a few steps away.
                    float half = size * (i == steps ? 0.035f : 0.012f) * (_level == 1 ? 1.5f : 1f);
                    int left = Vertex(at - across * half, spot.Way, HEART, 0.5f, 1f, u, weight, tone);
                    Vertex(at + across * half, spot.Way, HEART, 0.5f, 1f, u, weight, tone);
                    if (i > 0) _mesh.AddQuad(before, before + 1, left + 1, left);
                    before = left;
                    at += way * (reach / steps);
                }
            }
        }

        #endregion

        #region Stems and leaves

        private void AddLeaves(Spot[] stem, TreeRng rng)
        {
            if (_r.Leaves == FlowerLeaves.None) return;
            int count = _level == 2 ? (_r.LeafCount + 1) / 2 : _r.LeafCount;
            float wide = _r.LeafWidth * (_level == 2 ? 1.7f : 1f), roll = rng.Range(0f, 6.283f);
            for (int i = 0; i < count; i++)
            {
                float a = roll + i * TreeSkeleton.GOLDEN_ANGLE + rng.Range(-0.3f, 0.3f), length = _r.LeafLength * rng.Range(0.75f, 1.15f);
                switch (_r.Leaves)
                {
                    case FlowerLeaves.Blades:
                        AddLeaf(On(stem, 0.03f).At, a, rng.Range(0.1f, 0.35f), rng.Range(0.5f, 1.2f), length, wide, _level == 0 ? 4 : _level == 1 ? 2 : 1, rng);
                        break;
                    case FlowerLeaves.Rosette:
                        AddLeaf(On(stem, 0.05f).At, a, rng.Range(0.75f, 1.05f), rng.Range(0.3f, 0.7f), length, wide, _level == 0 ? 4 : _level == 1 ? 2 : 1, rng);
                        break;
                    case FlowerLeaves.Curls:
                        AddLeaf(On(stem, 0.05f).At, a, 0.15f, rng.Range(6f, 7.5f), length, wide, _level == 0 ? 12 : _level == 1 ? 7 : 4, rng);
                        break;
                    default:
                        float u = (i + 0.5f) / count * (_r.Growth == FlowerGrowth.Spike ? 0.42f : 0.72f);
                        AddLeaf(On(stem, u).At, a, rng.Range(0.6f, 0.85f), rng.Range(0.3f, 0.8f), length * Mathf.Lerp(1.1f, 0.6f, u), wide, _level == 0 ? 3 : _level == 1 ? 2 : 1, rng);
                        break;
                }
            }
        }

        // A leaf starts at an angle from upright and bends on as it goes. Bends beyond a full turn roll it up.
        private void AddLeaf(Vector3 at, float around, float tilt, float bend, float length, float wide, int steps, TreeRng rng)
        {
            float tone = rng.Value();
            bool rolls = bend > 3f;
            int before = -1;
            Vector3 across = Toward(Vector3.up, around + 1.571f, 1.571f);
            for (int i = 0; i <= steps; i++)
            {
                float u = i / (float)steps, now = tilt + bend * (rolls ? Mathf.Pow(u, 1.8f) : u);
                Vector3 way = Toward(Vector3.up, around, now), face = Toward(Vector3.up, around, now - 1.571f);
                float half = length * wide * 0.5f * (rolls ? Mathf.Lerp(1f, 0.35f, u) : steps == 1 ? 1f - u : Mathf.Max(0.35f * (1f - u), Mathf.Pow(Mathf.Max(0f, Mathf.Sin(3.1416f * Mathf.Pow(u, 0.75f))), 0.8f)));
                Vector3 normal = (face * 0.5f + Vector3.up * 0.7f).normalized;
                float sky = Mathf.Lerp(0.3f, 0.85f, Mathf.Max(u * 0.6f, Mathf.Clamp01(at.y / Mathf.Max(0.05f, _r.Height)))), weight = Weight(at.y);
                int left = Vertex(at - across * half, normal, LEAF, 1f, sky, u, weight, tone);
                Vertex(at + across * half, normal, LEAF, 0f, sky, u, weight, tone);
                if (i > 0) _mesh.AddQuad(before, before + 1, left + 1, left);
                before = left;
                at += way * (length / steps);
            }
        }

        // A round stem close by. Farther off, a flat strip that is a little too wide, so that it does not break up into dots.
        private void Tube(Spot[] line, int steps, float radius)
        {
            int sides = _level == 0 ? 3 : 2, before = -1;
            Vector3 start = Toward(line[0].Way, _phase * 6.283f, 1.571f);
            for (int i = 0; i <= steps; i++)
            {
                float u = i / (float)steps;
                Spot on = On(line, u);
                start = (start - on.Way * Vector3.Dot(start, on.Way)).normalized;     // carried along, so that the tube does not twist
                Vector3 beside = Vector3.Cross(on.Way, start);
                float thick = radius * Mathf.Lerp(1.15f, 0.7f, u) * (_level == 0 ? 1f : _level == 1 ? 1.5f : 2.2f);
                int first = _mesh.VertexCount;
                for (int k = 0; k < sides; k++)
                {
                    float a = k * 6.283f / sides;
                    Vector3 side = start * Mathf.Cos(a) + beside * Mathf.Sin(a);
                    Vertex(on.At + side * thick, (side + Vector3.up * 0.4f).normalized, STEM, 0f, Mathf.Lerp(0.25f, 0.9f, u), u, Weight(on.At.y), _tone);
                }
                for (int k = 0; i > 0 && k < (sides == 2 ? 1 : sides); k++) _mesh.AddQuad(before + k, before + (k + 1) % sides, first + (k + 1) % sides, first + k);
                before = first;
            }
        }

        private void Strip(Vector3 from, Vector3 to, float radius)
        {
            Vector3 way = (to - from).normalized, side = Toward(way, _phase * 6.283f, 1.571f) * (radius * (_level == 0 ? 1f : 1.6f));
            int a = Vertex(from - side, Vector3.up, STEM, 0f, 0.7f, 1f, Weight(from.y), _tone);
            Vertex(from + side, Vector3.up, STEM, 0f, 0.7f, 1f, Weight(from.y), _tone);
            Vertex(to + side, Vector3.up, STEM, 0f, 0.8f, 1f, Weight(to.y), _tone);
            Vertex(to - side, Vector3.up, STEM, 0f, 0.8f, 1f, Weight(to.y), _tone);
            _mesh.AddQuad(a, a + 1, a + 2, a + 3);
        }

        #endregion

        private int Vertex(Vector3 at, Vector3 normal, float part, float across, float sky, float along, float weight, float tone) =>
            _mesh.AddVertex(at, normal, new Vector2(part, across), new Vector2(_phase, FLUTTER), new Vector4(sky, along, weight, tone));

        // How far the wind moves something at this height. Low flowers stand in calmer air than tall ones.
        private float Weight(float y)
        {
            float h = Mathf.Clamp01(y / Mathf.Max(0.05f, _r.Height * 1.1f));
            return Mathf.Pow(h, 1.5f) * Mathf.Min(0.7f, 0.1f + 0.4f * _r.Height);
        }

        private static Spot On(Spot[] line, float u)
        {
            float at = Mathf.Clamp01(u) * (line.Length - 1);
            int i = Mathf.Min((int)at, line.Length - 2);
            return new Spot { At = Vector3.Lerp(line[i].At, line[i + 1].At, at - i), Way = Vector3.Lerp(line[i].Way, line[i + 1].Way, at - i).normalized };
        }

        // The direction that lies this far from an axis (radians), on the side given by the turn round it.
        internal static Vector3 Toward(Vector3 axis, float around, float tilt)
        {
            Vector3 x = Vector3.Cross(axis, axis.y > 0.9f || axis.y < -0.9f ? Vector3.right : Vector3.up).normalized, y = Vector3.Cross(axis, x);
            return axis * Mathf.Cos(tilt) + (x * Mathf.Cos(around) + y * Mathf.Sin(around)) * Mathf.Sin(tilt);
        }
    }
}
