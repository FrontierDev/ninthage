using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Game.Client.Rendering
{
    /// <summary>
    /// Builds the four atmosphere tables of "Hidden/Ninth Age/Atmosphere LUT" (Hillaire 2020) and publishes them as shader
    /// globals for the sky, the aerial perspective and the clouds. The transmittance and multiple scattering tables only depend
    /// on the Rayleigh and Mie scales, so they are rebuilt when those change. The sky-view and aerial perspective tables are
    /// rebuilt for the game camera every frame.
    /// </summary>
    internal sealed class AtmosphereLuts : IDisposable
    {
        private const string SHADER_NAME = "Hidden/Ninth Age/Atmosphere LUT";
        private const int TRANSMITTANCE_PASS = 0;
        private const int MULTI_SCATTERING_PASS = 1;
        private const int SKY_VIEW_PASS = 2;
        private const int AERIAL_PASS = 3;
        private const int AERIAL_SLICES = 32;

        // Same planet and media as Atmosphere.hlsl, in kilometres.
        private const float BOTTOM_RADIUS = 6360f;
        private const float TOP_RADIUS = 6460f;
        private const float CAMERA_HEIGHT_KM = 0.15f;

        private static readonly int PARAMS_ID = Shader.PropertyToID("_NAAtmosphereParams");
        private static readonly int SUN_ID = Shader.PropertyToID("_NAAtmosphereSun");
        private static readonly int SUN_DIRECTION_ID = Shader.PropertyToID("_NAAtmosphereSunDirection");
        private static readonly int CAMERA_ID = Shader.PropertyToID("_NAAtmosphereCamera");
        private static readonly int VIEW_PROJ_ID = Shader.PropertyToID("_NAAtmosphereViewProj");
        private static readonly int INV_VIEW_PROJ_ID = Shader.PropertyToID("_NAAtmosphereInvViewProj");
        private static readonly int TRANSMITTANCE_ID = Shader.PropertyToID("_NAAtmosphereTransmittance");
        private static readonly int MULTI_SCATTERING_ID = Shader.PropertyToID("_NAAtmosphereMultiScattering");
        private static readonly int SKY_VIEW_ID = Shader.PropertyToID("_NAAtmosphereSkyView");
        private static readonly int AERIAL_ID = Shader.PropertyToID("_NAAtmosphereAerial");
        private static readonly int BLIT_SCALE_BIAS_ID = Shader.PropertyToID("_BlitScaleBias");

        private readonly Material _material;
        private readonly RenderTexture _transmittance;
        private readonly RenderTexture _multiScattering;
        private readonly RenderTexture _skyView;
        private readonly RenderTexture _aerial;
        private readonly CommandBuffer _commands = new() { name = "Atmosphere LUTs" };
        private readonly MaterialPropertyBlock _properties = new();
        private Vector2 _staticScales = new(float.NaN, float.NaN);

        private AtmosphereLuts(Shader shader)
        {
            _material = new Material(shader) { hideFlags = HideFlags.DontSave };
            _transmittance = CreateTarget("Atmosphere Transmittance", 256, 64);
            _multiScattering = CreateTarget("Atmosphere Multiple Scattering", 32, 32);
            _skyView = CreateTarget("Atmosphere Sky View", 192, 108);
            _aerial = CreateTarget("Atmosphere Aerial Perspective", AERIAL_SLICES * AERIAL_SLICES, AERIAL_SLICES);
            _properties.SetVector(BLIT_SCALE_BIAS_ID, new Vector4(1f, 1f, 0f, 0f));
        }

        /// <summary>Returns the tables, or null with a warning when the shader is missing or unsupported.</summary>
        public static AtmosphereLuts TryCreate()
        {
            var shader = Shader.Find(SHADER_NAME);
            if (shader == null || !shader.isSupported ||
                !SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.Render))
            {
                Debug.LogWarning($"{SHADER_NAME} is missing or unsupported; the sky keeps its analytic model.");
                return null;
            }
            return new AtmosphereLuts(shader);
        }

        /// <summary>Tells the shaders to use their analytic fallbacks.</summary>
        public static void Disable()
        {
            var current = Shader.GetGlobalVector(PARAMS_ID);
            Shader.SetGlobalVector(PARAMS_ID, new Vector4(current.x, current.y, current.z, 0f));
        }

        /// <summary>
        /// Rebuilds the tables for this camera. towardSun is a unit vector, sun is the linear sun colour times exposure, and
        /// scales holds the Rayleigh scale, Mie scale and Mie anisotropy.
        /// </summary>
        public void Render(Camera camera, Vector3 towardSun, Vector4 sun, Vector3 scales)
        {
            var viewProj = GL.GetGPUProjectionMatrix(camera.projectionMatrix, false) * camera.worldToCameraMatrix;
            var position = camera.transform.position;
            Shader.SetGlobalVector(PARAMS_ID, new Vector4(scales.x, scales.y, scales.z, 0f));
            Shader.SetGlobalVector(SUN_ID, sun);
            Shader.SetGlobalVector(SUN_DIRECTION_ID, new Vector4(towardSun.x, towardSun.y, towardSun.z, 0f));
            Shader.SetGlobalVector(CAMERA_ID, new Vector4(position.x, position.y, position.z, 1f));
            Shader.SetGlobalMatrix(VIEW_PROJ_ID, viewProj);
            Shader.SetGlobalMatrix(INV_VIEW_PROJ_ID, viewProj.inverse);
            Shader.SetGlobalTexture(TRANSMITTANCE_ID, _transmittance);
            Shader.SetGlobalTexture(MULTI_SCATTERING_ID, _multiScattering);
            Shader.SetGlobalTexture(SKY_VIEW_ID, _skyView);
            Shader.SetGlobalTexture(AERIAL_ID, _aerial);

            _commands.Clear();
            var staticScales = new Vector2(scales.x, scales.y);
            if (staticScales != _staticScales)
            {
                Draw(_transmittance, TRANSMITTANCE_PASS);
                Draw(_multiScattering, MULTI_SCATTERING_PASS);
                _staticScales = staticScales;
            }
            Draw(_skyView, SKY_VIEW_PASS);
            Draw(_aerial, AERIAL_PASS);
            Graphics.ExecuteCommandBuffer(_commands);
            Shader.SetGlobalVector(PARAMS_ID, new Vector4(scales.x, scales.y, scales.z, 1f));
        }

        public void Dispose()
        {
            Disable();
            _commands.Release();
            _transmittance.Release();
            _multiScattering.Release();
            _skyView.Release();
            _aerial.Release();
            UnityEngine.Object.Destroy(_transmittance);
            UnityEngine.Object.Destroy(_multiScattering);
            UnityEngine.Object.Destroy(_skyView);
            UnityEngine.Object.Destroy(_aerial);
            UnityEngine.Object.Destroy(_material);
        }

        /// <summary>
        /// Sunlight transmittance through the same atmosphere, seen from 150 m above sea level, for the directional light's
        /// colour. elevationDegrees is the sun's height above the horizon.
        /// </summary>
        public static Vector3 SolarTransmittance(float elevationDegrees, float rayleighScale, float mieScale)
        {
            const int STEPS = 64;
            var r = BOTTOM_RADIUS + CAMERA_HEIGHT_KM;
            var mu = Mathf.Sin(Mathf.Clamp(elevationDegrees, 0f, 90f) * Mathf.Deg2Rad);
            var b = r * mu;
            var length = -b + Mathf.Sqrt(Mathf.Max(b * b - r * r + TOP_RADIUS * TOP_RADIUS, 0f));
            var tau = Vector3.zero;
            for (var i = 0; i < STEPS; i++)
            {
                var t0 = length * (i / (float)STEPS) * (i / (float)STEPS);
                var t1 = length * ((i + 1) / (float)STEPS) * ((i + 1) / (float)STEPS);
                var t = 0.5f * (t0 + t1);
                var radius = Mathf.Sqrt(r * r + t * t + 2f * r * mu * t);
                tau += Extinction(radius, rayleighScale, mieScale) * (t1 - t0);
            }
            return new Vector3(Mathf.Exp(-tau.x), Mathf.Exp(-tau.y), Mathf.Exp(-tau.z));
        }

        private static Vector3 Extinction(float radius, float rayleighScale, float mieScale)
        {
            var h = Mathf.Max(radius - BOTTOM_RADIUS, 0f);
            var rayleigh = Mathf.Exp(-h / 8f) * Mathf.Max(rayleighScale, 0f);
            var mie = 4.40e-3f * Mathf.Exp(-h / 1.2f) * Mathf.Max(mieScale, 0f);
            var ozone = Mathf.Max(0f, 1f - Mathf.Abs(h - 25f) / 15f);
            return new Vector3(
                5.802e-3f * rayleigh + mie + 0.650e-3f * ozone,
                13.558e-3f * rayleigh + mie + 1.881e-3f * ozone,
                33.1e-3f * rayleigh + mie + 0.085e-3f * ozone);
        }

        private void Draw(RenderTexture target, int pass)
        {
            _commands.SetRenderTarget(target);
            _commands.DrawProcedural(Matrix4x4.identity, _material, pass, MeshTopology.Triangles, 3, 1, _properties);
        }

        private static RenderTexture CreateTarget(string name, int width, int height)
        {
            var target = new RenderTexture(width, height, 0, GraphicsFormat.R16G16B16A16_SFloat)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                hideFlags = HideFlags.DontSave
            };
            target.Create();
            return target;
        }
    }
}
