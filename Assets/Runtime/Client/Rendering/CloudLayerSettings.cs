using UnityEngine;

namespace Game.Client.Rendering
{
    internal static class CloudLayerSettings
    {
        private static readonly int MIDDLE_GEOMETRY_ID = Shader.PropertyToID("_CloudMiddleGeometry");
        private static readonly int MIDDLE_WEATHER_ID = Shader.PropertyToID("_CloudMiddleWeather");
        private static readonly int HIGH_GEOMETRY_ID = Shader.PropertyToID("_CloudHighGeometry");
        private static readonly int HIGH_WEATHER_ID = Shader.PropertyToID("_CloudHighWeather");
        private static readonly int COVERAGE_ID = Shader.PropertyToID("_CloudCoverage");
        private static readonly int BASE_ID = Shader.PropertyToID("_CloudBaseAltitude");
        private static readonly int THICKNESS_ID = Shader.PropertyToID("_CloudThickness");
        private static readonly int WATER_ID = Shader.PropertyToID("_CloudWaterContent");
        private static readonly int SCALE_ID = Shader.PropertyToID("_CloudScale");
        private static readonly int TYPE_ID = Shader.PropertyToID("_CloudType");
        private static readonly int WIND_DIRECTION_ID = Shader.PropertyToID("_CloudWindDirection");
        private static readonly int WIND_SPEED_ID = Shader.PropertyToID("_CloudWindSpeed");

        internal static (Vector4, Vector4, Vector4, Vector4) ReadUpper(Material material)
        {
            if (material == null)
                return default;
            var middle = material.HasProperty(MIDDLE_GEOMETRY_ID) &&
                material.HasProperty(MIDDLE_WEATHER_ID);
            var high = material.HasProperty(HIGH_GEOMETRY_ID) &&
                material.HasProperty(HIGH_WEATHER_ID);
            return (middle ? material.GetVector(MIDDLE_GEOMETRY_ID) : Vector4.zero,
                middle ? material.GetVector(MIDDLE_WEATHER_ID) : Vector4.zero,
                high ? material.GetVector(HIGH_GEOMETRY_ID) : Vector4.zero,
                high ? material.GetVector(HIGH_WEATHER_ID) : Vector4.zero);
        }

        private static bool Finite(Vector4 v)
        {
            return float.IsFinite(v.x) && float.IsFinite(v.y) &&
                float.IsFinite(v.z) && float.IsFinite(v.w);
        }

        private static float AddDeck(Vector4 geometry, Vector4 weather,
            float extinctionScale, float sunY, ref float top, ref bool any)
        {
            if (!Finite(geometry) || !Finite(weather) || weather.x <= 0f ||
                (any && geometry.x < top))
                return 1f;
            var thickness = Mathf.Clamp(geometry.y, 1f, 2000f);
            top = geometry.x + thickness;
            any = true;
            var extinction = Mathf.Lerp(0.003f, 0.020f, Mathf.Clamp01(weather.y)) * extinctionScale;
            var tau = extinction * thickness * 0.35f / Mathf.Max(0.2f, sunY);
            return Mathf.Clamp01(1f - Mathf.Clamp01(weather.x) * (1f - Mathf.Exp(-tau)));
        }

        internal static float Estimate(Material material, float sunY, out bool any)
        {
            any = false;
            if (material == null || material.shader == null ||
                material.shader.name != "Ninth Age/Cloud" ||
                !material.HasProperty(COVERAGE_ID) ||
                !material.HasProperty(BASE_ID) ||
                !material.HasProperty(THICKNESS_ID) ||
                !material.HasProperty(WATER_ID) ||
                !material.HasProperty(SCALE_ID) ||
                !material.HasProperty(TYPE_ID) ||
                !material.HasProperty(WIND_DIRECTION_ID) ||
                !material.HasProperty(WIND_SPEED_ID))
                return 1f;
            var top = 0f;
            var lowGeometry = new Vector4(material.GetFloat(BASE_ID),
                material.GetFloat(THICKNESS_ID), material.GetFloat(SCALE_ID), material.GetFloat(TYPE_ID));
            var lowWeather = new Vector4(material.GetFloat(COVERAGE_ID),
                material.GetFloat(WATER_ID), material.GetFloat(WIND_DIRECTION_ID), material.GetFloat(WIND_SPEED_ID));
            var (mg, mw, hg, hw) = ReadUpper(material);
            var low = AddDeck(lowGeometry, lowWeather, 1f, sunY, ref top, ref any);
            var middle = AddDeck(mg, mw, 1f, sunY, ref top, ref any);
            var high = AddDeck(hg, hw, 0.15f, sunY, ref top, ref any);
            return low * middle * high;
        }
    }
}
