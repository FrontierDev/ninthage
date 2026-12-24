using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    internal sealed class WorldPipelineCheckpoints : IDisposable
    {
        internal const int ALIGN = 0, COAST = 1, DEQUANT = 2,
            RECONSTRUCT = 3, RESAMPLE = 4, LANDFORMS = 5,
            HYDROLOGY = 6, INVENTORY = 7, TREATMENTS = 8,
            LOCAL_CONDITIONING = 9, RUNOFF = 10;
        internal enum DerivedStage { Valleys, Morphology, Coastal, Contours, Expansion, Terraces }
        private static readonly string[] DERIVED_FILES =
        {
            "derived-valleys.bin", "derived-morphology.bin", "derived-coastal.bin",
            "derived-contours.bin", "derived-expansion.bin", "derived-terraces.bin"
        };
        private static readonly int[] DERIVED_VERSIONS = { 1, 7, 4, 4, 6, 10 };
        private const long MAX_DERIVED_BYTES = 16L * 1024L * 1024L * 1024L;
        private const long DERIVED_FREE_SPACE_RESERVE = 1024L * 1024L * 1024L;
        private const int FORMAT = 2;
        private const int REFINEMENT_VERSION = 5;
        private const string REFINEMENT_POINTER = "refinement.bin";
        private const int EDEN_VERSION = 37;
        private const string EDEN_POINTER = "eden.bin";
        // Increment the affected stage if its algorithm, record layout or
        // interpretation of its upstream result changes.
        // Slot 5 versions 1–3 were retired summit records; 4 is drainage.
        private static readonly int[] VERSIONS = { 1, 8, 1, 1, 6, 3, 5, 1, 2, 1, 1 };
        private const int MAX_FILES = 1000000;
        private readonly string _root;
        private readonly FileStream _lease;
        private List<Entry> _entries = new();
        private int _prefix;
        private bool _indexValid = true;
        private bool _refinementTransactionActive;
        private bool _edenTransactionActive;
        internal long RefinementAvailableBytes => new DriveInfo(Path.GetPathRoot(_root)).AvailableFreeSpace;
        internal static long RefinementMaxFiles => MAX_FILES;
        internal string Warning { get; private set; }
        internal string AlignmentKey => _prefix > 0 ? _entries[0].ID : "";
        internal string LastTerrainKey => _prefix > 0 ? _entries[Math.Min(_prefix - 1, LOCAL_CONDITIONING)].ID : "";
        internal string LastKey => _prefix > 0 ? _entries[_prefix - 1].ID : "";
        internal string RetiredFeatureKey { get; private set; }
        internal int Count => _prefix;

        private sealed class Entry
        {
            internal string ID, Digest;
            internal int Version;
        }

        internal static string HashFile(string path)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        internal static string HashText(string text)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text)))
                .Replace("-", "").ToLowerInvariant();
        }

        internal WorldPipelineCheckpoints(string sourceDirectory, string maskName)
        {
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Checkpoint storage requires little-endian.");
            var key = HashText(FileHashCache.Hash(Path.Combine(sourceDirectory, "world.json")) + ":"
                + FileHashCache.Hash(Path.Combine(sourceDirectory, "heightmap.f32")) + ":"
                + FileHashCache.Hash(Path.Combine(sourceDirectory, maskName)));
            _root = Path.GetFullPath(Path.Combine("Library", "WorldEditorV2", "Checkpoints", key));
            Directory.CreateDirectory(_root);
            _lease = new FileStream(Path.Combine(_root, "writer.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            CleanupDerivedScratch();
            try
            {
                var index = Path.Combine(_root, "index.bin");
                if (!File.Exists(index)) return;
                var migrate = false;
                ReadFile(index, reader =>
                {
                    var format = reader.ReadInt32();
                    if (format != 1 && format != FORMAT) throw new InvalidDataException("Checkpoint index format changed.");
                    migrate = format == 1;
                    var count = reader.ReadInt32();
                    if (count < 0 || count > VERSIONS.Length)
                        throw new InvalidDataException("Invalid checkpoint count.");
                    for (var i = 0; i < count; i++)
                    {
                        var id = reader.ReadString(); var version = reader.ReadInt32(); var digest = reader.ReadString();
                        if (!Guid.TryParseExact(id, "N", out _) || digest.Length != 64)
                            throw new InvalidDataException("Invalid checkpoint identity.");
                        if (migrate && i >= LANDFORMS)
                        {
                            if (i == LANDFORMS && version >= 1 && version <= 3) RetiredFeatureKey = id;
                            continue;
                        }
                        if (i == HYDROLOGY && version >= 1 && version <= 3)
                        {
                            RetiredFeatureKey = id;
                            continue;
                        }
                        _entries.Add(new Entry { ID = id, Version = version, Digest = digest });
                    }
                    // FORMAT 1 reserved approval flag: obsolete summit approval.
                    reader.ReadBoolean();
                });
                if (migrate) WriteIndex(_entries);
            }
            catch (Exception exception)
            {
                _entries.Clear(); RetiredFeatureKey = null; _indexValid = false;
                Warning = "Checkpoint index unavailable: " + exception.Message;
                return;
            }

            if (RetiredFeatureKey != null)
            {
                try
                {
                    // Atomically retire the legacy sixth entry before it can
                    // ever be pruned. Preserve all five upstream identities.
                    WriteIndex(_entries);
                }
                catch (Exception exception)
                {
                    // The five retained entries are still readable. Do not
                    // prune any directory until a successful index commit.
                    _indexValid = false;
                    Warning = "Legacy feature checkpoint could not be retired on disk: " + exception.Message;
                }
            }
        }

        private string StagePath(int stage, string id) => Path.Combine(_root, $"s{stage}_{id}");

        internal sealed class DerivedScratch : IDisposable
        {
            private bool _disposed;
            internal string DirectoryPath { get; }

            private DerivedScratch(WorldPipelineCheckpoints owner)
            {
                var parent = Path.Combine(owner._root, "derived-scratch");
                Directory.CreateDirectory(parent);
                if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Derived scratch directory cannot be a reparse point.");
                string path;
                do { path = Path.Combine(parent, "d_" + Guid.NewGuid().ToString("N")); }
                while (Directory.Exists(path) || File.Exists(path));
                Directory.CreateDirectory(path);
                DirectoryPath = path;
            }

            internal static DerivedScratch Create(WorldPipelineCheckpoints owner) => new(owner);

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                DeleteDerivedScratch(DirectoryPath);
            }
        }

        internal DerivedScratch BeginDerivedScratch() => DerivedScratch.Create(this);

        private static void DeleteDerivedScratch(string path)
        {
            try
            {
                var parent = Path.GetDirectoryName(path);
                if (!Directory.Exists(parent) || !Directory.Exists(path)) return;
                if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0
                    || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
                DeleteOwnedDirectory(path);
            }
            catch (Exception exception) { Debug.LogWarning("Terrain checkpoint cleanup: " + exception.Message); }
        }

        private void CleanupDerivedScratch()
        {
            var parent = Path.Combine(_root, "derived-scratch");
            try
            {
                if (!Directory.Exists(parent) || (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0) return;
                foreach (var path in Directory.GetDirectories(parent))
                {
                    var name = Path.GetFileName(path);
                    if (name.Length != 34 || !name.StartsWith("d_", StringComparison.Ordinal)
                        || !Guid.TryParseExact(name.Substring(2), "N", out _)) continue;
                    DeleteDerivedScratch(path);
                }
            }
            catch (Exception exception) { Debug.LogWarning("Terrain checkpoint cleanup: " + exception.Message); }
        }

        internal static void ReadFile(string path, Action<BinaryReader> read)
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            read(reader);
            if (reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException("Unexpected trailing checkpoint data.");
        }

        internal static void WriteFile(string path, Action<BinaryWriter> write)
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new BinaryWriter(stream);
            write(writer); writer.Flush(); stream.Flush(true);
        }

        private void ReplaceFile(string name, Action<BinaryWriter> write)
        {
            var target = Path.Combine(_root, name);
            var temp = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                WriteFile(temp, write);
                if (File.Exists(target)) File.Replace(temp, target, null);
                else File.Move(temp, target);
            }
            finally
            {
                if (File.Exists(temp))
                    try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private static string TransferDerived(Stream source, Stream destination, string message)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536];
            var start = source.Position;
            var length = source.Length - start;
            int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
            {
                Progress(message, (int)((source.Position - start) * 1000L / Math.Max(1L, length)), 1000);
                hash.AppendData(buffer, 0, count);
                destination?.Write(buffer, 0, count);
            }
            return BitConverter.ToString(hash.GetHashAndReset()).Replace("-", "").ToLowerInvariant();
        }

        internal string SaveDerived(DerivedStage stage, string parentKey, long maximumBytes,
            Action<BinaryWriter> write)
        {
            if (_prefix <= LOCAL_CONDITIONING)
                throw new InvalidOperationException("Conditioning not committed.");
            if (string.IsNullOrEmpty(parentKey))
                throw new ArgumentException("Derived checkpoint parent is required.", nameof(parentKey));

            var admittedBytes = Math.Min(maximumBytes, MAX_DERIVED_BYTES);
            var requiredFreeBytes = checked(admittedBytes + DERIVED_FREE_SPACE_RESERVE);
            if (RefinementAvailableBytes < requiredFreeBytes)
                throw new IOException("Insufficient disk space for derived checkpoint.");

            var id = Guid.NewGuid().ToString("N");
            var slot = (int)stage;
            var temp = Path.Combine(_root, id + ".derived.tmp");
            var target = Path.Combine(_root, DERIVED_FILES[slot]);
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew,
                           FileAccess.ReadWrite, FileShare.None))
                using (var writer = new BinaryWriter(stream))
                {
                    writer.Write(DERIVED_VERSIONS[slot]);
                    writer.Write(parentKey);
                    writer.Write(id);
                    var lengthPosition = stream.Position;
                    writer.Write(0L);
                    writer.Write(new string('0', 64));
                    writer.Flush();
                    var payloadPosition = stream.Position;

                    write(writer);
                    writer.Flush();
                    stream.Flush(true);

                    var length = stream.Length - payloadPosition;
                    if (length > MAX_DERIVED_BYTES || length > maximumBytes)
                        throw new InvalidDataException("Derived checkpoint exceeds admitted payload size.");

                    stream.Position = payloadPosition;
                    var hash = TransferDerived(stream, null, "Hash derived checkpoint");

                    stream.Position = lengthPosition;
                    writer.Write(length);
                    writer.Write(hash);
                    writer.Flush();
                    stream.Flush(true);
                }

                if (File.Exists(target)) File.Replace(temp, target, null);
                else File.Move(temp, target);
                return id;
            }
            finally
            {
                if (File.Exists(temp))
                    try { File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
            }
        }

        internal string ReadDerived(DerivedStage stage, string parentKey, long maximumBytes, Action<BinaryReader> read)
        {
            if (_prefix <= LOCAL_CONDITIONING) return null;
            if (string.IsNullOrEmpty(parentKey)) throw new ArgumentException("Derived checkpoint parent is required.", nameof(parentKey));
            var slot = (int)stage;
            var path = Path.Combine(_root, DERIVED_FILES[slot]);
            if (!File.Exists(path)) return null;
            string id = null;
            ReadFile(path, reader =>
            {
                var version = reader.ReadInt32();
                var parent = ReadDerivedHeaderString(reader, 256);
                var candidate = ReadDerivedHeaderString(reader, 32);
                var length = reader.ReadInt64();
                var expected = ReadDerivedHeaderString(reader, 64);
                var start = reader.BaseStream.Position;
                if (version != DERIVED_VERSIONS[slot] || parent != parentKey)
                {
                    reader.BaseStream.Position = reader.BaseStream.Length;
                    return;
                }
                if (!Guid.TryParseExact(candidate, "N", out _) || expected.Length != 64
                    || length < 0 || length > MAX_DERIVED_BYTES || length > maximumBytes
                    || length != reader.BaseStream.Length - start)
                    throw new InvalidDataException("Invalid derived checkpoint header.");
                var stamp = FileHashCache.StampOf(path);
                if (!FileHashCache.TryGet(path, "payload", stamp, out var hash))
                {
                    hash = TransferDerived(reader.BaseStream, null, "Verify derived checkpoint");
                    FileHashCache.Put(path, "payload", stamp, hash);
                }
                if (!string.Equals(expected, hash, StringComparison.Ordinal))
                    throw new InvalidDataException("Derived checkpoint checksum mismatch.");
                reader.BaseStream.Position = start;
                read(reader);
                id = candidate;
            });
            return id;
        }

        internal static string ReadDerivedHeaderString(BinaryReader reader, int maximumBytes)
        {
            uint length = 0;
            for (var shift = 0; shift < 35; shift += 7)
            {
                var value = reader.ReadByte();
                if (shift == 28 && (value & 0xf0) != 0)
                    throw new InvalidDataException("Invalid derived checkpoint string length.");
                length |= (uint)(value & 0x7f) << shift;
                if ((value & 0x80) != 0) continue;
                if (length > maximumBytes) throw new InvalidDataException("Derived checkpoint header is too large.");
                var bytes = reader.ReadBytes((int)length);
                if (bytes.Length != length) throw new EndOfStreamException();
                return System.Text.Encoding.UTF8.GetString(bytes);
            }
            throw new InvalidDataException("Invalid derived checkpoint string length.");
        }

        private void WriteIndex(List<Entry> entries)
        {
            ReplaceFile("index.bin", writer =>
            {
                writer.Write(FORMAT); writer.Write(entries.Count);
                foreach (var e in entries) { writer.Write(e.ID); writer.Write(e.Version); writer.Write(e.Digest); }
                writer.Write(false); // FORMAT 1 reserved legacy approval field
            });
        }

        private static void Progress(string message, int index, int count)
        {
            if (EditorUtility.DisplayCancelableProgressBar("Terrain checkpoints", message,
                index / (float)Math.Max(1, count)))
                throw new OperationCanceledException("Checkpoint operation canceled.");
        }

        internal string OpenNext(int stage)
        {
            if (stage != _prefix) throw new InvalidOperationException("Checkpoint restoration order mismatch.");
            if (stage >= _entries.Count) return null;
            var entry = _entries[stage];
            if (entry.Version != VERSIONS[stage])
                throw new InvalidDataException("Checkpoint algorithm or format version changed.");
            var directory = StagePath(stage, entry.ID);
            VerifyDirectory(directory, entry.Digest);
            return directory;
        }

        internal string OpenCoastlinePreferences(out bool hasGeologyHash)
        {
            hasGeologyHash = false;
            if (_prefix != COAST || _entries.Count <= COAST) return null;
            var entry = _entries[COAST];
            if (entry.Version != 4 && entry.Version != 5
                && entry.Version != 6 && entry.Version != 7 && entry.Version != VERSIONS[COAST]) return null;
            var directory = StagePath(COAST, entry.ID);
            VerifyDirectory(directory, entry.Digest);
            hasGeologyHash = entry.Version >= 5;
            return directory;
        }

        private static void VerifyDirectory(string directory, string digest)
        {
            var catalog = Path.Combine(directory, "catalog.bin");
            if (HashFile(catalog) != digest) throw new InvalidDataException("Checkpoint catalog checksum mismatch.");
            ReadFile(catalog, reader =>
            {
                var count = reader.ReadInt32();
                if (count <= 0 || count > MAX_FILES) throw new InvalidDataException("Invalid checkpoint file count.");
                var names = new HashSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < count; i++)
                {
                    var name = reader.ReadString(); var length = reader.ReadInt64(); var hash = reader.ReadString();
                    if (name != Path.GetFileName(name) || name == "." || name == ".." || name == "catalog.bin"
                        || !names.Add(name) || length < 0 || hash.Length != 64)
                        throw new InvalidDataException("Invalid checkpoint catalog entry.");
                    var path = Path.Combine(directory, name);
                    if ((i & 15) == 0) Progress("Verify " + name, i, count);
                    if (!File.Exists(path) || new FileInfo(path).Length != length || FileHashCache.Hash(path) != hash)
                        throw new InvalidDataException("Missing or damaged checkpoint file: " + name);
                }
                if (!names.Contains("state.bin") || Directory.GetFiles(directory).Length != count + 1
                    || Directory.GetDirectories(directory).Length != 0)
                    throw new InvalidDataException("Checkpoint directory does not match catalog.");
            });
        }

        private string DataKey(int stage)
        {
            if (stage >= _prefix) throw new InvalidOperationException("Checkpoint data not accepted.");
            var entry = _entries[stage];
            var text = new System.Text.StringBuilder();
            text.Append(entry.Version).Append(':');
            var catalog = Path.Combine(StagePath(stage, entry.ID), "catalog.bin");
            if (HashFile(catalog) != entry.Digest) throw new InvalidDataException("Checkpoint catalog changed.");
            ReadFile(catalog, reader =>
            {
                var count = reader.ReadInt32();
                for (var i = 0; i < count; i++)
                {
                    var name = reader.ReadString(); var length = reader.ReadInt64(); var hash = reader.ReadString();
                    if (name != "state.bin") text.Append(name).Append(':').Append(length).Append(':').Append(hash).Append(';');
                }
            });
            return HashText(text.ToString());
        }

        internal string TreatmentIdentity(ResampledHeightfields grid)
            => HashText($"{Path.GetFileName(_root)}:{grid.Width}:{grid.Depth}:{grid.Spacing}:"
                + DataKey(RESAMPLE) + ":" + DataKey(LANDFORMS) + ":" + DataKey(HYDROLOGY));

        internal void Accept(int stage)
        {
            if (stage != _prefix || stage >= _entries.Count)
                throw new InvalidOperationException("Checkpoint restoration order mismatch.");
            _prefix++;
        }

        internal sealed class Transaction : IDisposable
        {
            private readonly WorldPipelineCheckpoints _owner;
            internal readonly int Stage;
            internal readonly string ID;
            internal string DirectoryPath { get; }
            private bool _committed;

            internal Transaction(WorldPipelineCheckpoints owner, int stage)
            {
                _owner = owner; Stage = stage; ID = Guid.NewGuid().ToString("N");
                DirectoryPath = owner.StagePath(stage, ID);
                Directory.CreateDirectory(DirectoryPath);
            }

            internal void Commit(Action<BinaryWriter> write)
            {
                if (_committed) throw new InvalidOperationException("Checkpoint already committed.");
                try
                {
                    WriteFile(Path.Combine(DirectoryPath, "state.bin"), write);
                    _owner.Commit(this);
                    _committed = true;
                }
                finally { EditorUtility.ClearProgressBar(); }
            }

            public void Dispose()
            {
                if (!_committed) DeleteOwnedDirectory(DirectoryPath);
            }
        }

        internal Transaction Begin(int stage)
        {
            if (stage < 0 || stage >= VERSIONS.Length || stage > _prefix)
                throw new InvalidOperationException("Checkpoint upstream has not been restored or committed.");
            return new Transaction(this, stage);
        }

        internal void Save(int stage, Action<BinaryWriter> write)
        {
            using var transaction = Begin(stage);
            transaction.Commit(write);
        }

        private void Commit(Transaction transaction)
        {
            var digest = SealDirectory(transaction.DirectoryPath);
            var next = _entries.GetRange(0, transaction.Stage);
            next.Add(new Entry { ID = transaction.ID, Version = VERSIONS[transaction.Stage], Digest = digest });
            WriteIndex(next);
            _entries = next; _prefix = next.Count; _indexValid = true; Warning = null; RetiredFeatureKey = null;
        }

        private static string SealDirectory(string directory, Action checkMemory = null)
        {
            var files = Directory.GetFiles(directory);
            Array.Sort(files, StringComparer.Ordinal);
            if (files.Length == 0 || files.Length > MAX_FILES || !File.Exists(Path.Combine(directory, "state.bin"))
                || Directory.GetDirectories(directory).Length != 0) throw new IOException("Invalid checkpoint directory contents.");
            var catalog = Path.Combine(directory, "catalog.bin");
            WriteFile(catalog, writer =>
            {
                writer.Write(files.Length);
                for (var i = 0; i < files.Length; i++)
                {
                    var path = files[i];
                    if ((i & 15) == 0)
                    {
                        checkMemory?.Invoke();
                        if (checkMemory == null) Progress("Seal " + Path.GetFileName(path), i, files.Length);
                    }
                    writer.Write(Path.GetFileName(path)); writer.Write(new FileInfo(path).Length); writer.Write(FileHashCache.Hash(path));
                }
                checkMemory?.Invoke();
            });
            return HashFile(catalog);
        }

        private static bool ValidID(string id) => id != null && id.Length == 32
            && Guid.TryParseExact(id, "N", out var value) && value.ToString("N") == id;

        private void ValidateRefinementParent(string parent)
        {
            if (parent == null || parent.Length != 65 || parent[32] != ':'
                || !ValidID(parent.Substring(0, 32)) || !ValidID(parent.Substring(33)))
                throw new ArgumentException("Invalid refinement parent identity.", nameof(parent));
            if (_prefix <= LOCAL_CONDITIONING || parent.Substring(0, 32) != LastTerrainKey)
                throw new InvalidOperationException("Refinement parent is not available.");
        }

        private string RefinementPath(string id) => Path.Combine(_root, "r_" + id);

        internal sealed class RefinementTransaction : IDisposable
        {
            private readonly WorldPipelineCheckpoints _owner;
            private readonly string _parent;
            internal readonly string ID;
            internal string DirectoryPath { get; }
            private bool _committed, _disposed;

            internal RefinementTransaction(WorldPipelineCheckpoints owner, string parent)
            {
                _owner = owner; _parent = parent; ID = Guid.NewGuid().ToString("N");
                DirectoryPath = owner.RefinementPath(ID);
                Directory.CreateDirectory(DirectoryPath);
            }

            internal void Commit(Action<BinaryWriter> write)
            {
                if (_disposed || _committed) throw new InvalidOperationException("Refinement transaction is no longer writable.");
                try
                {
                    WriteFile(Path.Combine(DirectoryPath, "state.bin"), write);
                    var digest = SealDirectory(DirectoryPath);
                    _owner.ReplaceFile(REFINEMENT_POINTER, writer =>
                    { writer.Write(REFINEMENT_VERSION); writer.Write(_parent); writer.Write(ID); writer.Write(digest); });
                    _committed = true;
                }
                finally { EditorUtility.ClearProgressBar(); }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true; _owner._refinementTransactionActive = false;
                if (!_committed) DeleteOwnedDirectory(DirectoryPath);
            }
        }

        internal RefinementTransaction BeginRefinement(string parentKey)
        {
            ValidateRefinementParent(parentKey);
            if (_refinementTransactionActive || _edenTransactionActive) throw new InvalidOperationException("A terrain generation transaction is already active.");
            var transaction = new RefinementTransaction(this, parentKey);
            _refinementTransactionActive = true;
            return transaction;
        }

        private bool ReadRefinementPointer(out int version, out string parent, out string id, out string digest)
        {
            var path = Path.Combine(_root, REFINEMENT_POINTER);
            var v = 0; string p = null, i = null, h = null;
            if (!File.Exists(path)) { version = 0; parent = id = digest = null; return false; }
            ReadFile(path, reader =>
            {
                v = reader.ReadInt32(); p = ReadDerivedHeaderString(reader, 65);
                i = ReadDerivedHeaderString(reader, 32); h = ReadDerivedHeaderString(reader, 64);
            });
            if (p == null || p.Length != 65 || p[32] != ':' || !ValidID(p.Substring(0, 32))
                || !ValidID(p.Substring(33)) || !ValidID(i) || h == null || h.Length != 64)
                throw new InvalidDataException("Invalid refinement checkpoint pointer.");
            foreach (var c in h) if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))
                throw new InvalidDataException("Invalid refinement checkpoint digest.");
            version = v; parent = p; id = i; digest = h; return true;
        }

        internal string OpenRefinement(string parentKey, out string generationID)
        {
            ValidateRefinementParent(parentKey); generationID = null;
            if (!ReadRefinementPointer(out var version, out var parent, out var id, out var digest)
                || version != REFINEMENT_VERSION || parent != parentKey) return null;
            var path = RefinementPath(id); VerifyDirectory(path, digest); generationID = id; return path;
        }

        private static bool ValidEdenParent(string parent)
        {
            if (parent == null || parent.Length != 162 || parent[32] != ':' || parent[97] != ':'
                || !ValidID(parent.Substring(0, 32))) return false;
            for (var i = 33; i < parent.Length; i++)
            {
                if (i == 97) continue;
                var c = parent[i];
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) return false;
            }
            return true;
        }
        private void ValidateEdenParent(string parent)
        {
            if (!ValidEdenParent(parent)) throw new ArgumentException("Invalid EDEN parent identity.", nameof(parent));
            if (_prefix <= LOCAL_CONDITIONING || !ReadRefinementPointer(out var version, out _, out var id, out _)
                || version != REFINEMENT_VERSION || id != parent.Substring(0, 32))
                throw new InvalidOperationException("Saved refinement parent is unavailable.");
        }
        private string EdenPath(string id) => Path.Combine(_root, "e_" + id);
        internal sealed class EdenTransaction : IDisposable
        {
            private readonly WorldPipelineCheckpoints _owner;
            private readonly string _parent;
            internal readonly string ID;
            internal string DirectoryPath { get; }
            private bool _committed, _disposed;
            internal EdenTransaction(WorldPipelineCheckpoints owner, string parent)
            {
                _owner = owner; _parent = parent; ID = Guid.NewGuid().ToString("N");
                DirectoryPath = owner.EdenPath(ID); Directory.CreateDirectory(DirectoryPath);
            }
            internal void Commit(Action<BinaryWriter> write, Action checkMemory = null, Action validateInputs = null)
            {
                if (_disposed || _committed) throw new InvalidOperationException("EDEN transaction is no longer writable.");
                try
                {
                    checkMemory?.Invoke(); WriteFile(Path.Combine(DirectoryPath, "state.bin"), write); checkMemory?.Invoke();
                    var digest = SealDirectory(DirectoryPath, checkMemory); checkMemory?.Invoke();
                    _owner.ValidateEdenParent(_parent); validateInputs?.Invoke(); checkMemory?.Invoke();
                    _owner.ReplaceFile(EDEN_POINTER, writer => { writer.Write(EDEN_VERSION); writer.Write(_parent); writer.Write(ID); writer.Write(digest); });
                    _committed = true;
                }
                finally { EditorUtility.ClearProgressBar(); }
            }
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true; _owner._edenTransactionActive = false;
                if (!_committed) DeleteOwnedDirectory(DirectoryPath);
            }
        }
        internal EdenTransaction BeginEden(string parentKey)
        {
            ValidateEdenParent(parentKey);
            if (_edenTransactionActive || _refinementTransactionActive) throw new InvalidOperationException("A terrain generation transaction is already active.");
            var transaction = new EdenTransaction(this, parentKey); _edenTransactionActive = true; return transaction;
        }
        private bool ReadEdenPointer(out int version, out string parent, out string id, out string digest)
        {
            var path = Path.Combine(_root, EDEN_POINTER); var v = 0; string p = null, i = null, h = null;
            if (!File.Exists(path)) { version = 0; parent = id = digest = null; return false; }
            ReadFile(path, reader =>
            {
                v = reader.ReadInt32();
                if (v != 1 && v != 2 && v != 3 && v != 4 && v != 5 && v != 6
                    && v != 7 && v != 8 && v != 9 && v != 10 && v != 11 && v != 12
                    && v != 13 && v != 14 && v != 15 && v != 16 && v != 17
                    && v != 18 && v != 19 && v != 20
                    && v != 21 && v != 22 && v != 23 && v != 24 && v != 25 && v != 26 && v != 27 && v != 28 && v != 29 && v != 30 && v != 31 && v != 32 && v != 33 && v != 34 && v != 35 && v != 36 && v != EDEN_VERSION)
                    throw new InvalidDataException("Unsupported EDEN pointer version.");
                p = ReadDerivedHeaderString(reader, v == 1 ? 32 : 162);
                i = ReadDerivedHeaderString(reader, 32); h = ReadDerivedHeaderString(reader, 64);
            });
            if (!(v == 1 ? ValidID(p) : ValidEdenParent(p)) || !ValidID(i) || h == null || h.Length != 64)
                throw new InvalidDataException("Invalid EDEN checkpoint pointer.");
            foreach (var c in h) if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) throw new InvalidDataException("Invalid EDEN checkpoint digest.");
            version = v; parent = p; id = i; digest = h; return true;
        }
        internal string OpenEden(string parentKey, out string generationID)
        {
            ValidateEdenParent(parentKey); generationID = null;
            if (!ReadEdenPointer(out var version, out var parent, out var id, out var digest) || version != EDEN_VERSION || parent != parentKey) return null;
            var path = EdenPath(id); VerifyDirectory(path, digest); generationID = id; return path;
        }

        internal void SaveView(Action<BinaryWriter> write) => ReplaceFile("view.bin", write);
        internal void ReadView(Action<BinaryReader> read)
        {
            var path = Path.Combine(_root, "view.bin");
            if (File.Exists(path)) ReadFile(path, read);
        }

        private static void DeleteOwnedDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (Exception exception) { Debug.LogWarning("Could not remove terrain checkpoint: " + exception.Message); }
        }

        internal void Prune()
        {
            if (!_indexValid) return;
            try
            {
                var keep = new HashSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < _entries.Count; i++) keep.Add(StagePath(i, _entries[i].ID));
                var keepRefinement = (string)null; var pruneRefinement = !_refinementTransactionActive;
                var keepEden = (string)null; var pruneEden = !_edenTransactionActive;
                if (pruneEden)
                {
                    try
                    {
                        if (ReadEdenPointer(out _, out _, out var id, out _))
                        {
                            keepEden = EdenPath(id);
                        }
                    }
                    catch (Exception e) { pruneEden = false; Debug.LogWarning("EDEN checkpoint cleanup skipped: " + e.Message); }
                }
                if (pruneRefinement)
                {
                    try
                    {
                        if (ReadRefinementPointer(out var version, out _, out var id, out _))
                        {
                            if (version != REFINEMENT_VERSION) throw new InvalidDataException("Unsupported refinement pointer version.");
                            keepRefinement = RefinementPath(id);
                        }
                    }
                    catch (Exception exception) { pruneRefinement = false; Debug.LogWarning("Refinement checkpoint cleanup skipped: " + exception.Message); }
                }
                foreach (var path in Directory.GetDirectories(_root))
                {
                    var name = Path.GetFileName(path);
                    if (pruneEden && name.Length == 34 && name.StartsWith("e_", StringComparison.Ordinal)
                        && ValidID(name.Substring(2)) && path != keepEden && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                    { DeleteOwnedDirectory(path); continue; }
                    if (pruneRefinement && name.Length == 34 && name.StartsWith("r_", StringComparison.Ordinal)
                        && ValidID(name.Substring(2)) && path != keepRefinement
                        && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                    { DeleteOwnedDirectory(path); continue; }
                    if (!name.StartsWith("s", StringComparison.Ordinal)
                        || keep.Contains(path)
                        || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        continue;
                    var underscore = name.IndexOf('_', 1);
                    if (underscore < 2
                        || !int.TryParse(name.Substring(1, underscore - 1),
                            out var stage)
                        || stage < 0 || stage >= VERSIONS.Length
                        || !Guid.TryParseExact(name.Substring(underscore + 1),
                            "N", out _))
                        continue;
                    DeleteOwnedDirectory(path);
                }
            }
            catch (Exception exception) { Debug.LogWarning("Terrain checkpoint cleanup: " + exception.Message); }
        }

        public void Dispose() => _lease.Dispose();

        internal static void WritePlane<T>(BinaryWriter writer, T[] values) where T : unmanaged
        {
            var length = Buffer.ByteLength(values);
            writer.Write(values.Length);
            var buffer = new byte[65536];
            for (var offset = 0; offset < length;)
            {
                Progress("Write derived checkpoint plane", offset, length);
                var count = Math.Min(buffer.Length, length - offset);
                Buffer.BlockCopy(values, offset, buffer, 0, count);
                writer.Write(buffer, 0, count);
                offset += count;
            }
        }

        internal static void WritePlane<T>(BinaryWriter writer, WorldDerivedPlaneStore.Plane<T> plane) where T : unmanaged
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (plane == null) throw new ArgumentNullException(nameof(plane));
            writer.Write(plane.Length);
            var buffer = new byte[65536];
            var length = plane.PayloadBytes;
            for (long offset = 0; offset < length;)
            {
                Progress("Write derived checkpoint plane", (int)(checked(offset * 1000L) / length), 1000);
                var count = (int)Math.Min(buffer.Length, length - offset);
                plane.ReadBytes(offset, buffer, 0, count);
                writer.Write(buffer, 0, count);
                offset = checked(offset + count);
            }
        }

        internal static void ReadPlane<T>(BinaryReader reader, T[] values) where T : unmanaged
        {
            if (reader.ReadInt32() != values.Length) throw new InvalidDataException("Invalid derived checkpoint plane length.");
            ReadPlaneContents(reader, values);
        }

        internal static void ReadPlane<T>(BinaryReader reader, WorldDerivedPlaneStore.Plane<T> plane) where T : unmanaged
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            if (plane == null) throw new ArgumentNullException(nameof(plane));
            if (reader.ReadInt32() != plane.Length) throw new InvalidDataException("Invalid derived checkpoint plane length.");
            var buffer = new byte[65536];
            var length = plane.PayloadBytes;
            for (long offset = 0; offset < length;)
            {
                Progress("Read derived checkpoint plane", (int)(checked(offset * 1000L) / length), 1000);
                var count = (int)Math.Min(buffer.Length, length - offset);
                for (var read = 0; read < count;)
                {
                    var step = reader.Read(buffer, read, count - read);
                    if (step == 0) throw new EndOfStreamException();
                    read += step;
                }
                plane.WriteBytes(offset, buffer, 0, count);
                offset = checked(offset + count);
            }
        }

        private static void ReadPlaneContents<T>(BinaryReader reader, T[] values) where T : unmanaged
        {
            var length = Buffer.ByteLength(values);
            var buffer = new byte[65536];
            for (var offset = 0; offset < length;)
            {
                Progress("Read derived checkpoint plane", offset, length);
                var count = Math.Min(buffer.Length, length - offset);
                for (var read = 0; read < count;)
                {
                    var step = reader.Read(buffer, read, count - read);
                    if (step == 0) throw new EndOfStreamException();
                    read += step;
                }
                Buffer.BlockCopy(buffer, 0, values, offset, count);
                offset += count;
            }
        }

        internal static T[] ReadNewPlane<T>(BinaryReader reader, int expected) where T : unmanaged
        {
            if (reader.ReadInt32() != expected) throw new InvalidDataException("Invalid derived checkpoint plane length.");
            var values = new T[expected];
            ReadPlaneContents(reader, values);
            return values;
        }

        internal static void WritePreviews(BinaryWriter writer, Color32[][] pixels, int width, int depth)
        {
            var count = checked(width * depth);
            writer.Write(width); writer.Write(depth); writer.Write(pixels.Length);
            var buffer = new byte[65536];
            foreach (var plane in pixels)
            {
                if (plane.Length != count) throw new InvalidDataException("Invalid derived preview length.");
                writer.Write(count);
                for (var offset = 0; offset < count;)
                {
                    Progress("Write derived preview", offset, count);
                    var batch = Math.Min(buffer.Length / 4, count - offset);
                    for (var i = 0; i < batch; i++)
                    {
                        var colour = plane[offset + i];
                        buffer[4 * i] = colour.r; buffer[4 * i + 1] = colour.g;
                        buffer[4 * i + 2] = colour.b; buffer[4 * i + 3] = colour.a;
                    }
                    writer.Write(buffer, 0, batch * 4);
                    offset += batch;
                }
            }
        }

        internal static Color32[][] ReadPreviews(BinaryReader reader, int width, int depth, int views)
        {
            if (reader.ReadInt32() != width || reader.ReadInt32() != depth || reader.ReadInt32() != views)
                throw new InvalidDataException("Invalid derived preview dimensions.");
            var count = checked(width * depth);
            var pixels = new Color32[views][];
            var buffer = new byte[65536];
            for (var v = 0; v < views; v++)
            {
                if (reader.ReadInt32() != count) throw new InvalidDataException("Invalid derived preview length.");
                var plane = pixels[v] = new Color32[count];
                for (var offset = 0; offset < count;)
                {
                    Progress("Read derived preview", offset, count);
                    var batch = Math.Min(buffer.Length / 4, count - offset);
                    var bytes = batch * 4;
                    for (var read = 0; read < bytes;)
                    {
                        var step = reader.Read(buffer, read, bytes - read);
                        if (step == 0) throw new EndOfStreamException();
                        read += step;
                    }
                    for (var i = 0; i < batch; i++)
                        plane[offset + i] = new Color32(buffer[4 * i], buffer[4 * i + 1], buffer[4 * i + 2], buffer[4 * i + 3]);
                    offset += batch;
                }
            }
            return pixels;
        }

        internal static void WriteFloats(BinaryWriter writer, float[] values)
        {
            var buffer = new byte[65536];
            var length = checked(values.Length * sizeof(float));
            for (var offset = 0; offset < length;)
            {
                var count = Math.Min(buffer.Length, length - offset);
                Buffer.BlockCopy(values, offset, buffer, 0, count);
                writer.Write(buffer, 0, count); offset += count;
            }
        }

        internal static float[] ReadFloats(BinaryReader reader, int count)
        {
            if (count < 0 || count > 16777216) throw new InvalidDataException("Invalid native/preview sample count.");
            var values = new float[count]; var buffer = new byte[65536];
            var length = checked(count * sizeof(float));
            for (var offset = 0; offset < length;)
            {
                var n = Math.Min(buffer.Length, length - offset);
                for (var read = 0; read < n;)
                {
                    var step = reader.Read(buffer, read, n - read);
                    if (step == 0) throw new EndOfStreamException();
                    read += step;
                }
                Buffer.BlockCopy(buffer, 0, values, offset, n); offset += n;
            }
            return values;
        }

        internal static byte[] ReadBytes(BinaryReader reader, int count)
        {
            if (count < 0 || count > 83886080) throw new InvalidDataException("Invalid byte plane size.");
            var values = reader.ReadBytes(count);
            if (values.Length != count) throw new EndOfStreamException();
            return values;
        }
    }
}
