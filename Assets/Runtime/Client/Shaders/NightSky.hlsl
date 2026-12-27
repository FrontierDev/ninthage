#ifndef NINTH_AGE_NIGHT_SKY_INCLUDED
#define NINTH_AGE_NIGHT_SKY_INCLUDED

// The world's night sky. There are no stars. Two broken moons, the dawn moon and the dusk moon, keep a fixed angle
// from the sun, so they are seen around sunrise and sunset and never in the middle of the night. A colourful aurora
// crosses the sky from east to west through the night, strongest around 02:30, and shooting stars streak from west to
// east in the late evening. Test_EnvironmentController's time of day sets these every frame. Until it runs they are
// zero, and the sky is as before.

// x aurora strength (0 by day), y moon radiance, z where the aurora's band is (radians: 0 east horizon, pi/2 overhead,
// pi west horizon), w daylight left in the sky (1 by day .. 0 at night).
float4 _NANightSky;
// xyz unit vector towards the moon lighting the scene; w 0 (1 only from older controllers that lit the sky tables by
// the moon: the sky then draws no sun).
float4 _NAMoonDirection;
// xyz unit vector towards the sun, also when it is below the horizon; w unused.
float4 _NASunDirectionWS;
// xyz unit vector towards the dawn moon / dusk moon (its greatest fragment); w radians that fragment has turned
// (once in 74 / 37 days).
float4 _NADawnMoon;
float4 _NADuskMoon;
// x chance that a lane holds a shooting star in a 1.2 s slot, y their brightness (0 outside the evening hours).
float4 _NAMeteors;
// rgb the night sky's own faint glow (airglow), radiance; w 1 once the time of day runs.
float4 _NANightGlow;

#define NA_MOON_PLANETSHINE 0.012   // the world's own light on a moon's dark side
#define NA_METEOR_SLOT 1.2          // seconds; matches Test_EnvironmentController
#define NA_METEOR_LANES 3
#define NA_AURORA_STEPS 32

bool NANightSkyActive()
{
    return _NANightGlow.w >= 0.5;
}

// The sky's daylight scale for the older analytic sky models, which know nothing of twilight: 1 by day.
float NASkyDaylight()
{
    return NANightSkyActive() ? saturate(_NANightSky.w) : 1.0;
}

float NANightHash(float3 p)
{
    p = frac(p * 0.3183099 + 0.1);
    p *= 17.0;
    return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float3 NANightHash3(float3 p)
{
    return float3(NANightHash(p), NANightHash(p + 19.19), NANightHash(p + 47.47));
}

float NANightValueNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = NANightHash(float3(i, 3.1));
    float b = NANightHash(float3(i + float2(1.0, 0.0), 3.1));
    float c = NANightHash(float3(i + float2(0.0, 1.0), 3.1));
    float d = NANightHash(float3(i + float2(1.0, 1.0), 3.1));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

// Rotates v about a unit axis by an angle (radians).
float3 NANightRotate(float3 v, float3 axis, float angle)
{
    float s, c;
    sincos(angle, s, c);
    return v * c + cross(axis, v) * s + axis * dot(axis, v) * (1.0 - c);
}

// ---------------------------------------------------------------------------------------------------------------------
// The moons: each is a broken body strung out along its orbit. A few great jagged fragments sit near the middle,
// smaller shards spread along the arc, and dust thins out towards its ends. Every fragment is an irregular lumpy
// shape with bitten edges, often long, with chiselled facets, turning slowly about its own axis: the largest once a
// turn of the moon (74 days for the dawn moon, 37 for the dusk moon), the rest at their own rates. They are lit from the
// sun's side, about 50 deg away, so each shows a bright edge, with a faint glow from the world on the dark side.

// x half the arc the fragments spread along (degrees); y half the arc's width (degrees).
float4 _NAMoonField;

#define NA_MOON_MAIN_PIECES 4       // the dusk moon has 4 great fragments, the dawn moon 3

// How far inside an irregular fragment p is: below 1 inside. The fragment is a few overlapping lumps of random size
// and place, which leave notches where they meet, and its edge is bitten and chipped by noise. lump receives the
// offset from the middle of the lump p falls in, in that lump's radii, for its shading.
float NAShardShape(float2 p, float3 h, out float2 lump)
{
    float best = 8.0;
    lump = p;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float3 r = NANightHash3(h * 17.0 + k * 3.7);
        float2 center = (r.xy - 0.5) * (k == 0 ? 0.3 : 0.95);
        float radius = k == 0 ? 0.6 : 0.25 + 0.35 * r.z;
        float2 o = (p - center) / radius;
        float s = length(o);
        if (s < best)
        {
            best = s;
            lump = o;
        }
    }
    float bites = NANightValueNoise(p * 2.7 + h.xy * 40.0) - 0.5;
    float chips = NANightValueNoise(p * 7.0 + h.yz * 40.0) - 0.5;
    return best * (1.0 + 0.55 * bites + 0.22 * chips);
}

