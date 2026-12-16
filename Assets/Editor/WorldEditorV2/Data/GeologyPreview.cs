using System;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class GeologyPreview
    {
        internal const int SPACING = 128;
        internal const int MAX_AXIS = 1024;
        internal const int VIEW_COUNT = 11;
        internal static readonly Color32 WATER = new(25, 45, 62, 255);
        private static readonly Color32 MASSIVE = new(72, 76, 82, 255);
        private static readonly Color32 LOW = new(44, 80, 145, 255);
        private static readonly Color32 MID = new(225, 203, 127, 255);
        private static readonly Color32 HIGH = new(170, 61, 43, 255);

        internal static Color32 Category(int id)
            => Color.HSVToRGB(Mathf.Repeat(.12f + id * .61803398875f, 1f), .55f, .84f);

        internal static Color32 RockColour(GeologyDocument.Rock rock)
            => new((byte)(rock.Colour >> 16), (byte)(rock.Colour >> 8), (byte)rock.Colour, 255);

        private static Color32 Ramp(double value)
        {
            var t = (float)Math.Clamp(value, 0d, 1d);
            return t <= .5f ? Color32.Lerp(LOW, MID, 2f*t)
                : Color32.Lerp(MID, HIGH, 2f*t-1f);
        }

        internal static Color32[][] Build(GeologyField field, ResampledHeightfields grid,
            Action<float> progress, out int width, out int depth, out int landCount)
        {
            var document = field.Document;
            if (document.MinX != grid.MinX || document.MinZ != grid.MinZ
                || document.Width != grid.Definition.Width || document.Depth != grid.Definition.Depth)
                throw new ArgumentException("Geology preview footprint differs.");
            width = (int)Math.Clamp(Math.Ceiling(document.Width / SPACING) + 1d, 2d, MAX_AXIS);
            depth = (int)Math.Clamp(Math.Ceiling(document.Depth / SPACING) + 1d, 2d, MAX_AXIS);
            var pixels = new Color32[VIEW_COUNT][];
            for (var k = 0; k < pixels.Length; k++)
                pixels[k] = new Color32[width * depth];
            var heights = new float[ResampledHeightfields.BLOCK_SIZE];
            var types = new byte[ResampledHeightfields.BLOCK_SIZE];
            var scratch = new byte[ResampledHeightfields.BLOCK_SIZE * sizeof(float)];
            landCount = 0;
            for (var row = 0; row < depth; row++)
            {
                if ((row & 15) == 0) progress?.Invoke(row / (float)depth);
                var z = document.MinZ + row * document.Depth / (depth-1d);
                var iz = (int)Math.Clamp(Math.Round((z-grid.MinZ)/grid.Spacing), 0d, grid.Depth-1d);
                var start = -1;
                for (var col = 0; col < width; col++)
                {
                    var x = document.MinX + col * document.Width / (width-1d);
                    var ix = (int)Math.Clamp(Math.Round((x-grid.MinX)/grid.Spacing), 0d, grid.Width-1d);
                    var block = ix / ResampledHeightfields.BLOCK_SIZE * ResampledHeightfields.BLOCK_SIZE;
                    if (block != start)
                    {
                        start = block;
                        var count = Math.Min(ResampledHeightfields.BLOCK_SIZE, grid.Width-start);
                        grid.ReadRegionInto(start, iz, count, 1, heights, types, scratch);
                    }
                    var p = row*width+col;
                    if (types[ix-start] != CoastlineConditionedFields.LAND)
                    {
                        for (var k = 0; k < pixels.Length; k++) pixels[k][p] = WATER;
                        continue;
                    }
                    if (!field.TrySampleAt(x, heights[ix-start], z, out var s))
                        throw new InvalidOperationException("Geology preview sample unavailable.");
                    landCount++;
                    pixels[0][p] = Category(s.ProvinceID);
                    pixels[1][p] = Category(s.FormationID);
                    pixels[2][p] = RockColour(document.GetRock(s.RockID));
                    pixels[3][p] = Ramp(s.Material.Hydraulic);
                    pixels[4][p] = Ramp(s.Material.Wind);
                    pixels[5][p] = Ramp(s.Material.Weathering);
                    pixels[6][p] = Ramp(s.Material.Competence);
                    pixels[7][p] = Ramp(s.Material.Fracture);
                    pixels[8][p] = Ramp(s.Material.BeddingIntensity);
                    pixels[9][p] = s.HasBedding ? Ramp(s.Dip/90d) : MASSIVE;
                    pixels[10][p] = s.HasBedding ? Ramp(s.EffectiveThickness/200d) : MASSIVE;
                }
            }
            progress?.Invoke(1f);
            return pixels;
        }
    }
}
