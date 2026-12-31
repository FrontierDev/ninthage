Shader "Hidden/Ninth Age/Ground Flora Preview"
{
    // The same plants from a mesh, for the Tree Studio's view.
    Properties
    {
        _WindStrength("Wind strength", Range(0, 1)) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex FloraVertexProgram
            #pragma fragment FloraFragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            float _WindStrength;
            #define FLORA_PREVIEW
            #include "GroundFloraDraw.hlsl"
            ENDHLSL
        }
    }

    Fallback Off
}