// The cell of a jittered 2D grid nearest p: the shard's facets.
float2 NAShardFacet(float2 p)
{
    float2 base = floor(p);
    float2 cell = base;
    float best = 8.0;
    [unroll] for (int y = -1; y <= 1; y++)
    [unroll] for (int x = -1; x <= 1; x++)
    {
        float2 c = base + float2(x, y);
        float2 o = c + 0.2 + 0.6 * NANightHash3(float3(c, 2.7)).xy - p;
        float dist = dot(o, o);
        if (dist < best)
        {
            best = dist;
            cell = c;
        }
    }
    return cell;
}

// One fragment, at f (degrees on the arc): rgb light and a coverage. center and radius in degrees, spin in radians.
float4 NAMoonShard(float2 f, float2 center, float radius, float spin, float3 h, float3 toSun, float pixelDegrees, float3 tint)
{
    float2 offset = f - center;
    if (dot(offset, offset) > radius * radius * 9.0)
        return 0.0;
    float s, c;
    sincos(spin, s, c);
    float2 p = float2(c * offset.x + s * offset.y, c * offset.y - s * offset.x) / radius;
    p.x /= 1.0 + 0.6 * h.z;                                           // many fragments are long
    float2 lump;
    float edge = NAShardShape(p, h, lump);
    float soft = 1.5 * pixelDegrees / radius;
    float coverage = 1.0 - smoothstep(1.0 - soft, 1.0 + soft, edge);
    if (coverage <= 0.0)
        return 0.0;
    // Rounded lumps cut into flat facets, tilted at random.
    float2 facet = NAShardFacet(p * 2.2 + h.xy * 17.0);
    float3 tilt = NANightHash3(float3(facet, h.z * 31.0)) - 0.5;
    float2 slope = lump * (0.85 / max(1.0, length(lump)));
    float3 normal = normalize(float3(slope + tilt.xy * 0.6, sqrt(saturate(1.0 - dot(slope, slope))) + 0.2));
    normal.xy = float2(c * normal.x - s * normal.y, s * normal.x + c * normal.y);   // back to the arc's frame
    float lit = saturate(dot(normal, toSun));
    float land = NANightValueNoise(p * 3.0 + h.yz * 50.0);
    float albedo = (0.5 + 0.3 * h.y) * (0.65 + 0.5 * land) * (0.8 + 0.4 * frac(tilt.z * 7.0));
    return float4(tint * albedo * (lit + NA_MOON_PLANETSHINE) * coverage, coverage);
}

// Adds a fragment in front of what is already there.
void NAMoonOver(inout float4 sum, float4 piece)
{
    sum.rgb += (1.0 - sum.a) * piece.rgb;
    sum.a += (1.0 - sum.a) * piece.a;
}

