using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>Small deterministic generator, so a recipe and seed always rebuild the same tree on any machine.</summary>
    internal sealed class TreeRng
    {
        private uint _s;

        public TreeRng(int seed)
        {
            _s = (uint)seed * 2654435761u + 0x9E3779B9u;
            if (_s == 0) _s = 1;
            for (int i = 0; i < 4; i++) Next();
        }

        public uint Next()
        {
            _s ^= _s << 13; _s ^= _s >> 17; _s ^= _s << 5;
            return _s;
        }

        public float Value() => (Next() & 0xFFFFFF) / 16777216f;
        public float Range(float a, float b) => a + (b - a) * Value();
        public bool Chance(float p) => Value() < p;

        public float Gauss()
        {
            float a = Mathf.Max(Value(), 1e-6f), b = Value();
            return Mathf.Sqrt(-2f * Mathf.Log(a)) * Mathf.Cos(2f * Mathf.PI * b);
        }

        public Vector3 OnSphere()
        {
            Vector3 v = new Vector3(Gauss(), Gauss(), Gauss());
            return v.sqrMagnitude < 1e-6f ? Vector3.up : v.normalized;
        }

        public static float Hash01(int i)
        {
            uint h = (uint)i * 747796405u + 2891336453u;
            h = ((h >> (int)((h >> 28) + 4u)) ^ h) * 277803737u;
            h = (h >> 22) ^ h;
            return (h & 0xFFFFFF) / 16777216f;
        }
    }
}
