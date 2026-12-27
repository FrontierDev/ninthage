#ifndef NINTH_AGE_CLOUD_LIGHTING_INCLUDED
#define NINTH_AGE_CLOUD_LIGHTING_INCLUDED

float CloudLightOpticalDepth(float3 p, float3 sunDirection,
    CloudLayer l, float2 windOffset)
{
    float limit = clamp(_CloudLightMaxDistance,100.0,8000.0);
    float exitT = limit;
    if (sunDirection.y > 1e-5)
        exitT = min(limit,(l.baseY+l.thickness-p.y)/sunDirection.y);
    else if (sunDirection.y < -1e-5)
        exitT = min(limit,(l.baseY-p.y)/sunDirection.y);
    exitT = max(0.0,exitT);
    if (exitT <= 0.0 || l.extinction <= 0.0)
        return 0.0;

    int lightSamples = (int)clamp(ceil(exitT/max(0.125*l.scale,25.0)),4.0,8.0);
    float tau = 0.0;
    [loop] for (int j=0;j<lightSamples;++j)
    {
        float u0 = (float)j/(float)lightSamples;
        float u1 = (float)(j+1)/(float)lightSamples;
        float a = exitT*u0*u0;
        float b = exitT*u1*u1;
        float dt = b-a;
        float3 q = p+sunDirection*(0.5*(a+b));
        float vertical;
        float shape = CloudDensityBase(q,l,windOffset,sunDirection*dt,vertical);
        tau += l.extinction*shape*vertical*dt;
        if (tau >= 40.0)
            return 40.0;
    }
    return min(tau,40.0);
}

float CloudLayerMeanTransmission(CloudLayer l,float sunY)
{
    float tau = l.extinction*l.thickness*0.35/max(0.2,sunY);
    return saturate(1.0-l.coverage*(1.0-exp(-tau)));
}

float CloudOtherDeckTransmission(float3 p,float3 sunDirection,
    CloudLayer layers[3],uint ownSlot,float time)
{
    float transmission = 1.0;
    [loop] for (uint j=0u;j<3u;++j)
    {
        CloudLayer l = layers[j];
        if (j==ownSlot || l.coverage<=0.0 ||
            l.baseY+l.thickness<=p.y || sunDirection.y<=0.0)
            continue;
        float estimate = CloudLayerMeanTransmission(l,sunDirection.y);
        if (sunDirection.y<=0.05)
        { transmission *= estimate; continue; }
        float a,b;
        if (!CloudInterval(p,sunDirection,l.baseY,l.baseY+l.thickness,
            1e8,a,b)) continue;
        float dt = (b-a)*0.25;
        float tau = 0.0;
        float2 offset = CloudWindOffset(l,time);
        [unroll] for (int i=0;i<4;++i)
        {
            float vertical;
            float shape = CloudDensityBase(p+sunDirection*(a+(i+0.5)*dt),
                l,offset,sunDirection*dt,vertical);
            tau += l.extinction*shape*vertical*dt;
        }
        transmission *= lerp(estimate,exp(-min(20.0,tau)),
            smoothstep(0.05,0.20,sunDirection.y));
    }
    return transmission;
}

float CloudPhaseHG(float mu, float g)
{
    // HG multiplied by 4*pi: isotropic response is 1, not 1/(4*pi).
    float denom = max(1.0+g*g-2.0*g*mu,1e-4);
    return (1.0-g*g)/(denom*sqrt(denom));
}

float CloudDualPhase(float mu)
{
    const float gForward = 0.6;
    const float gBackward = -0.25;
    const float forwardWeight = 0.65;
    float response = lerp(CloudPhaseHG(mu,gBackward),
                          CloudPhaseHG(mu,gForward),forwardWeight);
    // Blend the unit-mean HG response with a unit-mean broad lobe.
    return lerp(1.0,response,0.65);
}

// Optical depth straight up to the top of the deck (up = true) or straight down to its base,
// from the base shape only, like the sun march.
float CloudColumnOpticalDepth(float3 p, CloudLayer l, float2 windOffset,
    bool up, int samples)
{
    float column = up ? l.baseY+l.thickness-p.y : p.y-l.baseY;
    if (column <= 0.0 || l.extinction <= 0.0)
        return 0.0;
    float dt = column/(float)samples;
    float3 stepWS = float3(0.0,up ? dt : -dt,0.0);
    float tau = 0.0;
    [loop] for (int j=0;j<samples;++j)
    {
        float vertical;
        float shape = CloudDensityBase(p+stepWS*(j+0.5),l,windOffset,stepWS,vertical);
        tau += l.extinction*shape*vertical*dt;
    }
    return min(tau,40.0);
}

