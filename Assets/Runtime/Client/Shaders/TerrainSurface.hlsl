#ifndef NINTH_AGE_TERRAIN_SURFACE_INCLUDED
#define NINTH_AGE_TERRAIN_SURFACE_INCLUDED

struct NinthAgeTerrainSurface
{
    half3 albedo;
    half3 normalTS;
    half metallic;
    half smoothness;
    half occlusion;
    half alpha;
};

// Called once for the current engine-bound four-layer group.
// Preserve per-pass weight independently of normalized layer weights.
NinthAgeTerrainSurface SampleNinthAgeTerrainSurface(Varyings input)
{
    NinthAgeTerrainSurface surface;
    surface.normalTS = half3(0.0h, 0.0h, 1.0h);

    half4 hasMask = half4(_LayerHasMask0, _LayerHasMask1,
                         _LayerHasMask2, _LayerHasMask3);
    half4 masks[4];
    ComputeMasks(masks, hasMask, input);

    float2 controlUV =
        (input.uvMainAndLM.xy * (_Control_TexelSize.zw - 1.0f)
         + 0.5f) * _Control_TexelSize.xy;
    half4 weights = SAMPLE_TEXTURE2D(_Control, sampler_Control, controlUV);
    surface.alpha = dot(weights, half4(1, 1, 1, 1));

#if defined(_TERRAIN_BLEND_HEIGHT)
    if (_NumLayersCount <= 4)
    {
        HeightBasedSplatModify(weights, masks);
    }
#endif

    half passWeight;
    half4 diffuse;
    half4 smoothness;
    SplatmapMix(input.uvMainAndLM, input.uvSplat01,
                input.uvSplat23, weights, passWeight,
                diffuse, smoothness, surface.normalTS);
    surface.albedo = diffuse.rgb;

    half4 metallic = half4(_Metallic0, _Metallic1,
                           _Metallic2, _Metallic3);
    half4 occlusion = half4(_MaskMapRemapScale0.g,
                            _MaskMapRemapScale1.g,
                            _MaskMapRemapScale2.g,
                            _MaskMapRemapScale3.g)
                    + half4(_MaskMapRemapOffset0.g,
                            _MaskMapRemapOffset1.g,
                            _MaskMapRemapOffset2.g,
                            _MaskMapRemapOffset3.g);
    smoothness = lerp(smoothness,
                     half4(masks[0].a, masks[1].a,
                           masks[2].a, masks[3].a), hasMask);
    metallic = lerp(metallic,
                    half4(masks[0].r, masks[1].r,
                          masks[2].r, masks[3].r), hasMask);
    occlusion = lerp(occlusion,
                     half4(masks[0].g, masks[1].g,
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
    InitializeInputData(input, surface.normalTS, inputData);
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

#endif
