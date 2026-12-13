using System;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Describes one immutable mountain in world-min-relative metres.</summary>
    [Serializable]
    public struct MountainFeature
    {
        [SerializeField] private int _id;
        [SerializeField] private float _x, _z, _majorRadius, _minorRadius, _axisX, _axisZ, _uplift, _incision, _phase;

        /// <summary>Gets the deterministic acceptance rank.</summary>
        public int Id => _id;
        /// <summary>Gets the centre's world-min-relative X coordinate in metres.</summary>
        public float X => _x;
        /// <summary>Gets the centre's world-min-relative Z coordinate in metres.</summary>
        public float Z => _z;
        /// <summary>Gets the major radius in metres.</summary>
        public float MajorRadius => _majorRadius;
        /// <summary>Gets the minor radius in metres.</summary>
        public float MinorRadius => _minorRadius;
        /// <summary>Gets the X component of the major-axis unit vector.</summary>
        public float AxisX => _axisX;
        /// <summary>Gets the Z component of the major-axis unit vector.</summary>
        public float AxisZ => _axisZ;
        /// <summary>Gets the requested centre elevation addition in metres.</summary>
        public float Uplift => _uplift;
        /// <summary>Gets the additional shoulder incision in metres.</summary>
        public float Incision => _incision;
        /// <summary>Gets the spur phase in radians.</summary>
        public float Phase => _phase;

        /// <summary>Initializes the feature's identity, geometry and shape.</summary>
        public MountainFeature(int id, float x, float z, float majorRadius, float minorRadius,
            float axisX, float axisZ, float uplift, float incision, float phase)
        {
            _id = id; _x = x; _z = z; _majorRadius = majorRadius; _minorRadius = minorRadius;
            _axisX = axisX; _axisZ = axisZ; _uplift = uplift; _incision = incision; _phase = phase;
        }
    }
}
