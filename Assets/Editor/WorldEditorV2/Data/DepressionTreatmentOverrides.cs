using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal enum DepressionTreatmentIntent { Automatic, Lake, DryBasin, Drain, Correct }

    /// <summary>Durable authored intent, independent of numerical checkpoints.</summary>
    internal sealed class DepressionTreatmentOverrides
    {
        private const long MAX_BYTES = 64L * 1024L * 1024L;
        [Serializable]
        private struct Record
        {
            public int id;
            public DepressionTreatmentIntent intent;
        }
        [Serializable]
        private sealed class Payload
        {
            public int schema;
            public string identity;
            public long revision;
            public Record[] records;
        }

        private readonly string _path;
        private readonly int _count;
        private SortedDictionary<int, DepressionTreatmentIntent> _values = new();
        private string _savedText;
        internal string Identity { get; }
        internal string ContentKey { get; private set; }
        internal long Revision { get; private set; }
        internal int Count => _values.Count;
        internal string PathOnDisk => _path;

        private DepressionTreatmentOverrides(string identity, int count)
        {
            Identity = identity;
            _count = count;
            _path = Path.GetFullPath(Path.Combine("WorldAuthoring", "DepressionTreatments", identity + ".json"));
            ContentKey = WorldPipelineCheckpoints.HashText("");
        }

        internal static DepressionTreatmentOverrides Open(string identity, int count)
        {
            var result = new DepressionTreatmentOverrides(identity, count);
            if (!File.Exists(result._path)) return result;
            if (new FileInfo(result._path).Length > MAX_BYTES)
                throw new InvalidDataException("Treatment override document exceeds size limit.");
            var text = File.ReadAllText(result._path);
            var p = JsonUtility.FromJson<Payload>(text);
            if (p == null || p.schema != 1 || p.identity != identity || p.revision < 1
                || p.records == null || p.records.Length > count)
                throw new InvalidDataException("Invalid treatment override document.");
            foreach (var record in p.records)
            {
                if (record.id < 1 || record.id > count || (uint)record.intent == 0
                    || (uint)record.intent > (uint)DepressionTreatmentIntent.Correct
                    || result._values.ContainsKey(record.id))
                    throw new InvalidDataException("Invalid or duplicate treatment override.");
                result._values.Add(record.id, record.intent);
            }
            result.Revision = p.revision;
            result._savedText = text;
            result.ContentKey = WorldPipelineCheckpoints.HashText(text);
            return result;
        }

        internal DepressionTreatmentIntent Get(int id)
            => _values.TryGetValue(id, out var intent) ? intent : DepressionTreatmentIntent.Automatic;

        internal void EnsureUnchanged()
        {
            var exists = File.Exists(_path);
            if (exists != (_savedText != null) || exists && (new FileInfo(_path).Length > MAX_BYTES
                || File.ReadAllText(_path) != _savedText))
                throw new IOException("Treatment overrides changed on disk. Reopen the world.");
        }

        internal void Set(int id, DepressionTreatmentIntent intent)
        {
            if (id < 1 || id > _count || (uint)intent > (uint)DepressionTreatmentIntent.Correct)
                throw new ArgumentOutOfRangeException(nameof(id));
            if (Get(id) == intent) return;
            var next = new SortedDictionary<int, DepressionTreatmentIntent>(_values);
            if (intent == DepressionTreatmentIntent.Automatic) next.Remove(id);
            else next[id] = intent;
            var records = new Record[next.Count];
            var i = 0;
            foreach (var pair in next) records[i++] = new Record { id = pair.Key, intent = pair.Value };
            var revision = checked(Revision + 1);
            var text = JsonUtility.ToJson(new Payload
            {
                schema = 1, identity = Identity, revision = revision, records = records
            }, true);
            var bytes = Encoding.UTF8.GetBytes(text);
            if (bytes.LongLength > MAX_BYTES) throw new InvalidDataException("Treatment overrides exceed size limit.");
            var key = WorldPipelineCheckpoints.HashText(text);
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                EnsureUnchanged();
                if (_savedText == null) File.Move(temp, _path);
                else File.Replace(temp, _path, null);
                _values = next;
                Revision = revision;
                _savedText = text;
                ContentKey = key;
            }
            finally
            {
                if (File.Exists(temp))
                    try { File.Delete(temp); }
                    catch (IOException e) { Debug.LogWarning(e.Message); }
                    catch (UnauthorizedAccessException e) { Debug.LogWarning(e.Message); }
            }
        }
    }
}
