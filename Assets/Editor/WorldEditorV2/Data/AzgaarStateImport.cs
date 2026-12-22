using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Reads Azgaar states and their capitals and converts the capitals to world positions.</summary>
    internal static class AzgaarStateImport
    {
        private const int MAX_BYTES = 64 * 1024 * 1024;
        private const int MAX_VERTICES = 786432, MAX_CELLS = 262144;
        private const long RASTER_BUDGET = 150000000L;

        internal readonly struct Capital
        {
            internal readonly int StateID;
            internal readonly string StateName;    // trimmed, cut to ZoneDocument.MAX_NAME_LENGTH, unique case-insensitively
            internal readonly string CapitalName;
            internal readonly double X, Z;         // world metres
            internal readonly bool InsideWorld;

            internal Capital(int stateID, string stateName, string capitalName, double x, double z, bool insideWorld)
            {
                StateID = stateID; StateName = stateName; CapitalName = capitalName;
                X = x; Z = z; InsideWorld = insideWorld;
            }
        }

        internal static IReadOnlyList<Capital> Read(string path, AzgaarEnvironmentalFields environment, WorldAuthoringDefinition world)
        {
            var sections = ReadSections(path, environment, "states", "burgs");
            if (sections[1] is not JArray stateArray || sections[2] is not JArray burgArray)
                throw new InvalidDataException("The Azgaar file has no states or burgs. Export the full JSON from Azgaar.");

            var mapping = environment.Mapping;
            var found = new List<(int ID, string Name, string Capital, double X, double Z, bool Inside)>();
            foreach (var state in stateArray)
            {
                if (state is not JObject s || !TryInteger(s["i"], out var id) || id <= 0 || s["removed"]?.Type == JTokenType.Boolean && s["removed"].Value<bool>()) continue;
                var name = s["name"]?.Type == JTokenType.String ? s["name"].Value<string>().Trim() : null;
                if (string.IsNullOrEmpty(name) || !TryInteger(s["capital"], out var capital) || capital <= 0 || capital >= burgArray.Count) continue;
                if (burgArray[capital] is not JObject burg || !TryInteger(burg["i"], out var burgID) || burgID != capital
                    || burg["removed"]?.Type == JTokenType.Boolean && burg["removed"].Value<bool>()
                    || !TryNumber(burg["x"], out var x) || !TryNumber(burg["y"], out var y)
                    || burg["name"]?.Type != JTokenType.String) continue;
                var u = (x - mapping.Left) / (mapping.Right - mapping.Left);
                var t = (y - mapping.Top) / (mapping.Bottom - mapping.Top);
                var v = mapping.NorthAtMaxZ ? 1d - t : t;
                found.Add((id, name, burg["name"].Value<string>(), world.MinX + u * world.Width, world.MinZ + v * world.Depth,
                    u >= 0d && u <= 1d && v >= 0d && v <= 1d));
            }
            found.Sort((a, b) => a.ID.CompareTo(b.ID));

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<Capital>(found.Count);
            foreach (var entry in found)
            {
                var name = Cut(entry.Name, ZoneDocument.MAX_NAME_LENGTH);
                for (var n = 2; !used.Add(name); n++)
                {
                    var suffix = $" ({n})";
                    name = Cut(entry.Name, ZoneDocument.MAX_NAME_LENGTH - suffix.Length) + suffix;
                }
                result.Add(new Capital(entry.ID, name, entry.Capital, entry.X, entry.Z, entry.Inside));
            }
            return result;
        }

        // Azgaar state ID per zone node (row-major, Width * Depth); 0 = neutral, water or outside the map.
        internal static ushort[] ReadStateNodes(string path, AzgaarEnvironmentalFields environment,
            WorldAuthoringDefinition world, ZoneDocument document, out int unknownStates)
        {
            var sections = ReadSections(path, environment, "vertices", "cells", "states");
            if (sections[1] is not JArray vertices || sections[2] is not JArray cells || sections[3] is not JArray stateArray)
                throw new InvalidDataException("The Azgaar file has no states or cells. Export the full JSON from Azgaar.");
            if (vertices.Count == 0 || vertices.Count > MAX_VERTICES || cells.Count == 0 || cells.Count > MAX_CELLS)
                throw new InvalidDataException("Unsupported Azgaar vertex or cell count.");

            var active = new HashSet<int>();
            foreach (var state in stateArray)
                if (state is JObject s && TryInteger(s["i"], out var id) && id > 0 && id <= ushort.MaxValue
                    && !(s["removed"]?.Type == JTokenType.Boolean && s["removed"].Value<bool>()))
                    active.Add(id);

            var width = environment.MapWidth; var height = environment.MapHeight;
            var mapping = environment.Mapping;
            var nodeX = new double[vertices.Count];
            var nodeZ = new double[vertices.Count];
            for (var i = 0; i < vertices.Count; i++)
            {
                if (vertices[i] is not JObject vertex || !TryInteger(vertex["i"], out var index) || index != i
                    || vertex["p"] is not JArray p || p.Count != 2 || !TryNumber(p[0], out var x) || !TryNumber(p[1], out var y))
                    throw new InvalidDataException("Invalid Azgaar vertex.");
                if (x < -width || x > 2d * width || y < -height || y > 2d * height)
                    throw new InvalidDataException("Vertex outside supported extent.");
                var u = (x - mapping.Left) / (mapping.Right - mapping.Left);
                var t = (y - mapping.Top) / (mapping.Bottom - mapping.Top);
                var v = mapping.NorthAtMaxZ ? 1d - t : t;
                nodeX[i] = (world.MinX + u * world.Width - document.MinX) / document.SpacingX;
                nodeZ[i] = (world.MinZ + v * world.Depth - document.MinZ) / document.SpacingZ;
            }

            var nodes = new ushort[document.Width * document.Depth];
            var polygon = new (double X, double Z)[256];
            var intersections = new double[256];
            long work = 0L;
            unknownStates = 0;
            for (var i = 0; i < cells.Count; i++)
            {
                if (cells[i] is not JObject cell || !TryInteger(cell["i"], out var index) || index != i
                    || cell["v"] is not JArray refs || refs.Count < 3 || refs.Count > polygon.Length
                    || !TryInteger(cell["state"], out var stateID))
                    throw new InvalidDataException("Invalid Azgaar cell.");
                var top = double.PositiveInfinity; var bottom = double.NegativeInfinity;
                for (var k = 0; k < refs.Count; k++)
                {
                    if (!TryInteger(refs[k], out var reference) || reference < 0 || reference >= vertices.Count)
                        throw new InvalidDataException("Invalid Azgaar vertex reference.");
                    polygon[k] = (nodeX[reference], nodeZ[reference]);
                    top = Math.Min(top, nodeZ[reference]); bottom = Math.Max(bottom, nodeZ[reference]);
                }
                if (stateID <= 0) continue;
                if (!active.Contains(stateID)) { unknownStates++; continue; }

                var first = Math.Clamp((int)Math.Ceiling(top), 0, document.Depth);
                var end = Math.Clamp((int)Math.Ceiling(bottom), 0, document.Depth);
                work += (long)(end - first) * refs.Count;
                if (work > RASTER_BUDGET) throw new InvalidDataException("State raster work limit exceeded.");
                for (var row = first; row < end; row++)
                {
                    var count = 0;
                    for (var k = 0; k < refs.Count; k++)
                    {
                        var a = polygon[k]; var b = polygon[(k + 1) % refs.Count];
                        if ((a.Z > row) == (b.Z > row)) continue;
                        intersections[count++] = a.X + (b.X - a.X) * (row - a.Z) / (b.Z - a.Z);
                    }
                    if ((count & 1) != 0) throw new InvalidDataException("Invalid polygon scanline.");
                    Array.Sort(intersections, 0, count);
                    for (var k = 0; k < count; k += 2)
                    {
                        var left = Math.Clamp((int)Math.Ceiling(intersections[k]), 0, document.Width);
                        var right = Math.Clamp((int)Math.Ceiling(intersections[k + 1]), 0, document.Width);
                        work += right - left;
                        if (work > RASTER_BUDGET) throw new InvalidDataException("State raster work limit exceeded.");
                        for (var col = left; col < right; col++)
                        {
                            var at = row * document.Width + col;
                            if (nodes[at] == 0) nodes[at] = (ushort)stateID;
                        }
                    }
                }
            }
            return nodes;
        }

        // Checks the file against the environment import and returns info followed by the requested pack sections (null when absent).
        private static JToken[] ReadSections(string path, AzgaarEnvironmentalFields environment, params string[] packKeys)
        {
            var sections = new JToken[packKeys.Length + 1];
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length <= 0L || stream.Length > MAX_BYTES)
                    throw new InvalidDataException("Azgaar JSON must be no larger than 64 MiB.");
                string digest;
                using (var sha = SHA256.Create()) digest = Hex(sha.ComputeHash(stream));
                if (digest != environment.JsonDigest)
                    throw new InvalidDataException("This is not the Azgaar file used for the environment import. Re-import the environment or pick that file.");
                stream.Position = 0;
                using var text = new StreamReader(stream, Encoding.UTF8, true);
                using var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None, MaxDepth = 128 };
                if (!reader.Read() || reader.TokenType != JsonToken.StartObject) throw new InvalidDataException("Expected JSON object.");
                while (reader.Read() && reader.TokenType != JsonToken.EndObject)
                {
                    var key = (string)reader.Value;
                    if (!reader.Read()) throw new EndOfStreamException();
                    if (key == "info") sections[0] = ReadToken(reader);
                    else if (key == "pack") ReadPack(reader, packKeys, sections);
                    else reader.Skip();
                }
                if (reader.TokenType != JsonToken.EndObject) throw new EndOfStreamException();
                if (reader.Read()) throw new InvalidDataException("Unexpected trailing JSON.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("The Azgaar file is not valid JSON: " + exception.Message);
            }
            var info = sections[0];
            if (info?["width"]?.Type != JTokenType.Integer || info["height"]?.Type != JTokenType.Integer
                || info["width"].Value<int>() != environment.MapWidth || info["height"].Value<int>() != environment.MapHeight)
                throw new InvalidDataException("The Azgaar map size does not match the environment import.");
            return sections;
        }

        private static JToken ReadToken(JsonTextReader reader)
            => JToken.ReadFrom(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });

        // Loads only the requested pack sections into sections[1..].
        private static void ReadPack(JsonTextReader reader, string[] packKeys, JToken[] sections)
        {
            if (reader.TokenType != JsonToken.StartObject) { reader.Skip(); return; }
            while (reader.Read() && reader.TokenType != JsonToken.EndObject)
            {
                var key = (string)reader.Value;
                if (!reader.Read()) throw new EndOfStreamException();
                var index = Array.IndexOf(packKeys, key);
                if (index >= 0) sections[index + 1] = ReadToken(reader);
                else reader.Skip();
            }
            if (reader.TokenType != JsonToken.EndObject) throw new EndOfStreamException();
        }

        private static bool TryNumber(JToken token, out double value)
        {
            value = 0d;
            if (token == null || token.Type != JTokenType.Integer && token.Type != JTokenType.Float) return false;
            value = token.Value<double>();
            return double.IsFinite(value);
        }

        private static bool TryInteger(JToken token, out int value)
        {
            value = 0;
            if (!TryNumber(token, out var number) || number != Math.Truncate(number) || number < int.MinValue || number > int.MaxValue) return false;
            value = (int)number;
            return true;
        }

        private static string Cut(string value, int length) => value.Length > length ? value.Substring(0, length) : value;

        private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }
}
