using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Source-registered environmental guidance, independent of terrain and drainage.</summary>
    internal sealed class AzgaarEnvironmentalFields
    {
        internal const ushort UNKNOWN = ushort.MaxValue;
        private const int FORMAT = 2, MAX_BYTES = 64 * 1024 * 1024;
        private const int WIND_BANDS = 6;
        private const double WIND_TRANSITION = 2d;
        private const int MAX_AXIS = 8192, MAX_PIXELS = 8388608, MAX_GRID = 262144;
        private const long RASTER_BUDGET = 150000000L;

        internal readonly struct Registration : IEquatable<Registration>
        {
            internal readonly double Left, Top, Right, Bottom;
            internal readonly bool NorthAtMaxZ;
            internal Registration(double left, double top, double right, double bottom, bool north)
            { Left = left; Top = top; Right = right; Bottom = bottom; NorthAtMaxZ = north; }
            internal bool Valid(int width, int height)
                => double.IsFinite(Left) && double.IsFinite(Right) && double.IsFinite(Top) && double.IsFinite(Bottom)
                    && Right - Left >= 1d && Bottom - Top >= 1d
                    && Left >= -4d * width && Right <= 5d * width && Top >= -4d * height && Bottom <= 5d * height;
            public bool Equals(Registration r) => Left == r.Left && Top == r.Top
                && Right == r.Right && Bottom == r.Bottom && NorthAtMaxZ == r.NorthAtMaxZ;
            internal void Write(BinaryWriter w)
            { w.Write(Left); w.Write(Top); w.Write(Right); w.Write(Bottom); w.Write(NorthAtMaxZ); }
            internal static Registration Read(BinaryReader r)
                => new(r.ReadDouble(), r.ReadDouble(), r.ReadDouble(), r.ReadDouble(), r.ReadBoolean());
        }

        internal readonly struct Biome
        {
            internal readonly ushort ID;
            internal readonly string Name;
            internal readonly Color32 Colour;
            internal Biome(ushort id, string name, Color32 colour)
            { ID = id; Name = name; Colour = colour; }
        }

        internal readonly struct Sample
        {
            internal readonly bool HasClimate;
            internal readonly float TemperatureC, PrecipitationIndex;
            internal readonly ushort BiomeID;
            internal readonly double MapX, MapY;
            internal Sample(bool climate, float temp, float prec, ushort biome, double x, double y)
            { HasClimate = climate; TemperatureC = temp; PrecipitationIndex = prec; BiomeID = biome; MapX = x; MapY = y; }
        }

        private readonly WorldAuthoringDefinition _world;
        private readonly double[] _winds;
        private readonly float[] _temperature, _precipitation;
        private readonly ushort[] _biome;
        private readonly Biome[] _definitions;
        private readonly Dictionary<ushort, int> _lookup;
        internal string SourceKey { get; }
        internal string JsonDigest { get; }
        internal string MapName { get; }
        internal string Version { get; }
        internal int MapWidth { get; }
        internal int MapHeight { get; }
        internal int ClimateX { get; }
        internal int ClimateY { get; }
        internal int PackedCells { get; }
        internal int BiomeCount => _definitions.Length;
        internal int UnknownPixels { get; }
        internal long OverlapReferences { get; }
        internal float MinTemperature { get; }
        internal float MaxTemperature { get; }
        internal float MinPrecipitation { get; }
        internal float MaxPrecipitation { get; }
        internal Registration Mapping { get; }
        internal bool HasPrevailingWind => _winds != null;
        internal double NorthLatitude { get; }
        internal double SouthLatitude { get; }
        internal double WindBearing(int band) => _winds[band];

        private static void ValidateWinds(double north, double south, double[] winds)
        {
            if (!double.IsFinite(north) || !double.IsFinite(south)
                || north > 90d || south < -90d || north <= south
                || winds == null || winds.Length != WIND_BANDS)
                throw new InvalidDataException("Invalid Azgaar latitude bounds or wind bands.");
            foreach (var angle in winds)
                if (!double.IsFinite(angle) || angle < 0d || angle >= 360d)
                    throw new InvalidDataException("Invalid Azgaar wind bearing.");
        }

        private AzgaarEnvironmentalFields(WorldAuthoringDefinition world, string sourceKey, string json,
            string map, string version, int width, int height, int cx, int cy, int packed,
            float minT, float maxT, float minP, float maxP, long overlaps, Registration mapping,
            float[] temperature, float[] precipitation, ushort[] biome, Biome[] definitions,
            double north, double south, double[] winds)
        {
            if (winds != null) ValidateWinds(north, south, winds);
            NorthLatitude = north; SouthLatitude = south; _winds = winds;
            _world = world; SourceKey = sourceKey; JsonDigest = json; MapName = map; Version = version;
            MapWidth = width; MapHeight = height; ClimateX = cx; ClimateY = cy; PackedCells = packed;
            MinTemperature = minT; MaxTemperature = maxT; MinPrecipitation = minP; MaxPrecipitation = maxP;
            OverlapReferences = overlaps; Mapping = mapping;
            _temperature = temperature; _precipitation = precipitation; _biome = biome; _definitions = definitions;
            _lookup = new Dictionary<ushort, int>(definitions.Length);
            for (var i = 0; i < definitions.Length; i++) _lookup.Add(definitions[i].ID, i);
            var unknown = 0;
            foreach (var b in biome) if (b == UNKNOWN) unknown++;
            UnknownPixels = unknown;
        }

        internal Biome GetBiome(int i) => _definitions[i];
        internal string BiomeName(ushort id) => _lookup.TryGetValue(id, out var i) ? _definitions[i].Name : "Unknown";
        internal Color32 BiomeColour(ushort id) => _lookup.TryGetValue(id, out var i)
            ? _definitions[i].Colour : new Color32(65, 65, 65, 255);
        internal AzgaarEnvironmentalFields WithRegistration(Registration mapping)
        {
            if (!mapping.Valid(MapWidth, MapHeight)) throw new ArgumentException("Invalid registration rectangle.");
            return new AzgaarEnvironmentalFields(_world, SourceKey, JsonDigest, MapName, Version,
                MapWidth, MapHeight, ClimateX, ClimateY, PackedCells, MinTemperature, MaxTemperature,
                MinPrecipitation, MaxPrecipitation, OverlapReferences, mapping,
                _temperature, _precipitation, _biome, _definitions, NorthLatitude, SouthLatitude, _winds);
        }

        internal static string TerrainKey(string heightmap)
            => WorldPipelineCheckpoints.HashFile(Path.Combine(Path.GetDirectoryName(heightmap), "world.json"))
                + "-" + WorldPipelineCheckpoints.HashFile(heightmap);
        internal static string StorePath(string key)
            => Path.GetFullPath(Path.Combine("WorldAuthoring", "EnvironmentalData", key + ".bin"));
        private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        private static bool IsDigest(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (var c in value) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }

        internal static void Progress(string message, double fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Environmental data", message, Mathf.Clamp01((float)fraction)))
                throw new OperationCanceledException("Environmental data operation canceled.");
        }

        // Skip all unrelated subtrees, in particular both feature arrays and
        // all river objects. Read only the environmental schema.
        private static JObject ReadSelected(JsonTextReader reader, string section)
        {
            if (reader.TokenType != JsonToken.StartObject) throw new InvalidDataException("Expected JSON object.");
            var result = new JObject();
            while (reader.Read() && reader.TokenType != JsonToken.EndObject)
            {
                if (reader.TokenType != JsonToken.PropertyName) throw new InvalidDataException("Expected JSON property.");
                var key = (string)reader.Value;
                if (!reader.Read()) throw new EndOfStreamException();
                var wanted = section switch
                {
                    "" => key == "info" || key == "settings" || key == "grid" || key == "pack" || key == "mapCoordinates",
                    "info" => key == "version" || key == "mapName" || key == "width" || key == "height",
                    "settings" => key == "temperatureScale" || key == "options",
                    "settings.options" => key == "map",
                    "settings.options.map" => key == "climate",
                    "settings.options.map.climate" => key == "winds",
                    "mapCoordinates" => key == "latN" || key == "latS",
                    "grid" => key == "cells" || key == "points" || key == "sampling"
                        || key == "spacing" || key == "cellsX" || key == "cellsY",
                    "pack" => key == "cells" || key == "vertices" || key == "biomes",
                    _ => false
                };
                if (!wanted) { reader.Skip(); continue; }
                if (result.Property(key) != null) throw new InvalidDataException("Duplicate environmental property: " + key);
                var child = section.Length == 0 ? key : section + "." + key;
                var descend = section.Length == 0 || child == "settings.options"
                    || child == "settings.options.map" || child == "settings.options.map.climate";
                result.Add(key, descend ? ReadSelected(reader, child)
                    : JToken.ReadFrom(reader, new JsonLoadSettings
                        { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }));
            }
            if (reader.TokenType != JsonToken.EndObject) throw new EndOfStreamException();
            return result;
        }

        private static JArray ArrayValue(JToken t, string name, int maximum)
        {
            if (t is not JArray a || a.Count == 0 || a.Count > maximum)
                throw new InvalidDataException("Invalid environmental array: " + name);
            return a;
        }

        private static double Number(JToken t, string name)
        {
            if (t == null || t.Type != JTokenType.Integer && t.Type != JTokenType.Float)
                throw new InvalidDataException("Missing/nonnumeric environmental field: " + name);
            var n = t.Value<double>();
            if (!double.IsFinite(n)) throw new InvalidDataException("Nonfinite environmental field: " + name);
            return n;
        }

        private static int Integer(JToken t, string name, int min, int max)
        {
            var n = Number(t, name);
            if (n != Math.Truncate(n) || n < min || n > max) throw new InvalidDataException("Invalid integer: " + name);
            return (int)n;
        }

        private static string Name(JToken t, string field)
        {
            if (t?.Type != JTokenType.String) throw new InvalidDataException("Missing environmental text: " + field);
            var s = t.Value<string>();
            if (string.IsNullOrWhiteSpace(s) || s.Length > 256) throw new InvalidDataException("Invalid environmental text: " + field);
            return s;
        }

        private static void Dimensions(int w, int h, int cx, int cy)
        {
            if (w < 2 || h < 2 || w > MAX_AXIS || h > MAX_AXIS || (long)w * h > MAX_PIXELS
                || cx < 2 || cy < 2 || (long)cx * cy > MAX_GRID
                || ((long)cx + 1) * (cy + 1L) > MAX_GRID + 2048L)
                throw new InvalidDataException("Unsupported environmental grid dimensions.");
        }

        private static (double X, double Y) Point(JToken t, string name)
        {
            if (t is not JArray p || p.Count != 2) throw new InvalidDataException("Invalid point: " + name);
            return (Number(p[0], name), Number(p[1], name));
        }

        internal static AzgaarEnvironmentalFields Import(string path, WorldAuthoringDefinition world, string key)
        {
            Progress("Read full JSON", 0d);
            JObject root;
            string digest;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length <= 0L || stream.Length > MAX_BYTES)
                    throw new InvalidDataException("Azgaar JSON must be no larger than 64 MiB.");
                using (var sha = SHA256.Create()) digest = Hex(sha.ComputeHash(stream));
                stream.Position = 0;
                using var text = new StreamReader(stream, Encoding.UTF8, true);
                using var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None, MaxDepth = 128 };
                if (!reader.Read()) throw new InvalidDataException("Empty JSON.");
                root = ReadSelected(reader, "");
                if (reader.Read()) throw new InvalidDataException("Unexpected trailing JSON.");
            }
            var info = root["info"] ?? throw new InvalidDataException("Missing info.");
            var grid = root["grid"] ?? throw new InvalidDataException("Missing grid.");
            var pack = root["pack"] ?? throw new InvalidDataException("Missing pack.");
            var map = Name(info["mapName"], "mapName"); var version = Name(info["version"], "version");
            if (root["settings"]?["temperatureScale"]?.Value<string>() != "°C"
                || grid["sampling"]?.Value<string>() != "square")
                throw new InvalidDataException("Importer requires Celsius and a square jittered climate grid.");
            var coordinates = root["mapCoordinates"];
            var north = Number(coordinates?["latN"], "mapCoordinates.latN");
            var south = Number(coordinates?["latS"], "mapCoordinates.latS");
            var rawWinds = ArrayValue(root["settings"]?["options"]?["map"]?["climate"]?["winds"],
                "settings.options.map.climate.winds", WIND_BANDS);
            if (rawWinds.Count != WIND_BANDS) throw new InvalidDataException("Expected six Azgaar wind bands.");
            var winds = new double[WIND_BANDS];
            for (var i = 0; i < winds.Length; i++)
                winds[i] = Number(rawWinds[i], "wind bearing");
            ValidateWinds(north, south, winds);
            var w = Integer(info["width"], "width", 2, MAX_AXIS);
            var h = Integer(info["height"], "height", 2, MAX_AXIS);
            var cx = Integer(grid["cellsX"], "cellsX", 2, MAX_GRID);
            var cy = Integer(grid["cellsY"], "cellsY", 2, MAX_GRID);
            Dimensions(w, h, cx, cy);
            var spacing = Number(grid["spacing"], "spacing");
            if (spacing <= 0d || Math.Abs(w - cx * spacing) > spacing || Math.Abs(h - cy * spacing) > spacing)
                throw new InvalidDataException("Climate spacing and dimensions disagree.");
            var cells = ArrayValue(grid["cells"], "grid.cells", MAX_GRID);
            var points = ArrayValue(grid["points"], "grid.points", MAX_GRID);
            if (cells.Count != cx * cy || points.Count != cells.Count) throw new InvalidDataException("Climate count mismatch.");
            var st = new float[cells.Count]; var sp = new float[cells.Count];
            var xy = new (double X, double Y)[cells.Count];
            var minT = float.PositiveInfinity; var maxT = float.NegativeInfinity;
            var minP = float.PositiveInfinity; var maxP = float.NegativeInfinity;
            for (var i = 0; i < cells.Count; i++)
            {
                if ((i & 4095) == 0) Progress("Validate climate samples", 0.1d + 0.1d * i / cells.Count);
                var c = cells[i];
                if (Integer(c["i"], "grid.i", 0, cells.Count - 1) != i) throw new InvalidDataException("Climate IDs not row-major.");
                var p = Point(points[i], "grid.points");
                if (p.X < 0d || p.X > w || p.Y < 0d || p.Y > h
                    || Math.Abs(p.X - (i % cx + 0.5d) * spacing) > spacing * 0.5d + 0.001d
                    || Math.Abs(p.Y - (i / cx + 0.5d) * spacing) > spacing * 0.5d + 0.001d)
                    throw new InvalidDataException("Climate point outside declared jitter neighbourhood.");
                xy[i] = p;
                var t = Number(c["temp"], "temp"); var rain = Number(c["prec"], "prec");
                if (t < -150d || t > 100d || rain < 0d || rain > 1000000d) throw new InvalidDataException("Climate value out of bounds.");
                st[i] = (float)t; sp[i] = (float)rain;
                minT = Math.Min(minT, st[i]); maxT = Math.Max(maxT, st[i]);
                minP = Math.Min(minP, sp[i]); maxP = Math.Max(maxP, sp[i]);
            }

            // Regular coarse climate nodes, IDW of actual jittered centres.
            var temperature = new float[(cx + 1) * (cy + 1)];
            var precipitation = new float[temperature.Length];
            for (var row = 0; row <= cy; row++)
            {
                Progress("Interpolate climate grid", 0.2d + 0.2d * row / cy);
                var y = row * (double)h / cy;
                var j0 = Math.Clamp((int)(y / spacing), 0, cy - 1);
                for (var col = 0; col <= cx; col++)
                {
                    var x = col * (double)w / cx;
                    var i0 = Math.Clamp((int)(x / spacing), 0, cx - 1);
                    double sum = 0d, t = 0d, p = 0d;
                    var exact = -1;
                    for (var j = Math.Max(0, j0 - 1); j <= Math.Min(cy - 1, j0 + 1); j++)
                        for (var i = Math.Max(0, i0 - 1); i <= Math.Min(cx - 1, i0 + 1); i++)
                        {
                            var at = j * cx + i;
                            var dx = xy[at].X - x; var dy = xy[at].Y - y;
                            var d2 = dx * dx + dy * dy;
                            if (d2 <= 1e-12d) { if (exact < 0) exact = at; continue; }
                            var weight = 1d / d2;
                            sum += weight; t += weight * st[at]; p += weight * sp[at];
                        }
                    var output = row * (cx + 1) + col;
                    temperature[output] = exact >= 0 ? st[exact] : (float)Math.Clamp(t / sum, minT, maxT);
                    precipitation[output] = exact >= 0 ? sp[exact] : (float)Math.Clamp(p / sum, minP, maxP);
                }
            }

            var defs = new List<Biome>(); var ids = new HashSet<ushort>();
            foreach (var b in ArrayValue(pack["biomes"], "pack.biomes", 1024))
            {
                var id = (ushort)Integer(b["i"], "biome.i", 0, UNKNOWN - 1);
                if (b["removed"]?.Type == JTokenType.Boolean && b["removed"].Value<bool>()) continue;
                if (!ids.Add(id)) throw new InvalidDataException("Duplicate active biome ID.");
                var name = Name(b["name"], "biome.name");
                if (!ColorUtility.TryParseHtmlString(Name(b["color"], "biome.color"), out var colour))
                    throw new InvalidDataException("Invalid active biome colour: " + name);
                defs.Add(new Biome(id, name, (Color32)colour));
            }
            if (!ids.Contains(0)) throw new InvalidDataException("Marine definition missing.");
            defs.Sort((a, b) => a.ID.CompareTo(b.ID));
            var vertices = ArrayValue(pack["vertices"], "pack.vertices", 786432);
            var positions = new (double X, double Y)[vertices.Count];
            for (var i = 0; i < vertices.Count; i++)
            {
                if (Integer(vertices[i]["i"], "vertex.i", 0, vertices.Count - 1) != i)
                    throw new InvalidDataException("Invalid vertex ID.");
                var p = Point(vertices[i]["p"], "vertex.p");
                if (p.X < -w || p.X > 2d * w || p.Y < -h || p.Y > 2d * h)
                    throw new InvalidDataException("Vertex outside supported extent.");
                positions[i] = p;
            }
            var packed = ArrayValue(pack["cells"], "pack.cells", MAX_GRID);
            var biome = new ushort[checked(w * h)];
            Array.Fill(biome, UNKNOWN);
            var polygon = new (double X, double Y)[256];
            var intersections = new double[256];
            long work = 0L, overlaps = 0L;
            for (var i = 0; i < packed.Count; i++)
            {
                if ((i & 255) == 0) Progress("Rasterize biome polygons", 0.4d + 0.6d * i / packed.Count);
                var c = packed[i];
                if (Integer(c["i"], "pack.i", 0, packed.Count - 1) != i)
                    throw new InvalidDataException("Invalid packed ID.");
                _ = Integer(c["g"], "pack.g", 0, cells.Count - 1);
                var id = (ushort)Integer(c["biome"], "pack.biome", 0, UNKNOWN - 1);
                if (!ids.Contains(id)) throw new InvalidDataException("Unknown/removed biome referenced.");
                var refs = ArrayValue(c["v"], "pack.v", polygon.Length);
                if (refs.Count < 3) throw new InvalidDataException("Invalid biome polygon.");
                var top = double.PositiveInfinity; var bottom = double.NegativeInfinity;
                for (var k = 0; k < refs.Count; k++)
                {
                    var p = positions[Integer(refs[k], "vertex reference", 0, positions.Length - 1)];
                    polygon[k] = p; top = Math.Min(top, p.Y); bottom = Math.Max(bottom, p.Y);
                }
                var first = Math.Clamp((int)Math.Ceiling(top - 0.5d), 0, h);
                var end = Math.Clamp((int)Math.Ceiling(bottom - 0.5d), 0, h);
                work += (long)(end - first) * refs.Count;
                if (work > RASTER_BUDGET) throw new InvalidDataException("Biome raster work limit exceeded.");
                for (var row = first; row < end; row++)
                {
                    var y = row + 0.5d; var count = 0;
                    for (var k = 0; k < refs.Count; k++)
                    {
                        var a = polygon[k]; var b = polygon[(k + 1) % refs.Count];
                        if ((a.Y > y) == (b.Y > y)) continue;
                        intersections[count++] = a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y);
                    }
                    if ((count & 1) != 0) throw new InvalidDataException("Invalid polygon scanline.");
                    Array.Sort(intersections, 0, count);
                    for (var k = 0; k < count; k += 2)
                    {
                        var left = Math.Clamp((int)Math.Ceiling(intersections[k] - 0.5d), 0, w);
                        var right = Math.Clamp((int)Math.Ceiling(intersections[k + 1] - 0.5d), 0, w);
                        work += right - left;
                        if (work > RASTER_BUDGET) throw new InvalidDataException("Biome raster work limit exceeded.");
                        for (var col = left; col < right; col++)
                        {
                            var at = row * w + col;
                            if (biome[at] == UNKNOWN) biome[at] = id;
                            else overlaps++;
                        }
                    }
                }
            }
            return new AzgaarEnvironmentalFields(world, key, digest, map, version, w, h, cx, cy, packed.Count,
                minT, maxT, minP, maxP, overlaps, new Registration(0d, 0d, w, h, true),
                temperature, precipitation, biome, defs.ToArray(), north, south, winds);
        }

        internal double LatitudeAt(double worldZ)
        {
            if (!HasPrevailingWind) throw new InvalidOperationException("Import Azgaar prevailing wind data first.");
            var v = Math.Clamp((worldZ - _world.MinZ) / _world.Depth, 0d, 1d);
            var y = Mapping.Top + (Mapping.NorthAtMaxZ ? 1d - v : v) * (Mapping.Bottom - Mapping.Top);
            return NorthLatitude + (SouthLatitude - NorthLatitude) * Math.Clamp(y / MapHeight, 0d, 1d);
        }

        internal double WindBearingAt(double worldZ)
        {
            var distance = 90d - LatitudeAt(worldZ);
            // Blend only within ±2 degrees of a band boundary. This is a
            // continuous 2D unit-vector rotation, not linear averaging of angles.
            for (var boundary = 1; boundary < WIND_BANDS; boundary++)
            {
                var offset = distance - 30d * boundary;
                if (Math.Abs(offset) > WIND_TRANSITION) continue;
                var a = _winds[boundary - 1];
                var b = _winds[boundary];
                var t = (offset + WIND_TRANSITION) / (2d * WIND_TRANSITION);
                t = t * t * (3d - 2d * t);
                var delta = (b - a + 540d) % 360d - 180d;
                // Antiparallel bands are common in this actual export.
                // Choose clockwise rotation deterministically at the exact tie.
                if (delta == -180d) delta = 180d;
                return (a + delta * t + 360d) % 360d;
            }
            return _winds[Math.Clamp((int)Math.Floor(distance / 30d), 0, WIND_BANDS - 1)];
        }

        internal float WindHeadingAt(double worldZ)
        {
            var radians = WindBearingAt(worldZ) * Math.PI / 180d;
            return (float)(Mapping.NorthAtMaxZ ? radians : Math.PI - radians);
        }

        internal Sample SampleAt(double worldX, double worldZ)
        {
            var u = (worldX - _world.MinX) / _world.Width; var v = (worldZ - _world.MinZ) / _world.Depth;
            var x = Mapping.Left + u * (Mapping.Right - Mapping.Left);
            var y = Mapping.Top + (Mapping.NorthAtMaxZ ? 1d - v : v) * (Mapping.Bottom - Mapping.Top);
            if (!double.IsFinite(u) || !double.IsFinite(v) || u < 0d || u > 1d || v < 0d || v > 1d
                || x < 0d || x > MapWidth || y < 0d || y > MapHeight)
                return new Sample(false, float.NaN, float.NaN, UNKNOWN, x, y);
            var gx = x * ClimateX / MapWidth; var gy = y * ClimateY / MapHeight;
            var ix = Math.Min(ClimateX - 1, (int)gx); var iy = Math.Min(ClimateY - 1, (int)gy);
            var tx = gx - ix; var ty = gy - iy; var stride = ClimateX + 1; var at = iy * stride + ix;
            float Interpolate(float[] field)
            {
                var a = field[at] + ((double)field[at + 1] - field[at]) * tx;
                var b = field[at + stride] + ((double)field[at + stride + 1] - field[at + stride]) * tx;
                return (float)(a + (b - a) * ty);
            }
            var px = Math.Min(MapWidth - 1, (int)x); var py = Math.Min(MapHeight - 1, (int)y);
            return new Sample(true, Interpolate(_temperature), Interpolate(_precipitation), _biome[py * MapWidth + px], x, y);
        }

        internal string Save(string path, string expectedHash)
        {
            if (!HasPrevailingWind)
                throw new InvalidOperationException("Reimport Azgaar JSON with prevailing winds before saving.");
            using var payload = new MemoryStream();
            using (var w = new BinaryWriter(payload, Encoding.UTF8, true))
            {
                w.Write(FORMAT); w.Write(SourceKey); w.Write(JsonDigest); w.Write(MapName); w.Write(Version);
                w.Write(MapWidth); w.Write(MapHeight); w.Write(ClimateX); w.Write(ClimateY); w.Write(PackedCells);
                w.Write(MinTemperature); w.Write(MaxTemperature); w.Write(MinPrecipitation); w.Write(MaxPrecipitation);
                w.Write(OverlapReferences); Mapping.Write(w);
                w.Write(NorthLatitude); w.Write(SouthLatitude);
                foreach (var wind in _winds) w.Write(wind);
                w.Write(_definitions.Length);
                foreach (var b in _definitions)
                { w.Write(b.ID); w.Write(b.Name); w.Write(b.Colour.r); w.Write(b.Colour.g); w.Write(b.Colour.b); w.Write(b.Colour.a); }
                foreach (var t in _temperature) w.Write(t);
                foreach (var p in _precipitation) w.Write(p);
                foreach (var b in _biome) w.Write(b);
            }
            var bytes = payload.ToArray();
            if (bytes.Length + 32 > MAX_BYTES) throw new InvalidDataException("Environmental store exceeds limit.");
            byte[] digest;
            using (var sha = SHA256.Create()) digest = sha.ComputeHash(bytes);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { stream.Write(bytes, 0, bytes.Length); stream.Write(digest, 0, digest.Length); stream.Flush(true); }
                var next = WorldPipelineCheckpoints.HashFile(temp);
                var actual = File.Exists(path) ? WorldPipelineCheckpoints.HashFile(path) : null;
                if (actual != expectedHash) throw new IOException("Environmental store changed on disk. Reload before saving.");
                if (actual == null) File.Move(temp, path);
                else File.Replace(temp, path, null);
                return next;
            }
            finally
            {
                if (File.Exists(temp))
                    try { File.Delete(temp); }
                    catch (IOException e) { UnityEngine.Debug.LogWarning(e.Message); }
                    catch (UnauthorizedAccessException e) { UnityEngine.Debug.LogWarning(e.Message); }
            }
        }

        internal static AzgaarEnvironmentalFields Open(string path, WorldAuthoringDefinition world,
            string sourceKey, out string fileHash)
        {
            fileHash = null;
            if (!File.Exists(path)) return null;
            var length = new FileInfo(path).Length;
            if (length <= 32L || length > MAX_BYTES) throw new InvalidDataException("Invalid environmental store size.");
            var bytes = File.ReadAllBytes(path);
            if (bytes.LongLength != length) throw new IOException("Environmental store changed while opening.");
            byte[] digest;
            using (var sha = SHA256.Create())
            {
                fileHash = Hex(sha.ComputeHash(bytes));
                digest = sha.ComputeHash(bytes, 0, bytes.Length - 32);
            }
            for (var i = 0; i < 32; i++)
                if (digest[i] != bytes[bytes.Length - 32 + i]) throw new InvalidDataException("Environmental checksum mismatch.");
            using var stream = new MemoryStream(bytes, 0, bytes.Length - 32, false);
            using var r = new BinaryReader(stream, Encoding.UTF8);
            var format = r.ReadInt32();
            if ((format != 1 && format != FORMAT) || r.ReadString() != sourceKey)
                throw new InvalidDataException("Environmental source or format differs.");
            var json = r.ReadString(); var map = r.ReadString(); var version = r.ReadString();
            if (!IsDigest(json) || string.IsNullOrWhiteSpace(map) || map.Length > 256
                || string.IsNullOrWhiteSpace(version) || version.Length > 256)
                throw new InvalidDataException("Invalid environmental provenance.");
            var w = r.ReadInt32(); var h = r.ReadInt32(); var cx = r.ReadInt32(); var cy = r.ReadInt32();
            Dimensions(w, h, cx, cy);
            var packed = r.ReadInt32();
            var minT = r.ReadSingle(); var maxT = r.ReadSingle(); var minP = r.ReadSingle(); var maxP = r.ReadSingle();
            var overlaps = r.ReadInt64(); var mapping = Registration.Read(r);
            double north = double.NaN, south = double.NaN;
            double[] winds = null;
            if (format == FORMAT)
            {
                north = r.ReadDouble(); south = r.ReadDouble();
                winds = new double[WIND_BANDS];
                for (var i = 0; i < winds.Length; i++) winds[i] = r.ReadDouble();
                ValidateWinds(north, south, winds);
            }
            var count = r.ReadInt32();
            if (packed < 1 || packed > MAX_GRID || !float.IsFinite(minT) || !float.IsFinite(maxT)
                || minT < -150f || maxT > 100f || maxT < minT
                || !float.IsFinite(minP) || !float.IsFinite(maxP) || minP < 0f || maxP < minP || maxP > 1000000f
                || overlaps < 0L || overlaps > RASTER_BUDGET || !mapping.Valid(w, h) || count < 1 || count > 1024)
                throw new InvalidDataException("Invalid environmental metadata.");
            var defs = new Biome[count]; var ids = new HashSet<ushort>();
            for (var i = 0; i < count; i++)
            {
                var id = r.ReadUInt16(); var name = r.ReadString();
                if (id == UNKNOWN || !ids.Add(id) || string.IsNullOrWhiteSpace(name) || name.Length > 256)
                    throw new InvalidDataException("Invalid stored biome.");
                defs[i] = new Biome(id, name, new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte()));
            }
            if (!ids.Contains(0)) throw new InvalidDataException("Missing Marine definition.");
            var temperature = new float[(cx + 1) * (cy + 1)];
            var precipitation = new float[temperature.Length];
            var biome = new ushort[w * h];
            for (var i = 0; i < temperature.Length; i++)
            {
                var t = r.ReadSingle();
                if (!float.IsFinite(t) || t < minT || t > maxT) throw new InvalidDataException("Invalid stored temperature.");
                temperature[i] = t;
            }
            for (var i = 0; i < precipitation.Length; i++)
            {
                var p = r.ReadSingle();
                if (!float.IsFinite(p) || p < minP || p > maxP) throw new InvalidDataException("Invalid stored precipitation.");
                precipitation[i] = p;
            }
            for (var i = 0; i < biome.Length; i++)
            {
                var b = r.ReadUInt16();
                if (b != UNKNOWN && !ids.Contains(b)) throw new InvalidDataException("Invalid stored biome reference.");
                biome[i] = b;
            }
            if (stream.Position != stream.Length) throw new InvalidDataException("Unexpected environmental store suffix.");
            return new AzgaarEnvironmentalFields(world, sourceKey, json, map, version, w, h, cx, cy, packed,
                minT, maxT, minP, maxP, overlaps, mapping, temperature, precipitation, biome, defs, north, south, winds);
        }
    }
}
