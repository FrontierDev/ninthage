#ifndef NINTH_AGE_LOCAL_FOG_GRID_INCLUDED
#define NINTH_AGE_LOCAL_FOG_GRID_INCLUDED
float4 _NinthAgeLocalFogGrid;
float4 _NinthAgeLocalFogDepth;
float4 _NinthAgeLocalFogCamera;
float4x4 _NinthAgeLocalFogInvVP;
float LocalFogSliceDistance(float s)
{
    return exp(_NinthAgeLocalFogDepth.y*s/_NinthAgeLocalFogGrid.z)-1.0;
}
uint2 LocalFogAtlasPixel(uint2 xy,uint s)
{
    uint2 n=(uint2)_NinthAgeLocalFogGrid.xy;
    return xy+uint2(s%8u,s/8u)*n;
}
float3 LocalFogRay(float2 uv)
{
    return normalize(ComputeWorldSpacePosition(uv,0.5,
        _NinthAgeLocalFogInvVP)-_NinthAgeLocalFogCamera.xyz);
}
#endif
