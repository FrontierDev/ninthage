using System;
using Game.Editor.WorldEditorV2.Heightmaps;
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

        internal static Color32[][] Build(GeologyField field, HeightmapTileProvider source, ContinentMaskSource mask,
            Action<float> progress, out int width, out int depth, out int landCount)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (mask == null) throw new ArgumentNullException(nameof(mask));
            var document = field.Document;
            var world = source.Definition;
            if (document.MinX != world.MinX || document.MinZ != world.MinZ
                || document.Width != world.Width || document.Depth != world.Depth)
                throw new ArgumentException("Geology preview footprint differs.");
            width = (int)Math.Clamp(Math.Ceiling(document.Width / SPACING) + 1d, 2d, MAX_AXIS);
            depth = (int)Math.Clamp(Math.Ceiling(document.Depth / SPACING) + 1d, 2d, MAX_AXIS);
            var pixels = new Color32[VIEW_COUNT][];
            for (var k = 0; k < pixels.Length; k++)
                pixels[k] = new Color32[width * depth];
            landCount = 0;
            for (var row = 0; row < depth; row++)
            {
                if ((row & 15) == 0) progress?.Invoke(row / (float)depth);
                var z = document.MinZ + row * document.Depth / (depth-1d);
                var sourceZ = (int)Math.Clamp(Math.Floor(
                    (z - world.MinZ) / world.Depth * (world.SourceHeight - 1) + .5d),
                    0d, world.SourceHeight - 1d);
                var mz = (int)((2L * sourceZ * (mask.Height - 1L)
                    + world.SourceHeight - 1L) / (2L * (world.SourceHeight - 1L)));
                for (var col = 0; col < width; col++)
                {
                    var x = document.MinX + col * document.Width / (width-1d);
                    var sourceX = (int)Math.Clamp(Math.Floor(
                        (x - world.MinX) / world.Width * (world.SourceWidth - 1) + .5d),
                        0d, world.SourceWidth - 1d);
                    var mx = (int)((2L * sourceX * (mask.Width - 1L)
                        + world.SourceWidth - 1L) / (2L * (world.SourceWidth - 1L)));
                    var p = row*width+col;
                    if (mask.GetSample(mx,mz) == 0)
                    {
                        for (var k = 0; k < pixels.Length; k++) pixels[k][p] = WATER;
                        continue;
                    }
                    var normalized = source.Sample(x, z);
                    if (!float.IsFinite(normalized) || normalized < 0f || normalized > 1f)
                        throw new InvalidOperationException("Invalid source elevation.");
                    var height = world.MinHeight + normalized * ((double)world.MaxHeight - world.MinHeight);
                    if (!field.TrySampleAt(x, height, z, out var s))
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
