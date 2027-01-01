#ifndef NINTH_AGE_STRUCTURE_SURFACE_INCLUDED
#define NINTH_AGE_STRUCTURE_SURFACE_INCLUDED

// The surface of the studio's buildings. Their meshes are plain block-outs; coursed stone, rubble, plaster, planks, logs, shingles, thatch
// and tiles are worked out for each pixel from formulas (no pictures), into which the line of sight is followed out to about 30 m.
// Stone is the local rock of the terrain (as for Rock.shader) or a palette rock named on the material.
// Include after TerrainArraySurface.hlsl (NA_ARRAY_MESH defined) and RockSurface.hlsl.
//
// MESH CONTRACT (StructureMeshData in the Tree Studio writes it):
//   UV0   = place on the face in metres: x along the face (the tangent), y up the face (the bitangent; up the slope on a roof).
//   UV1   = layer, unit height, unit length, seed. Layer: 0 coursed stone, 1 rubble, 2 plaster over stone, 3 planks, 4 logs,
//           5 shingles, 6 thatch, 7 clay tiles, 8 slate, 9 trim (gold by default), 10 leaded glass (glows), 11 iron. Unit height: a
//           course, a row, a log (m); for glass the size of a diamond pane. Unit length: a block,
//           a plank's width, a shingle (m). Seed: any number.
//   COLOR = open to the sky, edge (0.5 flat, up to 1 convex, down to 0 concave), unused, stain and soot (0..1).
//   TANGENT: xyz along UV0.x; w so that cross(normal, tangent.xyz) * w points along UV0.y.

#define NA_ST_DEEP_FROM 18.0         // camera distance over which the surface ceases to be moved by its height
#define NA_ST_DEEP_END 30.0
#define NA_ST_STEPS_LEAST 6.0
#define NA_ST_STEPS_MOST 16.0
#define NA_ST_SOIL 0.4               // metres above the ground up to which the ground's own material climbs the wall

CBUFFER_START(UnityPerMaterial)
    float _StoneMaterial;            // palette id of the rock; -1 = the local one
    float _GroundMaterial;           // palette id of the ground at the foot; -1 = the one under the middle
    float4 _Plaster;
    float4 _WoodLight;
    float4 _WoodDark;
    float4 _RoofA;
    float4 _RoofB;
    float4 _Trim;
    float4 _Glow;                    // colour of the light behind the windows
    float _GlowStrength;             // 0 = dark windows
    float _Age;                      // 0 new .. 1 old: dulls wood and roofs, wears plaster off, chips edges
    float _Moss;                     // 0..1
    float _Relief;                   // metres from the lowest to the highest point of stone
CBUFFER_END

struct StructureAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float4 tangentOS : TANGENT;
    float2 uv0 : TEXCOORD0;
    float4 uv1 : TEXCOORD1;
    float4 color : COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct StructureVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
    float4 tangentWS : TEXCOORD2;
    float2 uv0 : TEXCOORD3;
    float4 uv1 : TEXCOORD4;
    float4 color : TEXCOORD5;
    nointerpolation uint2 materials : TEXCOORD6;   // rock, ground (palette ids)
    float fogFactor : TEXCOORD7;
    UNITY_VERTEX_OUTPUT_STEREO
};

// The palette ids a building wears: the rock named on the material, else the local rock (as NARockMaterials does for a rock), and the
// strongest ground material under its middle.
uint2 NAStructureMaterials()
{
    bool named = _StoneMaterial >= 0.0;
    if (_NATileIDOrigin.w <= 0.0) return uint2(named ? (uint)_StoneMaterial : 0u, _GroundMaterial < 0.0 ? NA_RULE_MISSING : (uint)_GroundMaterial);
    float3 middle = TransformObjectToWorld(float3(0.0, 0.0, 0.0)) + _NAWorldOffset.xyz;
    int2 cell = (int2)round((middle.xz - _NATileIDOrigin.xy) / _NATileIDOrigin.z);
    uint rock = NARuleStoneMaterial(middle, NADecodeRuleIDs(NALoadTileIDs(cell)));
    uint ground = _GroundMaterial >= 0.0 ? (uint)_GroundMaterial : (_NATileControlParams.w > 0.0 ? NAControlLookup(middle.xz).materials[0] : NA_RULE_MISSING);
    if (named) rock = (uint)_StoneMaterial;
    else if (rock == NA_RULE_MISSING) rock = ground == NA_RULE_MISSING ? 0u : ground;
    return uint2(rock, ground);
}

