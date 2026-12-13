using System;
using System.IO;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Stores processing settings and the identity of a committed result.</summary>
    [Serializable]
    public sealed class HeightmapProcessingDefinition
    {
        [SerializeField] private float _seaLevel, _landFreeboard, _plateauTop, _plateauSharpness, _smoothingStrength;
        [SerializeField] private int _plateauCount, _smoothingPasses;
        [SerializeField] private string _sourceSha256, _revision;

        /// <summary>Gets sea level in metres.</summary>
        public float SeaLevel => _seaLevel;
        /// <summary>Gets minimum land elevation above sea level in metres.</summary>
        public float LandFreeboard => _landFreeboard;
        /// <summary>Gets the number of plateau bands, or zero when disabled.</summary>
        public int PlateauCount => _plateauCount;
        /// <summary>Gets the normalized upper plateau limit.</summary>
        public float PlateauTop => _plateauTop;
        /// <summary>Gets plateau sharpness.</summary>
        public float PlateauSharpness => _plateauSharpness;
        /// <summary>Gets the number of complete smoothing passes.</summary>
        public int SmoothingPasses => _smoothingPasses;
        /// <summary>Gets smoothing strength.</summary>
        public float SmoothingStrength => _smoothingStrength;
        /// <summary>Gets the original source SHA256.</summary>
        public string SourceSha256 => _sourceSha256;
        /// <summary>Gets the committed result revision.</summary>
        public string Revision => _revision;

        /// <summary>Initializes processing settings and source identity.</summary>
        public HeightmapProcessingDefinition(float seaLevel, float landFreeboard, int plateauCount,
            float plateauTop, float plateauSharpness, int smoothingPasses, float smoothingStrength,
            string sourceSha256, string revision)
        {
            _seaLevel = seaLevel; _landFreeboard = landFreeboard; _plateauCount = plateauCount;
            _plateauTop = plateauTop; _plateauSharpness = plateauSharpness;
            _smoothingPasses = smoothingPasses; _smoothingStrength = smoothingStrength;
            _sourceSha256 = sourceSha256; _revision = revision;
        }

        /// <summary>Validates processing parameters against the world elevation range.</summary>
        public void Validate(WorldAuthoringDefinition world, bool requireIdentity)
        {
            var floor = ((double)_seaLevel + _landFreeboard - world.MinHeight) / (world.MaxHeight - (double)world.MinHeight);
            if (!float.IsFinite(_seaLevel) || !float.IsFinite(_landFreeboard) || !float.IsFinite(_plateauTop)
                || !float.IsFinite(_plateauSharpness) || !float.IsFinite(_smoothingStrength)
                || _seaLevel <= world.MinHeight || _seaLevel >= world.MaxHeight || _landFreeboard <= 0
                || (double)_seaLevel + _landFreeboard >= world.MaxHeight
                || (_plateauCount != 0 && (_plateauCount < 2 || _plateauCount > 16))
                || (_plateauCount != 0 && (_plateauTop <= floor || _plateauTop > 1))
                || _plateauSharpness < 0 || _plateauSharpness > 10 || _smoothingPasses < 0 || _smoothingPasses > 8
                || _smoothingStrength < 0 || _smoothingStrength > 1)
                throw new InvalidDataException("Invalid heightmap processing settings.");
            if (requireIdentity)
            {
                if (_sourceSha256 == null || _sourceSha256.Length != 64
                    || !Guid.TryParseExact(_revision, "N", out _))
                    throw new InvalidDataException("Invalid processed source identity or revision.");
                foreach (var c in _sourceSha256)
                    if (!Uri.IsHexDigit(c)) throw new InvalidDataException("Invalid processed source SHA256.");
            }
        }
    }
}
