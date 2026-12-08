#ifndef NINTH_AGE_TERRAIN_SURFACE_INCLUDED
#define NINTH_AGE_TERRAIN_SURFACE_INCLUDED

struct NinthAgeProjection
{
    float3 weights;   // X, Y, Z
    float3 normalWS;  // unperturbed terrain normal
    float3x3 terrainFrame;
    float invTerrainSize;
    float height;
};

float3x3 NinthAgeTerrainFrame(Varyings input)
{
#if defined(_NORMALMAP) && !defined(ENABLE_TERRAIN_PERPIXEL_NORMAL)
    return float3x3(-input.tangent.xyz, input.bitangent.xyz,
                    input.normal.xyz);
#elif defined(ENABLE_TERRAIN_PERPIXEL_NORMAL)
    float2 uv = (input.uvMainAndLM.xy /
                 _TerrainHeightmapRecipSize.zw + 0.5f) *
                 _TerrainHeightmapRecipSize.xy;
    float3 n = TransformObjectToWorldNormal(normalize(
        SAMPLE_TEXTURE2D(_TerrainNormalmapTexture,
                         sampler_TerrainNormalmapTexture, uv).rgb * 2 - 1));
    float3 t = cross(GetObjectToWorldMatrix()._13_23_33, n);
    return float3x3(-t, cross(n, t), n);
#else
    return float3x3(float3(0, 0, 0), float3(0, 0, 0),
                    input.normal.xyz);
#endif
}

NinthAgeProjection NinthAgeGetProjection(Varyings input)
{
    NinthAgeProjection p;
    p.terrainFrame = NinthAgeTerrainFrame(input);
    p.normalWS = normalize(p.terrainFrame[2]);

    // Square TerrainData: local xz = normalized terrain UV * side.
    // The dot-product ratio uses both axes, including along tile edges.
    float2 localXZ = TransformWorldToObject(input.positionWS).xz;
    float2 terrainUV = input.uvMainAndLM.xy;
    float localSquared = dot(localXZ, localXZ);
    float2 dx = ddx(localXZ);
    float2 dy = ddy(localXZ);
    float2 du = ddx(terrainUV);
    float2 dv = ddy(terrainUV);
    float derivativeSquared = dot(dx, dx) + dot(dy, dy);
    float derivativeRatio =
        (dot(dx, du) + dot(dy, dv)) / max(derivativeSquared, 1e-12);
    p.invTerrainSize = localSquared > 1e-6
        ? dot(localXZ, terrainUV) / localSquared
        : derivativeRatio;
    p.height = input.positionWS.y;

    float3 a = abs(p.normalWS);
    float3 w = a * a;
    w *= w;
    w /= max(dot(w, float3(1, 1, 1)), 1e-6);

    const float cos30 = 0.866025404;
    const float cos55 = 0.573576436;
    float slope = 1.0 - smoothstep(cos55, cos30, a.y);
    float distanceFade = 1.0 - smoothstep(
        40.0, 80.0, distance(input.positionWS, GetCameraPositionWS()));
    float enabled = p.invTerrainSize > 0.0 ? 1.0 : 0.0;
    p.weights = lerp(float3(0, 1, 0), w,
                     slope * distanceFade * enabled);
    return p;
}

struct NinthAgeProjectionUV
{
    float2 x;
    float2 y;
    float2 z;
};

NinthAgeProjectionUV NinthAgeGetUV(
    NinthAgeProjection p, float2 planarUV, float4 st)
{
    NinthAgeProjectionUV uv;
    uv.y = planarUV;
    uv.x = float2(planarUV.y, p.height * p.invTerrainSize * st.x + st.z);
    uv.z = float2(planarUV.x, p.height * p.invTerrainSize * st.y + st.w);
    return uv;
}

