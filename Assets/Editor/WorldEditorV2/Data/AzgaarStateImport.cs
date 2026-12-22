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
            JToken info = null, states = null, burgs = null;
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
                    if (key == "info") info = ReadToken(reader);
                    else if (key == "pack") ReadPack(reader, ref states, ref burgs);
                    else reader.Skip();
                }
                if (reader.TokenType != JsonToken.EndObject) throw new EndOfStreamException();
                if (reader.Read()) throw new InvalidDataException("Unexpected trailing JSON.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("The Azgaar file is not valid JSON: " + exception.Message);
            }

            if (info?["width"]?.Type != JTokenType.Integer || info["height"]?.Type != JTokenType.Integer
                || info["width"].Value<int>() != environment.MapWidth || info["height"].Value<int>() != environment.MapHeight)
                throw new InvalidDataException("The Azgaar map size does not match the environment import.");
            if (states is not JArray stateArray || burgs is not JArray burgArray)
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

        private static JToken ReadToken(JsonTextReader reader)
            => JToken.ReadFrom(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });

        // Loads only pack.states and pack.burgs.
        private static void ReadPack(JsonTextReader reader, ref JToken states, ref JToken burgs)
        {
            if (reader.TokenType != JsonToken.StartObject) { reader.Skip(); return; }
            while (reader.Read() && reader.TokenType != JsonToken.EndObject)
            {
                var key = (string)reader.Value;
                if (!reader.Read()) throw new EndOfStreamException();
                if (key == "states") states = ReadToken(reader);
                else if (key == "burgs") burgs = ReadToken(reader);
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
