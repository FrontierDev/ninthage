using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Holds named zones, named subzones and the painted raster that assigns them to world nodes.</summary>
    internal sealed class ZoneDocument
    {
        internal const int MAX_ID = 255;
        internal const int MAX_NAME_LENGTH = 48;
        internal const int TARGET_CELL_METRES = 32;
        internal const int MAX_GRID_SIDE = 4096;
        internal const int MAX_MARKERS = 1024;
        internal const float MIN_REACH = 500f, MAX_REACH = 30000f, DEFAULT_REACH = 6000f;

        private readonly List<Zone> _zones = new();
        private readonly List<Subzone> _subzones = new();
        private readonly List<Marker> _markers = new();

        internal enum PaintMode { Subzone = 0, Zone = 1, Music = 2, Environment = 3, Erase = 4 }

        internal sealed class Zone
        {
            internal byte ID { get; }
            public string Name { get; internal set; }

            internal Zone(byte id, string name)
            {
                ID = id;
                Name = CleanName(name);
            }
        }

        internal sealed class Marker
        {
            internal byte ZoneID { get; }
            public double X { get; internal set; }
            public double Z { get; internal set; }
            public float Reach { get; internal set; }

            internal Marker(byte zoneID, double x, double z, float reach)
            {
                ZoneID = zoneID; X = x; Z = z; Reach = reach;
            }
        }

        internal sealed class Subzone
        {
            internal byte ZoneID { get; }
            internal byte ID { get; }
            public string Name { get; internal set; }
            public byte MusicID { get; internal set; }
            public byte EnvironmentID { get; internal set; }

            internal Subzone(byte zoneID, byte id, string name, byte musicID, byte environmentID)
            {
                ZoneID = zoneID;
                ID = id;
                Name = CleanName(name);
                MusicID = musicID;
                EnvironmentID = environmentID;
            }
        }

        internal ZoneDocument(WorldAuthoringDefinition world, string sourceKey)
            : this(sourceKey, world.MinX, world.MinZ, world.Width, world.Depth, null, null) { }

        internal ZoneDocument(string sourceKey, double minX, double minZ, double worldWidth, double worldDepth,
            Color32[] nodes, byte[] locks)
        {
            if (!GeologyDocument.ValidSourceKey(sourceKey)
                || !double.IsFinite(minX) || !double.IsFinite(minZ)
                || !double.IsFinite(worldWidth) || !double.IsFinite(worldDepth)
                || worldWidth <= 0d || worldDepth <= 0d
                || !double.IsFinite(minX + worldWidth) || !double.IsFinite(minZ + worldDepth))
                throw new ArgumentException("Invalid zone world registration.");
            SourceKey = sourceKey;
            MinX = minX; MinZ = minZ; WorldWidth = worldWidth; WorldDepth = worldDepth;
            Width = NodeCount(worldWidth);
            Depth = NodeCount(worldDepth);
            if (nodes != null && nodes.Length != Width * Depth)
                throw new ArgumentException("Zone raster does not match the world footprint.", nameof(nodes));
            if (locks != null && locks.Length != Width * Depth)
                throw new ArgumentException("Zone lock plane does not match the world footprint.", nameof(locks));
            Nodes = nodes ?? new Color32[Width * Depth];
            Locks = locks ?? new byte[Width * Depth];
        }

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
        internal IReadOnlyList<Marker> Markers => _markers;
        internal Color32[] Nodes { get; }
        internal byte[] Locks { get; }

        internal static int NodeCount(double extent)
        {
            double spacing = TARGET_CELL_METRES;
            while (Math.Ceiling(extent / spacing) + 1d > MAX_GRID_SIDE) spacing *= 2d;
            return (int)Math.Ceiling(extent / spacing) + 1;
        }

        internal Zone FindZone(int id)
        {
            for (var i = 0; i < _zones.Count; i++)
                if (_zones[i].ID == id) return _zones[i];
            return null;
        }

        internal Subzone FindSubzone(int zoneID, int id)
        {
            for (var i = 0; i < _subzones.Count; i++)
                if (_subzones[i].ZoneID == zoneID && _subzones[i].ID == id) return _subzones[i];
            return null;
        }

        internal Zone AddZone(string name)
        {
            for (var id = 1; id <= MAX_ID; id++)
            {
                if (FindZone(id) != null) continue;
                var zone = new Zone((byte)id, name);
                _zones.Add(zone);
                Version++;
                return zone;
            }
            return null;
        }

        internal Subzone AddSubzone(int zoneID, string name)
        {
            if (FindZone(zoneID) == null)
                throw new ArgumentException("Unknown zone.", nameof(zoneID));
            for (var id = 1; id <= MAX_ID; id++)
            {
                if (FindSubzone(zoneID, id) != null) continue;
                var subzone = new Subzone((byte)zoneID, (byte)id, name, 0, 0);
                _subzones.Add(subzone);
                Version++;
                return subzone;
            }
            return null;
        }

        internal void RemoveZone(int zoneID)
        {
            var zone = FindZone(zoneID);
            if (zone == null) return;
            _zones.Remove(zone);
            _subzones.RemoveAll(s => s.ZoneID == zoneID);
            _markers.RemoveAll(m => m.ZoneID == zoneID);
            for (var i = 0; i < Nodes.Length; i++)
            {
                if (Nodes[i].r != zoneID) continue;
                Nodes[i].r = 0; Nodes[i].g = 0;
            }
            Version++;
        }

        internal void RemoveSubzone(int zoneID, int id)
        {
            var subzone = FindSubzone(zoneID, id);
            if (subzone == null) return;
            _subzones.Remove(subzone);
            for (var i = 0; i < Nodes.Length; i++)
                if (Nodes[i].r == zoneID && Nodes[i].g == id) Nodes[i].g = 0;
            Version++;
        }

        internal void Rename(Zone zone, string name)
        {
            name = CleanName(name);
            if (zone.Name == name) return;
            zone.Name = name;
            Version++;
        }

        internal void Rename(Subzone subzone, string name)
        {
            name = CleanName(name);
            if (subzone.Name == name) return;
            subzone.Name = name;
            Version++;
        }

        internal void SetMusic(Subzone subzone, int id)
        {
            var value = (byte)Mathf.Clamp(id, 0, MAX_ID);
            if (subzone.MusicID == value) return;
            subzone.MusicID = value;
            Version++;
        }

        internal void SetEnvironment(Subzone subzone, int id)
        {
            var value = (byte)Mathf.Clamp(id, 0, MAX_ID);
            if (subzone.EnvironmentID == value) return;
            subzone.EnvironmentID = value;
            Version++;
        }

        internal bool Paint(double x, double z, double radius, PaintMode mode, int zoneID, int subzoneID, int value,
            out int x0, out int z0, out int x1, out int z1)
        {
            var sx = (x - MinX) / SpacingX;
            var sz = (z - MinZ) / SpacingZ;
            var rx = radius / SpacingX;
            var rz = radius / SpacingZ;
            x0 = (int)Math.Max(0d, Math.Ceiling(sx - rx));
            z0 = (int)Math.Max(0d, Math.Ceiling(sz - rz));
            x1 = (int)Math.Min(Width - 1d, Math.Floor(sx + rx));
            z1 = (int)Math.Min(Depth - 1d, Math.Floor(sz + rz));
            var paint = mode == PaintMode.Subzone ? SubzoneNode(zoneID, subzoneID) : default;
            var changed = false;
            var radiusSquared = radius * radius;
            for (var iz = z0; iz <= z1; iz++)
            {
                var dz = (iz - sz) * SpacingZ;
                for (var ix = x0; ix <= x1; ix++)
                {
                    var dx = (ix - sx) * SpacingX;
                    if (dx * dx + dz * dz > radiusSquared) continue;
                    var index = iz * Width + ix;
                    var node = Nodes[index];
                    var next = mode switch
                    {
                        PaintMode.Subzone => paint,
                        PaintMode.Zone => new Color32((byte)zoneID, 0, node.b, node.a),
                        PaintMode.Music => new Color32(node.r, node.g, (byte)value, node.a),
                        PaintMode.Environment => new Color32(node.r, node.g, node.b, (byte)value),
                        _ => default
                    };
                    if (next.r == node.r && next.g == node.g && next.b == node.b && next.a == node.a) continue;
                    Nodes[index] = next;
                    if (mode != PaintMode.Music && mode != PaintMode.Environment) Locks[index] = 1;
                    changed = true;
                }
            }
            if (changed) Version++;
            return changed;
        }

        internal bool ClearPainting()
        {
            var changed = false;
            for (var i = 0; i < Locks.Length; i++)
            {
                if (Locks[i] == 0) continue;
                Locks[i] = 0;
                changed = true;
            }
            for (var i = 0; i < Nodes.Length; i++)
            {
                var node = Nodes[i];
                if (node.r == 0 && node.g == 0 && node.b == 0 && node.a == 0) continue;
                Nodes[i] = default;
                changed = true;
            }
            if (changed) Version++;
            return changed;
        }

        private bool InFootprint(double x, double z)
            => x >= MinX && x <= MinX + WorldWidth && z >= MinZ && z <= MinZ + WorldDepth;

        internal Marker AddMarker(int zoneID, double x, double z)
        {
            if (FindZone(zoneID) == null) throw new ArgumentException("Unknown zone.", nameof(zoneID));
            if (!InFootprint(x, z)) throw new ArgumentException("Marker is outside the world footprint.");
            if (_markers.Count >= MAX_MARKERS) return null;
            var marker = new Marker((byte)zoneID, x, z, DEFAULT_REACH);
            _markers.Add(marker);
            Version++;
            return marker;
        }

        internal void MoveMarker(Marker marker, double x, double z)
        {
            if (!InFootprint(x, z) || marker.X == x && marker.Z == z) return;
            marker.X = x; marker.Z = z;
            Version++;
        }

        internal void SetReach(Marker marker, float reach)
        {
            reach = Mathf.Clamp(reach, MIN_REACH, MAX_REACH);
            if (marker.Reach == reach) return;
            marker.Reach = reach;
            Version++;
        }

        internal void RemoveMarker(Marker marker)
        {
            if (_markers.Remove(marker)) Version++;
        }

        internal bool ClearLocks()
        {
            var changed = false;
            for (var i = 0; i < Locks.Length; i++)
            {
                if (Locks[i] == 0) continue;
                Locks[i] = 0;
                changed = true;
            }
            if (changed) Version++;
            return changed;
        }

        internal bool ApplyEstimate(byte[] zones, out int x0, out int z0, out int x1, out int z1)
        {
            var hasMarker = new bool[MAX_ID + 1];
            foreach (var marker in _markers) hasMarker[marker.ZoneID] = true;
            x0 = z0 = x1 = z1 = 0;
            var changed = false;
            for (var i = 0; i < Nodes.Length; i++)
            {
                if (Locks[i] != 0) continue;
                var node = Nodes[i];
                if (zones[i] != 0)
                {
                    if (node.r == zones[i]) continue;
                    node.r = zones[i]; node.g = 0;
                }
                else if (node.r != 0 && hasMarker[node.r]) { node.r = 0; node.g = 0; }
                else continue;
                Nodes[i] = node;
                var x = i % Width; var z = i / Width;
                if (!changed) { x0 = x1 = x; z0 = z1 = z; changed = true; }
                else { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); z0 = Math.Min(z0, z); z1 = Math.Max(z1, z); }
            }
            if (changed) Version++;
            return changed;
        }

        internal Dictionary<int, int> CountNodes()
        {
            var counts = new Dictionary<int, int>();
            for (var i = 0; i < Nodes.Length; i++)
            {
                if (Nodes[i].r == 0) continue;
                var key = Nodes[i].r * 256 + Nodes[i].g;
                counts.TryGetValue(key, out var count);
                counts[key] = count + 1;
            }
            return counts;
        }

        internal static Color32 DisplayColour(int zoneID, int subzoneID)
        {
            if (zoneID == 0) return default;
            var hue = Mathf.Repeat(zoneID * 0.61803398f, 1f);
            var value = subzoneID == 0 ? 0.9f : 0.55f + 0.4f * Mathf.Repeat(subzoneID * 0.61803398f, 1f);
            Color32 colour = Color.HSVToRGB(hue, 0.65f, value);
            colour.a = 150;
            return colour;
        }

        internal void Restore(IEnumerable<Zone> zones, IEnumerable<Subzone> subzones)
        {
            _zones.Clear();
            _subzones.Clear();
            foreach (var zone in zones) _zones.Add(new Zone(zone.ID, zone.Name));
            foreach (var s in subzones)
                _subzones.Add(new Subzone(s.ZoneID, s.ID, s.Name, s.MusicID, s.EnvironmentID));
            Version++;
        }

        private Color32 SubzoneNode(int zoneID, int subzoneID)
        {
            var subzone = FindSubzone(zoneID, subzoneID);
            return new Color32((byte)zoneID, (byte)subzoneID, subzone.MusicID, subzone.EnvironmentID);
        }

        private static string CleanName(string name)
        {
            name = (name ?? string.Empty).Trim();
            return name.Length > MAX_NAME_LENGTH ? name.Substring(0, MAX_NAME_LENGTH) : name;
        }
    }
}
