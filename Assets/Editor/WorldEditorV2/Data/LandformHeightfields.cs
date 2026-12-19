using System;
using UnityEditor;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class LandformHeightfields
    {
        internal static ResampledHeightfields Build(
            ResampledHeightfields source, GeologyField geology,
            PreHydrologyRelief.Settings settings, string directory,
            out float[] previewElevation, out byte[] previewTypes)
        {
            if (source == null || geology == null
                || string.IsNullOrWhiteSpace(directory))
                throw new ArgumentException(
                    "Saved resampling, geology and output directory required.");

            try
            {
                var reconstruction = source.Input;
                var native = reconstruction.Source;
                var sampler = new ResampledHeightfields.ResamplingSurface(
                    reconstruction, source.Cubic);
                var relief = new PreHydrologyRelief(reconstruction,
                    geology, settings);
                var scratch = new byte[ResampledHeightfields.BLOCK_SIZE * 4];
                return ResampledHeightfields.BuildDerived(source, directory,
                    (sx, sz, width, depth, heights, types) =>
                    {
                    if (EditorUtility.DisplayCancelableProgressBar(
                        "Landform enhancement", $"Block {sx},{sz}",
                        (float)(((double)sz * source.Width + sx)
                            / source.SampleCount)))
                        throw new OperationCanceledException(
                            "Landform enhancement canceled.");
                    source.ReadRegionInto(sx, sz, width, depth,
                        heights, types, scratch);
                    for (var z = 0; z < depth; z++)
                    for (var x = 0; x < width; x++)
                    {
                        var i = z * width + x;
                        if (types[i] != CoastlineConditionedFields.LAND)
                            continue;
                        var gx = sx + x;
                        var gz = sz + z;
                        var u = (double)gx * (native.Width - 1)
                            / (source.Width - 1);
                        var v = (double)gz * (native.Depth - 1)
                            / (source.Depth - 1);
                        var worldX = source.MinX
                            + gx * (double)source.Spacing;
                        var worldZ = source.MinZ
                            + gz * (double)source.Spacing;
                        heights[i] = relief.Apply(u, v, worldX, worldZ,
                            sampler.LandDistance(u, v), heights[i]);
                    }
                    }, out previewElevation, out previewTypes);
            }
            finally { EditorUtility.ClearProgressBar(); }
        }
    }
}