half4 NinthAgeSampleProjected(
    TEXTURE2D_PARAM(tex, samp),
    NinthAgeProjectionUV uv, float3 w)
{
    float2 dxX = ddx(uv.x), dyX = ddy(uv.x);
    float2 dxY = ddx(uv.y), dyY = ddy(uv.y);
    float2 dxZ = ddx(uv.z), dyZ = ddy(uv.z);
    half4 value = 0.0h;
    if (w.y > 0.0)
    {
        value += w.y * SAMPLE_TEXTURE2D_GRAD(tex, samp, uv.y, dxY, dyY);
    }
    if (w.x > 0.0)
    {
        value += w.x * SAMPLE_TEXTURE2D_GRAD(tex, samp, uv.x, dxX, dyX);
    }
    if (w.z > 0.0)
    {
        value += w.z * SAMPLE_TEXTURE2D_GRAD(tex, samp, uv.z, dxZ, dyZ);
    }
    return value;
}

// Rotate a normal from a signed projection axis to the geometric
// normal using the shortest arc. dot(axis,n) is nonnegative.
float3 NinthAgeRotateNormal(float3 v, float3 axis, float3 n)
{
    float3 k = cross(axis, n);
    return v + cross(k, v) +
        cross(k, cross(k, v)) / (1.0 + dot(axis, n));
}

#if defined(_NORMALMAP)
float3 NinthAgeSampleProjectedNormal(
    TEXTURE2D_PARAM(tex, samp),
    NinthAgeProjectionUV uv, NinthAgeProjection p, half scale)
{
    float2 dxX = ddx(uv.x), dyX = ddy(uv.x);
    float2 dxY = ddx(uv.y), dyY = ddy(uv.y);
    float2 dxZ = ddx(uv.z), dyZ = ddy(uv.z);
    float3 n = p.normalWS;
    float3 w = p.weights;
    float3 result = 0.0;
    if (w.y > 0.0)
    {
        float3 t = UnpackNormalScale(
            SAMPLE_TEXTURE2D_GRAD(tex, samp, uv.y, dxY, dyY), scale);
        // Keep URP's native tangent-frame convention for Y.
        result += w.y * mul(t, p.terrainFrame);
    }
    if (w.x > 0.0)
    {
        float3 t = UnpackNormalScale(
            SAMPLE_TEXTURE2D_GRAD(tex, samp, uv.x, dxX, dyX), scale);
        float s = n.x < 0.0 ? -1.0 : 1.0;
        // X plane: U increases along +Z, V along +Y.
        result += w.x * NinthAgeRotateNormal(
            float3(s * t.z, t.y, t.x), float3(s, 0, 0), n);
    }
    if (w.z > 0.0)
    {
        float3 t = UnpackNormalScale(
            SAMPLE_TEXTURE2D_GRAD(tex, samp, uv.z, dxZ, dyZ), scale);
        float s = n.z < 0.0 ? -1.0 : 1.0;
        // Z plane: U increases along +X, V along +Y.
        result += w.z * NinthAgeRotateNormal(
            float3(t.x, t.y, s * t.z), float3(0, 0, s), n);
    }
    return result;
}
#endif

struct NinthAgeTerrainSurface
{
    half3 albedo;
    half3 normalWS;
    half metallic;
    half smoothness;
    half occlusion;
    half alpha;
};

