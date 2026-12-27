using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>The sky at one moment: the sun, the two moons, the aurora and shooting stars, and what the season adds.</summary>
    public struct SkyState
    {
        public Vector3 SunDirection;        // unit vector towards the sun; +Z north, +X east
        public Vector3 DawnMoonDirection;   // unit vector towards the dawn moon, which runs ahead of the sun
        public Vector3 DuskMoonDirection;   // unit vector towards the dusk moon, which follows the sun
        public float DawnMoonSpin;          // radians the dawn moon's fragments have turned this year
        public float DuskMoonSpin;
        public float SkyLight;              // daylight left in the sky: 1 with the sun up, about 0.08 at -6 deg, 0 by -18 deg
        public float Aurora;                // 0..1: darkness x the hour (most at 02:30) x the season (most in summer)
        public float AuroraTrack;           // radians: where the aurora's band is, 0 on the eastern horizon, pi/2 overhead, pi west
        public float Meteors;               // 0..1: the shooting-star hours, 2 to 5 hours after sunset
        public float SeasonalCelsius;       // added to a region's yearly mean temperature today
        public float Summer;                // -1 midwinter .. 1 midsummer
        public float Spring;                // 0..1, most in mid-spring
        public float Autumn;                // 0..1, most in mid-autumn
        public float DawnMist;              // 0..1, strongest just after sunrise, more in spring and autumn
        public float DayWarmth;             // 0 before dawn .. 1 in mid-afternoon: the day's heating, for the wind
    }

    /// <summary>
    /// The sky for a latitude, a day of the world's year (WorldCalendar: 296 days, day 1 = Erast 1 = midsummer) and a
    /// solar time of day (12 = the sun at its highest). The whole world shares the seasons. The two moons keep a fixed
    /// angle from the sun along its daily path: the dawn moon rises before the sun and is seen through the morning, the
    /// dusk moon follows it and is seen through the evening, and neither is up in the middle of the night.
    /// </summary>
    public static class SkyClock
    {
        public const float MOON_ANGLE_FROM_SUN = 50f;   // degrees: the moons rise or set 3 h 20 min before or after the sun
        private const float AXIAL_TILT = 23.44f;
        private const float DAWN_MOON_TURN_DAYS = 74f;
        private const float DUSK_MOON_TURN_DAYS = 37f;
        private const float AURORA_PEAK_HOURS = 2.5f;
        private const float AURORA_SPREAD_HOURS = 2.6f;

        /// <summary>The sky at a solar time of day (hours), a day of the year (1..296) and a latitude (degrees).</summary>
        public static SkyState Evaluate(float latitude, float dayOfYear, float hours, float seasonalSwingCelsius)
        {
            var day = dayOfYear - 1f + hours / 24f;
            var seasonAngle = 2f * Mathf.PI * day / WorldCalendar.DAYS_PER_YEAR;
            var sunDeclination = Mathf.Asin(Mathf.Sin(AXIAL_TILT * Mathf.Deg2Rad) * Mathf.Cos(seasonAngle)) * Mathf.Rad2Deg;
            var sunHourAngle = 15f * (hours - 12f);

            var state = new SkyState
            {
                SunDirection = Direction(latitude, sunDeclination, sunHourAngle),
                // A larger hour angle is further along the day's path: the dawn moon is ahead, the dusk moon behind.
                DawnMoonDirection = Direction(latitude, sunDeclination, sunHourAngle + MOON_ANGLE_FROM_SUN),
                DuskMoonDirection = Direction(latitude, sunDeclination, sunHourAngle - MOON_ANGLE_FROM_SUN),
                DawnMoonSpin = 2f * Mathf.PI * Mathf.Repeat(day / DAWN_MOON_TURN_DAYS, 1f),
                DuskMoonSpin = 2f * Mathf.PI * Mathf.Repeat(day / DUSK_MOON_TURN_DAYS, 1f)
            };

            var sunElevation = Mathf.Asin(Mathf.Clamp(state.SunDirection.y, -1f, 1f)) * Mathf.Rad2Deg;
            state.SkyLight = SkyLightAt(sunElevation);

            // Erast 1 is midsummer and the depth of winter half a year later; autumn runs between them.
            state.Summer = Mathf.Cos(seasonAngle);
            state.Autumn = Mathf.Clamp01(Mathf.Sin(seasonAngle));
            state.Spring = Mathf.Clamp01(-Mathf.Sin(seasonAngle));
            state.SeasonalCelsius = seasonalSwingCelsius * state.Summer;

            // The aurora rises in the east after dark, is overhead and brightest around 02:30 and sinks west before dawn.
            // It is stronger in summer and weaker in winter.
            var fromPeak = Mathf.Repeat(hours - AURORA_PEAK_HOURS + 12f, 24f) - 12f;
            var darkness = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-8f, -15f, sunElevation));
            var season = Mathf.Lerp(0.35f, 1f, 0.5f + 0.5f * state.Summer);
            state.Aurora = darkness * season * Mathf.Exp(-0.5f * fromPeak * fromPeak / (AURORA_SPREAD_HOURS * AURORA_SPREAD_HOURS));
            state.AuroraTrack = Mathf.PI * Mathf.Clamp01((fromPeak + 6f) / 12f);

            // Shooting stars cross the late evening sky, from about two to five hours after sunset.
            var sunrise = SunriseHours(latitude, sunDeclination);
            if (sunrise is float rise)
            {
                var sinceSunset = Mathf.Repeat(hours - (24f - rise), 24f);
                state.Meteors = Mathf.Clamp01((sinceSunset - 1.5f) / 1f) * Mathf.Clamp01((6f - sinceSunset) / 1f) * darkness;
            }

            // Mist gathers in the cold before dawn and burns off in the first hours of sun; most at the equinoxes.
            var sinceSunrise = sunrise is float start ? hours - start : 99f;
            var mistTime = sinceSunrise < -1.5f ? 0f : sinceSunrise < 0f ? (sinceSunrise + 1.5f) / 1.5f
                : Mathf.Clamp01(1f - sinceSunrise / 3f);
            state.DawnMist = mistTime * (0.55f + 0.45f * (1f - Mathf.Abs(state.Summer)));

            // The ground warms through the day, so wind and haze build to mid-afternoon and fall away at night.
            state.DayWarmth = Mathf.Clamp01(0.5f + 0.5f * Mathf.Cos(2f * Mathf.PI * (hours - 15f) / 24f)) *
                Mathf.Clamp01(state.SkyLight * 1.5f);
            return state;
        }

        /// <summary>How much daylight the sky still holds with the sun at an elevation (degrees): 1 at and above the horizon.</summary>
        public static float SkyLightAt(float sunElevationDegrees)
        {
            if (sunElevationDegrees >= 0f)
                return 1f;
            // Civil twilight keeps about 8% at -6 deg, nautical under 1% at -12 deg, and night by -18 deg.
            var light = Mathf.Exp(0.42f * sunElevationDegrees);
            return sunElevationDegrees <= -18f ? 0f : light * Mathf.Clamp01((sunElevationDegrees + 18f) / 6f);
        }

        // Unit vector towards a body of declination (degrees) at an hour angle (degrees, 0 = due south of the pole).
        private static Vector3 Direction(float latitude, float declination, float hourAngle)
        {
            var phi = latitude * Mathf.Deg2Rad;
            var delta = declination * Mathf.Deg2Rad;
            var h = hourAngle * Mathf.Deg2Rad;
            var up = Mathf.Sin(phi) * Mathf.Sin(delta) + Mathf.Cos(phi) * Mathf.Cos(delta) * Mathf.Cos(h);
            var east = -Mathf.Cos(delta) * Mathf.Sin(h);
            var north = Mathf.Cos(phi) * Mathf.Sin(delta) - Mathf.Sin(phi) * Mathf.Cos(delta) * Mathf.Cos(h);
            return new Vector3(east, up, north).normalized;
        }

        // Solar time of sunrise, or null in polar day or night.
        private static float? SunriseHours(float latitude, float declination)
        {
            var cos = -Mathf.Tan(latitude * Mathf.Deg2Rad) * Mathf.Tan(declination * Mathf.Deg2Rad);
            if (cos <= -1f || cos >= 1f)
                return null;
            return 12f - Mathf.Acos(cos) * Mathf.Rad2Deg / 15f;
        }
    }
}
