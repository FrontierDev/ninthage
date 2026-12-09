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
        if (tau >= 20.0)
            return 20.0;
    }
    return min(tau,20.0);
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

    return 1.0*skyAmbient*CloudDiffuseTransmission(tauUp)
        + 0.25*horizonAmbient*CloudDiffuseTransmission(tauSide)
        + 0.10*groundAmbient*CloudDiffuseTransmission(tauDown);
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