// What one moon adds to the sky along d. seed tells the moons apart; tint is its rock's colour.
float3 NABrokenMoon(float3 d, float4 moon, float seed, float3 tint, float pixelAngle)
{
    float3 m = normalize(moon.xyz);
    float arc = max(_NAMoonField.x, 2.0);
    float width = max(_NAMoonField.y, 0.5);
    float facing = dot(d, m);
    if (m.y < -0.35 || facing < cos(radians(min(arc + 4.0, 80.0))))
        return 0.0;
    float3 sun = normalize(_NASunDirectionWS.xyz);
    // The fragments spread along the moon's orbit: the great circle through the sun and the moon.
    float3 along = sun - m * dot(sun, m);
    along = dot(along, along) > 1e-6 ? normalize(along) : normalize(cross(m, float3(0.0, 1.0, 0.0)));
    float3 across = cross(m, along);
    float2 q = degrees(float2(dot(d, along), dot(d, across)) / facing);
    // The arc bends gently.
    float2 f = float2(q.x, q.y - width * 0.6 * sin(q.x / arc * 2.0 + seed * 3.0));
    if (abs(f.y) > width * 1.5 + 5.0)
        return 0.0;
    float pixelDegrees = max(degrees(pixelAngle), 0.002);
    float3 toSun = float3(dot(sun, along), dot(sun, across), -dot(sun, m));
    float4 sum = 0.0;

    // The great fragments near the middle; the first is the moon's heart, about 4 deg long.
    [unroll] for (int i = 0; i < NA_MOON_MAIN_PIECES; i++)
    {
        if (i == NA_MOON_MAIN_PIECES - 1 && seed < 1.5)
            continue;
        float3 h = NANightHash3(float3(i, seed, 5.0));
        float2 center = i == 0 ? 0.0 : float2((h.x - 0.5) * min(arc, 14.0), (h.y - 0.5) * 2.0 * width);
        float radius = i == 0 ? 1.7 : 0.5 + 0.8 * h.z;
        float spin = moon.w * (i == 0 ? 1.0 : 0.6 + 0.8 * h.y) + h.x * 6.2831853;
        NAMoonOver(sum, NAMoonShard(f, center, radius, spin, h, toSun, pixelDegrees, tint));
    }

    // Shards along the arc, in 1-degree cells, thinning towards its ends.
    [unroll] for (int y = -1; y <= 1; y++)
    [unroll] for (int x = -1; x <= 1; x++)
    {
        float2 cell = floor(f) + float2(x, y);
        float3 h = NANightHash3(float3(cell, seed + 9.0));
        float2 middle = (cell + 0.5) / float2(arc, width);
        if (h.x > 0.75 * exp(-dot(middle, middle) * 1.2))
            continue;
        float2 center = cell + 0.25 + 0.5 * h.yz;
        float radius = 0.1 + 0.32 * h.y * h.y;
        float spin = moon.w * (0.5 + h.z) + h.y * 6.2831853;
        NAMoonOver(sum, NAMoonShard(f, center, radius, spin, h, toSun, pixelDegrees, tint));
    }

    // Dust: specks in quarter-degree cells, spread wider than the shards.
    {
        float2 cell = floor(f * 4.0);
        float3 h = NANightHash3(float3(cell, seed + 21.0));
        float2 middle = (cell + 0.5) * 0.25 / float2(arc * 1.15, width * 1.3);
        if (h.x < 0.3 * exp(-dot(middle, middle)))
        {
            float2 center = (cell + 0.3 + 0.4 * h.yz) * 0.25;
            float size = 0.015 + 0.035 * h.y;
            float reachDegrees = max(size, pixelDegrees);
            float dist = length(f - center);
            float speck = saturate(1.0 - dist / reachDegrees) * min(1.0, size * size / (pixelDegrees * pixelDegrees));
            NAMoonOver(sum, float4(tint * 0.1 * (0.35 + 0.65 * h.z) * speck, speck));
        }
    }
    return sum.rgb * _NANightSky.y;
}

// ---------------------------------------------------------------------------------------------------------------------
// The aurora: curtains of light 95 to 260 km up, in a broad band that spans the sky from the northern horizon to the
// southern every night. It leans east in the evening, stands overhead at its height (around 02:30) and leans west
// towards dawn, and its curtains drift westward. Each curtain is folded and made of upright filaments that brighten,
// fade and slide along it. Green low down, teal and violet higher, rose along the lower edge.

