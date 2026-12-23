using System;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>An immutable grid of biome region labels over the world footprint; label 0 means no region.</summary>
    internal sealed class BiomeRegionGrid
    {
        internal readonly struct Region
        {
            internal readonly ushort ID, BiomeID;
            internal readonly int Cells;
            internal readonly double CentroidX, CentroidZ;   // world metres; mean of the region's nodes

            internal Region(ushort id, ushort biomeID, int cells, double centroidX, double centroidZ)
            {
                ID = id; BiomeID = biomeID; Cells = cells; CentroidX = centroidX; CentroidZ = centroidZ;
            }
        }

        private readonly ushort[] _labels;
        private readonly Region[] _regions;

        internal BiomeRegionGrid(double minX, double minZ, double worldWidth, double worldDepth,
            int width, int depth, float minRegionKm2, ushort[] labels, Region[] regions)
        {
            if (!double.IsFinite(minX) || !double.IsFinite(minZ) || !double.IsFinite(worldWidth) || !double.IsFinite(worldDepth)
                || worldWidth <= 0d || worldDepth <= 0d || !double.IsFinite(minX + worldWidth) || !double.IsFinite(minZ + worldDepth))
                throw new ArgumentException("Invalid biome region footprint.");
            if (width < 2 || width > 4096 || depth < 2 || depth > 4096)
                throw new ArgumentException("Biome region grid size must be 2 to 4096 nodes per axis.");
            if (!float.IsFinite(minRegionKm2) || minRegionKm2 < 0f || minRegionKm2 > 10000f)
                throw new ArgumentException("Minimum region area must be 0 to 10000 km².");
            if (labels == null || regions == null || labels.Length != width * depth)
                throw new ArgumentException("Biome region labels do not match the grid.");
            var counts = new int[regions.Length + 1];
            foreach (var label in labels)
            {
                if (label > regions.Length) throw new ArgumentException("A biome region label is out of range.");
                counts[label]++;
            }
            for (var i = 0; i < regions.Length; i++)
            {
                if (regions[i].ID != i + 1) throw new ArgumentException("Biome region IDs must be sequential from 1.");
                if (regions[i].Cells == 0 || regions[i].Cells != counts[i + 1])
                    throw new ArgumentException("A biome region's cell count differs from its labels.");
            }
            MinX = minX; MinZ = minZ; WorldWidth = worldWidth; WorldDepth = worldDepth;
            Width = width; Depth = depth; MinRegionKm2 = minRegionKm2;
            _labels = (ushort[])labels.Clone();
            _regions = (Region[])regions.Clone();
        }

        internal int Width { get; }
        internal int Depth { get; }
        internal double MinX { get; }
        internal double MinZ { get; }
        internal double WorldWidth { get; }
        internal double WorldDepth { get; }
        internal float MinRegionKm2 { get; }
        internal int RegionCount => _regions.Length;
        internal double CellAreaM2 => WorldWidth / (Width - 1) * (WorldDepth / (Depth - 1));

        internal ushort IDAt(int x, int z) => _labels[z * Width + x];

        internal Region GetRegion(ushort id) => _regions[id - 1];

        internal ushort[] CopyLabels() => (ushort[])_labels.Clone();

        // Nearest node, rounded; 0 outside the footprint.
        internal ushort RegionAt(double worldX, double worldZ)
        {
            var u = (worldX - MinX) / WorldWidth;
            var v = (worldZ - MinZ) / WorldDepth;
            if (!(u >= 0d && u <= 1d && v >= 0d && v <= 1d)) return 0;
            var x = (int)Math.Round(u * (Width - 1));
            var z = (int)Math.Round(v * (Depth - 1));
            return _labels[z * Width + x];
        }
    }
}
