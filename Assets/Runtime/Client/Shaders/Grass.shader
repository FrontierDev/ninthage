Shader "Ninth Age/Grass"
{
    // Blades from GrassGeneration.compute. A blade takes the colour of the lit ground round its root from the finished opaque picture,
    // so it is always lit, shadowed and tinted like the terrain it grows on, and then shades itself round that colour. Far off only
    // the ground's own colour is left, so the last blades melt into it.
    //
    // Every setting is read from the material, by this shader or by TerrainGrassRenderer, so one material tunes the grass everywhere.
    Properties
    {
        [Header(Placement)]
        _GrassSpacing("Metres between blades up close", Range(0.04, 0.2)) = 0.05
        _GrassViewDistance("View distance (m)", Range(15, 100)) = 60

        [Header(Blades)]
        _GrassHeightMin("Shortest blade (m)", Range(0.05, 1)) = 0.34
        _GrassHeightMax("Tallest blade (m)", Range(0.05, 1)) = 0.5
        _GrassWidthMin("Narrowest blade (m)", Range(0.005, 0.1)) = 0.013
        _GrassWidthMax("Widest blade (m)", Range(0.005, 0.1)) = 0.028
        _GrassBendMin("Straightest blade (radians)", Range(0, 1.2)) = 0.45
        _GrassBendMax("Most bent blade (radians)", Range(0, 1.2)) = 1.05
        _GrassTufting("Tufts", Range(0, 1)) = 0.7
        _GrassHeightVariation("Taller and shorter patches", Range(0, 1)) = 0.6

        [Header(Wind)]
        _WindAngle("Wind towards (degrees)", Range(0, 360)) = 60
        _WindStrength("Wind strength without weather", Range(0, 1)) = 0.35

        [Header(Colour)]
        _GrassRoot("Brightness at the root", Range(0.2, 1)) = 0.85
        _GrassTip("Brightness at the tip", Range(1, 2)) = 1.15
        _GrassForm("Light and shade over the sward", Range(0, 1)) = 0.8
        _GrassHollow("Shade in hollows", Range(0, 1)) = 0.45
        _GrassGlow("Sun shining through", Range(0, 2)) = 1.1
        _GrassSheen("Sheen of passing gusts", Range(0, 1)) = 0.35
        _GrassTint("Colour variation between tufts", Range(0, 1)) = 0.5
    }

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

            #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawIndexedArgs
            #include "UnityIndirect.cginc"
            #include "GrassBlade.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _GrassSpacing, _GrassViewDistance;
                float _GrassHeightMin, _GrassHeightMax, _GrassWidthMin, _GrassWidthMax, _GrassBendMin, _GrassBendMax;
                float _GrassTufting, _GrassHeightVariation;
                float _WindAngle, _WindStrength;
                float _GrassRoot, _GrassTip, _GrassForm, _GrassHollow, _GrassGlow, _GrassSheen, _GrassTint;
            CBUFFER_END

            StructuredBuffer<GrassBlade> _Blades;
            float4 _TerrainOrigin;
            float4 _GrassDraw;   // segments along a blade, root embed (set by the renderer)

            struct GrassVaryings
            {
                float4 positionCS : SV_POSITION;
                half3 colour : TEXCOORD0;
            };

            // The lit ground at a place, from the opaque picture. False when something else covers it. slack is how far it may lie off
            // the plane, in metres.
            bool GrassGround(float3 groundWS, float3 groundNormal, float slack, out float3 colour)
            {
                colour = 0.0;
                float4 clip = TransformWorldToHClip(groundWS);
                if (clip.w <= _ProjectionParams.y || clip.w >= _ProjectionParams.z)
                    return false;
                float4 screen = ComputeScreenPos(clip);
                float2 uv = screen.xy / screen.w;
                // A root just outside the picture takes the nearest ground inside it, or the bottom of the view would be bare.
                float2 inside = clamp(uv, _ScreenSize.zw, 1.0 - _ScreenSize.zw);
                float2 outside = abs(uv - inside);
                if (max(outside.x, outside.y) > 0.25)
                    return false;
                uv = (floor(inside * _ScreenSize.xy) + 0.5) * _ScreenSize.zw;

                // A vertex program has no screen derivatives, so SampleSceneDepth (which has none given) cannot be used here.
                float depth = SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_CameraDepthTexture, uv, 0).r;
            #if !UNITY_REVERSED_Z
                depth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, depth);
            #endif
                // Ground is what lies in the plane through the root. Comparing depths alone fails at a glancing angle, where
                // neighbouring pixels are decimetres apart.
                float3 seen = ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP) - groundWS;
                float allowed = slack + 0.008 * clip.w;
                if (any(outside > 0.0))
                    allowed += 0.15 * length(seen.xz);
                if (abs(dot(seen, groundNormal)) > allowed)
                    return false;
                // Between pixels, or the colour jumps from one to the next as the camera moves.
                colour = SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture, sampler_LinearClamp, inside, 0).rgb;
                return true;
            }

            // The lit ground round a blade's root, averaged over more than a tuft. One place alone carries every speck of the ground's
            // texture up into a blade, which makes a meadow look like noise.
            bool GrassGroundAround(float3 groundWS, float3 groundNormal, float away, out float3 colour)
            {
                static const float2 PLACES[5] = { float2(0.0, 0.0), float2(1.0, 0.3), float2(-0.3, 1.0), float2(-1.0, -0.3), float2(0.3, -1.0) };
                float reach = 0.3 + 0.02 * away;
                float4 sum = 0.0;
                [unroll]
                for (int i = 0; i < 5; i++)
                {
                    float2 beside = PLACES[i] * reach;
                    float3 there;
                    if (GrassGround(groundWS + float3(beside.x, -dot(beside, groundNormal.xz) / max(groundNormal.y, 0.2), beside.y), groundNormal, 0.05 + 0.25 * length(beside), there))
                        sum += float4(there, 1.0);
                }
                colour = sum.rgb / max(sum.a, 1.0);
                return sum.a > 0.0;
            }

            // How much more green than red and blue a colour holds, for its brightness: grass has more of it than stone, peat or mud.
            float GrassGreenness(float3 colour)
            {
                return (2.0 * colour.g - colour.r - colour.b) / max(colour.r + colour.g + colour.b, 1e-4);
            }

            GrassVaryings GrassVertex(
                uint vertexID : SV_VertexID,
                uint instanceID : SV_InstanceID)
            {
                InitIndirectDrawArgs(0);
                uint v = GetIndirectVertexID(vertexID);
                GrassBlade blade = _Blades[GetIndirectInstanceID(instanceID)];
                GrassVaryings output;
                output.positionCS = float4(2.0, 2.0, 2.0, 1.0);   // all vertices in one point: not drawn
                output.colour = 0.0h;

                float3 groundGust = GrassUnpackGround(blade.groundGust);
                float3 groundNormal = float3(groundGust.x, sqrt(saturate(1.0 - dot(groundGust.xy, groundGust.xy))), groundGust.y);
                float3 rootWS = blade.rootHeight.xyz + _TerrainOrigin.xyz;
                float3 ground;
                if (!GrassGroundAround(rootWS + float3(0.0, _GrassDraw.y, 0.0), groundNormal, distance(rootWS, _WorldSpaceCameraPos), ground))
                    return output;

                // At a stream's edge the root may stand among stones or in mud: the greenest of that and three places beside it is taken,
                // two on its land and one the other way, for a stream so narrow that the land across it was found.
                float2 land = GrassUnpackLand(blade.groundGust);
                if (any(land != 0.0))
                {
                    [unroll]
                    for (int k = 0; k < 3; k++)
                    {
                        float along = k == 0 ? 1.1 : (k == 1 ? 2.2 : -1.4);
                        float2 beside = land * along;
                        float3 there;
                        if (GrassGround(rootWS + float3(beside.x, _GrassDraw.y - dot(beside, groundNormal.xz) / max(groundNormal.y, 0.2), beside.y), groundNormal, 0.6 * abs(along), there)
                            && GrassGreenness(there) > GrassGreenness(ground))
                            ground = there;
                    }
                }

                // Two vertices at every joint from the root up, one at the tip.
                float t = float(v >> 1) / _GrassDraw.x;
                float side = t >= 1.0 ? 0.0 : ((v & 1u) != 0u ? 1.0 : -1.0);

                // The blade is an arc of its full length, so bending it does not stretch it.
                float3 widthTint = GrassUnpackWidth(blade.widthTint);
                float2 bend = GrassUnpack(blade.bend);
                float angle = max(length(bend), 1e-3);
                float2 towards = bend / angle;
                float s, c;
                sincos(angle * t, s, c);
                float2 arc = float2(1.0 - c, s) * (blade.rootHeight.w / angle);
                float2 sward;
                float2 across = GrassUnpackRight(blade.rightSward, sward);
                float3 right = float3(across.x, 0.0, across.y);
                float3 positionWS = rootWS + float3(towards.x * arc.x, arc.y, towards.y * arc.x)
                    + right * (side * 0.5 * widthTint.x * (1.0 - t * sqrt(t)));
                output.positionCS = TransformWorldToHClip(positionWS);

                // Shade round the ground's colour. The light follows the sward as a whole, the way it is combed and blown, not each blade,
                // and the shade lies in its hollows. Single blades show only up close.
                float3 toView = _WorldSpaceCameraPos - positionWS;
                float away = length(toView);
                toView /= away;
                float close = 1.0 - smoothstep(3.0, 14.0, away);
                float3 normal = normalize(groundNormal + float3(sward.x, 0.0, sward.y) * 0.8 + right * (0.2 * side * close));
                float3 sun = _MainLightPosition.xyz;
                float lit = (dot(normal, sun) + 0.9) / max(dot(groundNormal, sun) + 0.9, 0.4);
                float through = pow(saturate(dot(-toView, sun)), 3.0) * lerp(0.6, t, close);
                float3 shade = lerp(0.5 * (_GrassRoot + _GrassTip), lerp(_GrassRoot, _GrassTip, t), close) * lerp(1.0, clamp(lit, 0.6, 1.35), _GrassForm);
                shade *= 1.0 + _GrassHollow * (0.25 - 0.75 * widthTint.z * lerp(1.0, 1.0 - 0.5 * t, close));
                shade *= lerp(1.0, lerp(float3(0.80, 0.94, 0.82), float3(1.18, 1.08, 0.84), widthTint.y), _GrassTint);
                shade += through * _GrassGlow * float3(1.1, 1.0, 0.45) + groundGust.z * lerp(0.35, t * t, close) * _GrassSheen;
                shade = lerp(shade, 1.0, smoothstep(0.2, 0.9, away / _GrassViewDistance));
                output.colour = (half3)(ground * shade);
                return output;
            }

            half4 GrassFragment(GrassVaryings input) : SV_Target
            {
                // The ground's colour already holds lighting, shadows and fog; ordinary post-processing runs once on the result.
                return half4(input.colour, 1.0h);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
