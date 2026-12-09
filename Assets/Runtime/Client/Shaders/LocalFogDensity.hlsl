#ifndef NINTH_AGE_LOCAL_FOG_DENSITY_INCLUDED
#define NINTH_AGE_LOCAL_FOG_DENSITY_INCLUDED
float4 _NinthAgeLocalFogDensity;
float4 _NinthAgeLocalFogOptics;
float4 _NinthAgeLocalFogNoise;
float4 _NinthAgeLocalFogTerrainOrigin;
float4 _NinthAgeLocalFogTerrainSize;
float _NinthAgeLocalFogTime;
TEXTURE2D(_NinthAgeLocalFogHeightmap);
float LocalFogProfile(float h)
{
    float thickness=_NinthAgeLocalFogDensity.y;
    if(h<0.0 || h>=thickness) return 0.0;
    return exp(-h/_NinthAgeLocalFogDensity.z)*
        (1.0-smoothstep(0.75*thickness,thickness,h));
}
float LocalFogHash(float3 p)
{
    p=frac(p*0.1031);
    p+=dot(p,p.yzx+33.33);
    return frac((p.x+p.y)*p.z);
}
float LocalFogNoise(float3 p)
{
    float3 i=floor(p), f=frac(p);
    f=f*f*(3.0-2.0*f);
    float a=lerp(LocalFogHash(i),LocalFogHash(i+float3(1,0,0)),f.x);
    float b=lerp(LocalFogHash(i+float3(0,1,0)),LocalFogHash(i+float3(1,1,0)),f.x);
    float c=lerp(LocalFogHash(i+float3(0,0,1)),LocalFogHash(i+float3(1,0,1)),f.x);
    float d=lerp(LocalFogHash(i+float3(0,1,1)),LocalFogHash(i+float3(1,1,1)),f.x);
    return lerp(lerp(a,b,f.y),lerp(c,d,f.y),f.z);
}
float LocalFogExtinction(float3 p,float distance)
{
    float baseY=_NinthAgeLocalFogDensity.x;
    float blend=saturate(_NinthAgeLocalFogOptics.z);
    float absolute=LocalFogProfile(p.y-baseY);
    float profile=(1.0-blend)*absolute;
    if(blend>0.0 && _NinthAgeLocalFogTerrainOrigin.w>=0.5)
    {
        float2 size=_NinthAgeLocalFogTerrainSize.xz;
        float2 local=p.xz-_NinthAgeLocalFogTerrainOrigin.xz;
        float2 uv=local/size;
        if(all(uv>=0.0) && all(uv<=1.0))
        {
            uint w,h;
            _NinthAgeLocalFogHeightmap.GetDimensions(w,h);
            float2 dim=float2(w,h);
            float2 sampleUV=(uv*(dim-1.0)+0.5)/dim;
            float4 packed=SAMPLE_TEXTURE2D_LOD(_NinthAgeLocalFogHeightmap,
                sampler_LinearClamp,sampleUV,0);
            float elevation=_NinthAgeLocalFogTerrainOrigin.y+
                saturate(UnpackHeightmap(packed)*(65535.0/32766.0))*
                _NinthAgeLocalFogTerrainSize.y;
            float fittedBase=lerp(baseY,elevation+baseY,blend);
            float edge=min(min(local.x,local.y),min(size.x-local.x,size.y-local.y));
            float fade=smoothstep(0.0,_NinthAgeLocalFogTerrainSize.w,edge);
            profile=lerp(profile,LocalFogProfile(p.y-fittedBase),fade);
        }
    }
    if(profile<=0.0) return 0.0;
    float3 q=float3(p.x-_NinthAgeLocalFogNoise.z*_NinthAgeLocalFogTime,
        p.y,p.z-_NinthAgeLocalFogNoise.w*_NinthAgeLocalFogTime)/_NinthAgeLocalFogNoise.x;
    float n=0.67*LocalFogNoise(q)+0.33*LocalFogNoise(q*2.03);
    float modulation=lerp(1.0,smoothstep(0.25,0.75,n)*2.0,
        saturate(_NinthAgeLocalFogNoise.y));
    return _NinthAgeLocalFogDensity.w*profile*modulation*
        (1.0-smoothstep(0.9*_NinthAgeLocalFogDepth.x,_NinthAgeLocalFogDepth.x,distance));
}
#endif
