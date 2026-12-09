#ifndef NINTH_AGE_LOCAL_FOG_SAMPLING_INCLUDED
#define NINTH_AGE_LOCAL_FOG_SAMPLING_INCLUDED
#ifndef NINTH_AGE_LOCAL_FOG_GRID_INCLUDED
float4 _NinthAgeLocalFogGrid;
float4 _NinthAgeLocalFogDepth;
#endif
TEXTURE2D(_NinthAgeLocalFogCombined);
TEXTURE2D(_NinthAgeLocalFogLocal);
float2 LocalFogAtlasUV(float2 uv,uint slice)
{
    float2 n=_NinthAgeLocalFogGrid.xy;
    float2 pixel=clamp(uv*n,0.5,n-0.5)+float2(slice%8u,slice/8u)*n;
    return pixel/(n*float2(8.0,ceil(_NinthAgeLocalFogGrid.z/8.0)));
}
float4 LocalFogPrefix(float2 uv,float distance,bool localOnly)
{
    if(_NinthAgeLocalFogDepth.w<0.5 || distance<=0.0)
        return float4(0,0,0,1);
    float nz=_NinthAgeLocalFogGrid.z;
    float d=min(distance,_NinthAgeLocalFogDepth.x);
    float z=clamp(log(1.0+d)/_NinthAgeLocalFogDepth.y*nz,0.0,nz);
    uint hi=min((uint)floor(z),(uint)nz-1u);
    float start=exp(_NinthAgeLocalFogDepth.y*hi/nz)-1.0;
    float end=exp(_NinthAgeLocalFogDepth.y*(hi+1u)/nz)-1.0;
    float f=saturate((d-start)/max(end-start,1e-5));
    float2 uvHi=LocalFogAtlasUV(uv,hi);
    float4 b=localOnly ?
        SAMPLE_TEXTURE2D_LOD(_NinthAgeLocalFogLocal,sampler_LinearClamp,uvHi,0) :
        SAMPLE_TEXTURE2D_LOD(_NinthAgeLocalFogCombined,sampler_LinearClamp,uvHi,0);
    float4 a=float4(0,0,0,1);
    if(hi>0u)
    {
        float2 uvLo=LocalFogAtlasUV(uv,hi-1u);
        a=localOnly ?
            SAMPLE_TEXTURE2D_LOD(_NinthAgeLocalFogLocal,sampler_LinearClamp,uvLo,0) :
            SAMPLE_TEXTURE2D_LOD(_NinthAgeLocalFogCombined,sampler_LinearClamp,uvLo,0);
    }
    float ratio=clamp(b.a/max(a.a,1e-6),1e-6,1.0);
    float part=pow(ratio,f);
    float weight=ratio<0.9999 ? (1.0-part)/(1.0-ratio) : f;
    return float4(lerp(a.rgb,b.rgb,saturate(weight)),saturate(a.a*part));
}
float4 NinthAgeCombinedFog(float2 uv,float3 origin,float3 target)
{
    float3 delta=target-origin;
    float d=length(delta);
    if(_NinthAgeLocalFogDepth.w<0.5 || d<=1e-5)
    {
        float t; float3 atmosphere;
        NinthAgeAtmosphericPerspective(origin,target,t,atmosphere);
        return float4(atmosphere*(1.0-t),t);
    }
    float4 prefix=LocalFogPrefix(uv,d,false);
    if(d>_NinthAgeLocalFogDepth.x)
    {
        float3 end=origin+delta*(_NinthAgeLocalFogDepth.x/d);
        float t; float3 atmosphere;
        NinthAgeAtmosphericPerspective(end,target,t,atmosphere);
        prefix.rgb+=prefix.a*(1.0-t)*atmosphere;
        prefix.a*=t;
    }
    return prefix;
}
#endif