float3 NAAurora(float3 d)
{
    if (_NANightSky.x < 0.0005 || d.y <= -0.02)
        return 0.0;
    // The band is a great circle through north and south, leaning from the zenith by the track angle.
    float track = _NANightSky.z;
    float3 normal = float3(sin(track), -cos(track), 0.0);
    float band = exp(-pow(dot(d, normal) / 0.62, 2.0));
    if (band < 0.01)
        return 0.0;

    const float planet = 6360.0;
    float time = _Time.y;
    float up = max(d.y, 0.002);
    float3 color = 0.0;
    float hue = NANightValueNoise(float2(time * 0.01, 1.7));
    // The great folds and slow pulses are read once, 150 km up: they change little along one view ray.
    float b150 = planet * up;
    float2 mid = d.xz * (-b150 + sqrt(b150 * b150 + 150.0 * (2.0 * planet + 150.0)));
    float fold = 1.8 * NANightValueNoise(float2(mid.y * 0.004, time * 0.015)) +
        0.6 * NANightValueNoise(float2(mid.y * 0.0124, time * 0.04 + 4.0));
    float pulse = 0.55 + 0.45 * NANightValueNoise(float2(mid.y * 0.008 - time * 0.12, 9.0));
    float jitter = NANightHash(d * 4096.0 + frac(time));                 // breaks the steps' banding into fine grain
    [loop] for (int i = 0; i < NA_AURORA_STEPS; i++)
    {
        float height = 95.0 + 165.0 * (i + jitter) / NA_AURORA_STEPS;   // km above the ground
        float b = planet * up;                                         // the view ray meets the shell at this height
        float reach = -b + sqrt(b * b + height * (2.0 * planet + height));
        float2 p = d.xz * reach;                                       // km east and north of the camera
        // Filaments stand upright along the field lines, so they depend on where along the curtain this point is,
        // not on its height. Fine folds ripple each curtain.
        float north = p.y * 0.004;
        float ripple = NANightValueNoise(float2(north * 9.0, time * 0.05)) - 0.5;
        float filament = NANightValueNoise(float2(north * 16.0 + fold * 3.0 - time * 0.05, p.x * 0.02 + time * 0.25));
        filament = 0.08 + 1.6 * filament * filament * filament;
        // Main curtains about 170 km apart and fainter ones between them, drifting west.
        float across = (p.x + time * 0.8) * 0.006 + fold + 0.35 * ripple;
        float sheet = pow(1.0 - abs(frac(across) * 2.0 - 1.0), 14.0);
        float acrossFine = p.x * 0.017 + time * 0.012 + 1.3 * fold + 0.5 * ripple;
        sheet += 0.5 * pow(1.0 - abs(frac(acrossFine) * 2.0 - 1.0), 18.0);
        float profile = smoothstep(95.0, 106.0, height) * exp(-(height - 106.0) / 55.0);
        float upper = saturate((height - 118.0) / 90.0);
        float3 emission = lerp(float3(0.12, 1.0, 0.4), lerp(float3(0.1, 0.7, 0.95), float3(0.65, 0.25, 1.0), hue), upper);
        emission += float3(1.0, 0.18, 0.45) * (1.0 - smoothstep(97.0, 110.0, height));
        color += emission * (sheet * profile * filament);
    }
    color *= pulse * (10.0 / NA_AURORA_STEPS);
    // The thick air at the horizon dims it a little.
    float air = smoothstep(-0.02, 0.18, d.y);
    return color * (band * air * _NANightSky.x * 0.07);
}

// ---------------------------------------------------------------------------------------------------------------------
// Shooting stars: a few lanes, each of which may hold one streak a slot, starting anywhere 15 to 75 deg up and running
// west to east, give or take 30 deg. A bright head with a fading trail and a soft glow round it.

