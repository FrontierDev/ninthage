using System;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Cliff detail settings for terrain export, in degrees and metres; saved in EditorPrefs.</summary>
    internal struct TerrainDetailSettings
    {
        private const string KEY = "NinthAge.TerrainDetail.";

        internal bool Enabled;
        internal float CliffSlopeStart, CliffSlopeFull;   // degrees: detail fades in between these slopes
        internal float StrataHeight, StrataStrength;      // ledge band height (m) and how strongly bands are terraced (0..1)
        internal float RockRoughness;                     // metres of ridged-noise relief on rock
        internal float ApronHeight, ApronAngle;           // greatest scree thickness at a cliff foot (m), angle of repose (degrees)

        internal static TerrainDetailSettings Default => new()
        {
            Enabled = true, CliffSlopeStart = 35f, CliffSlopeFull = 50f, StrataHeight = 6f, StrataStrength = 0.7f,
            RockRoughness = 1.2f, ApronHeight = 6f, ApronAngle = 34f
        };

        internal static TerrainDetailSettings Load()
        {
            var d = Default;
            return new TerrainDetailSettings
            {
                Enabled = EditorPrefs.GetBool(KEY + "Enabled", d.Enabled),
                CliffSlopeStart = EditorPrefs.GetFloat(KEY + "CliffSlopeStart", d.CliffSlopeStart),
                CliffSlopeFull = EditorPrefs.GetFloat(KEY + "CliffSlopeFull", d.CliffSlopeFull),
                StrataHeight = EditorPrefs.GetFloat(KEY + "StrataHeight", d.StrataHeight),
                StrataStrength = EditorPrefs.GetFloat(KEY + "StrataStrength", d.StrataStrength),
                RockRoughness = EditorPrefs.GetFloat(KEY + "RockRoughness", d.RockRoughness),
                ApronHeight = EditorPrefs.GetFloat(KEY + "ApronHeight", d.ApronHeight),
                ApronAngle = EditorPrefs.GetFloat(KEY + "ApronAngle", d.ApronAngle)
            };
        }

        internal void Save()
        {
            EditorPrefs.SetBool(KEY + "Enabled", Enabled);
            EditorPrefs.SetFloat(KEY + "CliffSlopeStart", CliffSlopeStart);
            EditorPrefs.SetFloat(KEY + "CliffSlopeFull", CliffSlopeFull);
            EditorPrefs.SetFloat(KEY + "StrataHeight", StrataHeight);
            EditorPrefs.SetFloat(KEY + "StrataStrength", StrataStrength);
            EditorPrefs.SetFloat(KEY + "RockRoughness", RockRoughness);
            EditorPrefs.SetFloat(KEY + "ApronHeight", ApronHeight);
            EditorPrefs.SetFloat(KEY + "ApronAngle", ApronAngle);
        }

        /// <summary>Adds every value that changes the output to a tile's source hash.</summary>
        internal void AppendTo(IncrementalHash sha)
        {
            sha.AppendData(BitConverter.GetBytes(TerrainTileDetail.VERSION));
            sha.AppendData(BitConverter.GetBytes(Enabled));
            foreach (var value in new[] { CliffSlopeStart, CliffSlopeFull, StrataHeight, StrataStrength, RockRoughness, ApronHeight, ApronAngle })
                sha.AppendData(BitConverter.GetBytes(value));
        }
    }

    /// <summary>
    /// The cliff detail pass for one exported tile, on the smooth 1 m field around it: strata ledges and ridged roughness on
    /// steep ground, then scree aprons at cliff feet. Every step depends only on world position and the smooth field, so
    /// neighbouring tiles agree at their shared edges.
    /// </summary>
    internal static class TerrainTileDetail
    {
        internal const int VERSION = 1;
        internal const int MARGIN = 32;                 // metres of smooth field around the tile: apron reach (<= 23 m) plus foot search
        private const float BREAKUP_DEGREES = 6f;       // noise on the slope, so cliff edges are ragged
        private const float STRATA_WARP = 0.6f;         // band phase warp, as a fraction of the band height
        private const float RISER_FRACTION = 0.3f;      // share of each band spent rising; the rest is ledge
        private const float FOOT_MIN_CLIFF = 0.5f;      // cliff weight of the rock above a foot
        private const float FOOT_MAX_CLIFF = 0.5f;      // a foot cell itself is below this cliff weight
        private const int FOOT_SEARCH = 2;              // metres searched uphill for that rock

        /// <summary>
        /// Returns the detailed heights (world metres) for a side x side smooth field whose sample (j, k) is at world
        /// (originX + j, originZ + k). The caller uses only the interior, MARGIN metres in from each edge.
        /// </summary>
        internal static float[] Apply(float[] smooth, int side, int originX, int originZ, TerrainDetailSettings d)
        {
            var count = side * side;
            var cliff = new float[count];
            var result = new float[count];

            // 1. Cliff weight from the smooth field's slope (central differences at 1 m, one-sided at the outer edge).
            for (var k = 0; k < side; k++)
                for (var j = 0; j < side; j++)
                {
                    int jl = Math.Max(j - 1, 0), jr = Math.Min(j + 1, side - 1), kd = Math.Max(k - 1, 0), ku = Math.Min(k + 1, side - 1);
                    var gx = (smooth[k * side + jr] - smooth[k * side + jl]) / (jr - jl);
                    var gz = (smooth[ku * side + j] - smooth[kd * side + j]) / (ku - kd);
                    var slope = Mathf.Atan(Mathf.Sqrt(gx * gx + gz * gz)) * Mathf.Rad2Deg;
                    slope += BREAKUP_DEGREES * (Noise((originX + j) / 18f, (originZ + k) / 18f, 11u) - 0.5f) * 2f;
                    cliff[k * side + j] = SmoothStep(d.CliffSlopeStart, d.CliffSlopeFull, slope);
                }

            // 2. Strata ledges and ridged roughness, scaled by the cliff weight. The terrace is recentred so it does not
            //    lower the face on average.
            var recentre = (0.5f - RISER_FRACTION / 2f) * d.StrataHeight;
            for (var i = 0; i < count; i++)
            {
                var c = cliff[i];
                var h = smooth[i];
                if (c <= 0f) { result[i] = h; continue; }
                float wx = originX + i % side, wz = originZ + i / side;
                var warp = d.StrataHeight * STRATA_WARP * (Noise(wx / 70f, wz / 70f, 21u) - 0.5f) * 2f;
                var u = (h + warp) / d.StrataHeight;
                var band = Mathf.Floor(u);
                var stepped = (band + SmoothStep(1f - RISER_FRACTION, 1f, u - band)) * d.StrataHeight - warp + recentre;
                var ridged = 0.65f * Ridged(wx / 9f, wz / 9f, 31u) + 0.35f * Ridged(wx / 3f, wz / 3f, 32u);
                result[i] = Mathf.Lerp(h, stepped, c * d.StrataStrength) + c * d.RockRoughness * (ridged - 0.5f) * 2f;
            }

            if (d.ApronHeight <= 0f) return result;

            // 3. Scree aprons. A foot is open ground with higher rock within FOOT_SEARCH metres; it seeds a cone whose top is
            //    the foot plus a noisy apron height. Two chamfer passes spread the cones at the angle of repose.
            var apron = new float[count];
            for (var i = 0; i < count; i++) apron[i] = float.NegativeInfinity;
            for (var k = FOOT_SEARCH; k < side - FOOT_SEARCH; k++)
                for (var j = FOOT_SEARCH; j < side - FOOT_SEARCH; j++)
                {
                    var i = k * side + j;
                    if (cliff[i] >= FOOT_MAX_CLIFF) continue;
                    var foot = false;
                    for (var dz = -FOOT_SEARCH; dz <= FOOT_SEARCH && !foot; dz++)
                        for (var dx = -FOOT_SEARCH; dx <= FOOT_SEARCH; dx++)
                        {
                            var n = i + dz * side + dx;
                            if (cliff[n] >= FOOT_MIN_CLIFF && result[n] > result[i]) { foot = true; break; }
                        }
                    if (foot) apron[i] = result[i] + d.ApronHeight * (0.55f + 0.45f * Noise((originX + j) / 12f, (originZ + k) / 12f, 41u));
                }

            float straight = Mathf.Tan(d.ApronAngle * Mathf.Deg2Rad), diagonal = straight * 1.41421356f;
            for (var k = 1; k < side; k++)
                for (var j = 1; j < side - 1; j++)
                {
                    var i = k * side + j;
                    var best = apron[i];
                    best = Mathf.Max(best, apron[i - 1] - straight);
                    best = Mathf.Max(best, apron[i - side] - straight);
                    best = Mathf.Max(best, apron[i - side - 1] - diagonal);
                    best = Mathf.Max(best, apron[i - side + 1] - diagonal);
                    apron[i] = best;
                }
            for (var k = side - 2; k >= 0; k--)
                for (var j = side - 2; j >= 1; j--)
                {
                    var i = k * side + j;
                    var best = apron[i];
                    best = Mathf.Max(best, apron[i + 1] - straight);
                    best = Mathf.Max(best, apron[i + side] - straight);
                    best = Mathf.Max(best, apron[i + side + 1] - diagonal);
                    best = Mathf.Max(best, apron[i + side - 1] - diagonal);
                    apron[i] = best;
                }

            // Fill open ground below the cones; rock keeps its own surface.
            for (var i = 0; i < count; i++)
            {
                var fill = apron[i] - result[i];
                if (fill > 0f) result[i] += Mathf.Min(fill, d.ApronHeight) * (1f - cliff[i]);
            }
            return result;
        }

        private static float SmoothStep(float a, float b, float x)
        {
            var t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        private static float Ridged(float x, float z, uint seed) => 1f - Mathf.Abs(2f * Noise(x, z, seed) - 1f);

        // Smooth value noise in 0..1 on a unit lattice; the same at a world position in every tile.
        private static float Noise(float x, float z, uint seed)
        {
            var xi = Mathf.FloorToInt(x);
            var zi = Mathf.FloorToInt(z);
            float fx = x - xi, fz = z - zi;
            fx = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f);
            fz = fz * fz * fz * (fz * (fz * 6f - 15f) + 10f);
            var a = Mathf.Lerp(Hash(xi, zi, seed), Hash(xi + 1, zi, seed), fx);
            var b = Mathf.Lerp(Hash(xi, zi + 1, seed), Hash(xi + 1, zi + 1, seed), fx);
            return Mathf.Lerp(a, b, fz);
        }

        private static float Hash(int x, int z, uint seed)
        {
            unchecked
            {
                var h = (uint)x * 374761393u + (uint)z * 668265263u + seed * 2246822519u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFFu) / 16777215f;
            }
        }
    }
}
