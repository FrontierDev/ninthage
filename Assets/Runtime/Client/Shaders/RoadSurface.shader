Shader "Ninth Age/Road Surface"
{
    // The road mesh of a tile (TerrainTileRoadMesh): paving slabs and cobbles, ruts, potholes, washouts, weeds and ragged
    // edges, all computed from the mesh's own coordinates and per-vertex wear (see RoadSurface.hlsl). Dirt and gravel roads are
    // painted on the terrain; their mesh shows only the ruts and potholes, in colours set here to match the painted ground.
    Properties
    {
        _FlagstoneColor("Flagstone", Color) = (0.46, 0.44, 0.40, 1)
        _CobbleColor("Cobble", Color) = (0.40, 0.39, 0.37, 1)
        _EarthColor("Earth", Color) = (0.30, 0.23, 0.16, 1)
        _GravelColor("Gravel", Color) = (0.45, 0.41, 0.35, 1)
        _MortarColor("Mortar and joint earth", Color) = (0.22, 0.18, 0.13, 1)
        _GrowthColor("Weeds and moss", Color) = (0.20, 0.26, 0.09, 1)
        _SlabWidth("Flagstone width (m)", Range(0.4, 2.5)) = 1.1
        _SlabLength("Flagstone length (m)", Range(0.4, 2.5)) = 0.8
        _CobbleSize("Cobble size (m)", Range(0.08, 0.4)) = 0.17
        _JointWidth("Joint width (m)", Range(0.005, 0.08)) = 0.03
        _StoneVariation("Stone colour variation", Range(0, 0.6)) = 0.22
        _Relief("Stone relief", Range(0, 2)) = 1
        _Smoothness("Dry smoothness", Range(0, 1)) = 0.18
        _Wetness("Wetness (puddles and wet ruts)", Range(0, 1)) = 0.5
        _NormalStrength("Normal strength", Range(0, 2)) = 1
    }

    SubShader
    {
        Tags { "Queue" = "Geometry+1" "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex RoadVertex
            #pragma fragment RoadForward

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile_fog
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            #include "RoadSurface.hlsl"

            half4 RoadForward(RoadVaryings input) : SV_Target
            {
                return RoadFragmentLit(input);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            ZWrite On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex RoadVertex
            #pragma fragment RoadDepth
            #include "RoadSurface.hlsl"

            half RoadDepth(RoadVaryings input) : SV_Target
            {
                clip(RoadClipValue(input.color, input.uv0));
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex RoadVertex
            #pragma fragment RoadDepthNormals
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "RoadSurface.hlsl"

            half4 RoadDepthNormals(RoadVaryings input) : SV_Target
            {
                clip(RoadClipValue(input.color, input.uv0));
                float3 normalWS = normalize(input.normalWS);
                #if defined(_GBUFFER_NORMALS_OCT)
                float2 octNormalWS = PackNormalOctQuadEncode(normalWS);
                float2 remapped = octNormalWS * 0.5 + 0.5;
                return half4(PackFloat2To888(remapped), 0.0);
                #else
                return half4(NormalizeNormalPerPixel(normalWS), 0.0);
                #endif
            }
            ENDHLSL
        }
    }
    FallBack Off
}