// Light scattered more than once inside a cloud, fitted offline to a path tracer
// (random walks, Henyey-Greenstein g 0.5, albedo 0.9995) over 34 deck scenes made
// with CloudDensity, sun elevations 2 to 70 degrees and optical depths up to 40.
// Inputs x = (ln(1+tauSun), ln(1+tauUp), ln(1+tauDown), sun height, height in deck).
// Each table holds the 21 coefficients of a quadratic in x, ordered
// 1, x0..x4, then x0x0, x0x1, x0x2, x0x3, x0x4, x1x1, x1x2, x1x3, x1x4, x2x2, x2x3, x2x4, x3x3, x3x4, x4x4.
// The quadratic gives the square root of the term.
// Sun: radiance per unit of _NinthAgeCloudSunLight, beyond the single scattering term.
static const float CLOUD_MS_SUN[21] =
{
    0.440626, 0.081850, -0.016602, 0.365028, 0.708971, -0.719361, -0.073380,
    -0.000708, -0.040169, 0.159845, -0.007380, 0.003804, -0.029552, -0.038824,
    0.414732, 0.018826, -0.090459, -0.315648, -0.508534, 0.493921, 0.685164
};
// Sky: radiance per unit of light from the open sky above the deck.
static const float CLOUD_MS_SKY[21] =
{
    0.638770, -0.023260, -0.022974, 0.082709, 0.005763, 0.195426, -0.002378,
    -0.006242, 0.010875, -0.048994, 0.054604, -0.012495, 0.002212, 0.035573,
    -0.047521, -0.000068, 0.003899, -0.066719, -0.016672, 0.046974, 0.001392
};
// Ground: radiance per unit of light coming up from below the deck.
static const float CLOUD_MS_GROUND[21] =
{
    0.756552, 0.024648, 0.025389, -0.073857, -0.015826, -0.104625, 0.000485,
    -0.000752, -0.004004, 0.039834, -0.055393, 0.006307, 0.010145, -0.036799,
    0.076300, -0.012077, 0.003547, 0.041963, 0.033915, -0.063524, -0.109680
};

void CloudMultipleScattering(float tauSun, float tauUp, float tauDown,
    float sunY, float h, out float sunTerm, out float skyTerm, out float groundTerm)
{
    // Clamp to the range the fit was made over.
    float x0 = log(1.0+clamp(tauSun,0.0,40.0));
    float x1 = log(1.0+clamp(tauUp,0.0,40.0));
    float x2 = log(1.0+clamp(tauDown,0.0,40.0));
    float x3 = clamp(sunY,0.03,0.91);
    float x4 = saturate(h);
    float terms[21] =
    {
        1.0, x0, x1, x2, x3, x4,
        x0*x0, x0*x1, x0*x2, x0*x3, x0*x4,
        x1*x1, x1*x2, x1*x3, x1*x4,
        x2*x2, x2*x3, x2*x4,
        x3*x3, x3*x4,
        x4*x4
    };
    float s = 0.0;
    float k = 0.0;
    float g = 0.0;
    [unroll] for (int n=0;n<21;++n)
    {
        s += CLOUD_MS_SUN[n]*terms[n];
        k += CLOUD_MS_SKY[n]*terms[n];
        g += CLOUD_MS_GROUND[n]*terms[n];
    }
    s = max(s,0.0);
    k = max(k,0.0);
    g = max(g,0.0);
    sunTerm = s*s;
    skyTerm = k*k;
    groundTerm = g*g;
}

float CloudGroundShadowOpticalDepth(float3 p, float3 sunDirection,
    CloudLayer l, float2 windOffset, int samples)
{
    if (sunDirection.y <= 0.05 || l.extinction <= 0.0 ||
        l.coverage <= 0.0)
        return 0.0;

    // p lies on the bottom of the layer; the entire path reaches its top.
    float path = l.thickness/sunDirection.y;
    float dt = path/(float)samples;
    float3 stepWS = sunDirection*dt;
    float tau = 0.0;
    [loop] for (int i=0;i<samples;++i)
    {
        float3 q = p+stepWS*(i+0.5);
        float vertical;
        float shape = CloudDensityBase(q,l,windOffset,stepWS,vertical);
        tau += l.extinction*shape*vertical*dt;
        if (tau >= 20.0)
            return 20.0;
    }
    return min(tau,20.0);
}

#endif