StructureVaryings StructureVertex(StructureAttributes input)
{
    StructureVaryings output = (StructureVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
    output.positionCS = TransformWorldToHClip(output.positionWS);
    output.normalWS = TransformObjectToWorldNormal(input.normalOS);
    output.tangentWS = float4(TransformObjectToWorldDir(input.tangentOS.xyz), input.tangentOS.w * GetOddNegativeScale());
    output.uv0 = input.uv0;
    output.uv1 = input.uv1;
    output.color = input.color;
    output.materials = NAStructureMaterials();
    output.fogFactor = ComputeFogFactor(output.positionCS.z);
    return output;
}

float NAStHash(float2 p)
{
    float3 q = frac(float3(p.xyx) * 0.1031);
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}

float NAStNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(NAStHash(i), NAStHash(i + float2(1.0, 0.0)), f.x), lerp(NAStHash(i + float2(0.0, 1.0)), NAStHash(i + float2(1.0, 1.0)), f.x), f.y);
}

// What one point of a face is: its height (0..1, the top of the relief is 1), the tint of the piece it is on (-1..1), whether it is
// a joint or gap, how far the plaster has come off, and a grain for wood.
struct NAStTexel
{
    float height, shade, gap, reveal, grain;
};

NAStTexel NAStNew()
{
    NAStTexel t;
    t.height = 0.5; t.shade = 0.0; t.gap = 0.0; t.reveal = 0.0; t.grain = 0.5;
    return t;
}

NAStTexel NAStStone(float2 uv, float rowH, float len, float seed)
{
    float r = uv.y / rowH, row = floor(r), fy = r - row;
    float l = len * lerp(0.7, 1.3, NAStHash(float2(row, seed + 2.0)));
    float x = uv.x / l + NAStHash(float2(row, seed + 5.0)) * 11.0;
    float col = floor(x), fx = x - col;
    float id = NAStHash(float2(col + row * 7.0, seed + 9.0));
    float e = min(min(fx, 1.0 - fx) * l, min(fy, 1.0 - fy) * rowH);
    float face = smoothstep(0.012, 0.05, e);
    NAStTexel t = NAStNew();
    t.height = saturate(face * (0.6 + 0.3 * id + 0.08 * smoothstep(0.0, 0.25, e) + 0.1 * (NAStNoise(uv * 16.0 + id * 40.0) - 0.5)));
    t.shade = id * 2.0 - 1.0;
    t.gap = 1.0 - face;
    return t;
}

NAStTexel NAStRubble(float2 uv, float len, float seed)
{
    float2 p = uv / len, ip = floor(p), f = frac(p);
    float f1 = 8.0, f2 = 8.0, id = 0.0;
    [unroll]
    for (int j = -1; j <= 1; j++)
    {
        [unroll]
        for (int i = -1; i <= 1; i++)
        {
            float2 g = float2(i, j), c = ip + g;
            float2 o = float2(NAStHash(c + seed), NAStHash(c.yx + seed * 1.7 + 5.0));
            float2 r = g + o - f;
            float d = dot(r, r);
            if (d < f1) { f2 = f1; f1 = d; id = NAStHash(c + seed * 3.1); }
            else if (d < f2) f2 = d;
        }
    }
    float e = (sqrt(f2) - sqrt(f1)) * len * 0.5;
    float face = smoothstep(0.015, 0.07, e);
    NAStTexel t = NAStNew();
    t.height = saturate(face * (0.55 + 0.35 * id + 0.1 * smoothstep(0.0, 0.3, e)));
    t.shade = id * 2.0 - 1.0;
    t.gap = 1.0 - face;
    return t;
}

