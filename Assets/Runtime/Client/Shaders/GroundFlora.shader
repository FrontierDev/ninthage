Shader "Ninth Age/Ground Flora"
{
    // Ground flowers and mushrooms, drawn by TerrainGrassRenderer with the grass. Everything about them is in GroundFloraTable.
    SubShader
    {
        // After the opaque picture, as the grass, which would otherwise take their colour for that of the ground.
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent-99" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Cull Off
            ZWrite On
            ZTest LEqual
            Blend One Zero

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex FloraVertexProgram
            #pragma fragment FloraFragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "GroundFloraDraw.hlsl"
            ENDHLSL
        }
    }

    Fallback Off
}
