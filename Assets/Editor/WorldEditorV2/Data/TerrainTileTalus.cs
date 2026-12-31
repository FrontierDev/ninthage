using System.Collections.Generic;
using System.IO;
using Game.Client.Rendering;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Talus for one exported tile: broken rocks (25-70 cm) along the foot of bare rock and on ledges under cliffs. They
    /// start from the same rock-foot band the Texturing rules paint as scree (TerrainRules.hlsl) and run out a few metres
    /// from it, never resting on ground steeper than about 45 degrees. Placement depends only on world position, the tile's
    /// final heights and its form map, so a re-export gives the same rocks. The export stores each rock as its seed, ground
    /// point and ground normal (TerrainTalusData); TerrainTalusRocks builds the draw meshes and the collision mesh from that
    /// when the tile loads, so players can't walk through the rocks and the server stands on the same ones.
    /// </summary>
    internal static class TerrainTileTalus
    {
        internal const int VERSION = 3;
        internal const string DATA_NAME = "Talus Rocks";           // the TerrainTalusData sub-asset
        internal const string LEGACY_MESH_NAME = "Talus";          // VERSION 2 collision mesh sub-asset, removed on write
        internal const string LEGACY_SECTION_PREFIX = "Talus LOD"; // VERSION 2 section mesh sub-assets, removed on write
        private const int SIDE = 257;                   // heightmap and form map side
        private const float CELL = 0.6f;                // metres between candidate rocks
        private const int HOLE_CLEAR = 2;               // metres round a terrain hole (a cave's mouth) where no rock lies
        private const float MAX_CELL_SHARE = 0.45f;     // share of candidates kept where talus is full
        private const int MAX_ROCKS = 6000;             // per tile; past it the rest are dropped

        // The rock-foot band and ledge weights, matching NAEvaluateTerrainRules (TerrainRules.hlsl).
        private const float ROCKFOOT_DEGREES = 6f;
        private const float ROCKFOOT_OUT_FROM = 0.4f, ROCKFOOT_OUT_TO = 0.75f;
        private const float ROCKFOOT_SHARE = 0.85f;
        private const float FOOT_FROM = 0f, FOOT_FULL = 1.5f;    // metres of broad hollow
        private const float BROAD_RANGE = 6f;                    // TerrainTileForm.BROAD_RANGE
        private const float LEDGE_SHADE_FROM = 0.3f, LEDGE_SHADE_FULL = 0.55f;
        private const float LEDGE_SLOPE_FROM = 20f, LEDGE_SLOPE_TO = 30f;
        private const float TALUS_LEDGE = 0.6f;
        private const int SPREAD = 4;                   // metres fallen rock spreads out from the band, fading to nothing
        private const float STEEP_FROM = 40f, STEEP_NONE = 48f;  // degrees: no rocks resting on ground steeper than this

        // Whether a hole in the terrain lies within HOLE_CLEAR metres of a place (tile metres).
        private static bool NearHole(bool[,] solid, float lx, float lz)
        {
            int rows = solid.GetLength(0), columns = solid.GetLength(1);
            int x = Mathf.FloorToInt(lx), z = Mathf.FloorToInt(lz);
            for (var dz = -HOLE_CLEAR; dz <= HOLE_CLEAR; dz++)
                for (var dx = -HOLE_CLEAR; dx <= HOLE_CLEAR; dx++)
                {
                    int cx = x + dx, cz = z + dz;
                    if (cx >= 0 && cz >= 0 && cx < columns && cz < rows && !solid[cz, cx]) return true;
                }
            return false;
        }

        /// <summary>
        /// The tile's talus rocks in the TerrainTalusData layout (seed, ground point, ground normal; terrain-local metres).
        /// rendered is the tile's normalised 257 x 257 heights as the terrain stores them (row = Z) and heightRange its size
        /// Y; form is the tile's form map (TerrainTileForm); rockSlopeStart / rockSlopeFull are the Texturing rules' rock
        /// slope (degrees). originX/Z is the tile's min corner in world metres. solid, if given, is the tile's hole map
        /// (TerrainData.GetHoles, row = Z, false = hole): no rock lies within HOLE_CLEAR metres of a hole. Empty when there
        /// are no rocks.
        /// </summary>
        internal static byte[] Build(float[,] rendered, float heightRange, byte[] form, float rockSlopeStart, float rockSlopeFull,
            int originX, int originZ, bool[,] solid = null)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            var rocks = 0;
            var talus = TalusField(rendered, heightRange, form, rockSlopeStart, rockSlopeFull);

            int c0x = Mathf.FloorToInt(originX / CELL) - 1, c0z = Mathf.FloorToInt(originZ / CELL) - 1;
            int c1x = Mathf.CeilToInt((originX + SIDE - 1) / CELL) + 1, c1z = Mathf.CeilToInt((originZ + SIDE - 1) / CELL) + 1;
            for (var cz = c0z; cz <= c1z && rocks < MAX_ROCKS; cz++)
                for (var cx = c0x; cx <= c1x && rocks < MAX_ROCKS; cx++)
                {
                    var seed = TerrainTalusRocks.Hash((uint)cx * 0x9E3779B1u ^ TerrainTalusRocks.Hash((uint)cz + 0x7F4A7C15u));
                    float wx = (cx + Mathf.Lerp(0.05f, 0.95f, TerrainTalusRocks.Random01(seed, 1))) * CELL;
                    float wz = (cz + Mathf.Lerp(0.05f, 0.95f, TerrainTalusRocks.Random01(seed, 2))) * CELL;
                    float lx = wx - originX, lz = wz - originZ;
                    if (lx < 0f || lz < 0f || lx >= SIDE - 1 || lz >= SIDE - 1) continue;   // each rock belongs to one tile
                    if (solid != null && NearHole(solid, lx, lz)) continue;                  // a cave's mouth opens here

                    var groundNormal = Normal(rendered, heightRange, lx, lz);
                    var slope = Mathf.Acos(Mathf.Clamp(groundNormal.y, -1f, 1f)) * Mathf.Rad2Deg;
                    var density = talus[Mathf.RoundToInt(lz) * SIDE + Mathf.RoundToInt(lx)] * (1f - Smooth(STEEP_FROM, STEEP_NONE, slope));
                    if (TerrainTalusRocks.Random01(seed, 3) >= density * MAX_CELL_SHARE) continue;

                    writer.Write(seed);
                    writer.Write(lx);
                    writer.Write(Height(rendered, heightRange, lx, lz));
                    writer.Write(lz);
                    writer.Write(groundNormal.x);
                    writer.Write(groundNormal.y);
                    writer.Write(groundNormal.z);
                    rocks++;
                }
            writer.Flush();
            return stream.ToArray();
        }

        // Talus density (0..1) at every heightmap sample: the rock-foot band and ledge weights, then spread SPREAD metres
        // around (fading with distance), as fallen rock runs out from the foot.
        private static float[] TalusField(float[,] rendered, float heightRange, byte[] form, float rockSlopeStart, float rockSlopeFull)
        {
            var source = new float[SIDE * SIDE];
            for (var k = 0; k < SIDE; k++)
                for (var j = 0; j < SIDE; j++)
                {
                    var normal = Normal(rendered, heightRange, j, k);
                    var slope = Mathf.Acos(Mathf.Clamp(normal.y, -1f, 1f)) * Mathf.Rad2Deg;
                    var texel = (k * SIDE + j) * 4;
                    var broad = (form[texel + 1] / 255f - 0.5f) * 2f * BROAD_RANGE;
                    var sky = form[texel + 2] / 255f;
                    var rock = Smooth(rockSlopeStart, rockSlopeFull, slope);
                    var foot = Smooth(FOOT_FROM, FOOT_FULL, -broad);
                    var band = ROCKFOOT_SHARE * Mathf.Max(Smooth(rockSlopeStart - ROCKFOOT_DEGREES, rockSlopeStart, slope), rock)
                        * (1f - Smooth(ROCKFOOT_OUT_FROM, ROCKFOOT_OUT_TO, rock)) * foot;
                    var ledge = Smooth(LEDGE_SHADE_FROM, LEDGE_SHADE_FULL, 1f - sky) * (1f - Smooth(LEDGE_SLOPE_FROM, LEDGE_SLOPE_TO, slope));
                    source[k * SIDE + j] = Mathf.Clamp01(Mathf.Max(band, TALUS_LEDGE * ledge));
                }

            var spread = new float[SIDE * SIDE];
            for (var k = 0; k < SIDE; k++)
                for (var j = 0; j < SIDE; j++)
                {
                    var best = 0f;
                    for (var dk = -SPREAD; dk <= SPREAD; dk++)
                        for (var dj = -SPREAD; dj <= SPREAD; dj++)
                        {
                            int sj = j + dj, sk = k + dk;
                            if (sj < 0 || sk < 0 || sj >= SIDE || sk >= SIDE) continue;
                            var fade = 1f - Mathf.Sqrt(dj * dj + dk * dk) / (SPREAD + 1f);
                            if (fade > 0f) best = Mathf.Max(best, source[sk * SIDE + sj] * fade);
                        }
                    spread[k * SIDE + j] = best;
                }
            return spread;
        }

        // The ground normal at a terrain-local point, from heights 0.5 m either side.
        private static Vector3 Normal(float[,] rendered, float heightRange, float lx, float lz)
        {
            var dx = Height(rendered, heightRange, lx + 0.5f, lz) - Height(rendered, heightRange, lx - 0.5f, lz);
            var dz = Height(rendered, heightRange, lx, lz + 0.5f) - Height(rendered, heightRange, lx, lz - 0.5f);
            return new Vector3(-dx, 1f, -dz).normalized;
        }

        // Terrain-local height (metres) at a terrain-local point, bilinear like the terrain's own surface along cell edges.
        private static float Height(float[,] rendered, float heightRange, float lx, float lz)
        {
            lx = Mathf.Clamp(lx, 0f, SIDE - 1);
            lz = Mathf.Clamp(lz, 0f, SIDE - 1);
            int j = Mathf.Min((int)lx, SIDE - 2), k = Mathf.Min((int)lz, SIDE - 2);
            float tx = lx - j, tz = lz - k;
            var a = Mathf.Lerp(rendered[k, j], rendered[k, j + 1], tx);
            var b = Mathf.Lerp(rendered[k + 1, j], rendered[k + 1, j + 1], tx);
            return Mathf.Lerp(a, b, tz) * heightRange;
        }

        private static float Smooth(float from, float to, float value)
        {
            var t = Mathf.Clamp01((value - from) / (to - from));
            return t * t * (3f - 2f * t);
        }
    }
}