NAStTexel NAStPlank(float2 uv, float rowH, float width, float seed)
{
    float x = uv.x / width, col = floor(x), fx = x - col;
    float id = NAStHash(float2(col, seed + 1.0));
    float y = (uv.y + id * rowH) / rowH, row = floor(y), fy = y - row;
    float e = min(min(fx, 1.0 - fx) * width, min(fy, 1.0 - fy) * rowH * 0.5);
    float face = smoothstep(0.004, 0.018, e);
    float grain = NAStNoise(float2(uv.x * 38.0 + id * 9.0, uv.y * 1.3 + col * 3.0));
    NAStTexel t = NAStNew();
    t.height = saturate(face * (0.75 + 0.15 * grain + 0.08 * (id - 0.5)));
    t.shade = id * 2.0 - 1.0;
    t.gap = 1.0 - face;
    t.grain = grain;
    return t;
}

NAStTexel NAStLog(float2 uv, float rowH, float seed)
{
    float y = uv.y / rowH, row = floor(y), f = y - row;
    float id = NAStHash(float2(row, seed));
    float c = 2.0 * f - 1.0;
    float round_ = sqrt(saturate(1.0 - c * c));
    NAStTexel t = NAStNew();
    t.height = round_;
    t.shade = id * 2.0 - 1.0;
    t.gap = 1.0 - smoothstep(0.0, 0.25, round_);
    t.grain = NAStNoise(float2(uv.x * 3.0 + id * 20.0, uv.y * 40.0));
    return t;
}

// rows of pieces that overlap: each is highest at its lower edge. curve: 0 flat, 1 round (clay).
NAStTexel NAStRoof(float2 uv, float rowH, float len, float seed, float curve, float tilt)
{
    float y = uv.y / rowH, row = floor(y), f = y - row;
    float x = uv.x / len + 0.5 * fmod(row, 2.0) + NAStHash(float2(row, seed)) * 3.0;
    float col = floor(x), fx = x - col;
    float id = NAStHash(float2(col + row * 5.0, seed + 3.0));
    float gap = smoothstep(0.0, 0.014, min(fx, 1.0 - fx) * len);
    float h = lerp(1.0, 0.3, f) * (1.0 - curve * 0.3 * (0.5 - 0.5 * cos(6.2831853 * fx)));
    h += tilt * 0.25 * (id - 0.5) * f;
    NAStTexel t = NAStNew();
    t.height = saturate(h * lerp(0.3, 1.0, gap) * smoothstep(0.0, 0.03, f * rowH));
    t.shade = id * 2.0 - 1.0;
    t.gap = (1.0 - gap) * 0.7 + (1.0 - smoothstep(0.0, 0.12, f)) * 0.0;
    return t;
}

NAStTexel NAStThatch(float2 uv, float rowH, float seed)
{
    float shelf = frac(uv.y / rowH + NAStNoise(float2(uv.x * 2.0, seed)) * 0.3);
    float straw = NAStNoise(float2(uv.x * 55.0, uv.y * 5.0 + seed));
    NAStTexel t = NAStNew();
    t.height = saturate(0.35 + 0.35 * shelf + 0.3 * straw);
    t.shade = (straw - 0.5) * 2.0;
    t.gap = 0.0;
    t.grain = straw;
    return t;
}

