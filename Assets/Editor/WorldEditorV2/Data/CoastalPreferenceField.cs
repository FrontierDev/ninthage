using System;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Stores ephemeral geographic coastal character preferences.</summary>
    public sealed class CoastalPreferenceField
    {
        private byte[] _values;
        public AlignedHeightfields Source { get; }
        public int Version { get; private set; }

        public CoastalPreferenceField(AlignedHeightfields source)
        {
            Source = source ?? throw new ArgumentNullException(nameof(source));
            if ((long)source.Width * source.Depth > 4194304 || source.Width > 16384 || source.Depth > 16384)
                throw new ArgumentException("Coastal preferences exceed the native-grid limit.");
        }

        internal static void WriteCheckpoint(CoastalPreferenceField field, BinaryWriter writer)
        {
            writer.Write(field != null);
            if (field == null) return;
            writer.Write(field.Version); writer.Write(field._values != null);
            if (field._values != null) writer.Write(field._values);
        }

        internal static CoastalPreferenceField ReadCheckpoint(AlignedHeightfields source, BinaryReader reader)
        {
            if (!reader.ReadBoolean()) return null;
            var version = reader.ReadInt32();
            if (version < 0) throw new InvalidDataException("Invalid coastal preference version.");
            var field = new CoastalPreferenceField(source) { Version = version };
            if (reader.ReadBoolean()) field._values = WorldPipelineCheckpoints.ReadBytes(reader, checked(source.Width * source.Depth * 5));
            return field;
        }

        public bool Paint(double x, double z, float radius, float strength, int kind, bool erase)
        {
            if (!double.IsFinite(x) || !double.IsFinite(z) || !float.IsFinite(radius) || radius <= 0f
                || !float.IsFinite(strength) || strength < 0f || strength > 1f || kind < 1 || kind > 5)
                throw new ArgumentException("Invalid coastal brush parameters.");
            if (strength == 0f || (erase && _values == null)) return false;
            var sx = (x - Source.MinX) / Source.SpacingX;
            var sz = (z - Source.MinZ) / Source.SpacingZ;
            var x0 = (int)Math.Max(0d, Math.Min(Source.Width - 1d, Math.Ceiling(sx - radius / Source.SpacingX)));
            var x1 = (int)Math.Max(0d, Math.Min(Source.Width - 1d, Math.Floor(sx + radius / Source.SpacingX)));
            var z0 = (int)Math.Max(0d, Math.Min(Source.Depth - 1d, Math.Ceiling(sz - radius / Source.SpacingZ)));
            var z1 = (int)Math.Max(0d, Math.Min(Source.Depth - 1d, Math.Floor(sz + radius / Source.SpacingZ)));
            var changed = false;
            for (var iz = z0; iz <= z1; iz++)
                for (var ix = x0; ix <= x1; ix++)
                {
                    var dx = (ix - sx) * Source.SpacingX; var dz = (iz - sz) * Source.SpacingZ;
                    var t = Math.Sqrt(dx * dx + dz * dz) / radius;
                    if (t >= 1d) continue;
                    var target = (int)Math.Round(255d * strength * (1d - t * t * (3d - 2d * t)));
                    if (target == 0) continue;
                    if (_values == null) _values = new byte[checked(Source.Width * Source.Depth * 5)];
                    var index = (iz * Source.Width + ix) * 5;
                    for (var k = erase ? 0 : kind - 1; k < (erase ? 5 : kind); k++)
                    {
                        var old = _values[index + k];
                        var next = erase ? Math.Max(0, old - target) : Math.Max(old, target);
                        if (next == old) continue;
                        _values[index + k] = (byte)next; changed = true;
                    }
                }
            if (changed) Version++;
            return changed;
        }

        public bool Clear()
        {
            if (_values == null) return false;
            foreach (var value in _values)
                if (value != 0) { _values = null; Version++; return true; }
            return false;
        }

        public float Sample(double x, double z, int kind)
        {
            if (_values == null) return 0f;
            var sx = Math.Clamp((x - Source.MinX) / Source.SpacingX, 0d, Source.Width - 1d);
            var sz = Math.Clamp((z - Source.MinZ) / Source.SpacingZ, 0d, Source.Depth - 1d);
            var x0 = (int)sx; var z0 = (int)sz;
            var x1 = Math.Min(x0 + 1, Source.Width - 1); var z1 = Math.Min(z0 + 1, Source.Depth - 1);
            float At(int px, int pz) => _values[(pz * Source.Width + px) * 5 + kind - 1] / 255f;
            var a = Mathf.Lerp(At(x0, z0), At(x1, z0), (float)(sx - x0));
            var b = Mathf.Lerp(At(x0, z1), At(x1, z1), (float)(sx - x0));
            return Mathf.Lerp(a, b, (float)(sz - z0));
        }
    }
}
