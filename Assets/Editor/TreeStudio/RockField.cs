using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// The shape of a rock as a function of place: below 0 inside, above 0 outside, about metres. Y = 0 is the ground. It only reads
    /// what the constructor worked out, so many threads can ask at once.
    /// </summary>
    internal sealed class RockField
    {
        private const int SIDES = 15;                // flat sides of one mass
        private const float LEAST_BLOCK = 0.09f;     // smaller blocks than this share of the size are left to the shader

        private const float RIM = 0.16f;             // share of a block over which it goes over into the next

        private struct Mass
        {
            public Vector3 Middle;
            public Vector3 Half;                     // half its size
            public Quaternion Back;                  // turns a place into the mass's own frame
            public float Reach;
        }

        private readonly RockRecipe _r;
        private readonly Mass[] _masses;
        private readonly Vector4[] _sides;           // SIDES for each mass: which way a side faces, and how far out it is for a half size of 1
        private readonly Vector3 _low, _high;
        private readonly Quaternion _dip, _dipBack;
        private readonly Vector3 _cell;              // metres of a block: across, bed, across
        private readonly Vector3 _pull;              // the same, but not so high that a column would lose its top
        private readonly float _step;                // metres that a block can stand in or out
        private readonly float _blocky, _soft, _join;
        private readonly Vector3 _holeAt, _holeAlong;
        private readonly float _holeRadius;
        private readonly uint _seed;

        internal Vector3 Low => _low;
        internal Vector3 High => _high;

        internal RockField(RockRecipe recipe)
        {
            _r = recipe;
            _seed = (uint)recipe.Seed * 2654435761u;
            TreeRng rng = new TreeRng(recipe.Seed * 31 + 5);
            int count = Mathf.Clamp(recipe.Masses, 1, RockRecipe.MOST_MASSES);
            _masses = new Mass[count];
            _sides = new Vector4[count * SIDES];
            float width = recipe.Width, height = recipe.Width * recipe.Height, length = recipe.Width * recipe.Length;
            float leanTo = rng.Range(0f, 360f);
            float turn = rng.Range(0f, 360f);
            _low = new Vector3(1e9f, 0f, 1e9f);
            _high = new Vector3(-1e9f, 0f, -1e9f);
            for (int i = 0; i < count; i++)
            {
                // The first is the main one. The others stand round it, one after another at the golden angle.
                float small = i == 0 ? 1f : Mathf.Lerp(1f, rng.Range(0.3f, 0.72f), recipe.Uneven);
                float share = count == 1 ? 1f : Mathf.Lerp(1f, 1f / Mathf.Pow(count, 0.42f), recipe.Spread);
                float out_ = i == 0 ? (count > 1 ? 0.12f * recipe.Spread : 0f) : recipe.Spread * 0.5f * Mathf.Sqrt((i + 0.2f) / count);
                float angle = (turn + i * 137.5f + rng.Range(-22f, 22f)) * Mathf.Deg2Rad;
                Vector3 off = new Vector3(Mathf.Cos(angle) * out_ * width, 0f, Mathf.Sin(angle) * out_ * length);
                Vector3 half = new Vector3(width * share * small * 0.5f, height * small * Mathf.Lerp(1f, rng.Range(0.7f, 1.05f), i == 0 ? 0f : 1f), length * share * small * 0.5f);
                // A mass reaches as far into the ground as it needs to look rooted.
                float under = Mathf.Min(half.y * 0.8f, Mathf.Max(half.x, half.z) * 0.9f) + recipe.Sunk * 0.6f;
                Mass mass;
                mass.Half = new Vector3(half.x, (half.y + under) * 0.5f, half.z);
                mass.Middle = off + Vector3.up * ((half.y - under) * 0.5f);
                Vector3 apart = off.sqrMagnitude > 1e-6f ? off.normalized : Vector3.zero;
                Vector3 up = Vector3.up + apart * (recipe.Fan * 0.9f) + Quaternion.Euler(0f, leanTo, 0f) * Vector3.forward * (recipe.Lean * 1.1f)
                    + new Vector3(rng.Range(-1f, 1f), 0f, rng.Range(-1f, 1f)) * 0.1f;
                Quaternion way = Quaternion.FromToRotation(Vector3.up, up.normalized) * Quaternion.Euler(0f, count == 1 ? 0f : rng.Range(-24f, 24f), 0f);
                // Leaning turns it about its foot.
                mass.Middle = off + way * (Vector3.up * ((half.y - under) * 0.5f));
                mass.Back = Quaternion.Inverse(way);
                mass.Reach = mass.Half.magnitude;
                _masses[i] = mass;
                for (int k = 0; k < SIDES; k++) _sides[i * SIDES + k] = Side(k, mass.Half, rng);
                Vector3 box = Vector3.zero;
                for (int k = 0; k < 8; k++)
                {
                    Vector3 corner = way * Vector3.Scale(mass.Half, new Vector3((k & 1) * 2 - 1, (k >> 1 & 1) * 2 - 1, (k >> 2) * 2 - 1));
                    box = Vector3.Max(box, corner);
                }
                _low = Vector3.Min(_low, mass.Middle - box);
                _high = Vector3.Max(_high, mass.Middle + box);
            }
            float margin = width * (0.05f + 0.12f * recipe.Rough + 0.5f * recipe.Broken * recipe.Joint);
            _low -= Vector3.one * margin;
            _high += Vector3.one * margin;
            _low.y = -recipe.Sunk;
            _soft = Mathf.Lerp(0.02f, 0.4f, recipe.Round);
            _join = Mathf.Lerp(0.015f, 0.09f, recipe.Round) * width;
            _dip = Quaternion.Euler(0f, rng.Range(0f, 360f), 0f) * Quaternion.Euler(recipe.Dip, 0f, 0f);
            _dipBack = Quaternion.Inverse(_dip);
            float least = LEAST_BLOCK * Mathf.Max(width, height), joint = Mathf.Max(recipe.Joint * width, 1.4f * least);
            _cell = new Vector3(joint, Mathf.Max(recipe.Bed * width, least), joint * rng.Range(0.75f, 1.3f));
            _pull = new Vector3(_cell.x, Mathf.Min(_cell.y, 0.5f * _cell.x + 0.12f * height), _cell.z);
            _step = Mathf.Min(_cell.x, _cell.y * 1.6f);
            _blocky = recipe.Bed > 0f ? recipe.Blocky * 0.8f : 0f;
            _holeRadius = recipe.Hole * Mathf.Min(width, height) * 0.36f;
            _holeAlong = Quaternion.Euler(0f, rng.Range(-20f, 20f), 0f) * Vector3.forward;
            _holeAt = new Vector3(rng.Range(-0.08f, 0.08f) * width, height * Mathf.Lerp(0.3f, 0.52f, recipe.Window), 0f);
        }

        // The first six sides are those of a block, the others cut its edges and corners off.
        private Vector4 Side(int k, Vector3 half, TreeRng rng)
        {
            Vector3 way;
            if (k < 6)
            {
                way = new Vector3(k == 0 ? 1 : k == 1 ? -1 : 0, k == 2 ? 1 : k == 3 ? -1 : 0, k == 4 ? 1 : k == 5 ? -1 : 0) + rng.OnSphere() * Mathf.Lerp(0.34f, 0.13f, _r.Square);
                // Upright sides lean in towards the top.
                if (k != 2 && k != 3) way.y += _r.Taper * half.x / Mathf.Max(half.y, 0.1f) * 0.8f;
            }
            else
            {
                way = rng.OnSphere();
                way.y = Mathf.Abs(way.y) * 1.1f - 0.25f;
            }
            way = way.normalized;
            float lump = Vector3.Scale(half, way).magnitude;
            float block = half.x * Mathf.Abs(way.x) + half.y * Mathf.Abs(way.y) + half.z * Mathf.Abs(way.z);
            float far = k < 6
                ? Mathf.Lerp(lump * rng.Range(0.86f, 1f), lump * rng.Range(0.93f, 1.02f), _r.Square)
                : Mathf.Lerp(lump * rng.Range(0.82f, 1.02f), block * rng.Range(0.72f, 0.92f), _r.Square);
            // Tapering sides hold the foot where it is and draw in the top.
            if (k < 6 && k != 2 && k != 3) far *= 1f - 0.25f * _r.Taper;
            return new Vector4(way.x, way.y, way.z, far);
        }

        internal float At(Vector3 p)
        {
            float width = _r.Width;
            // Lumps and dents bend all of it.
            if (_r.Rough > 0f)
            {
                float step = 2.6f / width;
                Vector3 bent = new Vector3(Noise(p * step, 1u), Noise(p * step, 2u), Noise(p * step, 3u)) - Vector3.one * 0.5f;
                Vector3 finer = new Vector3(Noise(p * (step * 2.7f), 4u), Noise(p * (step * 2.7f), 5u), Noise(p * (step * 2.7f), 6u)) - Vector3.one * 0.5f;
                p += (bent + finer * 0.35f) * (_r.Rough * 0.34f * width);
            }
            float broken = 0f, cleft = 0f;
            if (_blocky > 0f || _r.Cleft > 0f || _r.Broken > 0f)
            {
                // Which block this place is in. Beds are of uneven thickness, and joints step aside from bed to bed.
                Vector3 q = _dipBack * p;
                float bed = q.y / _cell.y;
                bed += 0.7f * (Noise(new Vector3(bed * 0.6f, q.x / width * 0.7f, q.z / width * 0.7f), 11u) - 0.5f);
                float layer = Mathf.Floor(bed);
                float across = q.x / _cell.x + 0.55f * Hash((int)layer, 3, 0, 21u) + 0.5f * (Noise(new Vector3(q.z / _cell.z * 0.5f, layer * 0.37f, q.x / _cell.x * 0.5f), 12u) - 0.5f);
                float along = q.z / _cell.z + 0.55f * Hash((int)layer, 7, 0, 22u) + 0.5f * (Noise(new Vector3(q.x / _cell.x * 0.5f, layer * 0.37f, q.z / _cell.z * 0.5f), 13u) - 0.5f);
                float column = Mathf.Floor(across), row = Mathf.Floor(along);
                Vector3 inside = new Vector3(across - column - 0.5f, bed - layer - 0.5f, along - row - 0.5f);
                // At its rim a block goes over into the next one, so that nothing gets thinner than a few triangles can show.
                float rim = Mathf.Min(Rim(inside.x), Mathf.Min(Rim(inside.y), Rim(inside.z)));
                p -= _dip * Vector3.Scale(inside, _pull) * (_blocky * rim);
                broken = rim * (Hash((int)column, (int)layer, (int)row, 23u) - 0.5f) * _r.Broken * _step * 0.8f
                    + (Hash((int)layer, 1, 2, 24u) - 0.5f) * rim * _r.Broken * _step * 0.5f;
                if (_r.Cleft > 0f)
                {
                    float edge = Mathf.Min((0.5f - Mathf.Abs(inside.y)) * _cell.y, Mathf.Min((0.5f - Mathf.Abs(inside.x)) * _cell.x, (0.5f - Mathf.Abs(inside.z)) * _cell.z));
                    float reach = Mathf.Lerp(0.12f, 0.34f, _r.Round) * Mathf.Min(_cell.x, _cell.y);
                    float into = Mathf.Clamp01(1f - edge / reach);
                    cleft = _r.Cleft * 0.42f * Mathf.Min(_cell.x, _cell.y) * into * into;
                }
            }
            float d = 1e9f;
            for (int i = 0; i < _masses.Length; i++)
            {
                Mass m = _masses[i];
                Vector3 away = p - m.Middle;
                float far = away.magnitude - m.Reach;
                if (far > d + _join) continue;
                Vector3 own = m.Back * away;
                float soft = _soft * Mathf.Min(m.Half.x, Mathf.Min(m.Half.y, m.Half.z));
                float mass = -1e9f;
                for (int k = 0; k < SIDES; k++)
                {
                    Vector4 side = _sides[i * SIDES + k];
                    mass = Larger(mass, own.x * side.x + own.y * side.y + own.z * side.z - side.w, soft);
                }
                d = -Larger(-d, -mass, _join);
            }
            d += broken + cleft;
            if (_holeRadius > 0f)
            {
                Vector3 h = p - _holeAt;
                float aside = Vector3.Dot(h, _holeAlong);
                h -= _holeAlong * aside;
                h.y *= Mathf.Lerp(h.y > 0f ? 0.72f : 0.4f, 0.95f, _r.Window);   // an arch stands higher than it is wide
                float from = h.magnitude;
                // A ring of rock round the opening, so that breaks and dents never cut it through.
                float ring = Mathf.Sqrt((from - _holeRadius * 1.3f) * (from - _holeRadius * 1.3f) + aside * aside) - _holeRadius * 0.27f;
                d = -Larger(-d, -ring, _join);
                d = Larger(d, _holeRadius - from, _join * 0.5f);
            }
            return d;
        }

        // 1 in the middle of a block, 0 at its side.
        private static float Rim(float inside) => Mathf.Clamp01((0.5f - Mathf.Abs(inside)) / RIM);

        // The larger of two numbers, rounded over where they are closer than soft.
        private static float Larger(float a, float b, float soft)
        {
            float near = Mathf.Max(soft - Mathf.Abs(a - b), 0f) / soft;
            return Mathf.Max(a, b) + near * near * soft * 0.25f;
        }

        private float Hash(int x, int y, int z, uint salt)
        {
            uint h = (uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)z * 83492791u ^ salt * 2971215073u ^ _seed;
            h = (h ^ h >> 15) * 2246822519u;
            h = (h ^ h >> 13) * 3266489917u;
            return ((h ^ h >> 16) & 0xFFFFFF) / 16777216f;
        }

        private float Noise(Vector3 p, uint salt)
        {
            int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y), z = Mathf.FloorToInt(p.z);
            float u = p.x - x, v = p.y - y, w = p.z - z;
            u = u * u * (3f - 2f * u);
            v = v * v * (3f - 2f * v);
            w = w * w * (3f - 2f * w);
            float Row(int j, int k) => Mathf.Lerp(Hash(x, y + j, z + k, salt), Hash(x + 1, y + j, z + k, salt), u);
            return Mathf.Lerp(Mathf.Lerp(Row(0, 0), Row(1, 0), v), Mathf.Lerp(Row(0, 1), Row(1, 1), v), w);
        }
    }
}