// wear: 0..1, how much of the plaster has come off.
NAStTexel NAStHeightAt(float layer, float2 uv, float rowH, float len, float seed, float wear)
{
    [branch]
    if (layer < 0.5) return NAStStone(uv, rowH, len, seed);
    else if (layer < 1.5) return NAStRubble(uv, len, seed);
    else if (layer < 2.5)
    {
        NAStTexel stone = NAStStone(uv, 0.22, 0.34, seed);
        float off = NAStNoise(uv * 1.4 + seed) * 0.55 + NAStNoise(uv * 6.0 + seed * 2.0) * 0.3 + wear * 0.6;
        float reveal = smoothstep(0.8, 0.92, off);
        NAStTexel t = NAStNew();
        float smooth_ = 0.9 + 0.06 * NAStNoise(uv * 9.0);
        t.height = lerp(smooth_, stone.height * 0.85, reveal);
        t.shade = stone.shade;
        t.gap = stone.gap * reveal;
        t.reveal = reveal;
        return t;
    }
    else if (layer < 3.5) return NAStPlank(uv, rowH, len, seed);
    else if (layer < 4.5) return NAStLog(uv, rowH, seed);
    else if (layer < 5.5) return NAStRoof(uv, rowH, len, seed, 0.0, 1.0);
    else if (layer < 6.5) return NAStThatch(uv, rowH, seed);
    else if (layer < 7.5) return NAStRoof(uv, rowH, len, seed, 1.0, 0.0);
    else if (layer < 8.5) return NAStRoof(uv, rowH, len, seed, 0.0, 0.6);
    else if (layer < 9.5)
    {
        NAStTexel trim = NAStNew();
        trim.height = 0.8 + 0.1 * NAStNoise(uv * 20.0);
        return trim;
    }
    else if (layer < 10.5)
    {
        // diamond panes held in raised lead
        float2 q = float2(uv.x + uv.y, uv.y - uv.x) / max(len, 0.05);
        float2 f = frac(q);
        float lead = 1.0 - smoothstep(0.035, 0.07, min(min(f.x, 1.0 - f.x), min(f.y, 1.0 - f.y)));
        NAStTexel glass = NAStNew();
        glass.height = lerp(0.35 + 0.05 * NAStNoise(uv * 30.0), 1.0, lead);
        glass.gap = lead;
        glass.shade = NAStHash(floor(q) + seed) * 2.0 - 1.0;
        return glass;
    }
    NAStTexel iron = NAStNew();
    iron.height = 0.8 + 0.15 * NAStNoise(uv * 14.0);
    return iron;
}

// How deep the relief of a layer is compared with _Relief.
float NAStDepthOf(float layer)
{
    return layer < 0.5 ? 1.0 : layer < 1.5 ? 1.6 : layer < 2.5 ? 0.5 : layer < 3.5 ? 0.35 : layer < 4.5 ? 2.2 : layer < 5.5 ? 0.8 : layer < 6.5 ? 1.8 : layer < 7.5 ? 1.2 : layer < 8.5 ? 0.6 : layer < 9.5 ? 0.25 : layer < 10.5 ? 0.15 : 0.2;
}

