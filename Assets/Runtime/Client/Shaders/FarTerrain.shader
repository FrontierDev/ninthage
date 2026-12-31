Shader "Ninth Age/Far Terrain"
{
    // Drawn by Game.Client.Rendering.FarTerrain, never on a renderer: one GRID x GRID patch mesh, instanced from
    // _FarPatches (x, z of the patch's min corner, cell metres, level). Heights come from _FarHeights, one 512 x 512 R16
    // slice per level, texel (0, 0) at _FarLevel[l].xy. Each vertex morphs toward the next two coarser levels with ground
    // distance from _FarCamera, so every patch computes the same position and height for a shared point (no cracks).
    // Inside loaded chunks (_FarHole, _FarHoleMask) the ground sinks NA_FAR_HOLE_DROP metres under the real terrain.
    // The colour is the baked far colour (_FarColours, one BC1 texel per cell, sRGB), blended between levels like the
    // normal. Lighting is the main light and ambient only; the main light is shadowed by the baked horizon (_FarHorizon:
    // per cell, the horizon angle in 16 directions, levels 3 and 5), so mountains shade the ground behind them when the
    // sun is low. The atmospheric perspective pass adds haze from depth.
    Properties
    {
        _ColourScale ("Colour brightness", Range(0.5, 2)) = 1
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

    #define NA_FAR_LEVELS 8
    #define NA_FAR_TEXTURE 512.0
    #define NA_FAR_RANGE_CELLS 96.0   // FarTerrain.RANGE_CELLS
    #define NA_FAR_MORPH_FROM 0.8     // a level morphs to the next over the last 20% of its range
    #define NA_FAR_OFFSET -128.0      // FarTerrain.WORLD_OFFSET
    #define NA_FAR_HOLE_DROP 40.0

    CBUFFER_START(UnityPerMaterial)
        half _ColourScale;
    CBUFFER_END

    TEXTURE2D_ARRAY(_FarHeights);
    SAMPLER(sampler_FarHeights);
    TEXTURE2D_ARRAY(_FarColours);
    SAMPLER(sampler_FarColours);
    TEXTURE2D_ARRAY(_FarHorizon);      // slices 4h..4h+3: horizon level h, directions 4s..4s+3 in RGBA, sqrt(degrees / 90)
    SAMPLER(sampler_FarHorizon);
    float4 _FarHorizonLevel[2];        // texel (0, 0) world x, z; 1 / cell; 1 when filled
    StructuredBuffer<float4> _FarPatches;
    float4 _FarLevel[NA_FAR_LEVELS];   // texel (0, 0) world x, z; 1 / cell; cell
    float4 _FarHeight;                 // height min, height range, sea level
    float4 _FarCamera;                 // eye x, y, z
    float4 _FarHole;                   // window min x, z; chunk metres; chunks per side
    #define NA_FAR_HOLE_WORDS 8
    float _FarHoleBits[NA_FAR_HOLE_WORDS];   // which chunks of the window are loaded: bit (z * side + x), 16 bits a float
    float4 _NAWorldOffset;             // the floating origin (ClientPositionManager): world = drawn position + this

    // Height in metres at a world place, from one level's texture (bilinear; exact on that level's grid).
    float NAFarHeight(float2 xz, int level)
    {
        float4 l = _FarLevel[level];
        float2 uv = ((xz - l.xy) * l.z + 0.5) / NA_FAR_TEXTURE;
        return _FarHeight.x + SAMPLE_TEXTURE2D_ARRAY_LOD(_FarHeights, sampler_FarHeights, uv, level, 0).r * _FarHeight.y;
    }

    // How far a level has morphed into the next at ground distance d (0..1); the top level never morphs.
    float NAFarMorph(int level, float d)
    {
        if (level >= NA_FAR_LEVELS - 1) return 0.0;
        float range = NA_FAR_RANGE_CELLS * _FarLevel[level].w;
        return saturate((d - NA_FAR_MORPH_FROM * range) / ((1.0 - NA_FAR_MORPH_FROM) * range));
    }

    // Moves a point on a grid of spacing cell toward the grid twice as coarse: odd corners slide onto even ones.
    float2 NAFarSnap(float2 xz, float cell, float alpha)
    {
        float coarse = 2.0 * cell;
        float2 f = frac((xz - NA_FAR_OFFSET) / coarse);
        return xz - f * coarse * alpha;
    }

    // Whether every chunk touching a place has its terrain loaded.
    bool NAFarInHole(float2 xz)
    {
        float size = _FarHole.w;
        [unroll] for (int i = 0; i < 4; i++)
        {
            float2 p = xz + float2((i & 1) ? 0.5 : -0.5, (i & 2) ? 0.5 : -0.5);
            float2 c = floor((p - _FarHole.xy) / _FarHole.z);
            if (any(c < 0.0) || any(c >= size)) return false;
            uint bit = (uint)(c.y * size + c.x);
            uint word = (uint)_FarHoleBits[bit >> 4];
            if (((word >> (bit & 15u)) & 1u) == 0u) return false;
        }
        return true;
    }

    struct NAFarAttributes
    {
        float3 grid : POSITION;
        uint instance : SV_InstanceID;
    };

    struct NAFarVaryings
    {
        float4 positionCS : SV_POSITION;
        float3 positionWS : TEXCOORD0;
        float lod : TEXCOORD1;     // level + morph, for the normal
    };

    NAFarVaryings NAFarVertex(NAFarAttributes input)
    {
        float4 patch = _FarPatches[input.instance];
        int level = (int)patch.w;
        float cell = patch.z;
        float2 xz = patch.xy + input.grid.xz * cell;
        float d = distance(xz, _FarCamera.xz);
        float a1 = NAFarMorph(level, d);
        float a2 = NAFarMorph(min(level + 1, NA_FAR_LEVELS - 1), d);
        xz = NAFarSnap(xz, cell, a1);
        xz = NAFarSnap(xz, 2.0 * cell, a2);
        int l1 = min(level + 1, NA_FAR_LEVELS - 1), l2 = min(level + 2, NA_FAR_LEVELS - 1);
        float h = lerp(lerp(NAFarHeight(xz, level), NAFarHeight(xz, l1), a1), NAFarHeight(xz, l2), a2);
        if (NAFarInHole(xz)) h -= NA_FAR_HOLE_DROP;

        NAFarVaryings output;
        output.positionWS = float3(xz.x, h, xz.y);
        output.positionCS = TransformWorldToHClip(output.positionWS - _NAWorldOffset.xyz);   // positionWS stays in world metres
        output.lod = level + a1 + a2;
        return output;
    }

    // The ground normal at a place from one level's heights, one cell either side.
    float3 NAFarNormalAt(float2 xz, int level)
    {
        float c = _FarLevel[level].w;
        float hx = NAFarHeight(xz + float2(c, 0), level) - NAFarHeight(xz - float2(c, 0), level);
        float hz = NAFarHeight(xz + float2(0, c), level) - NAFarHeight(xz - float2(0, c), level);
        return normalize(float3(-hx, 2.0 * c, -hz));
    }

    // The baked colour at a place from one level's colour texture (texel centres at cell centres).
    half3 NAFarColourAt(float2 xz, int level)
    {
        float4 l = _FarLevel[level];
        float2 uv = (xz - l.xy) * l.z / NA_FAR_TEXTURE;
        return SAMPLE_TEXTURE2D_ARRAY_LOD(_FarColours, sampler_FarColours, uv, level, 0).rgb;
    }

    half3 NAFarColour(NAFarVaryings input)
    {
        float lod = clamp(input.lod, 0.0, NA_FAR_LEVELS - 1.0);
        int l0 = (int)floor(lod);
        int l1 = min(l0 + 1, NA_FAR_LEVELS - 1);
        return lerp(NAFarColourAt(input.positionWS.xz, l0), NAFarColourAt(input.positionWS.xz, l1), frac(lod)) * _ColourScale;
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

    float3 NAFarNormal(NAFarVaryings input)
    {
        float lod = clamp(input.lod, 0.0, NA_FAR_LEVELS - 1.0);
        int l0 = (int)floor(lod);
        int l1 = min(l0 + 1, NA_FAR_LEVELS - 1);
        return normalize(lerp(NAFarNormalAt(input.positionWS.xz, l0), NAFarNormalAt(input.positionWS.xz, l1), frac(lod)));
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry+10" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex NAFarVertex
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            half4 Fragment(NAFarVaryings input) : SV_Target
            {
                float3 n = NAFarNormal(input);
                half3 albedo = NAFarColour(input);

                Light sun = GetMainLight();
                half visible = NAFarSunVisibility(input.positionWS.xz, sun.direction);
                half3 light = sun.color * (saturate(dot(n, sun.direction)) * visible) + SampleSH(n);
                return half4(albedo * light, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex NAFarVertex
            #pragma fragment Fragment

            half Fragment(NAFarVaryings input) : SV_Target
            {
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex NAFarVertex
            #pragma fragment Fragment

            half4 Fragment(NAFarVaryings input) : SV_Target
            {
                return half4(NAFarNormal(input), 0.0);
            }
            ENDHLSL
        }
    }
}
