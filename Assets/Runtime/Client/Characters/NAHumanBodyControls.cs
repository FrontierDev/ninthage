using System;
using UnityEngine;

namespace Game.Client.Characters
{
    public enum HumanSkinTone
    {
        Porcelain,
        Fair,
        Light,
        Medium,
        Tan,
        Deep
    }

    public enum HumanBodyControl
    {
        Weight,
        Muscle,
        BicepsGirth,
        WaistGirth,
        ShoulderBreadth,
        TorsoDepth,
        HipGirth,
        ThighGirth,
        CalfGirth,
        NeckGirth,
        BustSize,
        GluteVolume
    }

    public enum HumanFaceFeature
    {
        Eyes,
        Nose,
        Ears,
        Mouth
    }

    [DisallowMultipleComponent]
    public sealed class NAHumanBodyControls : MonoBehaviour
    {
        private const string SkinShaderName = "Ninth Age/Humanoid Body";

        [Header("Continuous body controls (0 = lower, 0.5 = neutral, 1 = higher)")]
        [SerializeField, Range(0f, 1f)] private float _weight = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _muscle = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _bicepsGirth = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _waistGirth = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _shoulderBreadth = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _torsoDepth = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _hipGirth = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _thighGirth = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _calfGirth = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _neckGirth = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _bustSize = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _gluteVolume = 0.5f;

        [Header("Human skin palette")]
        [SerializeField] private HumanSkinTone _skinTone = HumanSkinTone.Light;
        [SerializeField] private Material[] _skinToneMaterials = new Material[0];

        private SkinnedMeshRenderer[] _renderers;

        public float Weight { get => _weight; set => SetControl(HumanBodyControl.Weight, value); }
        public float Muscle { get => _muscle; set => SetControl(HumanBodyControl.Muscle, value); }
        public float BicepsGirth { get => _bicepsGirth; set => SetControl(HumanBodyControl.BicepsGirth, value); }
        public float WaistGirth { get => _waistGirth; set => SetControl(HumanBodyControl.WaistGirth, value); }
        public float ShoulderBreadth { get => _shoulderBreadth; set => SetControl(HumanBodyControl.ShoulderBreadth, value); }
        public float TorsoDepth { get => _torsoDepth; set => SetControl(HumanBodyControl.TorsoDepth, value); }
        public float HipGirth { get => _hipGirth; set => SetControl(HumanBodyControl.HipGirth, value); }
        public float ThighGirth { get => _thighGirth; set => SetControl(HumanBodyControl.ThighGirth, value); }
        public float CalfGirth { get => _calfGirth; set => SetControl(HumanBodyControl.CalfGirth, value); }
        public float NeckGirth { get => _neckGirth; set => SetControl(HumanBodyControl.NeckGirth, value); }
        public float BustSize { get => _bustSize; set => SetControl(HumanBodyControl.BustSize, value); }
        public float GluteVolume { get => _gluteVolume; set => SetControl(HumanBodyControl.GluteVolume, value); }
        public HumanSkinTone SkinTone => _skinTone;

        private void OnEnable()
        {
            CacheRenderers();
        }

        private void Start()
        {
            ApplyAll();
        }

        public void ApplyAll()
        {
            CacheRenderers();
            ApplyBodyControls();
            ApplySkinTone();
        }

        public void SetControl(HumanBodyControl control, float value)
        {
            value = Mathf.Clamp01(value);
            switch (control)
            {
                case HumanBodyControl.Weight: _weight = value; break;
                case HumanBodyControl.Muscle: _muscle = value; break;
                case HumanBodyControl.BicepsGirth: _bicepsGirth = value; break;
                case HumanBodyControl.WaistGirth: _waistGirth = value; break;
                case HumanBodyControl.ShoulderBreadth: _shoulderBreadth = value; break;
                case HumanBodyControl.TorsoDepth: _torsoDepth = value; break;
                case HumanBodyControl.HipGirth: _hipGirth = value; break;
                case HumanBodyControl.ThighGirth: _thighGirth = value; break;
                case HumanBodyControl.CalfGirth: _calfGirth = value; break;
                case HumanBodyControl.NeckGirth: _neckGirth = value; break;
                case HumanBodyControl.BustSize: _bustSize = value; break;
                case HumanBodyControl.GluteVolume: _gluteVolume = value; break;
                default: throw new ArgumentOutOfRangeException(nameof(control), control, "Unknown body control.");
            }

            ApplyBodyControls();
        }

        public void SetSkinTone(HumanSkinTone tone)
        {
            if (!Enum.IsDefined(typeof(HumanSkinTone), tone))
                throw new ArgumentOutOfRangeException(nameof(tone), tone, "Unknown human skin tone.");

            _skinTone = tone;
            ApplySkinTone();
        }

