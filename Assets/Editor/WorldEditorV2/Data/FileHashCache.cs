using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Remembers the SHA-256 of a file together with its length and last-write time, so an
    /// unchanged file is not hashed again. Entries live in <see cref="SessionState"/>, which
    /// survives script recompiles and is cleared when the editor closes, so the first open in
    /// a fresh editor still verifies in full.
    /// </summary>
    internal static class FileHashCache
    {
        private const string PREFIX = "WorldEditorV2.FileHash:";
        private static readonly Dictionary<string, string> _memory = new(StringComparer.Ordinal);

        /// <summary>Length and last-write ticks. Capture it before hashing the file.</summary>
        internal static string StampOf(string path)
        {
            var info = new FileInfo(path);
            return info.Length + "|" + info.LastWriteTimeUtc.Ticks;
        }

        internal static bool TryGet(string path, string scope, string stamp, out string hash)
        {
            var key = PREFIX + scope + ":" + Path.GetFullPath(path);
            if (!_memory.TryGetValue(key, out var value))
            {
                value = SessionState.GetString(key, "");
                if (value.Length == 0) { hash = null; return false; }
                _memory[key] = value;
            }
            var split = value.LastIndexOf('|');
            if (split < 0 || !string.Equals(value.Substring(0, split), stamp, StringComparison.Ordinal))
            {
                hash = null;
                return false;
            }
            hash = value.Substring(split + 1);
            return true;
        }

        internal static void Put(string path, string scope, string stamp, string hash)
        {
            var key = PREFIX + scope + ":" + Path.GetFullPath(path);
            var value = stamp + "|" + hash;
            _memory[key] = value;
            SessionState.SetString(key, value);
        }

        /// <summary>SHA-256 of the whole file, reusing the last result while the file is unchanged.</summary>
        internal static string Hash(string path)
        {
            var stamp = StampOf(path);
            if (TryGet(path, "file", stamp, out var cached)) return cached;
            var hash = WorldPipelineCheckpoints.HashFile(path);
            Put(path, "file", stamp, hash);
            return hash;
        }
    }
}
