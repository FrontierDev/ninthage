using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Stores authored gameplay zones, their subzones and a painted zone raster for one world.
    /// Each raster node packs R = zone ID, G = subzone ID, B = background music ID and
    /// A = environment profile ID; zero means unassigned.
    /// </summary>
    internal sealed class ZoneDocument
    {
        internal const int MAX_ID = 255;
        internal const int MAX_NAME_LENGTH = 48;
        private const int TARGET_CELL_METRES = 32;
        private const int MAX_GRID_SIDE = 4096;

        /// <summary>Identifies how a brush stroke modifies the raster.</summary>
        internal enum PaintMode { Subzone = 0, Zone = 1, Music = 2, Environment = 3, Erase = 4 }

        /// <summary>A named gameplay zone.</summary>
        internal sealed class Zone
        {
            internal byte ID { get; }
            internal string Name { get; internal set; }

            internal Zone(byte id, string name)
            {
                ID = id;
                Name = name;
            }
        }

        /// <summary>A named subzone that belongs to one zone and supplies default music and environment IDs.</summary>
        internal sealed class Subzone
        {
            internal byte ZoneID { get; }
            internal byte ID { get; }
            internal string Name { get; internal set; }
            internal byte MusicID { get; internal set; }
            internal byte EnvironmentID { get; internal set; }

            internal Subzone(byte zoneID, byte id, string name, byte musicID, byte environmentID)
            {
                ZoneID = zoneID;
                ID = id;
                Name = name;
                MusicID = musicID;
                EnvironmentID = environmentID;
            }
        }

        private readonly List<Zone> _zones = new();
        private readonly List<Subzone> _subzones = new();
        private readonly Color32[] _nodes;

        internal string SourceKey { get; }
        internal double MinX { get; }
        internal double MinZ { get; }
        internal double WorldWidth { get; }
        internal double WorldDepth { get; }
        internal int Width { get; }
        internal int Depth { get; }
        internal double SpacingX => WorldWidth / (Width - 1);
        internal double SpacingZ => WorldDepth / (Depth - 1);
        internal int Version { get; private set; }
        internal IReadOnlyList<Zone> Zones => _zones;
        internal IReadOnlyList<Subzone> Subzones => _subzones;
        internal Color32[] Nodes => _nodes;

        /// <summary>Creates an empty document sampled on the node grid of the supplied world footprint.</summary>
        internal ZoneDocument(WorldAuthoringDefinition world, string sourceKey)
            : this(sourceKey, world.MinX, world.MinZ, world.Width, world.Depth, null) { }

        internal ZoneDocument(string sourceKey, double minX, double minZ, double worldWidth, double worldDepth, Color32[] nodes)
        {
            SourceKey = sourceKey;
            MinX = minX;
            MinZ = minZ;
            WorldWidth = worldWidth;
            WorldDepth = worldDepth;
            Width = NodeCount(worldWidth);
            Depth = NodeCount(worldDepth);
            _nodes = nodes ?? new Color32[checked(Width * Depth)];
        }

        /// <summary>Returns the node count along one world axis: about 32 m spacing, capped at the maximum grid side.</summary>
        internal static int NodeCount(double extent)
        {
            var spacing = (double)TARGET_CELL_METRES;
            while (Math.Ceiling(extent / spacing) + 1d > MAX_GRID_SIDE) spacing *= 2d;
            return (int)Math.Ceiling(extent / spacing) + 1;
        }

        internal Zone FindZone(int id)
        {
            foreach (var zone in _zones)
                if (zone.ID == id) return zone;
            return null;
        }

        internal Subzone FindSubzone(int zoneID, int id)
        {
            foreach (var subzone in _subzones)
                if (subzone.ZoneID == zoneID && subzone.ID == id) return subzone;
            return null;
        }

        /// <summary>Adds a zone with the lowest unused ID, or returns null when all 255 IDs are in use.</summary>
        internal Zone AddZone(string name)
        {
            for (var id = 1; id <= MAX_ID; id++)
            {
                if (FindZone(id) != null) continue;
                var zone = new Zone((byte)id, NormaliseName(name));
                _zones.Add(zone);
                Version++;
                return zone;
            }
            return null;
        }

        /// <summary>Adds a subzone with the lowest ID unused within its zone, or returns null when none remain.</summary>
        internal Subzone AddSubzone(int zoneID, string name)
        {
            if (FindZone(zoneID) == null) throw new ArgumentException("Unknown zone.", nameof(zoneID));
            for (var id = 1; id <= MAX_ID; id++)
            {
                if (FindSubzone(zoneID, id) != null) continue;
                var subzone = new Subzone((byte)zoneID, (byte)id, NormaliseName(name), 0, 0);
                _subzones.Add(subzone);
                Version++;
                return subzone;
            }
            return null;
        }

        /// <summary>Removes a zone, its subzones and every node assigned to it.</summary>
        internal void RemoveZone(int zoneID)
        {
            var zone = FindZone(zoneID);
            if (zone == null) return;
            _zones.Remove(zone);
            _subzones.RemoveAll(s => s.ZoneID == zoneID);
            for (var i = 0; i < _nodes.Length; i++)
                if (_nodes[i].r == zoneID) _nodes[i].r = _nodes[i].g = 0;
            Version++;
        }

        /// <summary>Removes a subzone and unassigns it from the raster, leaving its zone, music and environment IDs.</summary>
        internal void RemoveSubzone(int zoneID, int id)
        {
            var subzone = FindSubzone(zoneID, id);
            if (subzone == null) return;
            _subzones.Remove(subzone);
            for (var i = 0; i < _nodes.Length; i++)
                if (_nodes[i].r == zoneID && _nodes[i].g == id) _nodes[i].g = 0;
            Version++;
        }

        internal void Rename(Zone zone, string name)
        {
            var next = NormaliseName(name);
            if (zone.Name == next) return;
            zone.Name = next;
            Version++;
        }

        internal void Rename(Subzone subzone, string name)
        {
            var next = NormaliseName(name);
            if (subzone.Name == next) return;
            subzone.Name = next;
            Version++;
        }

        internal void SetMusic(Subzone subzone, int id)
        {
            var next = (byte)Math.Clamp(id, 0, MAX_ID);
            if (subzone.MusicID == next) return;
            subzone.MusicID = next;
            Version++;
        }

        internal void SetEnvironment(Subzone subzone, int id)
        {
            var next = (byte)Math.Clamp(id, 0, MAX_ID);
            if (subzone.EnvironmentID == next) return;
            subzone.EnvironmentID = next;
            Version++;
        }

        /// <summary>
        /// Paints a hard-edged disc. Subzone mode writes all four channels from the subzone; Zone mode writes the
        /// zone and clears the subzone; Music and Environment write only their channel; Erase clears all four.
        /// Returns false when nothing changed; otherwise the touched node rectangle is returned.
        /// </summary>
        internal bool Paint(double x, double z, double radius, PaintMode mode, int zoneID, int subzoneID, int value,
            out int x0, out int z0, out int x1, out int z1)
        {
            var sx = (x - MinX) / SpacingX;
            var sz = (z - MinZ) / SpacingZ;
            x0 = (int)Math.Max(0d, Math.Ceiling(sx - radius / SpacingX));
            x1 = (int)Math.Min(Width - 1d, Math.Floor(sx + radius / SpacingX));
            z0 = (int)Math.Max(0d, Math.Ceiling(sz - radius / SpacingZ));
            z1 = (int)Math.Min(Depth - 1d, Math.Floor(sz + radius / SpacingZ));
            var subzone = mode == PaintMode.Subzone ? FindSubzone(zoneID, subzoneID) : null;
            var changed = false;
            for (var iz = z0; iz <= z1; iz++)
                for (var ix = x0; ix <= x1; ix++)
                {
                    var dx = (ix - sx) * SpacingX;
                    var dz = (iz - sz) * SpacingZ;
                    if (dx * dx + dz * dz > radius * radius) continue;
                    var index = iz * Width + ix;
                    var old = _nodes[index];
                    var next = old;
                    switch (mode)
                    {
                        case PaintMode.Subzone:
                            next = new Color32((byte)zoneID, (byte)subzoneID, subzone.MusicID, subzone.EnvironmentID);
                            break;
                        case PaintMode.Zone: next.r = (byte)zoneID; next.g = 0; break;
                        case PaintMode.Music: next.b = (byte)value; break;
                        case PaintMode.Environment: next.a = (byte)value; break;
                        default: next = default; break;
                    }
                    if (next.r == old.r && next.g == old.g && next.b == old.b && next.a == old.a) continue;
                    _nodes[index] = next;
                    changed = true;
                }
            if (changed) Version++;
            return changed;
        }

        /// <summary>Clears every node and keeps the zone and subzone definitions.</summary>
        internal bool ClearPainting()
        {
            var changed = false;
            for (var i = 0; i < _nodes.Length; i++)
            {
                if (_nodes[i].r == 0 && _nodes[i].g == 0 && _nodes[i].b == 0 && _nodes[i].a == 0) continue;
                _nodes[i] = default;
                changed = true;
            }
            if (changed) Version++;
            return changed;
        }

        /// <summary>Counts nodes per zone/subzone key, where key = zone ID * 256 + subzone ID.</summary>
        internal Dictionary<int, int> CountNodes()
        {
            var counts = new Dictionary<int, int>();
            foreach (var node in _nodes)
            {
                if (node.r == 0) continue;
                var key = node.r * 256 + node.g;
                counts.TryGetValue(key, out var count);
                counts[key] = count + 1;
            }
            return counts;
        }

        /// <summary>Returns the display colour for a zone, and for a subzone when its ID is non-zero.</summary>
        internal static Color32 DisplayColour(int zoneID, int subzoneID)
        {
            if (zoneID == 0) return default;
            var hue = Mathf.Repeat(zoneID * 0.61803398f, 1f);
            var value = subzoneID == 0 ? 0.9f : 0.55f + 0.4f * Mathf.Repeat(subzoneID * 0.61803398f, 1f);
            var colour = (Color32)Color.HSVToRGB(hue, 0.65f, value);
            colour.a = 150;
            return colour;
        }

        internal void Restore(IEnumerable<Zone> zones, IEnumerable<Subzone> subzones)
        {
            _zones.AddRange(zones);
            _subzones.AddRange(subzones);
        }

        private static string NormaliseName(string name)
        {
            var trimmed = (name ?? "").Trim();
            return trimmed.Length > MAX_NAME_LENGTH ? trimmed.Substring(0, MAX_NAME_LENGTH) : trimmed;
        }
    }
}
