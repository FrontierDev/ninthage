#ifndef NINTH_AGE_CLOUD_LIGHTING_INCLUDED
#define NINTH_AGE_CLOUD_LIGHTING_INCLUDED

float CloudLightOpticalDepth(float3 p, float3 sunDirection,
    float baseY, float thickness, float scale, float2 windOffset,
    float extinction)
{
    float limit = clamp(_CloudLightMaxDistance,100.0,8000.0);
    float exitT = limit;
    if (sunDirection.y > 1e-5)
        exitT = min(limit,(baseY+thickness-p.y)/sunDirection.y);
    else if (sunDirection.y < -1e-5)
        exitT = min(limit,(baseY-p.y)/sunDirection.y);
    exitT = max(0.0,exitT);
    if (exitT <= 0.0 || extinction <= 0.0)
        return 0.0;

    int lightSamples = (int)clamp(ceil(exitT/max(0.125*scale,25.0)),4.0,8.0);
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
        float shape = CloudDensityBase(q,baseY,thickness,scale,
            windOffset,sunDirection*dt,vertical);
        tau += extinction*shape*vertical*dt;
        if (tau >= 20.0)
            return 20.0;
    }
    return min(tau,20.0);
}

float CloudPhaseHG(float mu, float g)
{
    // HG multiplied by 4*pi: isotropic response is 1, not 1/(4*pi).
    float denom = max(1.0+g*g-2.0*g*mu,1e-4);
    return (1.0-g*g)/(denom*sqrt(denom));
}

float CloudDualPhase(float mu)
{
    // Fixed accepted renderer calibration, not weather state.
    const float gForward = 0.6;
    const float gBackward = -0.25;
    const float forwardWeight = 0.65;
    const float phaseGain = 0.75;
    float response = lerp(CloudPhaseHG(mu,gBackward),
                          CloudPhaseHG(mu,gForward),forwardWeight);
    return response*phaseGain;
}

float CloudDiffuseTransmission(float tau)
{
    return rcp(1.0+0.5*max(tau,0.0));
}

float3 CloudDiffuseAmbient(float h, float localDensity, float thickness,
    float scale, float extinction, float3 skyAmbient,
    float3 horizonAmbient, float3 groundAmbient)
{
    // Bounded representative column density, not a new density evaluation.
    float meanDensity = lerp(0.25,0.5,saturate(localDensity));
    float sigma = extinction*meanDensity;
    float tauUp = sigma*thickness*(1.0-h);
    float tauDown = sigma*thickness*h;
    float tauSide = sigma*min(0.25*scale,0.5*thickness);

    return 0.65*skyAmbient*CloudDiffuseTransmission(tauUp)
        + 0.25*horizonAmbient*CloudDiffuseTransmission(tauSide)
        + 0.10*groundAmbient*CloudDiffuseTransmission(tauDown);
}

#endif
