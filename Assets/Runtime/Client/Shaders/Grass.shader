Shader "Ninth Age/Grass"
{
    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent-100"
        }

        Pass
        {
            Name "GrassForward"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Cull Off
            ZWrite On
            ZTest LEqual
            Blend One Zero

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex GrassVertex
            #pragma fragment GrassFragment

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawArgs
            #include "UnityIndirect.cginc"
            #include "GrassBlade.hlsl"

            StructuredBuffer<GrassBlade> _Blades;
            float4 _TerrainOrigin;
            float4 _GrassGeneration;

            struct GrassVaryings
            {
                float4 positionCS : SV_POSITION;
                nointerpolation float3 rootSample : TEXCOORD0; // normalized screen UV, eye depth
            };

            GrassVaryings GrassVertex(
                uint vertexID : SV_VertexID,
                uint instanceID : SV_InstanceID)
            {
                InitIndirectDrawArgs(0);
                uint v = GetIndirectVertexID(vertexID);
                GrassBlade blade = _Blades[GetIndirectInstanceID(instanceID)];

                // Triangles: rootL/rootR/midL; rootR/midR/midL;
                // midL/midR/tip.
                float t = 0.0;
                float side = -1.0;
                if (v == 1u || v == 3u)
                {
                    side = 1.0;
                }
                else if (v == 2u || v == 5u || v == 6u)
                {
                    t = 0.5;
                }
                else if (v == 4u || v == 7u)
                {
                    t = 0.5;
                    side = 1.0;
                }
                else if (v == 8u)
                {
                    t = 1.0;
                    side = 0.0;
                }

                float height = blade.rootHeight.w;
                float halfWidth = blade.shape.x * 0.5 *
                    (t == 0.0 ? 1.0 : (t == 0.5 ? 0.45 : 0.0));
                float3 right = float3(blade.shape.y, 0.0, blade.shape.z);
                float3 forward = float3(-blade.shape.z, 0.0, blade.shape.y);

                float3 rootWS = blade.rootHeight.xyz + _TerrainOrigin.xyz;
                float3 positionWS = rootWS + float3(0.0, height * t, 0.0)
                    + right * (side * halfWidth)
                    + forward * (blade.shape.w * height * t * t);

                GrassVaryings output;
                output.positionCS = TransformWorldToHClip(positionWS);

                float3 groundWS = rootWS + float3(0.0, _GrassGeneration.w, 0.0);
                float4 rootClip = TransformWorldToHClip(groundWS);
                float4 screen = ComputeScreenPos(rootClip);
                float rootEye = -TransformWorldToView(groundWS).z;
                output.rootSample = float3(screen.xy / max(screen.w, 1e-6), rootEye);
                return output;
            }

            half4 GrassFragment(GrassVaryings input) : SV_Target
            {
                float2 rootUV = input.rootSample.xy;
                float rootEye = input.rootSample.z;

                // Reject roots outside the camera or behind its clipping planes.
                clip(min(rootEye - _ProjectionParams.y,
                         _ProjectionParams.z - rootEye));
                clip(min(min(rootUV.x, rootUV.y),
                         min(1.0 - rootUV.x, 1.0 - rootUV.y)));

                float rawDepth = SampleSceneDepth(rootUV);
            #if UNITY_REVERSED_Z
                clip(rawDepth - 1e-6);
            #else
                clip(1.0 - 1e-6 - rawDepth);
            #endif

                float sceneEye = IsPerspectiveProjection()
                    ? LinearEyeDepth(rawDepth, _ZBufferParams)
                    : LinearDepthToEyeDepth(rawDepth);

                // Reject unrelated opaque samples substantially in front of or
                // behind the heightfield root (including sky and occluding props).
                const float rootDepthTolerance = 0.05;
                clip(rootDepthTolerance - abs(sceneEye - rootEye));

                // This snapshot already includes lighting, shadows and fog.
                // Preserve scene-linear RGB and let ordinary post-processing run once.
                return half4(
                    SAMPLE_TEXTURE2D_X(
                        _CameraOpaqueTexture,
                        sampler_PointClamp,
                        rootUV
                    ).rgb,
                    1.0h
                );
            }
            ENDHLSL
        }
    }

    Fallback Off
}
