using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Defines spatial geometry without assigning generation semantics.</summary>
    public enum TerrainFeatureGeometry { Point = 0, Path = 1, Polygon = 2 }

    /// <summary>Authored hydrological intent, never an applied result.</summary>
    public enum HydrologicalFeatureKind
    {
        None = 0, RiverSource = 1, RiverConfluence = 2, RiverMouth = 3,
        RiverCorridor = 4, Lake = 5, LakeOutlet = 6, ClosedBasin = 7, DrainageBreach = 8
    }

    public static class HydrologicalFeatureRules
    {
        public static string Name(HydrologicalFeatureKind kind) => kind switch
        {
            HydrologicalFeatureKind.None => "Generic",
            HydrologicalFeatureKind.RiverSource => "River source",
            HydrologicalFeatureKind.RiverConfluence => "River confluence",
            HydrologicalFeatureKind.RiverMouth => "River mouth",
            HydrologicalFeatureKind.RiverCorridor => "River corridor",
            HydrologicalFeatureKind.Lake => "Lake",
            HydrologicalFeatureKind.LakeOutlet => "Lake outlet",
            HydrologicalFeatureKind.ClosedBasin => "Closed basin",
            HydrologicalFeatureKind.DrainageBreach => "Drainage breach",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        public static TerrainFeatureGeometry Geometry(HydrologicalFeatureKind kind) => kind switch
        {
            HydrologicalFeatureKind.RiverSource or HydrologicalFeatureKind.RiverConfluence
                or HydrologicalFeatureKind.RiverMouth or HydrologicalFeatureKind.LakeOutlet
                or HydrologicalFeatureKind.DrainageBreach => TerrainFeatureGeometry.Point,
            HydrologicalFeatureKind.RiverCorridor => TerrainFeatureGeometry.Path,
            HydrologicalFeatureKind.Lake or HydrologicalFeatureKind.ClosedBasin => TerrainFeatureGeometry.Polygon,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        public static bool IsUpstreamNode(HydrologicalFeatureKind kind)
            => kind == HydrologicalFeatureKind.RiverSource || kind == HydrologicalFeatureKind.RiverConfluence
                || kind == HydrologicalFeatureKind.LakeOutlet;

        public static bool IsDownstreamNode(HydrologicalFeatureKind kind)
            => kind == HydrologicalFeatureKind.RiverConfluence || kind == HydrologicalFeatureKind.RiverMouth
                || kind == HydrologicalFeatureKind.Lake;
    }

    /// <summary>Stores an absolute world-space position in metres.</summary>
    [Serializable]
    public struct TerrainFeaturePosition
    {
        [SerializeField] private double _x;
        [SerializeField] private double _z;

        public double X => _x;
        public double Z => _z;

        public TerrainFeaturePosition(double x, double z)
        {
            _x = x;
            _z = z;
        }
    }

    /// <summary>Stores one immutable authored spatial definition.</summary>
    [Serializable]
    public sealed class TerrainFeatureDefinition
    {
        [SerializeField] private string _id;
        [SerializeField] private string _name;
        [SerializeField] private TerrainFeatureGeometry _geometry;
        [SerializeField] private TerrainFeaturePosition[] _vertices;
        [SerializeField] private HydrologicalFeatureKind _hydrologyKind;
        [SerializeField] private string _upstreamID, _downstreamID, _lakeID;

        public string ID => _id;
        public string Name => _name;
        public TerrainFeatureGeometry Geometry => _geometry;
        public HydrologicalFeatureKind HydrologyKind => _hydrologyKind;
        public string UpstreamID => _upstreamID ?? "";
        public string DownstreamID => _downstreamID ?? "";
        public string LakeID => _lakeID ?? "";
        public int VertexCount => _vertices.Length;
        public TerrainFeaturePosition GetVertex(int index) => _vertices[index];

        internal TerrainFeatureDefinition(string id, string name, TerrainFeatureGeometry geometry,
            TerrainFeaturePosition[] vertices, HydrologicalFeatureKind hydrologyKind = HydrologicalFeatureKind.None,
            string upstreamID = "", string downstreamID = "", string lakeID = "")
        {
            _id = id;
            _name = name;
            _geometry = geometry;
            _vertices = (TerrainFeaturePosition[])vertices.Clone();
            _hydrologyKind = hydrologyKind;
            _upstreamID = upstreamID ?? "";
            _downstreamID = downstreamID ?? "";
            _lakeID = lakeID ?? "";
        }

        internal TerrainFeatureDefinition WithoutHydrology()
            => new TerrainFeatureDefinition(ID, Name, Geometry, _vertices);

        internal bool HasVertices => _vertices != null;
    }

    /// <summary>Owns the persisted feature definitions for one imported elevation source.</summary>
    public sealed class TerrainFeatureDocument
    {
        private const int SCHEMA = 4;
        public const int MAX_FEATURES = 4096;
        public const int MAX_VERTICES = 256;
        private const long MAX_FILE_BYTES = 64L * 1024L * 1024L;
        private readonly WorldAuthoringDefinition _source;
        private readonly string _path;
        private readonly string _sourceID;
        private TerrainFeatureDefinition[] _features;
        private long _revision;
        private string _savedText;
        private int _legacySchema;
        public int ConvertedLegacyPoints { get; private set; }
        internal string ContentKey { get; private set; }

        [Serializable]
        private sealed class Payload
        {
            public int schema;
            public string sourceID;
            public long revision;
            public TerrainFeatureDefinition[] features;
        }

        // Only used to interpret legacy schema 1/2 records on load.
        // Old summit kind 1 is never a hydrological feature.
        [Serializable]
        private sealed class LegacyFeature
        {
            public int _kind;
        }

        [Serializable]
        private sealed class LegacyPayload
        {
            public LegacyFeature[] features;
        }

        public long Revision => _revision;
        public int Count => _features.Length;
        public string PathOnDisk => _path;
        public TerrainFeatureDefinition GetFeature(int index) => _features[index];

        private TerrainFeatureDocument(WorldAuthoringDefinition source, string sourceID, string path,
            TerrainFeatureDefinition[] features, long revision, string savedText)
        {
            _source = source;
            _sourceID = sourceID;
            _path = path;
            _features = features;
            _revision = revision;
            _savedText = savedText;
            ContentKey = WorldPipelineCheckpoints.HashText(savedText ?? "");
        }

        private static string Hash(string path)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>Loads a source-associated document, or an empty unsaved document.</summary>
        public static TerrainFeatureDocument Open(WorldAuthoringDefinition source, string heightmapPath)
        {
            var definitionPath = Path.Combine(Path.GetDirectoryName(heightmapPath), "world.json");
            var sourceID = Hash(definitionPath) + "-" + Hash(heightmapPath);
            var root = Path.GetFullPath("WorldAuthoring/TerrainFeatures");
            var path = Path.Combine(root, sourceID + ".json");
            if (!File.Exists(path))
                return new TerrainFeatureDocument(source, sourceID, path,
                    Array.Empty<TerrainFeatureDefinition>(), 0L, null);
            if (new FileInfo(path).Length > MAX_FILE_BYTES)
                throw new InvalidDataException("Terrain feature document exceeds its size limit.");
            var text = File.ReadAllText(path);
            var payload = JsonUtility.FromJson<Payload>(text);
            if (payload == null || (payload.schema < 1 || payload.schema > SCHEMA) || payload.sourceID != sourceID
                || payload.revision < 1L || payload.features == null
                || payload.features.Length > MAX_FEATURES)
                throw new InvalidDataException("Unsupported or mismatched terrain feature document.");
            var document = new TerrainFeatureDocument(source, sourceID, path,
                payload.features, payload.revision, text);
            LegacyPayload legacy = null;
            if (payload.schema < SCHEMA) document._legacySchema = payload.schema;
            if (payload.schema <= 2)
            {
                legacy = JsonUtility.FromJson<LegacyPayload>(text);
                if (legacy?.features == null || legacy.features.Length != payload.features.Length)
                    throw new InvalidDataException("Invalid legacy feature document.");
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < payload.features.Length; i++)
            {
                var feature = payload.features[i];
                if (payload.schema < SCHEMA && feature != null && feature.HasVertices
                    && feature.VertexCount <= MAX_VERTICES)
                {
                    feature = feature.WithoutHydrology();
                    payload.features[i] = feature;
                }
                document.Validate(feature);
                if (legacy != null)
                {
                    var record = legacy.features[i];
                    if (record == null || record._kind < 0 || record._kind > 1
                        || payload.schema == 1 && record._kind != 0
                        || record._kind == 1 && feature.Geometry != TerrainFeatureGeometry.Point)
                        throw new InvalidDataException("Unknown or invalid legacy feature kind.");
                    if (record._kind == 1) document.ConvertedLegacyPoints++;
                }
                if (!ids.Add(feature.ID))
                    throw new InvalidDataException("Duplicate terrain feature ID.");
            }
            ValidateHydrologicalGraph(payload.features);
            return document;
        }

        internal void EnsureUnchangedForTreatment()
        {
            var exists = File.Exists(_path);
            if (exists != (_savedText != null)
                || exists && (new FileInfo(_path).Length > MAX_FILE_BYTES || File.ReadAllText(_path) != _savedText))
                throw new IOException("Feature document changed on disk. Reopen the world before analysing treatments.");
        }

        public bool Contains(double x, double z)
            => double.IsFinite(x) && double.IsFinite(z)
                && x >= _source.MinX && x <= _source.MinX + _source.Width
                && z >= _source.MinZ && z <= _source.MinZ + _source.Depth;

        private static bool Equal(TerrainFeaturePosition a, TerrainFeaturePosition b)
            => a.X == b.X && a.Z == b.Z;

        private static double Cross(TerrainFeaturePosition a, TerrainFeaturePosition b,
            TerrainFeaturePosition c)
            => (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);

        private static bool OnSegment(TerrainFeaturePosition a, TerrainFeaturePosition b,
            TerrainFeaturePosition p)
            => Cross(a, b, p) == 0d
                && p.X >= Math.Min(a.X, b.X) && p.X <= Math.Max(a.X, b.X)
                && p.Z >= Math.Min(a.Z, b.Z) && p.Z <= Math.Max(a.Z, b.Z);

        private static bool Intersects(TerrainFeaturePosition a, TerrainFeaturePosition b,
            TerrainFeaturePosition c, TerrainFeaturePosition d)
        {
            var abC = Cross(a, b, c);
            var abD = Cross(a, b, d);
            var cdA = Cross(c, d, a);
            var cdB = Cross(c, d, b);
            if (abC == 0d && OnSegment(a, b, c) || abD == 0d && OnSegment(a, b, d)
                || cdA == 0d && OnSegment(c, d, a) || cdB == 0d && OnSegment(c, d, b)) return true;
            return (abC > 0d && abD < 0d || abC < 0d && abD > 0d)
                && (cdA > 0d && cdB < 0d || cdA < 0d && cdB > 0d);
        }

        private void Validate(TerrainFeatureDefinition feature)
        {
            if (feature == null || !Guid.TryParseExact(feature.ID, "N", out _)
                || string.IsNullOrWhiteSpace(feature.Name) || feature.Name.Length > 80
                || !feature.HasVertices || feature.VertexCount > MAX_VERTICES)
                throw new InvalidDataException("Invalid feature identity, name or vertex count.");
            var count = feature.VertexCount;
            if (!(feature.Geometry == TerrainFeatureGeometry.Point && count == 1
                || feature.Geometry == TerrainFeatureGeometry.Path && count >= 2
                || feature.Geometry == TerrainFeatureGeometry.Polygon && count >= 3))
                throw new InvalidDataException("Invalid feature geometry or vertex count.");

            var kind = feature.HydrologyKind;
            if ((uint)kind > (uint)HydrologicalFeatureKind.DrainageBreach
                || kind != HydrologicalFeatureKind.None && HydrologicalFeatureRules.Geometry(kind) != feature.Geometry)
                throw new InvalidDataException("Invalid hydrological kind or geometry.");
            if (kind == HydrologicalFeatureKind.RiverCorridor)
            {
                if (!Guid.TryParseExact(feature.UpstreamID, "N", out _)
                    || !Guid.TryParseExact(feature.DownstreamID, "N", out _)
                    || feature.UpstreamID == feature.DownstreamID || feature.LakeID.Length != 0)
                    throw new InvalidDataException("A corridor requires distinct upstream and downstream IDs.");
            }
            else if (kind == HydrologicalFeatureKind.LakeOutlet)
            {
                if (!Guid.TryParseExact(feature.LakeID, "N", out _)
                    || feature.UpstreamID.Length != 0 || feature.DownstreamID.Length != 0)
                    throw new InvalidDataException("A lake outlet requires one owning lake ID.");
            }
            else if (feature.UpstreamID.Length != 0 || feature.DownstreamID.Length != 0 || feature.LakeID.Length != 0)
                throw new InvalidDataException("This feature kind does not own hydrological references.");

            for (var i = 0; i < count; i++)
            {
                var p = feature.GetVertex(i);
                if (!Contains(p.X, p.Z))
                    throw new InvalidDataException("Feature vertex is outside the world.");
                for (var j = 0; j < i; j++)
                    if (Equal(p, feature.GetVertex(j)))
                        throw new InvalidDataException("Feature contains repeated vertices.");
            }
            if (kind == HydrologicalFeatureKind.RiverCorridor)
                for (var i = 0; i + 1 < count; i++)
                {
                    var a = feature.GetVertex(i);
                    var b = feature.GetVertex(i + 1);
                    if (i > 0 && (OnSegment(feature.GetVertex(i - 1), a, b)
                        || OnSegment(a, b, feature.GetVertex(i - 1))))
                        throw new InvalidDataException("River corridor has overlapping adjacent segments.");
                    for (var j = i + 2; j + 1 < count; j++)
                        if (Intersects(a, b, feature.GetVertex(j), feature.GetVertex(j + 1)))
                            throw new InvalidDataException("River corridor intersects itself.");
                }
            if (feature.Geometry != TerrainFeatureGeometry.Polygon) return;

            var origin = feature.GetVertex(0);
            double twiceArea = 0d;
            for (var i = 0; i < count; i++)
            {
                var a = feature.GetVertex(i);
                var b = feature.GetVertex((i + 1) % count);
                var previous = feature.GetVertex((i + count - 1) % count);
                // Adjacent edges may share their common endpoint, not overlap.
                if (OnSegment(previous, a, b) || OnSegment(a, b, previous))
                    throw new InvalidDataException("Polygon has overlapping adjacent edges.");
                twiceArea += Cross(origin, a, b);
                for (var j = i + 1; j < count; j++)
                {
                    if (j == i + 1 || i == 0 && j == count - 1) continue;
                    if (Intersects(a, b, feature.GetVertex(j), feature.GetVertex((j + 1) % count)))
                        throw new InvalidDataException("Polygon edges intersect.");
                }
            }
            if (Math.Abs(twiceArea) < 0.02d)
                throw new InvalidDataException("Polygon area must be at least 0.01 square metres.");
        }

        // Validate the entire candidate document before any durable mutation.
        private static void ValidateHydrologicalGraph(TerrainFeatureDefinition[] features)
        {
            var indices = new Dictionary<string, int>(features.Length, StringComparer.Ordinal);
            for (var i = 0; i < features.Length; i++) indices.Add(features[i].ID, i);
            var edges = new List<int>[features.Length];
            var indegree = new int[features.Length];
            int Resolve(string id)
            {
                if (!indices.TryGetValue(id, out var index))
                    throw new InvalidDataException("A hydrological reference does not exist.");
                return index;
            }
            void Edge(int from, int to)
            {
                if (from == to) throw new InvalidDataException("A hydrological link cannot reference itself.");
                (edges[from] ??= new List<int>()).Add(to);
                indegree[to]++;
            }

            for (var i = 0; i < features.Length; i++)
            {
                var feature = features[i];
                if (feature.HydrologyKind == HydrologicalFeatureKind.RiverCorridor)
                {
                    var from = Resolve(feature.UpstreamID);
                    var to = Resolve(feature.DownstreamID);
                    if (!HydrologicalFeatureRules.IsUpstreamNode(features[from].HydrologyKind)
                        || !HydrologicalFeatureRules.IsDownstreamNode(features[to].HydrologyKind))
                        throw new InvalidDataException($"Invalid endpoint type for corridor '{feature.Name}'.");
                    Edge(from, to);
                }
                else if (feature.HydrologyKind == HydrologicalFeatureKind.LakeOutlet)
                {
                    var lake = Resolve(feature.LakeID);
                    if (features[lake].HydrologyKind != HydrologicalFeatureKind.Lake)
                        throw new InvalidDataException($"Outlet '{feature.Name}' must reference a lake.");
                    Edge(lake, i);
                }
            }
            var queue = new int[features.Length];
            var tail = 0;
            for (var i = 0; i < features.Length; i++)
                if (indegree[i] == 0) queue[tail++] = i;
            var head = 0;
            while (head < tail)
            {
                var i = queue[head++];
                var outgoing = edges[i];
                if (outgoing == null) continue;
                foreach (var next in outgoing)
                    if (--indegree[next] == 0) queue[tail++] = next;
            }
            if (head != features.Length)
                throw new InvalidDataException("Authored hydrological links form a directed cycle.");
        }

        private int Find(string id)
        {
            for (var i = 0; i < _features.Length; i++)
                if (_features[i].ID == id) return i;
            return -1;
        }

        // All mutations are replacement transactions. Persistence succeeds
        // before any authoritative in-memory state changes.
        private void Commit(TerrainFeatureDefinition[] next)
        {
            ValidateHydrologicalGraph(next);
            var revision = checked(_revision + 1L);
            var text = JsonUtility.ToJson(new Payload
            {
                schema = SCHEMA,
                sourceID = _sourceID,
                revision = revision,
                features = next
            }, true);
            if (Encoding.UTF8.GetByteCount(text) > MAX_FILE_BYTES)
                throw new InvalidDataException("Terrain feature document exceeds its size limit.");

            var contentKey = WorldPipelineCheckpoints.HashText(text);
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var bytes = Encoding.UTF8.GetBytes(text);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                // Refuse to overwrite an externally changed document.
                var exists = File.Exists(_path);
                if (exists != (_savedText != null)
                    || exists && (new FileInfo(_path).Length > MAX_FILE_BYTES
                        || File.ReadAllText(_path) != _savedText))
                    throw new IOException("Terrain feature document changed on disk. Reopen it before editing.");
                if (exists)
                {
                    var backup = _legacySchema == 0 ? null
                        : _path + $".legacy-v{_legacySchema}.{Guid.NewGuid():N}.bak";
                    File.Replace(temp, _path, backup);
                }
                else File.Move(temp, _path);
                _features = next;
                _revision = revision;
                _savedText = text;
                ContentKey = contentKey;
                _legacySchema = 0;
                ConvertedLegacyPoints = 0;
            }
            finally
            {
                if (File.Exists(temp))
                    try { File.Delete(temp); }
                    catch (IOException exception) { Debug.LogWarning(exception.Message); }
                    catch (UnauthorizedAccessException exception) { Debug.LogWarning(exception.Message); }
            }
        }

        public string Add(string name, TerrainFeatureGeometry geometry, TerrainFeaturePosition[] vertices,
            HydrologicalFeatureKind hydrologyKind = HydrologicalFeatureKind.None,
            string upstreamID = "", string downstreamID = "", string lakeID = "")
        {
            if (_features.Length >= MAX_FEATURES)
                throw new InvalidOperationException("Terrain feature limit reached.");
            var id = Guid.NewGuid().ToString("N");
            var feature = new TerrainFeatureDefinition(id, name.Trim(), geometry, vertices,
                hydrologyKind, upstreamID, downstreamID, lakeID);
            Validate(feature);
            var next = new TerrainFeatureDefinition[_features.Length + 1];
            Array.Copy(_features, next, _features.Length);
            next[next.Length - 1] = feature;
            Commit(next);
            return id;
        }

        public void Replace(string id, string name, TerrainFeaturePosition[] vertices,
            HydrologicalFeatureKind hydrologyKind, string upstreamID, string downstreamID, string lakeID)
        {
            var index = Find(id);
            if (index < 0) throw new InvalidOperationException("Terrain feature no longer exists.");
            var old = _features[index];
            if (old.HydrologyKind != HydrologicalFeatureKind.None && hydrologyKind != old.HydrologyKind)
                throw new InvalidOperationException("An authored hydrological kind cannot be changed in place.");
            var feature = new TerrainFeatureDefinition(id, name.Trim(), old.Geometry, vertices,
                hydrologyKind, upstreamID, downstreamID, lakeID);
            Validate(feature);
            if (old.Name == feature.Name && old.VertexCount == feature.VertexCount
                && old.HydrologyKind == feature.HydrologyKind && old.UpstreamID == feature.UpstreamID
                && old.DownstreamID == feature.DownstreamID && old.LakeID == feature.LakeID)
            {
                var same = true;
                for (var i = 0; i < old.VertexCount; i++)
                    if (!Equal(old.GetVertex(i), feature.GetVertex(i))) { same = false; break; }
                if (same) return;
            }
            var next = (TerrainFeatureDefinition[])_features.Clone();
            next[index] = feature;
            Commit(next);
        }

        public void Remove(string id)
        {
            var index = Find(id);
            if (index < 0) throw new InvalidOperationException("Terrain feature no longer exists.");
            foreach (var feature in _features)
                if (feature.UpstreamID == id || feature.DownstreamID == id || feature.LakeID == id)
                    throw new InvalidOperationException($"'{feature.Name}' references this feature. Remove or relink it first.");
            var next = new TerrainFeatureDefinition[_features.Length - 1];
            Array.Copy(_features, 0, next, 0, index);
            Array.Copy(_features, index + 1, next, index, next.Length - index);
            Commit(next);
        }
    }
}