// sun: unit vector towards it. emission: the light of lit windows.
NATerrainArraySurface NAStructureSurface(StructureVaryings input, float3 sun, out half3 emission)
{
    emission = half3(0.0h, 0.0h, 0.0h);
    float metallic = 0.0;
    float3 N = normalize(input.normalWS);
    float3 T = normalize(input.tangentWS.xyz - N * dot(input.tangentWS.xyz, N));
    float3 B = cross(N, T) * input.tangentWS.w;
    float3 V = GetCameraPositionWS() - input.positionWS;
    float away = length(V);
    V /= away;
    float layer = round(input.uv1.x), rowH = max(input.uv1.y, 0.02), len = max(input.uv1.z, 0.02), seed = input.uv1.w;
    float edge = 2.0 * input.color.g - 1.0;
    float wear = saturate(_Age * 0.8 + input.color.a + 0.5 * saturate(edge) * _Age);
    float2 uv = input.uv0, dx = ddx(uv), dy = ddy(uv);

    float deep = 1.0 - smoothstep(NA_ST_DEEP_FROM, NA_ST_DEEP_END, away);
    float depth = _Relief * NAStDepthOf(layer) * deep;
    float3 eyeTS = float3(dot(V, T), dot(V, B), dot(V, N));
    float2 hit = uv;
    [branch]
    if (depth > 0.0005 && eyeTS.z > 0.03)
    {
        float facing = max(eyeTS.z, 0.2);
        float count = floor(lerp(NA_ST_STEPS_MOST, NA_ST_STEPS_LEAST, saturate(eyeTS.z)));
        float2 run = -eyeTS.xy / facing * depth;
        float at = 1.0, before = 1.0, last = 1.0, under = 0.0;
        [loop]
        for (float i = 1.0; i <= count; i += 1.0)
        {
            at = 1.0 - i / count;
            under = NAStHeightAt(layer, uv + run * (1.0 - at), rowH, len, seed, wear).height;
            if (under >= at) break;
            before = at;
            last = under;
        }
        float over = before - last, in_ = under - at;
        float met = lerp(before, at, saturate(over / max(1e-4, over + in_)));
        hit = uv + run * (1.0 - met);
    }
    NAStTexel t = NAStHeightAt(layer, hit, rowH, len, seed, wear);
    float e = 0.012;
    float hx = NAStHeightAt(layer, hit + float2(e, 0.0), rowH, len, seed, wear).height;
    float hy = NAStHeightAt(layer, hit + float2(0.0, e), rowH, len, seed, wear).height;
    float2 slope = float2(hx - t.height, hy - t.height) / e * depth;
    float3 nTS = normalize(float3(-slope, 1.0));

    float3 albedo = 1.0;
    float smoothness = 0.2, occlusion = 1.0;
    uint stone = input.materials.x;
    bool usesStone = layer < 2.5;
    float3 wood = lerp(_WoodDark.rgb, _WoodLight.rgb, saturate(0.25 + 0.6 * t.grain + 0.2 * t.shade));
    float gray = dot(wood, float3(0.3, 0.59, 0.11));
    wood = lerp(wood, float3(gray, gray, gray) * 1.15, 0.5 * _Age) * (1.0 - 0.25 * _Age);
    float3 stoneColour = 0.0;
    [branch]
    if (usesStone)
    {
        float4 props = _NATerrainMaterialProps[2 * stone];
        float tl = props.x;
        float4 ah = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, hit * tl, stone, dx * tl, dy * tl);
        float4 ns = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, hit * tl, stone, dx * tl, dy * tl);
        float3 bumps = NAUnpackArrayNormal(ns, props.y);
        nTS = normalize(float3(nTS.xy + 0.5 * bumps.xy, nTS.z));
        stoneColour = ah.rgb * (1.0 + 0.16 * t.shade);
        // joints are mortar: a little paler and much darker in the gaps
        stoneColour = lerp(stoneColour, stoneColour * 0.5, t.gap);
        smoothness = ns.b;
        occlusion = ns.a;
    }
    [branch]
    if (layer < 1.5) albedo = stoneColour;
    else if (layer < 2.5)
    {
        float3 plaster = _Plaster.rgb * (1.0 + 0.05 * t.shade) * (1.0 - 0.18 * _Age);
        albedo = lerp(plaster, stoneColour, t.reveal);
        smoothness = lerp(0.12, smoothness, t.reveal);
    }
    else if (layer < 3.5) { albedo = wood * (1.0 + 0.1 * t.shade); smoothness = 0.2; }
    else if (layer < 4.5) { albedo = wood * (1.0 + 0.1 * t.shade); smoothness = 0.22; }
    else if (layer < 5.5) { albedo = wood * 0.85 * (1.0 + 0.12 * t.shade); smoothness = 0.2; }
    else if (layer < 6.5) { albedo = lerp(_RoofB.rgb, _RoofA.rgb, saturate(0.5 + 0.5 * t.shade)) * (1.0 - 0.3 * _Age); smoothness = 0.08; }
    else if (layer < 8.5) { albedo = lerp(_RoofB.rgb, _RoofA.rgb, saturate(0.5 + 0.5 * t.shade)) * (1.0 + 0.08 * t.shade); smoothness = 0.3; }
    else if (layer < 9.5) { albedo = _Trim.rgb * (1.0 + 0.06 * t.shade); smoothness = 0.55; metallic = 0.85; }
    else if (layer < 10.5)
    {
        // dark, glossy glass that lets the room's light through, and dull lead
        albedo = lerp(float3(0.05, 0.05, 0.06), float3(0.09, 0.09, 0.1), t.gap);
        smoothness = lerp(0.88, 0.3, t.gap);
        emission = (half3)(_Glow.rgb * _GlowStrength * (1.0 - t.gap) * (0.85 + 0.15 * t.shade));
    }
    else { albedo = float3(0.09, 0.09, 0.1) * (1.0 + 0.1 * t.shade); smoothness = 0.35; metallic = 0.75; }
    albedo *= 1.0 - 0.45 * t.gap * (layer < 1.5 ? 0.0 : 1.0);

    float3 normalWS = normalize(T * nTS.x + B * nTS.y + N * nTS.z);

    // Where the sun is blocked by the relief itself.
    float lit = 1.0;
    float3 sunTS = float3(dot(sun, T), dot(sun, B), dot(sun, N));
    [branch]
    if (depth > 0.0005 && sunTS.z > 0.08 && deep > 0.0)
    {
        float2 way = sunTS.xy / max(sunTS.z, 0.3) * depth;
        float hidden = 0.0;
        [unroll]
        for (int k = 1; k <= 3; k++)
        {
            float up = (1.0 - t.height) * k / 4.0;
            hidden = max(hidden, NAStHeightAt(layer, hit + way * up, rowH, len, seed, wear).height - t.height - up);
        }
        lit = 1.0 - saturate(6.0 * hidden) * deep;
    }
    occlusion *= lerp(0.35, 1.0, input.color.r) * lerp(0.45, 1.0, pow(saturate(t.height), 0.7));

    // Moss grows on tops and in the shade; soot and rain stain.
    float3 P = input.positionWS + _NAWorldOffset.xyz;
    float mossNoise = NAStNoise(P.xz * 1.7 + P.y * 0.9);
    float moss = _Moss * smoothstep(0.4, 0.75, 0.6 * mossNoise + 0.45 * (1.0 - input.color.r) + 0.35 * saturate(N.y) - 0.35 * t.height);
    moss *= layer < 9.0 ? 1.0 : 0.0;
    albedo = lerp(albedo, float3(0.16, 0.22, 0.07) * (0.7 + 0.6 * mossNoise), moss);
    float streak = NAStNoise(float2(P.x + P.z, P.y * 0.12) * float2(1.3, 1.0) + seed);
    albedo *= 1.0 - 0.3 * smoothstep(0.55, 0.9, streak) * (1.0 - abs(N.y)) * (0.4 + _Age);
    albedo *= 1.0 - 0.6 * input.color.a;
    emission *= (half)(1.0 - input.color.a);

    // The ground's own material climbs the foot of the wall.
    float pivotY = TransformObjectToWorld(float3(0.0, 0.0, 0.0)).y;
    float ground = NARockGroundY(input.positionWS.xz, pivotY);
    float above = input.positionWS.y - ground;
    float cover = (1.0 - smoothstep(0.0, NA_ST_SOIL, above + 0.15 * (NAStNoise(P.xz * 4.0) - 0.5) - 0.1 * (t.height - 0.5))) * (layer < 2.5 ? 1.0 : 0.6);
    float shade = 1.0;
    [branch]
    if (cover > 0.0 && input.materials.y != NA_RULE_MISSING && layer < 9.0)
    {
        float3 dpx = ddx(input.positionWS), dpy = ddy(input.positionWS);
        NARockLay(input.materials.y, cover, input.positionWS, dpx, dpy, N, ground, above, NA_ST_SOIL, input.color.r, albedo, normalWS, smoothness, occlusion, shade);
    }

    NATerrainArraySurface surface;
    surface.albedo = (half3)(albedo * lerp(0.5, 1.0, lit * shade));
    surface.normalWS = (half3)normalWS;
    surface.metallic = (half)metallic;
    surface.smoothness = (half)smoothness;
    surface.occlusion = (half)occlusion;
    return surface;
}

#endif