        public void SetSkinToneMaterials(Material[] materials)
        {
            if (materials == null || materials.Length != Enum.GetValues(typeof(HumanSkinTone)).Length)
                throw new ArgumentException("Provide one shared material for every HumanSkinTone value.", nameof(materials));

            for (int i = 0; i < materials.Length; i++)
            {
                if (materials[i] == null || materials[i].shader == null || materials[i].shader.name != SkinShaderName)
                    throw new ArgumentException("Every skin palette entry must use the Ninth Age/Humanoid Body shader.", nameof(materials));
            }

            _skinToneMaterials = (Material[])materials.Clone();
            ApplySkinTone();
        }

        public void SelectFaceOption(HumanFaceFeature feature, int optionIndex)
        {
            string token = "_" + feature + "_Option_";
            var options = new System.Collections.Generic.List<SkinnedMeshRenderer>();
            SkinnedMeshRenderer[] renderers = GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i].name.IndexOf(token, StringComparison.Ordinal) >= 0)
                    options.Add(renderers[i]);
            }

            options.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            if (options.Count == 0)
                throw new InvalidOperationException("No " + feature + " option renderers were found below " + name + ".");
            if (optionIndex < 0 || optionIndex >= options.Count)
                throw new ArgumentOutOfRangeException(nameof(optionIndex), optionIndex, "Face option index is outside the available options.");

            for (int i = 0; i < options.Count; i++)
                options[i].gameObject.SetActive(i == optionIndex);
        }

        private void ApplyBodyControls()
        {
            if (_renderers == null)
                CacheRenderers();

            for (int i = 0; i < _renderers.Length; i++)
            {
                SkinnedMeshRenderer renderer = _renderers[i];
                Mesh mesh = renderer != null ? renderer.sharedMesh : null;
                if (mesh == null)
                    continue;

                ApplyPair(renderer, mesh, "Body_Weight", _weight);
                ApplyPair(renderer, mesh, "Body_Muscle", _muscle);
                ApplyPair(renderer, mesh, "Biceps_Girth", _bicepsGirth);
                ApplyPair(renderer, mesh, "Waist_Girth", _waistGirth);
                ApplyPair(renderer, mesh, "Shoulder_Breadth", _shoulderBreadth);
                ApplyPair(renderer, mesh, "Torso_Depth", _torsoDepth);
                ApplyPair(renderer, mesh, "Hip_Girth", _hipGirth);
                ApplyPair(renderer, mesh, "Thigh_Girth", _thighGirth);
                ApplyPair(renderer, mesh, "Calf_Girth", _calfGirth);
                ApplyPair(renderer, mesh, "Neck_Girth", _neckGirth);
                ApplyPair(renderer, mesh, "Bust_Size", _bustSize);
                ApplyPair(renderer, mesh, "Glute_Volume", _gluteVolume);
            }
        }

        private static void ApplyPair(SkinnedMeshRenderer renderer, Mesh mesh, string shapePrefix, float value)
        {
            int lowerIndex = mesh.GetBlendShapeIndex(shapePrefix + "_Lower");
            int higherIndex = mesh.GetBlendShapeIndex(shapePrefix + "_Higher");
            float lowerWeight = Mathf.Clamp01((0.5f - value) * 2f) * 100f;
            float higherWeight = Mathf.Clamp01((value - 0.5f) * 2f) * 100f;
            if (lowerIndex >= 0)
                renderer.SetBlendShapeWeight(lowerIndex, lowerWeight);
            if (higherIndex >= 0)
                renderer.SetBlendShapeWeight(higherIndex, higherWeight);
        }

        private void ApplySkinTone()
        {
            if (_skinToneMaterials == null || _skinToneMaterials.Length != Enum.GetValues(typeof(HumanSkinTone)).Length)
                return;

            int toneIndex = (int)_skinTone;
            if (toneIndex < 0 || toneIndex >= _skinToneMaterials.Length || _skinToneMaterials[toneIndex] == null)
                return;

            if (_renderers == null)
                CacheRenderers();

            Material toneMaterial = _skinToneMaterials[toneIndex];
            for (int i = 0; i < _renderers.Length; i++)
            {
                SkinnedMeshRenderer renderer = _renderers[i];
                if (renderer == null)
                    continue;

                Material[] materials = renderer.sharedMaterials;
                bool changed = false;
                for (int materialIndex = 0; materialIndex < materials.Length; materialIndex++)
                {
                    Material material = materials[materialIndex];
                    if (material != null && material.shader != null && material.shader.name == SkinShaderName)
                    {
                        materials[materialIndex] = toneMaterial;
                        changed = true;
                    }
                }

                if (changed)
                    renderer.sharedMaterials = materials;
            }
        }

        private void CacheRenderers()
        {
            _renderers = GetComponentsInChildren<SkinnedMeshRenderer>(true);
        }
    }
}