NinthAgeTerrainSurface SampleNinthAgeTerrainSurface(Varyings input)
{
    NinthAgeTerrainSurface surface;
    NinthAgeProjection p = NinthAgeGetProjection(input);
    NinthAgeProjectionUV uv0 = NinthAgeGetUV(p, input.uvSplat01.xy, _Splat0_ST);
    NinthAgeProjectionUV uv1 = NinthAgeGetUV(p, input.uvSplat01.zw, _Splat1_ST);
    NinthAgeProjectionUV uv2 = NinthAgeGetUV(p, input.uvSplat23.xy, _Splat2_ST);
    NinthAgeProjectionUV uv3 = NinthAgeGetUV(p, input.uvSplat23.zw, _Splat3_ST);

    half4 hasMask = half4(_LayerHasMask0, _LayerHasMask1,
                         _LayerHasMask2, _LayerHasMask3);
    half4 masks[4];
    masks[0] = masks[1] = masks[2] = masks[3] = 0.5h;
#if defined(_MASKMAP)
    masks[0] = lerp(masks[0], NinthAgeSampleProjected(
        TEXTURE2D_ARGS(_Mask0, sampler_Mask0), uv0, p.weights), hasMask.x);
    masks[1] = lerp(masks[1], NinthAgeSampleProjected(
        TEXTURE2D_ARGS(_Mask1, sampler_Mask0), uv1, p.weights), hasMask.y);
    masks[2] = lerp(masks[2], NinthAgeSampleProjected(
        TEXTURE2D_ARGS(_Mask2, sampler_Mask0), uv2, p.weights), hasMask.z);
    masks[3] = lerp(masks[3], NinthAgeSampleProjected(
        TEXTURE2D_ARGS(_Mask3, sampler_Mask0), uv3, p.weights), hasMask.w);
#endif
    masks[0] = masks[0] * _MaskMapRemapScale0 + _MaskMapRemapOffset0;
    masks[1] = masks[1] * _MaskMapRemapScale1 + _MaskMapRemapOffset1;
    masks[2] = masks[2] * _MaskMapRemapScale2 + _MaskMapRemapOffset2;
    masks[3] = masks[3] * _MaskMapRemapScale3 + _MaskMapRemapOffset3;

    float2 controlUV =
        (input.uvMainAndLM.xy * (_Control_TexelSize.zw - 1.0f)
         + 0.5f) * _Control_TexelSize.xy;
    half4 weights = SAMPLE_TEXTURE2D(_Control, sampler_Control, controlUV);
    surface.alpha = dot(weights, 1.0h);
#if defined(_TERRAIN_BLEND_HEIGHT)
    if (_NumLayersCount <= 4)
    {
        HeightBasedSplatModify(weights, masks);
    }
#endif

    half4 d0 = NinthAgeSampleProjected(
        TEXTURE2D_ARGS(_Splat0, sampler_Splat0), uv0, p.weights);
    half4 d1 = NinthAgeSampleProjected(
        TEXTURE2D_ARGS(_Splat1, sampler_Splat0), uv1, p.weights);
    half4 d2 = NinthAgeSampleProjected(
        TEXTURE2D_ARGS(_Splat2, sampler_Splat0), uv2, p.weights);
    half4 d3 = NinthAgeSampleProjected(
        TEXTURE2D_ARGS(_Splat3, sampler_Splat0), uv3, p.weights);

    half4 alphas = half4(d0.a, d1.a, d2.a, d3.a);
    half4 smoothness = alphas *
        half4(_Smoothness0, _Smoothness1, _Smoothness2, _Smoothness3);
#if !defined(_TERRAIN_BLEND_HEIGHT)
    if (_NumLayersCount <= 4)
    {
        half4 density = saturate((alphas - (1.0h - weights)) * 20.0h);
        density += 0.001h * weights;
        weights = lerp(density, weights, half4(
            _DiffuseRemapScale0.w, _DiffuseRemapScale1.w,
            _DiffuseRemapScale2.w, _DiffuseRemapScale3.w));
    }
#endif
    half passWeight = dot(weights, 1.0h);
#if defined(TERRAIN_SPLAT_ADDPASS)
    clip(passWeight <= 0.005h ? -1.0h : 1.0h);
#endif
    weights /= passWeight + HALF_MIN;

    surface.albedo =
        d0.rgb * _DiffuseRemapScale0.rgb * weights.r +
        d1.rgb * _DiffuseRemapScale1.rgb * weights.g +
        d2.rgb * _DiffuseRemapScale2.rgb * weights.b +
        d3.rgb * _DiffuseRemapScale3.rgb * weights.a;

    surface.normalWS = p.normalWS;
#if defined(_NORMALMAP)
    float3 n =
        weights.r * NinthAgeSampleProjectedNormal(
            TEXTURE2D_ARGS(_Normal0, sampler_Normal0), uv0, p, _NormalScale0) +
        weights.g * NinthAgeSampleProjectedNormal(
            TEXTURE2D_ARGS(_Normal1, sampler_Normal0), uv1, p, _NormalScale1) +
        weights.b * NinthAgeSampleProjectedNormal(
            TEXTURE2D_ARGS(_Normal2, sampler_Normal0), uv2, p, _NormalScale2) +
        weights.a * NinthAgeSampleProjectedNormal(
            TEXTURE2D_ARGS(_Normal3, sampler_Normal0), uv3, p, _NormalScale3);
#if !HALF_IS_FLOAT
    n += p.terrainFrame[2] * 0.01;
#else
    n += p.terrainFrame[2] * 1e-5;
#endif
    surface.normalWS = normalize(n);
#endif

    half4 metallic = half4(_Metallic0, _Metallic1, _Metallic2, _Metallic3);
    half4 occlusion = half4(_MaskMapRemapScale0.g, _MaskMapRemapScale1.g,
                            _MaskMapRemapScale2.g, _MaskMapRemapScale3.g)
                    + half4(_MaskMapRemapOffset0.g, _MaskMapRemapOffset1.g,
                            _MaskMapRemapOffset2.g, _MaskMapRemapOffset3.g);
    smoothness = lerp(smoothness, half4(masks[0].a, masks[1].a,
                                      masks[2].a, masks[3].a), hasMask);
    metallic = lerp(metallic, half4(masks[0].r, masks[1].r,
                                  masks[2].r, masks[3].r), hasMask);
    occlusion = lerp(occlusion, half4(masks[0].g, masks[1].g,
                                    masks[2].g, masks[3].g), hasMask);

    surface.smoothness = dot(weights, smoothness);
    surface.metallic = dot(weights, metallic);
    surface.occlusion = dot(weights, occlusion);
    return surface;
}

