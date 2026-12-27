using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Grades the picture for night the way games commonly do it ("day for night"): the post exposure rises as the
    /// light falls, so the night reads instead of going black, while the colour cools and loses some saturation, as the
    /// eye does in low light. It adds its own hidden global Volume one priority above the scene's strongest global
    /// Volume. It starts from that volume's Color Adjustments and White Balance values, so the scene's own grade still
    /// holds by day, and removes everything again when disposed. Nothing is saved to the scene or the profile asset.
    /// </summary>
    public sealed class NightGrade : IDisposable
    {
        private static readonly Color NIGHT_FILTER = new(0.86f, 0.93f, 1f);   // a little blue on top of the cooler white balance

        private readonly GameObject _host;
        private readonly VolumeProfile _profile;
        private readonly ColorAdjustments _color;
        private readonly WhiteBalance _balance;
        private readonly float _basePostExposure, _baseSaturation, _baseTemperature;
        private readonly Color _baseColorFilter;
        private float _lastNight = float.NaN, _lastExposure, _lastDesaturation, _lastCoolness;

        /// <summary>Adds the night grade's volume to a scene; the scene's own grade is read from its strongest global Volume.</summary>
        public NightGrade(Scene scene)
        {
            Volume strongest = null;
            foreach (var volume in Object.FindObjectsByType<Volume>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (!volume.isGlobal || volume.gameObject.scene != scene || volume.sharedProfile == null)
                    continue;
                if (strongest == null || volume.priority > strongest.priority)
                    strongest = volume;
            }

            _baseColorFilter = Color.white;
            var priority = 0f;
            if (strongest != null)
            {
                priority = strongest.priority;
                if (strongest.sharedProfile.TryGet(out ColorAdjustments color) && color.active)
                {
                    if (color.postExposure.overrideState)
                        _basePostExposure = color.postExposure.value;
                    if (color.saturation.overrideState)
                        _baseSaturation = color.saturation.value;
                    if (color.colorFilter.overrideState)
                        _baseColorFilter = color.colorFilter.value;
                }
                if (strongest.sharedProfile.TryGet(out WhiteBalance balance) && balance.active &&
                    balance.temperature.overrideState)
                    _baseTemperature = balance.temperature.value;
            }

            _profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _profile.name = "Night grade (runtime)";
            _profile.hideFlags = HideFlags.DontSave;
            // Only these values are overridden; contrast, hue and the rest stay as the scene's volume sets them.
            _color = _profile.Add<ColorAdjustments>();
            _color.postExposure.overrideState = true;
            _color.saturation.overrideState = true;
            _color.colorFilter.overrideState = true;
            _balance = _profile.Add<WhiteBalance>();
            _balance.temperature.overrideState = true;

            _host = new GameObject("Night grade (runtime)") { hideFlags = HideFlags.HideAndDontSave };
            SceneManager.MoveGameObjectToScene(_host, scene);
            var nightVolume = _host.AddComponent<Volume>();
            nightVolume.isGlobal = true;
            nightVolume.priority = priority + 1f;
            nightVolume.weight = 1f;
            nightVolume.sharedProfile = _profile;
            Apply(0f, 0f, 0f, 0f);
        }

        /// <summary>
        /// night 0 (day, the scene's own grade) .. 1 (full night). exposureStops is added to the post exposure as it is
        /// (the caller decides how it follows the night, see the controller's twilight floor); desaturation is taken from
        /// the saturation and coolness from the white balance temperature, both in full night and scaled by night.
        /// </summary>
        public void Apply(float night, float exposureStops, float desaturation, float coolness)
        {
            night = Mathf.Clamp01(night);
            if (Mathf.Abs(night - _lastNight) < 0.002f && exposureStops == _lastExposure &&
                desaturation == _lastDesaturation && coolness == _lastCoolness)
                return;
            _lastNight = night;
            _lastExposure = exposureStops;
            _lastDesaturation = desaturation;
            _lastCoolness = coolness;
            _color.postExposure.value = _basePostExposure + exposureStops;
            _color.saturation.value = Mathf.Clamp(_baseSaturation - desaturation * night, -100f, 100f);
            _color.colorFilter.value = Color.Lerp(_baseColorFilter, _baseColorFilter * NIGHT_FILTER, night);
            _balance.temperature.value = Mathf.Clamp(_baseTemperature - coolness * night, -100f, 100f);
        }

        public void Dispose()
        {
            if (_host != null)
                Object.Destroy(_host);
            if (_profile != null)
            {
                foreach (var component in _profile.components)
                    Object.Destroy(component);
                Object.Destroy(_profile);
            }
        }
    }
}
