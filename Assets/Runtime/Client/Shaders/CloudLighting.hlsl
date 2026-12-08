#ifndef NINTH_AGE_CLOUD_LIGHTING_INCLUDED
#define NINTH_AGE_CLOUD_LIGHTING_INCLUDED

float CloudLightOpticalDepth(float3 p, float3 sunDirection,
    float baseY, float thickness, float scale, float windOffset,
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

    float dt = exitT*0.25;
    float3 lightStepWS = sunDirection*dt;
    float tau = 0.0;
    [loop] for (int j=0;j<4;++j)
    {
        float3 q = p+lightStepWS*(j+0.5);
        float vertical;
        float shape = CloudDensityBase(q,baseY,thickness,scale,
                                       windOffset,lightStepWS,vertical);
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
    float gForward = clamp(_CloudForwardAnisotropy,0.0,0.85);
    float gBackward = -clamp(_CloudBackwardAnisotropy,0.0,0.6);
    float forwardWeight = saturate(_CloudForwardWeight);
    float response = lerp(CloudPhaseHG(mu,gBackward),
                          CloudPhaseHG(mu,gForward),forwardWeight);
    return response*clamp(_CloudPhaseGain,0.0,2.0);
}

#endif
