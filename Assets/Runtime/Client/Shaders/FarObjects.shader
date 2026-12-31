Shader "Ninth Age/Far Objects"
{
    // Drawn by Game.Client.Rendering.FarObjects, never on a renderer: one quad (corners -1..1) instanced from _FarObjects
    // (x, z, scale, prototype | seed << 16). Each stands on the far ground, read from the far terrain's own height
    // textures (FarTerrain.Share binds _FarHeights, _FarLevel, _FarHeight) at the level and morph the far terrain uses at
    // that distance, turned by a yaw from its seed, and faces the camera. Its prototype's impostor is a slice of
    // _FarObjectAlbedo / _FarObjectNormal: NA_FAR_VIEWS x NA_FAR_VIEWS views over the upper hemisphere, laid out
    // hemi-octahedrally (FarObjectsBake.ViewDirection). The four views nearest the direction to the camera are blended.
    // Lighting is the sun (wrapped, for foliage) shadowed by the far terrain's baked horizon, plus ambient. Objects under
    // water are dropped, and the last 15% of the range dissolves.
    Properties
    {
        [NoScaleOffset] _FarObjectAlbedo ("Impostor albedo", 2DArray) = "" {}
        [NoScaleOffset] _FarObjectNormal ("Impostor normal", 2DArray) = "" {}
        _Wrap ("Light wrap", Range(0, 1)) = 0.35
        _Brightness ("Brightness", Range(0.5, 2)) = 1
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

    #define NA_FAR_LEVELS 8
    #define NA_FAR_TEXTURE 512.0
    #define NA_FAR_RANGE_CELLS 96.0   // FarTerrain.RANGE_CELLS
    #define NA_FAR_MORPH_FROM 0.8     // FarTerrain.shader
    #define NA_FAR_BASE_CELL 4.0      // FarTerrain.BASE_CELL_METRES
    #define NA_FAR_VIEWS 8            // FarObjectsBake.VIEWS
    #define NA_FAR_UNDERWATER 0.5     // metres of water over the ground that hide an object

    CBUFFER_START(UnityPerMaterial)
        half _Wrap;
        half _Brightness;
    CBUFFER_END

    struct NAFarObject
    {
        float x;
        float z;
        float scale;
        uint protoSeed;
    };

    StructuredBuffer<NAFarObject> _FarObjects;
    StructuredBuffer<float4> _FarProtos;       // radius, centre x, y, z (metres at scale 1, yaw 0)
    float4 _FarObjectRange;                   // range, where the dissolve starts
    TEXTURE2D_ARRAY(_FarObjectAlbedo);
    SAMPLER(sampler_FarObjectAlbedo);
    TEXTURE2D_ARRAY(_FarObjectNormal);
    SAMPLER(sampler_FarObjectNormal);

    // Shared with the far terrain (FarTerrain.Share).
    TEXTURE2D_ARRAY(_FarHeights);
    SAMPLER(sampler_FarHeights);
    TEXTURE2D_ARRAY(_FarHorizon);
    SAMPLER(sampler_FarHorizon);
    float4 _FarHorizonLevel[2];
    float4 _FarLevel[NA_FAR_LEVELS];
    float4 _FarHeight;
    float4 _NAWorldOffset;   // the floating origin (ClientPositionManager): world = drawn position + this

    // As FarTerrain.shader: ground and water surface in metres from one level's texture.
    float2 NAFarSample(float2 xz, int level)
    {
        float4 l = _FarLevel[level];
        float2 uv = ((xz - l.xy) * l.z + 0.5) / NA_FAR_TEXTURE;
        return _FarHeight.x + SAMPLE_TEXTURE2D_ARRAY_LOD(_FarHeights, sampler_FarHeights, uv, level, 0).rg * _FarHeight.y;
    }

    float NAFarMorph(int level, float d)
    {
        if (level >= NA_FAR_LEVELS - 1) return 0.0;
        float range = NA_FAR_RANGE_CELLS * _FarLevel[level].w;
        return saturate((d - NA_FAR_MORPH_FROM * range) / ((1.0 - NA_FAR_MORPH_FROM) * range));
    }

    // Ground and water at a place d metres from the camera: the finest level whose range reaches d, morphed on toward
    // the next two as the far terrain morphs its patches, so an object stands on the ground that is drawn.
    float2 NAFarGround(float2 xz, float d)
    {
        int level = clamp((int)ceil(log2(max(d, 1.0) / (NA_FAR_RANGE_CELLS * NA_FAR_BASE_CELL))), 0, NA_FAR_LEVELS - 1);
        int l1 = min(level + 1, NA_FAR_LEVELS - 1), l2 = min(level + 2, NA_FAR_LEVELS - 1);
        float a1 = NAFarMorph(level, d), a2 = NAFarMorph(l1, d);
        return lerp(lerp(NAFarSample(xz, level), NAFarSample(xz, l1), a1), NAFarSample(xz, l2), a2);
    }

    // Hemi-octahedral: a direction with y >= 0 to the square -1..1 (FarObjectsBake.ViewDirection is the inverse).
    float2 NAFarHemiOct(float3 d)
    {
        d.y = max(d.y, 0.0);
        d /= (abs(d.x) + abs(d.y) + abs(d.z));
        return float2(d.x + d.z, d.z - d.x);
    }

    float2 NAFarRotate(float2 v, float c, float s)
    {
        return float2(c * v.x - s * v.y, s * v.x + c * v.y);
    }

    struct NAFarObjectAttributes
    {
        float3 corner : POSITION;
        uint instance : SV_InstanceID;
    };

    struct NAFarObjectVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float2 local : TEXCOORD1;                    // 0..1 across the quad
        nointerpolation float4 view : TEXCOORD2;    // nearest lower view (column, row), blend toward the next (x, y)
        nointerpolation float4 info : TEXCOORD3;    // prototype, cos yaw, sin yaw, dissolve (1 kept .. 0 gone)
    };

    NAFarObjectVaryings NAFarObjectVertex(NAFarObjectAttributes input)
    {
        NAFarObjectVaryings output = (NAFarObjectVaryings)0;
        NAFarObject o = _FarObjects[input.instance];
        uint proto = o.protoSeed & 0xFFFFu;
        float yaw = (o.protoSeed >> 16) * (2.0 * PI / 65536.0);
        float c = cos(yaw), s = sin(yaw);
        float4 p = _FarProtos[proto];

        float2 xz = float2(o.x, o.z);
        float3 eye = _WorldSpaceCameraPos + _NAWorldOffset.xyz;   // all of this is in world metres
        float d = distance(xz, eye.xz);
        float2 ground = NAFarGround(xz, d);
        float depth = max(ground.y - ground.x, _FarHeight.z - ground.x);
        if (depth > NA_FAR_UNDERWATER || d > _FarObjectRange.x)
        {
            output.positionCS = asfloat(0x7FC00000u).xxxx;   // NaN: the quad is dropped
            return output;
        }

        float2 offset = NAFarRotate(p.yw, c, s) * o.scale;
        float3 centre = float3(xz.x + offset.x, ground.x + p.z * o.scale, xz.y + offset.y);
        float3 v = normalize(eye - centre);
        float3 vo = float3(0.0, v.y, 0.0);
        vo.xz = NAFarRotate(v.xz, c, -s);   // the view in the prototype's own frame

        // The same camera frame the bake drew its views with (Quaternion.LookRotation(-view, up)).
        float3 forward = -vo;
        float3 up = abs(vo.y) > 0.999 ? float3(0.0, 0.0, 1.0) : float3(0.0, 1.0, 0.0);
        float3 right = normalize(cross(up, forward));
        float3 cameraUp = cross(forward, right);
        float3 rightWS = float3(0.0, right.y, 0.0), upWS = float3(0.0, cameraUp.y, 0.0);
        rightWS.xz = NAFarRotate(right.xz, c, s);
        upWS.xz = NAFarRotate(cameraUp.xz, c, s);

        float size = p.x * o.scale;
        output.positionWS = centre + (rightWS * input.corner.x + upWS * input.corner.y) * size;
        output.positionCS = TransformWorldToHClip(output.positionWS - _NAWorldOffset.xyz);
        output.local = input.corner.xy * 0.5 + 0.5;

        float2 grid = (NAFarHemiOct(vo) * 0.5 + 0.5) * (NA_FAR_VIEWS - 1.0);
        float2 lower = clamp(floor(grid), 0.0, NA_FAR_VIEWS - 2.0);
        output.view = float4(lower, saturate(grid - lower));
        output.info = float4(proto, c, s, saturate((_FarObjectRange.x - d) / max(_FarObjectRange.x - _FarObjectRange.y, 1.0)));
        return output;
    }

    #define NA_FAR_DIRECTIONS 16
    #define NA_FAR_PENUMBRA_DEGREES 1.5

    // How much of the sun reaches a place past the baked horizon (0 behind a mountain, 1 in the open).
    half NAFarSunVisibility(float2 xz, float3 sunDirection)
    {
        float elevation = degrees(asin(clamp(sunDirection.y, -1.0, 1.0)));
        float azimuth = atan2(sunDirection.x, sunDirection.z);
        float a = (azimuth < 0.0 ? azimuth + 2.0 * PI : azimuth) / (2.0 * PI / NA_FAR_DIRECTIONS);
        uint k0 = (uint)floor(a) % NA_FAR_DIRECTIONS;
        uint k1 = (k0 + 1u) % NA_FAR_DIRECTIONS;
        float t = frac(a);
        float horizon = 0.0;
        [unroll] for (uint h = 0u; h < 2u; h++)
        {
            float4 l = _FarHorizonLevel[h];
            float2 uv = (xz - l.xy) * l.z / NA_FAR_TEXTURE;
            if (l.w == 0.0 || any(uv < 0.0) || any(uv > 1.0)) continue;
            float4 s0 = SAMPLE_TEXTURE2D_ARRAY_LOD(_FarHorizon, sampler_FarHorizon, uv, h * 4u + (k0 >> 2), 0);
            float4 s1 = SAMPLE_TEXTURE2D_ARRAY_LOD(_FarHorizon, sampler_FarHorizon, uv, h * 4u + (k1 >> 2), 0);
            float v = lerp(s0[k0 & 3u], s1[k1 & 3u], t);
            horizon = max(horizon, v * v * 90.0);
        }
        return (half)smoothstep(-NA_FAR_PENUMBRA_DEGREES, NA_FAR_PENUMBRA_DEGREES, elevation - horizon);
    }

    // The impostor's albedo (alpha = coverage) and world normal at a pixel, from the four nearest views. Drops the
    // pixel where it is not covered or dissolved.
    half4 NAFarImpostor(NAFarObjectVaryings input, out float3 normalWS)
    {
        float2 dx = ddx(input.local) / NA_FAR_VIEWS, dy = ddy(input.local) / NA_FAR_VIEWS;
        half4 albedo = 0.0h;
        float3 normal = 0.0;
        [unroll] for (int k = 0; k < 4; k++)
        {
            float2 next = float2(k & 1, k >> 1);
            float2 w2 = lerp(1.0 - input.view.zw, input.view.zw, next);
            float w = w2.x * w2.y;
            float2 uv = (input.view.xy + next + input.local) / NA_FAR_VIEWS;
            albedo += w * SAMPLE_TEXTURE2D_ARRAY_GRAD(_FarObjectAlbedo, sampler_FarObjectAlbedo, uv, input.info.x, dx, dy);
            normal += w * SAMPLE_TEXTURE2D_ARRAY_GRAD(_FarObjectNormal, sampler_FarObjectNormal, uv, input.info.x, dx, dy).rgb;
        }
        clip(albedo.a - 0.5h);
        float noise = frac(52.9829189 * frac(dot(input.positionCS.xy, float2(0.06711056, 0.00583715))));
        clip(input.info.w - noise);
        float3 n = normal * 2.0 - 1.0;
        normalWS = float3(0.0, n.y, 0.0);
        normalWS.xz = NAFarRotate(n.xz, input.info.y, input.info.z);
        normalWS = normalize(normalWS);
        return albedo;
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex NAFarObjectVertex
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            half4 Fragment(NAFarObjectVaryings input) : SV_Target
            {
                float3 n;
                half4 albedo = NAFarImpostor(input, n);
                Light sun = GetMainLight();
                half visible = NAFarSunVisibility(input.positionWS.xz, sun.direction);
                half lit = (half)saturate((dot(n, sun.direction) + _Wrap) / (1.0 + _Wrap));
                half3 light = sun.color * (lit * visible) + SampleSH(n);
                return half4(albedo.rgb * _Brightness * light, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex NAFarObjectVertex
            #pragma fragment Fragment

            half Fragment(NAFarObjectVaryings input) : SV_Target
            {
                float3 n;
                NAFarImpostor(input, n);
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex NAFarObjectVertex
            #pragma fragment Fragment

            half4 Fragment(NAFarObjectVaryings input) : SV_Target
            {
                float3 n;
                NAFarImpostor(input, n);
                return half4(n, 0.0);
            }
            ENDHLSL
        }
    }
}
