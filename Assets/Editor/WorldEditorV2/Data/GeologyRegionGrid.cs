using System;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class GeologyRegionGrid
    {
        private readonly byte[] _labels;
        internal int Width { get; }
        internal int Depth { get; }

        internal GeologyRegionGrid(int width, int depth, byte[] labels)
        {
            if (width < 2 || width > GeologyStructuralField.MAX_AXIS
                || depth < 2 || depth > GeologyStructuralField.MAX_AXIS
                || labels == null || labels.Length != checked(width * depth))
                throw new ArgumentException("Invalid geological region lattice.");
            Width = width;
            Depth = depth;
            _labels = (byte[])labels.Clone();
        }

        internal byte IDAt(int x, int z) => _labels[z * Width + x];

        internal void Validate(int count)
        {
            var present = new bool[count];
            foreach (var id in _labels)
            {
                if (id >= count) throw new ArgumentException("Unknown geological region.");
                present[id] = true;
            }
            foreach (var found in present)
                if (!found) throw new ArgumentException("Geological region has no assigned cells.");
        }
    }
}
