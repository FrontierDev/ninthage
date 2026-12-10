using PurrNet.Modules;
using PurrNet.Packing;

namespace Game.Shared.Networking
{
    /// <summary>Serializes typed actor resource values.</summary>
    public static class PackResourceSnapshot
    {
        /// <summary>Writes a resource entry to a bit packer.</summary>
        [UsedByIL]
        public static void Write(this BitPacker packer, ResourceSnapshotEntry value)
        {
            packer.Write(value.ResourceID);
            packer.Write(value.IntrinsicMaximum);
            packer.Write(value.EffectiveMaximum);
            packer.Write(value.CurrentValue);
        }

        /// <summary>Reads a resource entry from a bit packer.</summary>
        [UsedByIL]
        public static void Read(this BitPacker packer, ref ResourceSnapshotEntry value)
        {
            packer.Read(ref value.ResourceID);
            packer.Read(ref value.IntrinsicMaximum);
            packer.Read(ref value.EffectiveMaximum);
            packer.Read(ref value.CurrentValue);
        }

        /// <summary>Writes a resource snapshot to a bit packer.</summary>
        [UsedByIL]
        public static void Write(this BitPacker packer, ResourceSnapshot value)
        {
            int length = value.Entries?.Length ?? 0;
            packer.Write(length);
            for (int i = 0; i < length; i++)
                packer.Write(value.Entries[i]);
        }

        /// <summary>Reads a resource snapshot from a bit packer.</summary>
        [UsedByIL]
        public static void Read(this BitPacker packer, ref ResourceSnapshot value)
        {
            int length = default;
            packer.Read(ref length);
            var entries = new ResourceSnapshotEntry[length];
            for (int i = 0; i < length; i++)
                packer.Read(ref entries[i]);

            value = new ResourceSnapshot { Entries = entries };
        }
    }
}
