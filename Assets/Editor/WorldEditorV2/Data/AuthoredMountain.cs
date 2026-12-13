using Game.Editor.WorldEditorV2.Heightmaps;
using System;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Stores one user-authored summit and its mountain shape in physical units.</summary>
    [Serializable]
    public struct AuthoredMountain
    {
        /// <summary>Maximum number of authored features in one world revision.</summary>
        public const int MAX_COUNT = 4096;
        [SerializeField] private int _id;
        [SerializeField] private float _x, _z, _baseHeight;
        [SerializeField] private float _diameter, _uplift, _elongation, _rotation;
        [SerializeField] private float _profile, _irregularity, _alongBias, _crossBias, _maskDepth, _incision;

        /// <summary>Gets the stable feature identifier.</summary>
        public int Id => _id;
        /// <summary>Gets the summit X in metres relative to the world minimum.</summary>
        public float X => _x;
        /// <summary>Gets the summit Z in metres relative to the world minimum.</summary>
        public float Z => _z;
        /// <summary>Gets the sampled processed summit elevation in metres.</summary>
        public float BaseHeight => _baseHeight;
        /// <summary>Gets the nominal base diameter in metres.</summary>
        public float Diameter => _diameter;
        /// <summary>Gets the requested summit uplift in metres.</summary>
        public float Uplift => _uplift;
        /// <summary>Gets the major to minor radius ratio.</summary>
        public float Elongation => _elongation;
        /// <summary>Gets the major axis angle in degrees from positive X toward positive Z.</summary>
        public float Rotation => _rotation;
        /// <summary>Gets the slope profile exponent.</summary>
        public float Profile => _profile;
        /// <summary>Gets the footprint irregularity fraction.</summary>
        public float Irregularity => _irregularity;
        /// <summary>Gets the signed bias along the major axis.</summary>
        public float AlongBias => _alongBias;
        /// <summary>Gets the signed bias along the minor axis.</summary>
        public float CrossBias => _crossBias;
        /// <summary>Gets the vertical range used to mask lower terrain.</summary>
        public float MaskDepth => _maskDepth;
        /// <summary>Gets the requested inter-spur incision in metres.</summary>
        public float Incision => _incision;
        /// <summary>Gets the nominal major radius in metres.</summary>
        public float MajorRadius => _diameter * 0.5f;
        /// <summary>Gets the nominal minor radius in metres.</summary>
        public float MinorRadius => MajorRadius / _elongation;
        /// <summary>Gets the conservative support radius in metres.</summary>
        public float SupportRadius => MajorRadius * 1.75f;

        private static bool InRange(float value, float min, float max)
            => float.IsFinite(value) && value >= min && value <= max;

        /// <summary>Creates a default mountain at the selected absolute world position.</summary>
        public static AuthoredMountain Create(HeightmapTileProvider source, int id, double x, double z)
        {
            var mountain = new AuthoredMountain
            {
                _id = id, _diameter = 1000f, _uplift = 250f, _elongation = 1.4f, _rotation = 0f,
                _profile = 1.3f, _irregularity = 0.35f, _alongBias = 0f, _crossBias = 0f,
                _maskDepth = 250f, _incision = 30f
            };
            return mountain.MoveTo(source, x, z);
        }

        /// <summary>Moves the summit to the nearest canonical 2 m sample and samples its source height.</summary>
        public AuthoredMountain MoveTo(HeightmapTileProvider source, double x, double z)
        {
            var world = source.Definition;
            if (!double.IsFinite(x) || !double.IsFinite(z) || x < world.MinX || z < world.MinZ
                || x >= world.MinX + world.Width || z >= world.MinZ + world.Depth)
                throw new InvalidOperationException("Choose a summit inside the world.");
            var next = this;
            next._x = (float)Math.Clamp(2d * Math.Round((x - world.MinX) / 2d, MidpointRounding.AwayFromZero), 0d, world.Width - 2d);
            next._z = (float)Math.Clamp(2d * Math.Round((z - world.MinZ) / 2d, MidpointRounding.AwayFromZero), 0d, world.Depth - 2d);
            next._baseHeight = SampleBaseHeight(source, next._x, next._z);
            next.Validate(source, false);
            return next;
        }

        /// <summary>Returns a copy with the supplied shape and unchanged summit.</summary>
        public AuthoredMountain WithShape(float diameter, float uplift, float elongation, float rotation,
            float profile, float irregularity, float alongBias, float crossBias, float maskDepth, float incision)
        {
            var next = this;
            next._diameter = diameter; next._uplift = uplift; next._elongation = elongation;
            next._rotation = rotation == 360f ? 0f : rotation;
            next._profile = profile; next._irregularity = irregularity;
            next._alongBias = alongBias; next._crossBias = crossBias;
            next._maskDepth = maskDepth; next._incision = incision;
            return next;
        }

        private static float SampleBaseHeight(HeightmapTileProvider source, float x, float z)
        {
            var world = source.Definition;
            var normalized = source.Sample(world.MinX + x, world.MinZ + z);
            if (!InRange(normalized, 0f, 1f)) throw new InvalidOperationException("Invalid processed summit elevation.");
            return world.MinHeight + normalized * (world.MaxHeight - world.MinHeight);
        }

        internal void Validate(HeightmapTileProvider source, bool checkSourceHeight)
        {
            var world = source.Definition;
            if (_id <= 0 || !float.IsFinite(_x) || !float.IsFinite(_z)
                || _x < 0f || _x >= world.Width || _z < 0f || _z >= world.Depth
                || _x % 2f != 0f || _z % 2f != 0f
                || !InRange(_baseHeight, source.Processing.SeaLevel + 80f, world.MaxHeight)
                || !InRange(_diameter, 400f, 1800f) || !InRange(_uplift, 0f, 500f)
                || !InRange(_elongation, 1f, 3f) || !float.IsFinite(_rotation) || _rotation < 0f || _rotation >= 360f
                || !InRange(_profile, 0.5f, 3f) || !InRange(_irregularity, 0f, 1f)
                || !InRange(_alongBias, -1f, 1f) || !InRange(_crossBias, -1f, 1f)
                || !InRange(_maskDepth, 40f, 400f) || !InRange(_incision, 0f, 120f))
                throw new InvalidOperationException($"Mountain {Id}: summit must be at least 80 m above sea, with valid shape parameters.");
            if (checkSourceHeight && Mathf.Abs(_baseHeight - SampleBaseHeight(source, _x, _z)) > 0.001f)
                throw new InvalidOperationException($"Mountain {Id}: processed summit elevation changed; reposition the summit.");
        }

        /// <summary>Gets the unmasked footprint boundary point at the specified local angle in radians.</summary>
        public Vector2 BoundaryPoint(float theta)
        {
            var c = Mathf.Cos(theta);
            var s = Mathf.Sin(theta);
            var irregular = 1f + 0.2f * _irregularity * (0.6f * Mathf.Cos(3f * theta + 0.7f) + 0.4f * Mathf.Sin(5f * theta));
            var bias = 1f + 0.3f * (_alongBias * c + _crossBias * s);
            var u = MajorRadius * c * irregular * bias;
            var v = MinorRadius * s * irregular * bias;
            var a = _rotation * Mathf.Deg2Rad;
            var ca = Mathf.Cos(a);
            var sa = Mathf.Sin(a);
            return new Vector2(_x + ca * u - sa * v, _z + sa * u + ca * v);
        }
    }
}
