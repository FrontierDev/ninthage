using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// All of a cave's mouths, one for each of its ways out (Cave.Entrances), the first node's first. The land and the field ask
    /// it about a place, and it answers from the mouth whose region holds the place.
    /// </summary>
    internal sealed class CaveMouths
    {
        private readonly List<CaveMouth> _all = new();
        private Rect _region;

        /// <summary>Every mouth, the first node's first.</summary>
        internal IReadOnlyList<CaveMouth> All => _all;
        /// <summary>The first mouth: where the stream and the paths meet the land's rivers and roads.</summary>
        internal CaveMouth First => _all[0];
        /// <summary>A box round the ground every mouth changes: x = X, y = Z.</summary>
        internal Rect Region => _region;

        /// <summary>The mouths of a cave whose nodes have been built (CaveGraph.Build), or null when none has ground exported at it.</summary>
        internal static CaveMouths Find(Cave cave, GroundAt ground)
        {
            if (ground == null) return null;
            var found = new CaveMouths();
            foreach (var entrance in cave.Entrances)
            {
                var mouth = CaveMouth.Find(cave, entrance, ground);
                if (mouth == null) continue;
                var region = mouth.Region;
                found._region = found._all.Count == 0 ? region : Rect.MinMaxRect(Mathf.Min(found._region.xMin, region.xMin), Mathf.Min(found._region.yMin, region.yMin),
                    Mathf.Max(found._region.xMax, region.xMax), Mathf.Max(found._region.yMax, region.yMax));
                found._all.Add(mouth);
            }
            return found._all.Count > 0 ? found : null;
        }

        /// <summary>The mouth whose region holds a place, seen from above, or null.</summary>
        internal CaveMouth At(float x, float z)
        {
            var place = new Vector3(x, 0f, z);
            foreach (var mouth in _all)
                if (mouth.InRegion(place))
                    return mouth;
            return null;
        }

        /// <summary>The land's height at a place with the mouths' shaping, from its height there before the cave (CaveMouth.Ground).</summary>
        internal float Ground(float x, float z, float before, out float hold)
        {
            hold = 0f;
            var mouth = At(x, z);
            return mouth != null ? mouth.Ground(x, z, before, out hold) : before;
        }

        /// <summary>The mouth nearest a place, by its face.</summary>
        internal CaveMouth Nearest(Vector3 place)
        {
            var best = _all[0];
            foreach (var mouth in _all)
                if ((mouth.Face - place).sqrMagnitude < (best.Face - place).sqrMagnitude)
                    best = mouth;
            return best;
        }
    }
}
