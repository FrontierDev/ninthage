using System;
using System.Collections.Generic;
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
        internal float GullySpacing, GullyDepth;          // distance between the largest gullies (m) and their greatest depth (m)
        internal float ShoulderHeight;                    // greatest height (m) of the square edge where rock rounds over, on the tallest cliffs (0 = off)

        internal static TerrainDetailSettings Default => new()
        {
            Enabled = true, CliffSlopeStart = 35f, CliffSlopeFull = 50f, StrataHeight = 6f, StrataStrength = 0.7f,
            RockRoughness = 1.2f, ApronHeight = 6f, ApronAngle = 34f, GullySpacing = 32f, GullyDepth = 8f, ShoulderHeight = 12f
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
                ApronAngle = EditorPrefs.GetFloat(KEY + "ApronAngle", d.ApronAngle),
                GullySpacing = EditorPrefs.GetFloat(KEY + "GullySpacing", d.GullySpacing),
                GullyDepth = EditorPrefs.GetFloat(KEY + "GullyDepth", d.GullyDepth),
                ShoulderHeight = EditorPrefs.GetFloat(KEY + "ShoulderMaxHeight", d.ShoulderHeight)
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
            EditorPrefs.SetFloat(KEY + "GullySpacing", GullySpacing);
            EditorPrefs.SetFloat(KEY + "GullyDepth", GullyDepth);
            EditorPrefs.SetFloat(KEY + "ShoulderMaxHeight", ShoulderHeight);
        }

        /// <summary>Adds every value that changes the output to a tile's source hash.</summary>
        internal void AppendTo(IncrementalHash sha)
        {
            sha.AppendData(BitConverter.GetBytes(TerrainTileDetail.VERSION));
            sha.AppendData(BitConverter.GetBytes(Enabled));
            foreach (var value in new[] { CliffSlopeStart, CliffSlopeFull, StrataHeight, StrataStrength, RockRoughness, ApronHeight, ApronAngle, GullySpacing, GullyDepth, ShoulderHeight })
                sha.AppendData(BitConverter.GetBytes(value));
        }
    }

    /// <summary>
    /// The cliff detail pass for one exported tile, on the smooth 1 m field around it: gullies and spurs carved down the fall
    /// line of sloping ground, strata ledges and ridged roughness on steep ground, square edges where rock rounds over into
    /// gentler ground, then scree aprons at cliff feet. Every step depends only on world position and the smooth field, so
    /// neighbouring tiles agree at their shared edges.
    /// </summary>
    internal static class TerrainTileDetail
    {
        internal const int VERSION = 17;
        internal const int MARGIN = 76;                 // metres of smooth field around the tile. A detailed height is exact when the
                                                        // field reaches about 52 m past it: the square shoulders search the smooth field
                                                        // SHOULDER_DROP_REACH (48 m) down the fall line, plus a metre for sampling and
                                                        // two for the median, more than the scree aprons' 44 m (APRON_REACH, foot
                                                        // search, gully reach of about 18 m). The form bake needs exact heights within
                                                        // TerrainTileForm.REACH (20 m) of the tile, so 72 m, and the cliff meshes
                                                        // within TerrainTileCliffs.REACH (14 m). Raise this with any of those reaches.
        private const float BREAKUP_DEGREES = 6f;       // noise on the slope, so cliff edges are ragged
        private const float STRATA_WARP = 0.6f;         // band phase warp, as a fraction of the band height
        private const float RISER_FRACTION = 0.3f;      // share of each band spent rising; the rest is ledge
        private const float FOOT_MIN_CLIFF = 0.9f;      // cliff weight of the rock above a foot
        private const float FOOT_REPOSE_MARGIN = 4f;    // degrees: a foot is ground at least this much gentler than the angle of repose
        private const float APRON_EDGE = 1.5f;          // metres of scree over which its surface takes over from the bedrock's, so
                                                        // that the edge of an apron is not a lip of the rock it covers
        private const float APRON_FILLET = 4f;          // metres: scree meets a rock face in a hollow this wide, not in a crease
        private const float APRON_LUMP = 0.35f;         // share of its thickness that scree varies by, over APRON_LUMP_METRES, so
        private const float APRON_LUMP_METRES = 7f;     // that it meets the rock along an uneven line with ribs standing through it
        private const float FOOT_MAX_CLIFF = 0.5f;      // a foot cell itself is below this cliff weight
        private const int FOOT_SEARCH = 2;              // metres searched uphill for that rock
        private const int APRON_REACH = 24;             // metres: a scree cone ends this far from its foot
        private const float APRON_FADE = 16f;           // metres: past this a cone thins out, to nothing at APRON_REACH, instead of
                                                        // ending in a scarp of its own
        private const float APRON_SEED_LEVEL = 0.75f;   // share of ApronHeight every cone has; the rest is noise this wide (metres),
        private const float APRON_SEED_METRES = 20f;    // so neighbouring cones differ by little and a bank's top isn't a row of teeth
        private const float GULLY_SLOPE_START = 20f;    // degrees: gullies fade in between these slopes
        private const float GULLY_SLOPE_FULL = 32f;
        private const float GULLY_STEEP_FULL = 50f;     // degrees: from GULLY_SLOPE_FULL to here gullies narrow and deepen to the set values
        private const float GULLY_LOW_SPACING = 2f;     // on lower slopes, gullies are this many times as wide apart
        private const float GULLY_LOW_DEPTH = 0.35f;    // and this share as deep
        private const int GULLY_OCTAVES = 3;            // each octave has half the spacing of the one before
        private const float GULLY_GAIN = 0.4f;          // depth of each octave relative to the one before
        private const float GULLY_NORMALISE = 2f;       // greatest boost for a weak blend of neighbouring cells' stripes
        private const float GULLY_CREST_KEEP = 0.35f;   // share of the next octave kept on crests and gully beds (1 on walls)
        private const float GULLY_DRAIN_METRES = 12f;   // a gully never sinks below this share of the drop this far downhill
        private const float GULLY_DRAIN_SHARE = 0.8f;
        private const int GULLY_BROAD_RADIUS = 8;       // metres: gullies follow the fall line and steepness of the ground averaged this far
                                                        // round, so a knoll on a slope neither turns them nor makes them deeper and narrower
        private const float GULLY_KNOLL_FROM = 0.5f;    // metres a knoll stands above that average ground: from here the gullies on it give
        private const float GULLY_KNOLL_FULL = 2f;      // way to the average carve round it, and fully from here, so the knoll sinks with
                                                        // the slope whole instead of being cut into a thin spike
        private const float SHOULDER_TOP_SLOPE = 15f;   // degrees: ground flatter than this is the top a shoulder squares up to
        private const float SHOULDER_TOP_RAGGED = 4f;   // degrees of noise on that, so the square edge wanders
        private const int SHOULDER_REACH = 24;          // metres searched up the fall line for the top
        private const float SHOULDER_TOP_MAX_SLOPE = 25f; // degrees: a top steeper than this all round (a spur's crest) is not squared
        private const float SHOULDER_TOP_WIDTH = 3f;    // metres to either side of the top, and beyond it, that must be as gentle: a knoll
                                                        // narrower than that on a slope would be squared into a spike
        private const int SHOULDER_FACE_REACH = 6;      // metres searched down the fall line for the rock face below
        private const float SHOULDER_FACE_START = 30f;  // degrees: shoulders above faces this steep start to square up,
        private const float SHOULDER_FACE_FULL = 40f;   // fully above faces this steep
        private const float SHOULDER_LIFT_FROM = 0.3f;  // metres: raises smaller than this fade out, so the edge meets the top smoothly
        private const float SHOULDER_LIFT_FULL = 1.5f;
        private const int SHOULDER_DROP_REACH = 48;     // metres searched down the fall line for the foot of the slope below
        private const float SHOULDER_EDGE_SHARE = 0.3f; // the square edge is at most this share of the drop from the top to that foot
        private const float SHOULDER_DROP_FROM = 4f;    // metres: slopes that drop less than this are left alone,
        private const float SHOULDER_DROP_FULL = 10f;   // and squared fully from this drop
        private const float SHOULDER_SIDE_RISE = 0.5f;  // metres per metre: a squared sample rises at most this much above the squaring
                                                        // beside it, across the fall line, so a squared strip can't stand as a fin

        /// <summary>
        /// Returns the detailed heights (world metres) for a side x side smooth field whose sample (j, k) is at world
        /// (originX + j, originZ + k). The caller uses only the interior, MARGIN metres in from each edge.
        /// </summary>
        internal static float[] Apply(float[] smooth, int side, int originX, int originZ, TerrainDetailSettings d)
        {
            var count = side * side;
            var cliff = new float[count];
            var result = new float[count];
            var gradX = new float[count];
            var gradZ = new float[count];
            var steepness = new float[count];   // degrees, of the smooth field

            // 1. Slope and cliff weight from the smooth field (central differences at 1 m, one-sided at the outer edge).
            for (var k = 0; k < side; k++)
                for (var j = 0; j < side; j++)
                {
                    int jl = Math.Max(j - 1, 0), jr = Math.Min(j + 1, side - 1), kd = Math.Max(k - 1, 0), ku = Math.Min(k + 1, side - 1);
                    var gx = (smooth[k * side + jr] - smooth[k * side + jl]) / (jr - jl);
                    var gz = (smooth[ku * side + j] - smooth[kd * side + j]) / (ku - kd);
                    gradX[k * side + j] = gx;
                    gradZ[k * side + j] = gz;
                    var slope = Mathf.Atan(Mathf.Sqrt(gx * gx + gz * gz)) * Mathf.Rad2Deg;
                    steepness[k * side + j] = slope;
                    slope += BREAKUP_DEGREES * (Noise((originX + j) / 18f, (originZ + k) / 18f, 11u) - 0.5f) * 2f;
                    cliff[k * side + j] = SmoothStep(d.CliffSlopeStart, d.CliffSlopeFull, slope);
                }

            // 1b. Gullies and spurs on sloping ground. The strata below terrace the carved surface, so ledges wrap around them.
            var carved = d.GullyDepth > 0f ? Gullies(smooth, gradX, gradZ, side, originX, originZ, d) : smooth;

            // 2. Strata ledges and ridged roughness, scaled by the cliff weight. The terrace is recentred so it does not
            //    lower the face on average.
            var recentre = (0.5f - RISER_FRACTION / 2f) * d.StrataHeight;
            for (var i = 0; i < count; i++)
            {
                var c = cliff[i];
                var h = carved[i];
                if (c <= 0f) { result[i] = h; continue; }
                float wx = originX + i % side, wz = originZ + i / side;
                var warp = d.StrataHeight * STRATA_WARP * (Noise(wx / 70f, wz / 70f, 21u) - 0.5f) * 2f;
                var u = (h + warp) / d.StrataHeight;
                var band = Mathf.Floor(u);
                var stepped = (band + SmoothStep(1f - RISER_FRACTION, 1f, u - band)) * d.StrataHeight - warp + recentre;
                var ridged = 0.65f * Ridged(wx / 9f, wz / 9f, 31u) + 0.35f * Ridged(wx / 3f, wz / 3f, 32u);
                result[i] = Mathf.Lerp(h, stepped, c * d.StrataStrength) + c * d.RockRoughness * (ridged - 0.5f) * 2f;
            }

            // 2b. Square shoulders, where rock rounds over into gentler ground.
            if (d.ShoulderHeight > 0f) SquareShoulders(smooth, carved, side, originX, originZ, d.ShoulderHeight, result);

            if (d.ApronHeight <= 0f) return result;

            // 3. Scree aprons. A foot is open ground gentler than the angle of repose with higher, clearly cliff rock within
            //    FOOT_SEARCH metres: scree only comes to rest below a real face, never on a slope it would slide down. It seeds
            //    a cone whose top is the foot plus a noisy apron height, falling at the angle of repose. A cone is at most as thick
            //    as that height, thinning from APRON_FADE metres to nothing at APRON_REACH, so its edge peters out instead of
            //    standing as a scarp, and each height depends only on feet within APRON_REACH, so neighbouring tiles agree.
            //    Heights are the carved field's, not the detailed one's, both for the cones and for the ground they are measured
            //    against: a cone seeded on a strata ledge stands a band higher than the one beside it, and scree laid on the
            //    detailed heights carries the ledges and the roughness of the rock below it up to its own surface.
            var apron = new float[count];
            var cover = new float[count];
            for (var i = 0; i < count; i++) apron[i] = float.NegativeInfinity;
            var offsets = ApronOffsets(Mathf.Tan(d.ApronAngle * Mathf.Deg2Rad), out var drops, out var shares);
            for (var k = FOOT_SEARCH; k < side - FOOT_SEARCH; k++)
                for (var j = FOOT_SEARCH; j < side - FOOT_SEARCH; j++)
                {
                    var i = k * side + j;
                    if (cliff[i] >= FOOT_MAX_CLIFF || steepness[i] > d.ApronAngle - FOOT_REPOSE_MARGIN) continue;
                    var foot = false;
                    for (var dz = -FOOT_SEARCH; dz <= FOOT_SEARCH && !foot; dz++)
                        for (var dx = -FOOT_SEARCH; dx <= FOOT_SEARCH; dx++)
                        {
                            var n = i + dz * side + dx;
                            if (cliff[n] >= FOOT_MIN_CLIFF && carved[n] > carved[i]) { foot = true; break; }
                        }
                    if (!foot) continue;

                    var top = carved[i] + d.ApronHeight * (APRON_SEED_LEVEL + (1f - APRON_SEED_LEVEL)
                        * Noise((originX + j) / APRON_SEED_METRES, (originZ + k) / APRON_SEED_METRES, 41u));
                    for (var o = 0; o < offsets.Length; o++)
                    {
                        int jj = j + offsets[o].x, kk = k + offsets[o].y;
                        if (jj < 0 || jj >= side || kk < 0 || kk >= side) continue;
                        var n = kk * side + jj;
                        apron[n] = Mathf.Max(apron[n], top - drops[o]);
                        cover[n] = Mathf.Max(cover[n], shares[o]);
                    }
                }

            // Lay the scree on the carved ground, as the cone's own surface where the cone stands clear of it and as a sheet of
            // the cone's thickness where the cone is higher than scree can lie; rock standing above that is left showing through.
            // The thickness is measured from the carved ground, not from the detailed heights: measuring it from those raised the
            // rock's strata ledges and roughness bodily, which is what stands at the foot of a tall cliff as a row of flat-topped
            // slabs with the gullies between them kept intact. No slope fade is needed to keep scree off a face: a cone falling at
            // the angle of repose is below any ground that rises faster than that, so it pinches out against the face on its own,
            // and fading it by slope is what cut a bank away along a wandering line and left a slot between it and the rock.
            for (var i = 0; i < count; i++)
            {
                float wx = originX + i % side, wz = originZ + i / side;
                var lump = 1f - APRON_LUMP * Noise(wx / APRON_LUMP_METRES, wz / APRON_LUMP_METRES, 42u);
                var thickness = Mathf.Min(apron[i] - carved[i], d.ApronHeight * cover[i] * lump);
                if (thickness <= 0f) continue;
                var edge = Mathf.Min(1f, thickness / APRON_EDGE);
                var scree = Mathf.Lerp(result[i], carved[i] + thickness, edge);
                result[i] = SoftMax(result[i], scree, APRON_FILLET * edge);
            }
            return result;
        }

        // Gullies: GULLY_OCTAVES octaves of stripes that run down the fall line. Each octave splits the plane into cells
        // of its spacing with a random pivot each; every cell lays one stripe wavelength across the fall line through its
        // pivot, and the 3 x 3 nearest cells are blended by distance. Stripe crests are left as spurs and troughs are carved
        // as gullies, so the pass only removes ground. Each octave's walls bend the fall line the next octave follows, so
        // small gullies branch off the sides of large ones, and the next octave is weakened on crests and in gully beds.
        // Lower slopes get wider, shallower gullies: the pattern is carved twice, at the set spacing and depth and at
        // GULLY_LOW_SPACING times the spacing and GULLY_LOW_DEPTH times the depth, and the two are blended by steepness
        // between GULLY_SLOPE_FULL and GULLY_STEEP_FULL. The carve is limited to GULLY_DRAIN_SHARE of the smooth drop
        // GULLY_DRAIN_METRES downhill, so gullies fade out at slope feet instead of leaving pits. Every value depends only on
        // world position and the smooth field.
        private static float[] Gullies(float[] smooth, float[] gradX, float[] gradZ, int side, int originX, int originZ,
            in TerrainDetailSettings d)
        {
            var count = side * side;
            var result = new float[count];
            // The ground averaged GULLY_BROAD_RADIUS metres round, and its gradient. Gullies take their fall line and steepness
            // from it, so they run straight past a knoll instead of wrapping round it, and the knoll's steep flanks don't get
            // the deepest, narrowest gullies.
            var broad = BoxAverage(smooth, side, GULLY_BROAD_RADIUS);
            var carved = new float[count];
            for (var i = 0; i < count; i++)
            {
                int j = i % side, k = i / side;
                int jl = Math.Max(j - 1, 0), jr = Math.Min(j + 1, side - 1), kd = Math.Max(k - 1, 0), ku = Math.Min(k + 1, side - 1);
                var broadX = (broad[k * side + jr] - broad[k * side + jl]) / (jr - jl);
                var broadZ = (broad[ku * side + j] - broad[kd * side + j]) / (ku - kd);
                var slope = Mathf.Atan(Mathf.Sqrt(broadX * broadX + broadZ * broadZ)) * Mathf.Rad2Deg;
                var mask = SmoothStep(GULLY_SLOPE_START, GULLY_SLOPE_FULL, slope);
                if (mask <= 0f) continue;   // below GULLY_SLOPE_START, so the broad gradient is not zero past here

                float wx = originX + j, wz = originZ + k;
                var steepness = SmoothStep(GULLY_SLOPE_FULL, GULLY_STEEP_FULL, slope);
                var carve = steepness >= 1f ? 0f
                    : (1f - steepness) * Carve(wx, wz, broadX, broadZ, mask, d.GullySpacing * GULLY_LOW_SPACING, d.GullyDepth * GULLY_LOW_DEPTH);
                if (steepness > 0f) carve += steepness * Carve(wx, wz, broadX, broadZ, mask, d.GullySpacing, d.GullyDepth);
                carved[i] = carve;
            }

            // A knoll, which stands above the broad ground, takes the average carve round it instead of its own gullies:
            // gullies form in hollows, and cutting them into a knoll, or around it while it keeps its height, leaves a thin,
            // sharp spike. So it sinks with the slope whole. Then the carve is limited by the drop downhill.
            var average = BoxAverage(carved, side, GULLY_BROAD_RADIUS);
            for (var i = 0; i < count; i++)
            {
                var h = smooth[i];
                result[i] = h;
                var length = Mathf.Sqrt(gradX[i] * gradX[i] + gradZ[i] * gradZ[i]);
                if (length <= 0f) continue;
                int j = i % side, k = i / side;
                var carve = Mathf.Lerp(carved[i], average[i], SmoothStep(GULLY_KNOLL_FROM, GULLY_KNOLL_FULL, h - broad[i]));
                float fallX = -gradX[i] / length, fallZ = -gradZ[i] / length;
                var drop = h - Bilinear(smooth, side, j, k, fallX * GULLY_DRAIN_METRES, fallZ * GULLY_DRAIN_METRES);
                result[i] = h + Mathf.Max(carve, -GULLY_DRAIN_SHARE * Mathf.Max(drop, 0f));
            }
            return result;
        }

        // The mean of a side x side field over the (2 radius + 1) square round each sample, clamped to the field (two
        // passes of running sums). Samples within radius of the field's edge are less exact; the margin covers them.
        private static float[] BoxAverage(float[] field, int side, int radius)
        {
            var across = new float[field.Length];
            var result = new float[field.Length];
            var width = 2 * radius + 1;
            for (var k = 0; k < side; k++)
            {
                var sum = 0f;
                for (var a = -radius; a <= radius; a++) sum += field[k * side + Math.Clamp(a, 0, side - 1)];
                for (var j = 0; j < side; j++)
                {
                    across[k * side + j] = sum / width;
                    sum += field[k * side + Math.Min(j + radius + 1, side - 1)] - field[k * side + Math.Max(j - radius, 0)];
                }
            }
            for (var j = 0; j < side; j++)
            {
                var sum = 0f;
                for (var a = -radius; a <= radius; a++) sum += across[Math.Clamp(a, 0, side - 1) * side + j];
                for (var k = 0; k < side; k++)
                {
                    result[k * side + j] = sum / width;
                    sum += across[Math.Min(k + radius + 1, side - 1) * side + j] - across[Math.Max(k - radius, 0) * side + j];
                }
            }
            return result;
        }

        // The gully carve (zero or less) at world (wx, wz) for one pattern: GULLY_OCTAVES octaves from the given spacing and
        // depth, on ground whose smooth gradient is (slopeX, slopeZ), faded by mask.
        private static float Carve(float wx, float wz, float slopeX, float slopeZ, float mask, float spacing, float depth)
        {
            var carve = 0f;
            for (var octave = 0; octave < GULLY_OCTAVES; octave++)
            {
                var steep = Mathf.Max(Mathf.Sqrt(slopeX * slopeX + slopeZ * slopeZ), 1e-6f);
                float acrossX = slopeZ / steep, acrossZ = -slopeX / steep;   // across the fall line
                float qx = wx / spacing, qz = wz / spacing;
                int cellX = Mathf.FloorToInt(qx), cellZ = Mathf.FloorToInt(qz);
                float cos = 0f, sin = 0f, total = 0f;
                for (var b = -1; b <= 1; b++)
                    for (var a = -1; a <= 1; a++)
                    {
                        int ix = cellX + a, iz = cellZ + b;
                        var dx = qx - (ix + Hash(ix, iz, 101u + (uint)octave));
                        var dz = qz - (iz + Hash(ix, iz, 201u + (uint)octave));
                        var weight = Mathf.Exp(-2f * (dx * dx + dz * dz));
                        var phase = 2f * Mathf.PI * (dx * acrossX + dz * acrossZ);
                        cos += weight * Mathf.Cos(phase);
                        sin += weight * Mathf.Sin(phase);
                        total += weight;
                    }
                cos /= total;
                sin /= total;
                var boost = Mathf.Min(1f / Mathf.Max(Mathf.Sqrt(cos * cos + sin * sin), 1e-6f), GULLY_NORMALISE);
                cos *= boost;
                sin *= boost;

                carve += mask * depth * (cos - 1f) * 0.5f;
                var wall = -mask * depth * Mathf.PI / spacing * sin;   // this octave's slope across the fall line
                slopeX += wall * acrossX;
                slopeZ += wall * acrossZ;
                var flat = 1f - Mathf.Abs(sin);
                mask *= GULLY_CREST_KEEP + (1f - GULLY_CREST_KEEP) * (1f - flat * flat);
                spacing *= 0.5f;
                depth *= GULLY_GAIN;
            }
            return carve;
        }

        // The cells within APRON_REACH of a foot: how far a cone falls at each (the angle of repose times the distance), and what
        // share of its thickness it still has there (all of it to APRON_FADE, none at APRON_REACH).
        // Squared shoulders: where steep rock rounds over into its top (a plateau, a ridge, a spur between gullies or a
        // peak) the rounded part is raised to the level of that top, so the face ends in a square edge instead of a curve;
        // a rounded spur or hill becomes a flat-topped block with near-vertical sides. Each sample walks up its fall line
        // (at most SHOULDER_REACH metres) on the carved field until the ground stops rising steeply along that line, which
        // is the top: the edge of a plateau, or the crest of a ridge, spur or peak. Down the fall line (SHOULDER_FACE_REACH
        // metres) it finds the steepest slope, the face. The raise is the top's height, carried back with the top's own
        // gradient, minus the sample's height. It fades in with the face's steepness, fades out for raises below
        // SHOULDER_LIFT_FULL (where the edge meets the top) and above maxRaise (so the edge forms where the raise reaches
        // about the edge height and the face below keeps its shape). The edge height is SHOULDER_EDGE_SHARE of the drop to
        // the foot of the slope below, at most maxRaise, so tall cliffs get tall edges and small slopes small ones or none.
        // The squared part is set to that level, replacing the ledges and roughness there, so the cap is flat and its edge is
        // a clean line; the face below keeps its detail.
        private static void SquareShoulders(float[] smooth, float[] carved, int side, int originX, int originZ, float maxRaise, float[] result)
        {
            var count = side * side;
            var gradX = new float[count];
            var gradZ = new float[count];
            var slope = new float[count];
            for (var k = 0; k < side; k++)
                for (var j = 0; j < side; j++)
                {
                    int jl = Math.Max(j - 1, 0), jr = Math.Min(j + 1, side - 1), kd = Math.Max(k - 1, 0), ku = Math.Min(k + 1, side - 1);
                    var i = k * side + j;
                    gradX[i] = (carved[k * side + jr] - carved[k * side + jl]) / (jr - jl);
                    gradZ[i] = (carved[ku * side + j] - carved[kd * side + j]) / (ku - kd);
                    slope[i] = Mathf.Atan(Mathf.Sqrt(gradX[i] * gradX[i] + gradZ[i] * gradZ[i])) * Mathf.Rad2Deg;
                }

            var level = new float[count];
            var share = new float[count];
            for (var k = 0; k < side; k++)
                for (var j = 0; j < side; j++)
                {
                    var i = k * side + j;
                    var top = SHOULDER_TOP_SLOPE + SHOULDER_TOP_RAGGED * (Noise((originX + j) / 14f, (originZ + k) / 14f, 51u) - 0.5f) * 2f;
                    var topRise = Mathf.Tan(top * Mathf.Deg2Rad);   // metres of rise per metre along the fall line
                    if (slope[i] < top) continue;   // already on the top
                    var length = Mathf.Sqrt(gradX[i] * gradX[i] + gradZ[i] * gradZ[i]);
                    float ux = gradX[i] / length, uz = gradZ[i] / length;   // uphill

                    // The top: the first point up the fall line past which the ground rises less than topRise per metre.
                    var rim = 0;
                    var previous = carved[i];
                    for (var step = 1; step <= SHOULDER_REACH; step++)
                    {
                        var height = Bilinear(carved, side, j, k, ux * step, uz * step);
                        if (height - previous < topRise) { rim = step - 1; break; }
                        previous = height;
                    }
                    if (rim == 0) continue;
                    // A real top is gentle all round. A spur or rib on a steep face has a crest that still falls steeply along
                    // its length, so it is not a top, and squaring it would leave a thin spike.
                    if (Bilinear(slope, side, j, k, ux * rim, uz * rim) > SHOULDER_TOP_MAX_SLOPE) continue;
                    // And it is broad: gentle to both sides of the top and past it, as the top of an outcrop or plateau is. The
                    // crest of a small knoll on a slope falls away within a few metres, and squaring it would leave a spike.
                    float topX = ux * rim, topZ = uz * rim;
                    if (Bilinear(slope, side, j, k, topX - uz * SHOULDER_TOP_WIDTH, topZ + ux * SHOULDER_TOP_WIDTH) > SHOULDER_TOP_MAX_SLOPE
                        || Bilinear(slope, side, j, k, topX + uz * SHOULDER_TOP_WIDTH, topZ - ux * SHOULDER_TOP_WIDTH) > SHOULDER_TOP_MAX_SLOPE
                        || Bilinear(slope, side, j, k, topX + ux * SHOULDER_TOP_WIDTH, topZ + uz * SHOULDER_TOP_WIDTH) > SHOULDER_TOP_MAX_SLOPE) continue;

                    var face = slope[i];
                    for (var step = 1; step <= SHOULDER_FACE_REACH; step++)
                        face = Mathf.Max(face, Bilinear(slope, side, j, k, -ux * step, -uz * step));
                    var weight = SmoothStep(SHOULDER_FACE_START, SHOULDER_FACE_FULL, face);
                    if (weight <= 0f) continue;

                    // The foot: the first point down the fall line past which the smooth ground (before gullies, so a spur on a
                    // tall face measures the whole face, not its gully) falls less than topRise per metre.
                    var foot = smooth[i];
                    for (var step = 1; step <= SHOULDER_DROP_REACH; step++)
                    {
                        var height = Bilinear(smooth, side, j, k, -ux * step, -uz * step);
                        if (foot - height < topRise) break;
                        foot = height;
                    }

                    // The top's level at this sample: its height, less its own gradient along the way back here. On a ridge
                    // or spur crest that gradient runs along the crest, across the way back, so the level is the crest's.
                    float rx = ux * rim, rz = uz * rim;
                    var level0 = Bilinear(carved, side, j, k, rx, rz)
                        - Mathf.Min(Bilinear(gradX, side, j, k, rx, rz) * rx + Bilinear(gradZ, side, j, k, rx, rz) * rz, topRise * rim);
                    var lift = level0 - carved[i];
                    if (lift <= 0f) continue;

                    // The edge scales with the slope it tops: a tall cliff gets up to maxRaise, a small hill a small edge,
                    // and slopes that drop less than SHOULDER_DROP_FROM keep their shape.
                    var drop = level0 - foot;
                    var edge = Mathf.Min(maxRaise, SHOULDER_EDGE_SHARE * drop);
                    weight *= SmoothStep(SHOULDER_DROP_FROM, SHOULDER_DROP_FULL, drop);
                    if (weight <= 0f || edge <= SHOULDER_LIFT_FULL) continue;
                    weight *= SmoothStep(SHOULDER_LIFT_FROM, SHOULDER_LIFT_FULL, lift) * (1f - SmoothStep(0.8f * edge, edge, lift));
                    level[i] = level0;
                    share[i] = weight;
                }
            // The squared part is set to the top's level, replacing the ledges and roughness there, so the cap is flat and
            // its edge is a clean line. A 3x3 median of the share drops lone squared or missed samples (spikes and pits) and
            // keeps the edge; the level is averaged over the squared samples around, so neighbouring rays agree.
            var raise = new float[count];
            var window = new float[9];
            for (var k = 0; k < side; k++)
                for (var j = 0; j < side; j++)
                {
                    var n = 0;
                    float levelSum = 0f, shareSum = 0f;
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var o = Math.Clamp(k + dz, 0, side - 1) * side + Math.Clamp(j + dx, 0, side - 1);
                            window[n++] = share[o];
                            levelSum += share[o] * level[o];
                            shareSum += share[o];
                        }
                    Array.Sort(window);
                    var i = k * side + j;
                    if (window[4] <= 0f || shareSum <= 0f) continue;
                    raise[i] = window[4] * (levelSum / shareSum - result[i]);
                }

            // Rays from neighbouring samples can part round a knoll, a spur or a gully, so that only a strip running down the
            // slope reaches the top and is squared, with unsquared ground to either side: a fin or tower as tall as the edge.
            // So a squared sample rises at most SHOULDER_SIDE_RISE per metre above the squaring beside it, across the fall
            // line. A real shoulder edge runs along the contour, so the ground beside it is squared as well and it keeps its
            // height, and its ends ramp down to the side; a strip narrower than twice its raise is held down.
            var sideReach = Mathf.CeilToInt(maxRaise / SHOULDER_SIDE_RISE);
            for (var k = 0; k < side; k++)
                for (var j = 0; j < side; j++)
                {
                    var i = k * side + j;
                    var limit = raise[i];
                    var length = Mathf.Sqrt(gradX[i] * gradX[i] + gradZ[i] * gradZ[i]);
                    if (limit > 0f && length > 0f)
                    {
                        float acrossX = -gradZ[i] / length, acrossZ = gradX[i] / length;
                        for (var step = 1; step <= sideReach && limit > step * SHOULDER_SIDE_RISE; step++)
                        {
                            var beside = Mathf.Min(Bilinear(raise, side, j, k, acrossX * step, acrossZ * step),
                                Bilinear(raise, side, j, k, -acrossX * step, -acrossZ * step));
                            limit = Mathf.Min(limit, Mathf.Max(beside, 0f) + step * SHOULDER_SIDE_RISE);
                        }
                    }
                    result[i] += limit;
                }
        }

        private static Vector2Int[] ApronOffsets(float repose, out float[] drops, out float[] shares)
        {
            var offsets = new List<Vector2Int>();
            var fall = new List<float>();
            var share = new List<float>();
            for (var dz = -APRON_REACH; dz <= APRON_REACH; dz++)
                for (var dx = -APRON_REACH; dx <= APRON_REACH; dx++)
                {
                    var distance = Mathf.Sqrt(dx * dx + dz * dz);
                    if (distance > APRON_REACH) continue;
                    offsets.Add(new Vector2Int(dx, dz));
                    fall.Add(repose * distance);
                    share.Add(1f - SmoothStep(APRON_FADE, APRON_REACH, distance));
                }
            drops = fall.ToArray();
            shares = share.ToArray();
            return offsets.ToArray();
        }

        // Bilinear sample of a side x side field at sample (j, k) moved by (offsetX, offsetZ), clamped to the field. The
        // offset is split into whole and fractional metres before adding j and k, so the same world position gives the
        // same value in every tile.
        internal static float Bilinear(float[] field, int side, int j, int k, float offsetX, float offsetZ)
        {
            int wholeX = Mathf.FloorToInt(offsetX), wholeZ = Mathf.FloorToInt(offsetZ);
            float tx = offsetX - wholeX, tz = offsetZ - wholeZ;
            int x0 = Math.Clamp(j + wholeX, 0, side - 2), z0 = Math.Clamp(k + wholeZ, 0, side - 2);
            var i = z0 * side + x0;
            return Mathf.Lerp(Mathf.Lerp(field[i], field[i + 1], tx), Mathf.Lerp(field[i + side], field[i + side + 1], tx), tz);
        }

        // The greater of two surfaces, with a hollow k wide where they cross instead of a crease. Scree lies against a rock face
        // in a corner whose walls are tens of degrees apart, and a plain Max leaves that corner as a drawn line.
        private static float SoftMax(float a, float b, float k)
        {
            if (k <= 0f) return Mathf.Max(a, b);
            var h = Mathf.Clamp01(0.5f + 0.5f * (b - a) / k);
            return Mathf.Lerp(a, b, h) + k * h * (1f - h);
        }

        private static float SmoothStep(float a, float b, float x)
        {
            var t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        private static float Ridged(float x, float z, uint seed) => 1f - Mathf.Abs(2f * Noise(x, z, seed) - 1f);

        // Smooth value noise in 0..1 on a unit lattice; the same at a world position in every tile.
        internal static float Noise(float x, float z, uint seed)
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
