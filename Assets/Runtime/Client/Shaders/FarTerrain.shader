Shader "Ninth Age/Far Terrain"
{
    // Drawn by Game.Client.Rendering.FarTerrain, never on a renderer: one GRID x GRID patch mesh, instanced from
    // _FarPatches (x, z of the patch's min corner, cell metres, level). Heights come from _FarHeights, one 512 x 512 R16
    // slice per level, texel (0, 0) at _FarLevel[l].xy. Each vertex morphs toward the next two coarser levels with ground
    // distance from _FarCamera, so every patch computes the same position and height for a shared point (no cracks).
    // Inside loaded chunks (_FarHole, _FarHoleMask) the ground sinks NA_FAR_HOLE_DROP metres under the real terrain.
    // The colour is the baked far colour (_FarColours, one BC1 texel per cell, sRGB). Colour and normal are read from the
    // finest level the pixel needs and whose texture holds the place (not the coarser level the mesh is drawn at), so the
    // ground keeps its detail out to the edge of each level's texture. The near terrain's large mottling and its rock beds
    // (on steep ground, the same layered relief picture at the same size) are drawn as the terrain shader draws them.
    // Lighting is URP's own (BRDF, main light, ambient with sky occlusion and reflections), as on the near terrain. The
    // main light is shadowed by the baked horizon (_FarHorizon: per cell, the horizon angle in 16 directions, levels 3 and
    // 5), which also gives the share of the sky each place sees. The atmospheric perspective pass adds haze from depth.
    Properties
    {
        _ColourScale ("Colour brightness", Range(0.5, 2)) = 1
        _Smoothness ("Smoothness", Range(0, 1)) = 0.15
        [NoScaleOffset] _RockRelief ("Relief pictures (the cliff material's)", 2DArray) = "" {}
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

    #define NA_FAR_LEVELS 8
    #define NA_FAR_TEXTURE 512.0
    #define NA_FAR_RANGE_CELLS 96.0   // FarTerrain.RANGE_CELLS
    #define NA_FAR_MORPH_FROM 0.8     // a level morphs to the next over the last 20% of its range
    #define NA_FAR_OFFSET -128.0      // FarTerrain.WORLD_OFFSET
    #define NA_FAR_HOLE_DROP 40.0

    #define NA_FAR_TEXTURE_MARGIN 64.0      // texels kept off a level's texture edge (it recentres every 48 cells)
    #define NA_FAR_TEXTURE_FADE 32.0        // texels inside that over which the next level takes over
    // As TerrainArraySurface.hlsl draws the near terrain:
    #define NA_MACRO_LARGE_METRES 180.0
    #define NA_MACRO_MEDIUM_METRES 45.0
    #define NA_MACRO_SATURATION_METRES 300.0
    #define NA_MACRO_LARGE_WEIGHT 0.6
    #define NA_MACRO_DARKEST 0.82
    #define NA_MACRO_LIGHTEST 1.12
    #define NA_MACRO_SATURATION 0.08
    #define NA_TERRAIN_BED_PICTURE 1.0
    #define NA_TERRAIN_BED_METRES 8.0
    #define NA_TERRAIN_BED_DEPTH 0.34
    #define NA_TERRAIN_BED_SLOPE 60.0
    #define NA_TERRAIN_BED_BROAD 4.7
    #define NA_TERRAIN_BED_BROAD_SHARE 0.6
    #define NA_TERRAIN_BED_FLAT_COS 0.85    // 32 degrees: no beds
    #define NA_TERRAIN_BED_STEEP_COS 0.78   // 39 degrees: full beds
    #define NA_TERRAIN_BED_DARK 0.42
    #define NA_TERRAIN_BED_PALE 0.55
    #define NA_TERRAIN_BED_SHADE 0.55

    CBUFFER_START(UnityPerMaterial)
        half _ColourScale;
        half _Smoothness;
    CBUFFER_END

    TEXTURE2D_ARRAY(_RockRelief);
    SAMPLER(sampler_RockRelief);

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

    // The level colour and normal are read from at a place: the one its pixel's footprint asks for, but no finer than the
    // finest level whose texture holds the place. Near a level's texture edge the next level takes over smoothly.
    float NAFarSurfaceLevel(float2 xz)
    {
        float2 dx = ddx(xz), dy = ddy(xz);
        float footprint = max(sqrt(max(dot(dx, dx), dot(dy, dy))), 1e-3);
        float wanted = log2(footprint / _FarLevel[0].w);
        float finest = NA_FAR_LEVELS - 1.0;
        [unroll] for (int l = NA_FAR_LEVELS - 2; l >= 0; l--)
        {
            float2 t = (xz - _FarLevel[l].xy) * _FarLevel[l].z;                 // texels from the texture's corner
            float edge = min(min(t.x, t.y), min(NA_FAR_TEXTURE - t.x, NA_FAR_TEXTURE - t.y)) - NA_FAR_TEXTURE_MARGIN;
            float inside = saturate(edge / NA_FAR_TEXTURE_FADE);
            if (inside > 0.0) finest = min(finest, l + 1.0 - inside);
        }
        return clamp(max(wanted, finest), 0.0, NA_FAR_LEVELS - 1.0);
    }

    half3 NAFarColour(NAFarVaryings input, float level)
    {
        int l0 = (int)floor(level);
        int l1 = min(l0 + 1, NA_FAR_LEVELS - 1);
        return lerp(NAFarColourAt(input.positionWS.xz, l0), NAFarColourAt(input.positionWS.xz, l1), frac(level)) * _ColourScale;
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

    float3 NAFarNormal(NAFarVaryings input, float level)
    {
        int l0 = (int)floor(level);
        int l1 = min(l0 + 1, NA_FAR_LEVELS - 1);
        return normalize(lerp(NAFarNormalAt(input.positionWS.xz, l0), NAFarNormalAt(input.positionWS.xz, l1), frac(level)));
    }

    // The share of the sky a place sees (cosine-weighted), from the horizon angles of the finer filled horizon level.
    half NAFarSkyVisibility(float2 xz)
    {
        [unroll] for (uint h = 0u; h < 2u; h++)
        {
            float4 l = _FarHorizonLevel[h];
            float2 uv = (xz - l.xy) * l.z / NA_FAR_TEXTURE;
            if (l.w == 0.0 || any(uv < 0.0) || any(uv > 1.0)) continue;
            float sum = 0.0;
            [unroll] for (uint s = 0u; s < 4u; s++)
            {
                float4 v = SAMPLE_TEXTURE2D_ARRAY_LOD(_FarHorizon, sampler_FarHorizon, uv, h * 4u + s, 0);
                float4 c = cos(v * v * (0.5 * PI));       // cos(horizon angle); stored as sqrt(degrees / 90)
                sum += dot(c * c, 0.25);
            }
            return (half)(sum * 0.25);
        }
        return 1.0h;
    }

    // As NARuleValueNoise in TerrainRules.hlsl: value noise in [0, 1) with smoothstep-faded cells.
    uint NAFarHash(uint x)
    {
        x ^= x >> 16; x *= 0x7feb352dU;
        x ^= x >> 15; x *= 0x846ca68bU;
        x ^= x >> 16;
        return x;
    }

    float NAFarLattice(int2 cell, uint seed)
    {
        return (NAFarHash(NAFarHash((uint)cell.x * 0x9E3779B1U + seed * 0x85EBCA6BU) ^ ((uint)cell.y * 0xC2B2AE35U)) >> 8) * (1.0 / 16777216.0);
    }

    float NAFarValueNoise(float2 p, uint seed)
    {
        float2 cell = floor(p);
        float2 f = p - cell;
        float2 u = f * f * (3.0 - 2.0 * f);
        int2 c = (int2)cell;
        return lerp(lerp(NAFarLattice(c, seed), NAFarLattice(c + int2(1, 0), seed), u.x),
            lerp(NAFarLattice(c + int2(0, 1), seed), NAFarLattice(c + int2(1, 1), seed), u.x), u.y);
    }

    // The near terrain's large light and dark mottling and saturation drift (TerrainArraySurface.hlsl), at world xz.
    half3 NAFarMottle(half3 albedo, float2 xz)
    {
        float mottling = NAFarValueNoise(xz / NA_MACRO_LARGE_METRES, 601u) * NA_MACRO_LARGE_WEIGHT
            + NAFarValueNoise(xz / NA_MACRO_MEDIUM_METRES, 602u) * (1.0 - NA_MACRO_LARGE_WEIGHT);
        albedo *= (half)lerp(NA_MACRO_DARKEST, NA_MACRO_LIGHTEST, mottling);
        half luma = dot(albedo, half3(0.299, 0.587, 0.114));
        return lerp(luma, albedo, (half)(1.0 + (NAFarValueNoise(xz / NA_MACRO_SATURATION_METRES, 603u) - 0.5) * 2.0 * NA_MACRO_SATURATION));
    }

    // The near terrain's rock beds on steep ground (NATerrainRockBeds in TerrainArraySurface.hlsl): the layered relief
    // picture at the same size, read in world metres so it lines up with the near terrain's, bending the normal and darkening
    // the hollows. Two texture reads, only where the ground is steep.
    void NAFarRockBeds(float3 worldPosition, float3 n, inout half3 albedo, inout float3 normal, inout half occlusion)
    {
        // The near terrain draws beds on bare rock: the rules paint the Rock face from about 35 degrees, and the cliff meshes
        // (baked into the far colour from 37 degrees) are all rock. The far ground follows the slope alone, whatever the
        // rock's colour.
        float share = 1.0 - smoothstep(NA_TERRAIN_BED_STEEP_COS, NA_TERRAIN_BED_FLAT_COS, n.y);
        [branch]
        if (share <= 0.0) return;
        float3 dpdx = ddx(worldPosition), dpdy = ddy(worldPosition);
        bool sideIsX = abs(n.x) > abs(n.z);
        float2 across = sideIsX ? dpdx.zy : dpdx.xy, down = sideIsX ? dpdy.zy : dpdy.xy;
        float wide = NA_TERRAIN_BED_METRES * NA_TERRAIN_BED_BROAD;
        float2 place = sideIsX ? worldPosition.zy : worldPosition.xy;
        float4 fine = SAMPLE_TEXTURE2D_ARRAY_GRAD(_RockRelief, sampler_RockRelief, place / NA_TERRAIN_BED_METRES,
            NA_TERRAIN_BED_PICTURE, across / NA_TERRAIN_BED_METRES, down / NA_TERRAIN_BED_METRES);
        float4 broad = SAMPLE_TEXTURE2D_ARRAY_GRAD(_RockRelief, sampler_RockRelief, place / wide + 0.37,
            NA_TERRAIN_BED_PICTURE, across / wide, down / wide);
        float2 fineSlope = fine.rg * 2.0 - 1.0, broadSlope = broad.rg * 2.0 - 1.0;
        float2 along = (fineSlope * abs(fineSlope) + NA_TERRAIN_BED_BROAD_SHARE * broadSlope * abs(broadSlope))
            * (NA_TERRAIN_BED_SLOPE * NA_TERRAIN_BED_DEPTH / NA_TERRAIN_BED_METRES) * share;
        float3 slope = sideIsX ? float3(0.0, along.y, along.x) : float3(along.x, 0.0, along.y);
        slope -= n * dot(slope, n);
        normal = normalize(normal - slope);
        float worn = 0.55 * (2.0 * fine.a - 1.0) + 0.35 * (2.0 * broad.a - 1.0);
        float tint = worn < 0.0 ? lerp(1.0, NA_TERRAIN_BED_DARK, saturate(-worn)) : 1.0 + NA_TERRAIN_BED_PALE * saturate(worn);
        albedo *= (half)lerp(1.0, tint, share);
        occlusion *= (half)lerp(1.0, lerp(NA_TERRAIN_BED_SHADE, 1.0, smoothstep(0.1, 0.55, fine.a + 0.25 * fine.b)), share);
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
                float level = NAFarSurfaceLevel(input.positionWS.xz);
                float3 n = NAFarNormal(input, level);
                half3 albedo = NAFarMottle(NAFarColour(input, level), input.positionWS.xz);
                float3 normal = n;
                half occlusion = NAFarSkyVisibility(input.positionWS.xz);
                NAFarRockBeds(input.positionWS, n, albedo, normal, occlusion);

                // URP's own lighting, as the near terrain gets it, in drawn space (world minus the floating origin).
                float3 drawn = input.positionWS - _NAWorldOffset.xyz;
                half3 view = (half3)normalize(_WorldSpaceCameraPos - drawn);
                half alpha = 1.0h;
                BRDFData brdf;
                InitializeBRDFData(albedo, 0.0h, half3(0.0h, 0.0h, 0.0h), _Smoothness, alpha, brdf);
                Light sun = GetMainLight();
                sun.distanceAttenuation = 1.0h; // unity_LightData is per renderer; these patches have none (RenderMeshPrimitives)
                sun.shadowAttenuation = NAFarSunVisibility(input.positionWS.xz, sun.direction);
                half3 colour = GlobalIllumination(brdf, SampleSH((half3)normal), occlusion, drawn, (half3)normal, view);
                colour += LightingPhysicallyBased(brdf, sun, (half3)normal, view);
                return half4(colour, 1.0);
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
                return half4(NAFarNormal(input, NAFarSurfaceLevel(input.positionWS.xz)), 0.0);
            }
            ENDHLSL
        }
    }
}
