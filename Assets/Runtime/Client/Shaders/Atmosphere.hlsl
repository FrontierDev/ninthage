#ifndef NINTH_AGE_ATMOSPHERE_INCLUDED
#define NINTH_AGE_ATMOSPHERE_INCLUDED

// Physically based sky and aerial perspective after Hillaire 2020, "A Scalable and Production
// Ready Sky and Atmosphere Rendering Technique". Distances are in kilometres. Sea level is world
// height 0, so a world position p (metres) sits at (0, NA_ATMO_BOTTOM + p.y / 1000, 0).

#define NA_ATMO_BOTTOM 6360.0
#define NA_ATMO_TOP 6460.0
#define NA_TRANSMITTANCE_SIZE float2(256.0,64.0)
#define NA_MULTI_SIZE 32.0
#define NA_SKY_VIEW_SIZE float2(192.0,108.0)
#define NA_AP_SLICES 32.0
#define NA_AP_MAX_KM 64.0

// x Rayleigh scale, y Mie scale, z Mie anisotropy g, w 1 once the tables are ready.
float4 _NAAtmosphereParams;
// rgb sun illuminance the tables are multiplied by (sun colour x exposure).
float4 _NAAtmosphereSun;
// xyz unit vector towards the sun.
float4 _NAAtmosphereSunDirection;
// Camera the aerial perspective table was built for: xyz position (metres).
float4 _NAAtmosphereCamera;
float4x4 _NAAtmosphereViewProj;
float4x4 _NAAtmosphereInvViewProj;

TEXTURE2D(_NAAtmosphereTransmittance);
TEXTURE2D(_NAAtmosphereMultiScattering);
TEXTURE2D(_NAAtmosphereSkyView);
TEXTURE2D(_NAAtmosphereAerial);
SAMPLER(sampler_NA_linear_clamp);

struct NAMedium
{
    float3 scattering;   // Rayleigh + Mie scattering, per km
    float3 extinction;   // per km
    float3 rayleigh;     // Rayleigh scattering alone
    float mie;           // Mie scattering alone
};

NAMedium NAMediumAt(float r)
{
    float h = max(r-NA_ATMO_BOTTOM,0.0);
    float rayleighScale = max(_NAAtmosphereParams.x,0.0);
    float mieScale = max(_NAAtmosphereParams.y,0.0);
    float rayleighDensity = exp(-h/8.0);
    float mieDensity = exp(-h/1.2);
    float ozoneDensity = max(0.0,1.0-abs(h-25.0)/15.0);
    NAMedium m;
    m.rayleigh = float3(5.802,13.558,33.1)*1e-3*rayleighDensity*rayleighScale;
    m.mie = 3.996e-3*mieDensity*mieScale;
    float mieExtinction = 4.40e-3*mieDensity*mieScale;
    float3 ozone = float3(0.650,1.881,0.085)*1e-3*ozoneDensity;
    m.scattering = m.rayleigh+m.mie;
    m.extinction = m.rayleigh+mieExtinction+ozone;
    return m;
}

float NARayleighPhase(float mu)
{
    return 3.0/(16.0*PI)*(1.0+mu*mu);
}

float NAMiePhase(float mu, float g)
{
    // Cornette-Shanks.
    float g2 = g*g;
    float denom = max(1.0+g2-2.0*g*mu,1e-4);
    return 3.0/(8.0*PI)*((1.0-g2)*(1.0+mu*mu))/((2.0+g2)*denom*sqrt(denom));
}

// Distance along the ray from radius r with zenith cosine mu to a sphere of radius R, or -1.
float NARaySphere(float r, float mu, float R)
{
    float b = r*mu;
    float c = r*r-R*R;
    float disc = b*b-c;
    if (disc < 0.0)
        return -1.0;
    float s = sqrt(disc);
    float t0 = -b-s;
    float t1 = -b+s;
    if (t1 < 0.0)
        return -1.0;
    return t0 >= 0.0 ? t0 : t1;
}

bool NAHitsGround(float r, float mu)
{
    return mu < 0.0 && r*r*(mu*mu-1.0)+NA_ATMO_BOTTOM*NA_ATMO_BOTTOM >= 0.0;
}

// --- Transmittance table (Bruneton mapping) ---
float2 NATransmittanceUv(float r, float mu)
{
    float H = sqrt(NA_ATMO_TOP*NA_ATMO_TOP-NA_ATMO_BOTTOM*NA_ATMO_BOTTOM);
    float rho = sqrt(max(r*r-NA_ATMO_BOTTOM*NA_ATMO_BOTTOM,0.0));
    float discriminant = r*r*(mu*mu-1.0)+NA_ATMO_TOP*NA_ATMO_TOP;
    float d = max(0.0,-r*mu+sqrt(max(discriminant,0.0)));
    float dMin = NA_ATMO_TOP-r;
    float dMax = rho+H;
    return float2((d-dMin)/max(dMax-dMin,1e-4),rho/H);
}

