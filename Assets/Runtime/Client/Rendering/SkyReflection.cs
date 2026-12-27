using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Game.Client.Rendering
{
    /// <summary>
    /// A realtime reflection of the sky alone, so water and glossy surfaces reflect the sky as it is now: the sunset,
    /// the moons and the aurora. Without it they reflect the default skybox reflection, which Unity only updates when the
    /// environment is rebuilt, and blurs. One hidden probe follows the camera; its bounds cover the whole world at the
    /// lowest importance, so any baked local probe still wins. It renders the sky only (no geometry, no clouds), one
    /// face a frame, and starts again a few times a second. Realtime reflection probes are switched on in the quality
    /// settings while it runs (the PC level has them off), and put back as they were when it stops. Its cubemap is also
    /// made the scene's default reflection, which every surface outside a local probe falls back to, so the water
    /// reflects the live sky even where the probe itself is not picked.
    /// </summary>
    public sealed class SkyReflection : IDisposable
    {
        private const int RESOLUTION = 256;
        private const float REFRESH_SECONDS = 0.25f;
        private const float WORLD_SIZE = 200000f;

        private readonly GameObject _host;
        private readonly ReflectionProbe _probe;
        private readonly bool _realtimeProbesWereOn;
        private readonly DefaultReflectionMode _previousMode;
        private readonly Texture _previousCustom;
        private int _renders;
        private RenderTexture _stable;   // the last finished render, copied: the default reflection reads this
        private int _renderId = -1;
        private float _nextRender;

        public SkyReflection(Scene scene)
        {
            _realtimeProbesWereOn = QualitySettings.realtimeReflectionProbes;
            QualitySettings.realtimeReflectionProbes = true;
            _previousMode = RenderSettings.defaultReflectionMode;
            _previousCustom = RenderSettings.customReflectionTexture;
            _host = new GameObject("Sky reflection (runtime)") { hideFlags = HideFlags.HideAndDontSave };
            SceneManager.MoveGameObjectToScene(_host, scene);
            _probe = _host.AddComponent<ReflectionProbe>();
            _probe.mode = ReflectionProbeMode.Realtime;
            _probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            // All six faces and the blur in one go: the sky alone is cheap, and the cubemap is never half updated.
            _probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
            _probe.resolution = RESOLUTION;
            _probe.hdr = true;
            _probe.cullingMask = 0;
            _probe.clearFlags = ReflectionProbeClearFlags.Skybox;
            _probe.size = new Vector3(WORLD_SIZE, WORLD_SIZE, WORLD_SIZE);
            _probe.boxProjection = false;
            _probe.importance = 0;
            _probe.shadowDistance = 0f;
        }

        /// <summary>Follows the camera and starts the next refresh once the last one has finished.</summary>
        public void Update(Vector3 cameraPosition)
        {
            _host.transform.position = cameraPosition;
            if (Time.unscaledTime < _nextRender)
                return;
            if (_renderId >= 0 && !_probe.IsFinishedRendering(_renderId))
                return;
            var source = _probe.realtimeTexture;
            if (_renderId >= 0 && source != null)
            {
                // The last render is complete: copy it into a cubemap of our own, which becomes the default reflection.
                // The probe's own texture can be swapped or rewritten while it renders again, and pointing the default
                // reflection at it made reflective surfaces flash.
                if (_stable == null || _stable.width != source.width || _stable.format != source.format ||
                    _stable.mipmapCount != source.mipmapCount)
                {
                    if (_stable != null)
                        _stable.Release();
                    var descriptor = source.descriptor;
                    descriptor.autoGenerateMips = false;
                    _stable = new RenderTexture(descriptor) { name = "Sky Reflection", hideFlags = HideFlags.DontSave };
                    _stable.Create();
                }
                Graphics.CopyTexture(source, _stable);
                if (RenderSettings.customReflectionTexture != _stable)
                    RenderSettings.customReflectionTexture = _stable;
                if (RenderSettings.defaultReflectionMode != DefaultReflectionMode.Custom)
                    RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
                _renders++;
            }
            _renderId = _probe.RenderProbe();
            _nextRender = Time.unscaledTime + REFRESH_SECONDS;
        }

        /// <summary>Whether the default reflection is the live sky (once the first render has been copied).</summary>
        public bool Live => _renders > 0;

        /// <summary>One line for the Weather Status box.</summary>
        public string Status => _renders > 0
            ? $"Sky reflection: live, {RESOLUTION} px, {_renders} refreshes."
            : QualitySettings.realtimeReflectionProbes
                ? "Sky reflection: waiting for its first render."
                : "Sky reflection: OFF (realtime reflection probes are disabled).";

        public void Dispose()
        {
            QualitySettings.realtimeReflectionProbes = _realtimeProbesWereOn;
            RenderSettings.defaultReflectionMode = _previousMode;
            RenderSettings.customReflectionTexture = _previousCustom;
            if (_host != null)
                Object.Destroy(_host);
            if (_stable != null)
            {
                _stable.Release();
                Object.Destroy(_stable);
            }
        }
    }
}