float3 NAMeteors(float3 d, float pixelAngle)
{
    if (_NAMeteors.y < 0.001 || d.y <= 0.0)
        return 0.0;
    float3 color = 0.0;
    float width = max(pixelAngle * 1.5, 0.0012);
    [unroll] for (int lane = 0; lane < NA_METEOR_LANES; lane++)
    {
        float t = _Time.y / NA_METEOR_SLOT + lane * 0.37;
        float slot = floor(t);
        float3 h = NANightHash3(float3(slot, lane, 11.0));
        if (h.x > _NAMeteors.x)
            continue;
        float3 h2 = NANightHash3(float3(slot, lane, 23.0));
        float life = frac(t) / (0.55 + 0.4 * h2.x);                     // 0..1 while it burns
        if (life > 1.0)
            continue;
        float azimuth = h.y * 6.2831853;
        float elevation = radians(15.0 + 60.0 * h.z);
        float3 start = float3(cos(elevation) * sin(azimuth), sin(elevation), cos(elevation) * cos(azimuth));
        float3 east = normalize(float3(1.0, 0.0, 0.0) - start * start.x);
        float3 north = cross(start, east);
        float heading = radians(60.0) * (h2.y - 0.5);
        float3 motion = east * cos(heading) + north * sin(heading);
        float travel = radians(10.0 + 15.0 * h2.z);
        float head = travel * life;
        float trail = radians(4.0 + 5.0 * h2.z);
        float along = atan2(dot(d, motion), dot(d, start));
        float across = abs(dot(d, cross(start, motion)));
        if (along > head + width * 3.0 || along < head - trail || dot(d, start) < 0.0 || across > width * 4.0)
            continue;
        float fadeAlong = saturate((along - (head - trail)) / trail) * step(along, head);
        float core = saturate(1.0 - across / width);
        float glow = exp(-across * across / (width * width * 4.0)) * 0.35;
        float headGlow = exp(-((along - head) * (along - head) + across * across) / (width * width * 6.0));
        float flare = sin(3.14159 * life);
        color += float3(0.9, 1.0, 0.85) * ((core + glow) * fadeAlong * fadeAlong + headGlow) * flare * (0.6 + 0.8 * h2.x);
    }
    return color * (_NAMeteors.y * 0.6 * smoothstep(0.0, 0.15, d.y));
}

// The glow of the air round a moon: its light scattered by the sky, which brightens the sky about it after dusk.
float3 NAMoonGlow(float3 d, float4 moon, float3 tint)
{
    float3 m = normalize(moon.xyz);
    float away = 1.0 - dot(d, m);
    float glow = 0.0035 * exp(-away / 0.022) + 0.0012 * exp(-away / 0.2);
    return tint * glow * saturate(m.y * 4.0 + 0.3) * (_NANightSky.y / 1.6) * (1.0 - saturate(_NANightSky.w));
}

// What the night adds to the sky along a view direction: the two moons and their glow, the aurora, shooting stars and
// the sky's own glow. The moons can be seen faintly in daylight too.
float3 NANightSky(float3 d, float pixelAngle)
{
    if (!NANightSkyActive())
        return 0.0;
    // The thick air near the horizon dims and reddens the moons.
    float air = smoothstep(-0.03, 0.2, d.y);
    float3 moonAir = lerp(float3(1.0, 0.55, 0.3), 1.0, air) * (0.35 + 0.65 * air);
    float3 night = _NANightGlow.rgb * (0.6 + 0.4 * (1.0 - saturate(d.y)));
    night += NAAurora(d) + NAMeteors(d, pixelAngle);
    night += NAMoonGlow(d, _NADawnMoon, float3(0.75, 0.82, 1.0)) + NAMoonGlow(d, _NADuskMoon, float3(0.9, 0.85, 0.8));
    night += (NABrokenMoon(d, _NADawnMoon, 1.0, float3(0.86, 0.9, 1.0), pixelAngle) +
        NABrokenMoon(d, _NADuskMoon, 2.0, float3(1.0, 0.86, 0.74), pixelAngle)) * moonAir;
    return night;
}

#endif