void NATransmittanceRMu(float2 uv, out float r, out float mu)
{
    float H = sqrt(NA_ATMO_TOP*NA_ATMO_TOP-NA_ATMO_BOTTOM*NA_ATMO_BOTTOM);
    float rho = H*uv.y;
    r = sqrt(rho*rho+NA_ATMO_BOTTOM*NA_ATMO_BOTTOM);
    float dMin = NA_ATMO_TOP-r;
    float dMax = rho+H;
    float d = dMin+uv.x*(dMax-dMin);
    mu = d <= 0.0 ? 1.0 : (H*H-rho*rho-d*d)/(2.0*r*d);
    mu = clamp(mu,-1.0,1.0);
}

float3 NASampleTransmittance(float r, float mu)
{
    if (NAHitsGround(r,mu))
        return 0.0;
    return SAMPLE_TEXTURE2D_LOD(_NAAtmosphereTransmittance,sampler_NA_linear_clamp,
        NATransmittanceUv(r,mu),0.0).rgb;
}

float3 NASampleMultiScattering(float r, float sunMu)
{
    float2 uv = float2(saturate(sunMu*0.5+0.5),
        saturate((r-NA_ATMO_BOTTOM)/(NA_ATMO_TOP-NA_ATMO_BOTTOM)));
    // Keep inside texel centres.
    uv = (uv*(NA_MULTI_SIZE-1.0)+0.5)/NA_MULTI_SIZE;
    return SAMPLE_TEXTURE2D_LOD(_NAAtmosphereMultiScattering,sampler_NA_linear_clamp,uv,0.0).rgb;
}

// Single scattering of the sun plus the multiple scattering table, marched from radius r
// along a ray with zenith cosine mu, for tMax km. Sun at zenith cosine sunMu, scattering
// angle cosine nu between the ray and the sun. Returns radiance per unit sun illuminance;
// transmittance along the ray goes to throughput.
float3 NAIntegrate(float r, float mu, float sunMu, float nu, float tMax, int steps,
    bool useMulti, out float3 throughput)
{
    float g = clamp(_NAAtmosphereParams.z,0.0,0.95);
    float phaseR = NARayleighPhase(nu);
    float phaseM = NAMiePhase(nu,g);
    float3 L = 0.0;
    throughput = 1.0;
    float invSteps = 1.0/(float)steps;
    [loop] for (int i=0;i<steps;++i)
    {
        // Quadratic step spacing: short steps near the camera, long ones far away.
        float t0 = tMax*(i*invSteps)*(i*invSteps);
        float t1 = tMax*((i+1)*invSteps)*((i+1)*invSteps);
        float t = 0.5*(t0+t1);
        float dt = t1-t0;
        // Radius and sun zenith cosine at the sample, in the plane of the ray.
        float ri = sqrt(max(r*r+t*t+2.0*r*mu*t,0.0));
        float sunMuI = clamp((r*sunMu+t*nu)/ri,-1.0,1.0);
        NAMedium m = NAMediumAt(ri);
        float3 sampleT = exp(-m.extinction*dt);
        float3 sunT = NASampleTransmittance(ri,sunMuI);
        float3 S = sunT*(m.rayleigh*phaseR+m.mie*phaseM);
        if (useMulti)
            S += NASampleMultiScattering(ri,sunMuI)*m.scattering;
        // Energy-conserving integration over the step.
        float3 Sint = (S-S*sampleT)/max(m.extinction,1e-6);
        L += throughput*Sint;
        throughput *= sampleT;
    }
    return L;
}

// --- Sky-view table mapping (Hillaire) ---
float2 NASkyViewUv(float r, float viewMu, float lightViewCos)
{
    float vHorizon = sqrt(max(r*r-NA_ATMO_BOTTOM*NA_ATMO_BOTTOM,0.0));
    float beta = acos(clamp(vHorizon/r,-1.0,1.0));
    float zenithHorizon = PI-beta;
    float viewZenith = acos(clamp(viewMu,-1.0,1.0));
    float2 uv;
    if (viewZenith < zenithHorizon)
    {
        float coord = 1.0-sqrt(max(1.0-viewZenith/zenithHorizon,0.0));
        uv.y = coord*0.5;
    }
    else
    {
        float coord = sqrt(saturate((viewZenith-zenithHorizon)/beta));
        uv.y = coord*0.5+0.5;
    }
    uv.x = sqrt(saturate(-lightViewCos*0.5+0.5));
    return (uv*(NA_SKY_VIEW_SIZE-1.0)+0.5)/NA_SKY_VIEW_SIZE;
}