void NinthAgeTerrainFragment(
    Varyings input,
    out half4 outColor : SV_Target0
#if defined(_WRITE_RENDERING_LAYERS)
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
#if defined(_ALPHATEST_ON)
    ClipHoles(input.uvMainAndLM.xy);
#endif

    NinthAgeTerrainSurface surface = SampleNinthAgeTerrainSurface(input);

    InputData inputData;
    InitializeInputData(input, half3(0.0h, 0.0h, 1.0h), inputData);
    inputData.normalWS = surface.normalWS;
    SetupTerrainDebugTextureData(inputData, input.uvMainAndLM.xy);

#if defined(_DBUFFER)
    half3 decalSpecular = half3(0.0h, 0.0h, 0.0h);
    ApplyDecal(input.clipPos, surface.albedo, decalSpecular,
               inputData.normalWS, surface.metallic,
               surface.occlusion, surface.smoothness);
#endif

    InitializeBakedGIData(input, inputData);

    half4 colour = UniversalFragmentPBR(
        inputData, surface.albedo, surface.metallic,
        half3(0.0h, 0.0h, 0.0h), surface.smoothness,
        surface.occlusion, half3(0.0h, 0.0h, 0.0h),
        surface.alpha);

    SplatmapFinalColor(colour, inputData.fogCoord);
    outColor = half4(colour.rgb, 1.0h);

#if defined(_WRITE_RENDERING_LAYERS)
    outRenderingLayers = EncodeMeshRenderingLayer();
#endif
}

void NinthAgeTerrainDepthNormalsFragment(
    Varyings input,
    out half4 outNormalWS : SV_Target0
#if defined(_WRITE_RENDERING_LAYERS)
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
#if defined(_ALPHATEST_ON)
    ClipHoles(input.uvMainAndLM.xy);
#endif
    NinthAgeTerrainSurface surface = SampleNinthAgeTerrainSurface(input);
    outNormalWS = half4(surface.normalWS, 0.0h);
#if defined(_WRITE_RENDERING_LAYERS)
    outRenderingLayers = EncodeMeshRenderingLayer();
#endif
}

#endif
