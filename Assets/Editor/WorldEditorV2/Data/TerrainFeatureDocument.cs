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

    /// <summary>Defines geographical meaning independently of geometry.</summary>
    public enum TerrainFeatureKind { Generic = 0, MountainSummit = 1 }

    /// <summary>Stores summit constraints without prescribing terrain deformation.</summary>
    [Serializable]
    public struct MountainSummitSettings
    {
        public const float MIN_ELEVATION = -10000f;
        public const float MAX_ELEVATION = 10000f;
        public const float MIN_INFLUENCE_RADIUS = 100f;
        public const float MAX_INFLUENCE_RADIUS = 10000f;
        public const float MIN_SUMMIT_RADIUS = 16f;
        public const float MAX_SUMMIT_RADIUS = 2000f;
        [SerializeField] private float _targetElevation;
        [SerializeField] private float _influenceRadius;
        [SerializeField] private float _summitRadius;
        [SerializeField] private float _terrainPreservation;

        public float TargetElevation => _targetElevation;
        public float InfluenceRadius => _influenceRadius;
        public float SummitRadius => _summitRadius;
        public float TerrainPreservation => _terrainPreservation;

        public MountainSummitSettings(float targetElevation, float influenceRadius,
            float summitRadius, float terrainPreservation)
        {
            _targetElevation = targetElevation;
            _influenceRadius = influenceRadius;
            _summitRadius = summitRadius;
            _terrainPreservation = terrainPreservation;
        }

        public static MountainSummitSettings CreateDefault(float elevation)
            => new(Math.Clamp(elevation, MIN_ELEVATION, MAX_ELEVATION), 1500f, 100f, 0.75f);

        internal bool IsEmpty => _targetElevation == 0f && _influenceRadius == 0f
            && _summitRadius == 0f && _terrainPreservation == 0f;

        internal bool SameAs(MountainSummitSettings other)
            => _targetElevation == other._targetElevation
                && _influenceRadius == other._influenceRadius
                && _summitRadius == other._summitRadius
                && _terrainPreservation == other._terrainPreservation;

        internal bool IsValid => float.IsFinite(_targetElevation)
            && _targetElevation >= MIN_ELEVATION && _targetElevation <= MAX_ELEVATION
            && float.IsFinite(_influenceRadius) && _influenceRadius >= MIN_INFLUENCE_RADIUS
            && _influenceRadius <= MAX_INFLUENCE_RADIUS
            && float.IsFinite(_summitRadius) && _summitRadius >= MIN_SUMMIT_RADIUS
            && _summitRadius <= MAX_SUMMIT_RADIUS && _summitRadius < _influenceRadius
            && float.IsFinite(_terrainPreservation) && _terrainPreservation >= 0f
            && _terrainPreservation <= 1f;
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
        [SerializeField] private TerrainFeatureKind _kind;
        [SerializeField] private MountainSummitSettings _summit;
        [SerializeField] private TerrainFeaturePosition[] _vertices;

        public string ID => _id;
        public string Name => _name;
        public TerrainFeatureGeometry Geometry => _geometry;
        public TerrainFeatureKind Kind => _kind;
        public MountainSummitSettings Summit => _summit;
        public int VertexCount => _vertices.Length;
        public TerrainFeaturePosition GetVertex(int index) => _vertices[index];

        internal TerrainFeatureDefinition(string id, string name, TerrainFeatureGeometry geometry,
            TerrainFeaturePosition[] vertices, TerrainFeatureKind kind, MountainSummitSettings summit)
        {
            _id = id;
            _kind = kind;
            _summit = summit;
            _name = name;
            _geometry = geometry;
            _vertices = (TerrainFeaturePosition[])vertices.Clone();
        }

        internal bool HasVertices => _vertices != null;
    }

    /// <summary>Owns the persisted feature definitions for one imported elevation source.</summary>
    public sealed class TerrainFeatureDocument
    {
        private const int SCHEMA = 2;
        public const int MAX_FEATURES = 4096;
        public const int MAX_VERTICES = 256;
        private const long MAX_FILE_BYTES = 64L * 1024L * 1024L;
        private readonly WorldAuthoringDefinition _source;
        private readonly string _path;
        private readonly string _sourceID;
        private TerrainFeatureDefinition[] _features;
        private long _revision;
        private string _savedText;

        [Serializable]
        private sealed class Payload
        {
            public int schema;
            public string sourceID;
            public long revision;
            public TerrainFeatureDefinition[] features;
        }

        internal string CheckpointFingerprint() => WorldPipelineCheckpoints.HashText(_savedText == null ? "absent" : "saved:" + _savedText);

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
            if (payload == null || (payload.schema != 1 && payload.schema != SCHEMA) || payload.sourceID != sourceID
                || payload.revision < 1L || payload.features == null
                || payload.features.Length > MAX_FEATURES)
                throw new InvalidDataException("Unsupported or mismatched terrain feature document.");
            var document = new TerrainFeatureDocument(source, sourceID, path,
                payload.features, payload.revision, text);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var feature in payload.features)
            {
                document.Validate(feature);
                if (payload.schema == 1 && feature.Kind != TerrainFeatureKind.Generic)
                    throw new InvalidDataException("Legacy feature documents may contain only generic geometry.");
                if (!ids.Add(feature.ID))
                    throw new InvalidDataException("Duplicate terrain feature ID.");
            }
            return document;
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
            if (feature.Kind == TerrainFeatureKind.Generic)
            {
                if (!feature.Summit.IsEmpty)
                    throw new InvalidDataException("Generic geometry must not contain summit settings.");
            }
            else if (feature.Kind == TerrainFeatureKind.MountainSummit)
            {
                if (feature.Geometry != TerrainFeatureGeometry.Point || !feature.Summit.IsValid)
                    throw new InvalidDataException("A mountain summit requires point geometry and valid summit settings; summit radius must be smaller than influence radius.");
            }
            else throw new InvalidDataException("Unknown terrain feature kind.");
            var count = feature.VertexCount;
            if (!(feature.Geometry == TerrainFeatureGeometry.Point && count == 1
                || feature.Geometry == TerrainFeatureGeometry.Path && count >= 2
                || feature.Geometry == TerrainFeatureGeometry.Polygon && count >= 3))
                throw new InvalidDataException("Invalid feature geometry or vertex count.");

            for (var i = 0; i < count; i++)
            {
                var p = feature.GetVertex(i);
                if (!Contains(p.X, p.Z))
                    throw new InvalidDataException("Feature vertex is outside the world.");
                for (var j = 0; j < i; j++)
                    if (Equal(p, feature.GetVertex(j)))
                        throw new InvalidDataException("Feature contains repeated vertices.");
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
                if (exists) File.Replace(temp, _path, null);
                else File.Move(temp, _path);
                _features = next;
                _revision = revision;
                _savedText = text;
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
            TerrainFeatureKind kind = TerrainFeatureKind.Generic, MountainSummitSettings summit = default)
        {
            if (_features.Length >= MAX_FEATURES)
                throw new InvalidOperationException("Terrain feature limit reached.");
            var id = Guid.NewGuid().ToString("N");
            var feature = new TerrainFeatureDefinition(id, name.Trim(), geometry, vertices, kind, summit);
            Validate(feature);
            var next = new TerrainFeatureDefinition[_features.Length + 1];
            Array.Copy(_features, next, _features.Length);
            next[next.Length - 1] = feature;
            Commit(next);
            return id;
        }

        public void Replace(string id, string name, TerrainFeaturePosition[] vertices, MountainSummitSettings summit)
        {
            var index = Find(id);
            if (index < 0) throw new InvalidOperationException("Terrain feature no longer exists.");
            var old = _features[index];
            var feature = new TerrainFeatureDefinition(id, name.Trim(), old.Geometry, vertices, old.Kind, summit);
            Validate(feature);
            if (old.Name == feature.Name && old.VertexCount == feature.VertexCount
                && old.Summit.SameAs(feature.Summit))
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
            var next = new TerrainFeatureDefinition[_features.Length - 1];
            Array.Copy(_features, 0, next, 0, index);
            Array.Copy(_features, index + 1, next, index, next.Length - index);
            Commit(next);
        }
    }
}