void NASkyViewAngles(float2 uv, float r, out float viewMu, out float lightViewCos)
{
    uv = (uv*NA_SKY_VIEW_SIZE-0.5)/(NA_SKY_VIEW_SIZE-1.0);
    uv = saturate(uv);
    float vHorizon = sqrt(max(r*r-NA_ATMO_BOTTOM*NA_ATMO_BOTTOM,0.0));
    float beta = acos(clamp(vHorizon/r,-1.0,1.0));
    float zenithHorizon = PI-beta;
    if (uv.y < 0.5)
    {
        float coord = 1.0-2.0*uv.y;
        coord = 1.0-coord*coord;
        viewMu = cos(zenithHorizon*coord);
    }
    else
    {
        float coord = uv.y*2.0-1.0;
        viewMu = cos(zenithHorizon+beta*coord*coord);
    }
    float c = uv.x*uv.x;
    lightViewCos = -(c*2.0-1.0);
}

float NACameraRadius(float worldY)
{
    // Keep the camera just inside the atmosphere and above the planet surface.
    return clamp(NA_ATMO_BOTTOM+max(worldY,1.0)*0.001,NA_ATMO_BOTTOM+0.001,NA_ATMO_TOP-0.01);
}

bool NAAtmosphereReady()
{
    return _NAAtmosphereParams.w >= 0.5;
}

// Sky radiance seen from the table camera's height towards a world direction (no sun disk).
float3 NASkyRadiance(float3 direction)
{
    float r = NACameraRadius(_NAAtmosphereCamera.y);
    float3 s = normalize(_NAAtmosphereSunDirection.xyz);
    float2 dh = direction.xz;
    float2 sh = s.xz;
    float lightViewCos = (dot(dh,dh) > 1e-8 && dot(sh,sh) > 1e-8) ?
        dot(normalize(dh),normalize(sh)) : 1.0;
    float2 uv = NASkyViewUv(r,direction.y,lightViewCos);
    return SAMPLE_TEXTURE2D_LOD(_NAAtmosphereSkyView,sampler_NA_linear_clamp,uv,0.0).rgb*
        _NAAtmosphereSun.rgb;
}

// Light added and transmittance between the table camera and a world position, from the
// aerial perspective table. Returns false when the table is not ready.
bool NAAerialPerspective(float3 positionWS, out float3 inscatter, out float transmittance)
{
    inscatter = 0.0;
    transmittance = 1.0;
    if (!NAAtmosphereReady())
        return false;
    float4 clip = mul(_NAAtmosphereViewProj,float4(positionWS,1.0));
    if (clip.w <= 1e-4)
        return false;
    float2 uv = saturate(clip.xy/clip.w*0.5+0.5);
    float km = distance(positionWS,_NAAtmosphereCamera.xyz)*0.001;
    float slice = sqrt(saturate(km/NA_AP_MAX_KM))*NA_AP_SLICES-0.5;
    float s0 = clamp(floor(slice),0.0,NA_AP_SLICES-1.0);
    float s1 = min(s0+1.0,NA_AP_SLICES-1.0);
    float f = saturate(slice-s0);
    // The table pass writes texel x at screen u = x / (slices - 1), so texel centres span 0..1.
    float2 texel = uv*(NA_AP_SLICES-1.0)+0.5;
    float2 uv0 = float2((s0*NA_AP_SLICES+texel.x)/(NA_AP_SLICES*NA_AP_SLICES),texel.y/NA_AP_SLICES);
    float2 uv1 = float2((s1*NA_AP_SLICES+texel.x)/(NA_AP_SLICES*NA_AP_SLICES),texel.y/NA_AP_SLICES);
    float4 a = SAMPLE_TEXTURE2D_LOD(_NAAtmosphereAerial,sampler_NA_linear_clamp,uv0,0.0);
    float4 b = SAMPLE_TEXTURE2D_LOD(_NAAtmosphereAerial,sampler_NA_linear_clamp,uv1,0.0);
    // Nearer than the first slice centre: fade from no atmosphere at the camera.
    float near = saturate((slice+0.5)*2.0);
    float4 v = slice < 0.0 ? lerp(float4(0.0,0.0,0.0,1.0),a,near) : lerp(a,b,f);
    inscatter = v.rgb*_NAAtmosphereSun.rgb;
    transmittance = v.a;
    return true;
}

#endif
