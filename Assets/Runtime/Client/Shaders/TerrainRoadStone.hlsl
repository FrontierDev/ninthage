#ifndef NINTH_AGE_TERRAIN_ROAD_STONE_INCLUDED
#define NINTH_AGE_TERRAIN_ROAD_STONE_INCLUDED

// The look of a road's separate stones, slabs and kerbs (RoadStones in the editor): the local rock, turned and shifted on each
// stone so that no two show the same piece of it, worn (NARoadStoneWear), with the road's earth against its sides.
// Include after TerrainArraySurface.hlsl and TerrainRoad.hlsl.

#define NA_STONE_UV_SCALE 2.0        // stones read the rock material at this many times its tile density
#define NA_STONE_SOIL_FROM 0.05      // metres above the ground at which the earth against a stone ends, and where it is thickest
#define NA_STONE_SOIL_FULL 0.004
#define NA_STONE_SOIL_AO 0.5         // occlusion where a stone meets the ground
#define NA_STONE_HEWN 2.0            // what the rock of hewn cuts has added to its own number (HEWN in RoadCutting)
#define NA_STONE_COVER_RAGGED 0.5     // metres by which the edge of what grows over it wanders,
#define NA_STONE_COVER_HEIGHT 0.12    // by which it follows the hollows of the rock,
#define NA_STONE_COVER_EDGE 0.05      // and half the width of that edge
#define NA_STONE_STROKE 0.075        // metres between the furrows a mason's pick left in it,
#define NA_STONE_STROKE_ROW 0.42     // and height of the rows they were cut in
#define NA_STONE_STROKE_SLOPE 0.22   // how steep their sides are

// The palette ids a stone needs: the local rock's Rock face (else Scree) material, and the earth of the road it lies in. The rock of a
// hewn cut needs what covers the hillside above it instead: its "middle" is a place up there.
uint2 NARoadStoneMaterials(float2 centreLocal, float centreY, float own)
{
    float2 absoluteXZ = _NATileOrigin.xy + centreLocal;
    int2 cell = (int2)round((absoluteXZ - _NATileIDOrigin.xy) / _NATileIDOrigin.z);
    uint4 ids = NALoadTileIDs(cell);
    uint soil = _NATileRoadMaterials.x >= 0.0 ? (uint)_NATileRoadMaterials.x : NARoadBiomeMaterial(ids.x, 3u);
    if (soil == NA_RULE_MISSING) soil = NARoadBiomeMaterial(ids.x, 7u);
    if (soil == NA_RULE_MISSING) soil = NARoadBiomeMaterial(ids.x, 6u);
    uint rock = NARuleStoneMaterial(float3(absoluteXZ.x, centreY, absoluteXZ.y), NADecodeRuleIDs(ids));
    if (rock == NA_RULE_MISSING) rock = soil;
    [branch]
    if (own >= NA_STONE_HEWN - 0.5 && _NATileControlParams.w > 0.0)
    {
        // What there is most of at the nearest sample of the tile's control map.
        int2 texel = (int2)clamp(round((absoluteXZ - _NATileControlParams.xy) / _NATileControlParams.z), 0.0, 256.0);
        float4 control = LOAD_TEXTURE2D_LOD(_NATileControl, texel, 0), weight = LOAD_TEXTURE2D_LOD(_NATileWeights, texel, 0);
        float most = 0.0;
        [unroll]
        for (uint c = 0; c < 3; c++)
        {
            uint id = (uint)round(control[c] * 255.0);
            if (id == 255 || weight[c] <= most) continue;
            most = weight[c];
            soil = id;
        }
    }
    if (soil == NA_RULE_MISSING) soil = rock;
    return uint2(rock, soil);
}

// The rock of a hewn cut, drawn like the ground: the local rock's own material at its own size, lying as it lies in the hillside, and
// never repeating visibly. What covers the hillside (materials.y) grows over its top and its foot, and on its ledges. bare: metres
// from there, below 0 where it is covered. albedo, normal, smoothness, occlusion, height and metallic come back.
NATerrainLayer NARoadHewnRock(uint2 materials, float3 positionWS, float3 n, float bare)
{
    float3 absolutePosition = positionWS + _NAWorldOffset.xyz;
    float cameraDistance = distance(positionWS, GetCameraPositionWS());
    NAProjectionSetup setup;
    setup.dpdx = ddx(positionWS);
    setup.dpdy = ddy(positionWS);
    setup.sideIsX = abs(n.x) > abs(n.z);
    setup.sideWeight = 1.0 - smoothstep(NA_SIDE_COS_FULL, NA_SIDE_COS_NONE, abs(n.y));
    setup.far = smoothstep(NA_FAR_START_METRES, NA_FAR_END_METRES, cameraDistance);
    setup.stochastic = 1.0 - smoothstep(NA_STOCHASTIC_START_METRES, NA_STOCHASTIC_END_METRES, cameraDistance);
    setup.topPatch = NAGetStochasticPatch(absolutePosition.xz);
    setup.sidePatch = NAGetStochasticPatch(setup.sideIsX ? absolutePosition.zy : absolutePosition.xy);
    float2 absoluteXZ = absolutePosition.xz;

    NATerrainLayer layer[2];
    [unroll]
    for (uint i = 0; i < 2; i++) layer[i] = NASampleTerrainLayer(materials[i], positionWS, absoluteXZ, n, setup, true);
    NATerrainLayer rock = layer[0], cover = layer[1];

    // Ragged, and deeper in the hollows of the rock.
    float patches = 0.6 * NARuleValueNoise(absoluteXZ / 0.9 + absolutePosition.y, 1811u) + 0.4 * NARuleValueNoise(absoluteXZ / 0.27 + absolutePosition.y, 1812u);
    float ledge = smoothstep(0.6, 0.85, n.y) * smoothstep(0.35, 0.6, patches);
    float grown = max(NA_STONE_COVER_RAGGED * (patches - 0.5) - bare, 0.25 * ledge - 0.05) + NA_STONE_COVER_HEIGHT * (cover.height - rock.height);
    float share = smoothstep(-NA_STONE_COVER_EDGE, NA_STONE_COVER_EDGE, grown);
    rock.albedo = lerp(rock.albedo, cover.albedo, share);
    rock.normalWS = normalize(lerp(rock.normalWS, cover.normalWS, share));
    rock.smoothness = lerp(rock.smoothness, cover.smoothness, share);
    rock.occlusion = lerp(rock.occlusion, cover.occlusion, share);
    rock.metallic = lerp(rock.metallic, cover.metallic, share);
    rock.height = share;

    float mottling = NARuleValueNoise(absoluteXZ / NA_MACRO_LARGE_METRES, 601u) * NA_MACRO_LARGE_WEIGHT
        + NARuleValueNoise(absoluteXZ / NA_MACRO_MEDIUM_METRES, 602u) * (1.0 - NA_MACRO_LARGE_WEIGHT);
    rock.albedo *= lerp(NA_MACRO_DARKEST, NA_MACRO_LIGHTEST, mottling);
    return rock;
}

// materials: from NARoadStoneMaterials; local: metres from the stone's middle, along the world's axes; n: its mesh normal;
// above: metres above the ground, on hewn rock from what grows round it; own: a number 0..1 of the stone's own.
NATerrainArraySurface NARoadStoneSurface(uint2 materials, float3 positionWS, float3 local, float3 n, float above, float own)
{
    NATerrainArraySurface surface;
    bool hewn = own >= NA_STONE_HEWN - 0.5;
    if (hewn) own -= NA_STONE_HEWN;
    float2 absoluteXZ = positionWS.xz + _NAWorldOffset.xz;
    float4 props = _NATerrainMaterialProps[2 * materials.x];
    float t = props.x * NA_STONE_UV_SCALE;

    // Turned about its own middle, and shifted to another part of the material.
    float turn = 6.2831853 * own, s, c;
    sincos(turn, s, c);
    float2x2 way = float2x2(c, -s, s, c);
    float3 p = local, m = n;
    p.xz = mul(way, p.xz);
    m.xz = mul(way, m.xz);
    p += 40.0 * float3(frac(own * 13.0), frac(own * 29.0), frac(own * 53.0));
    float3 w = pow(abs(m), 4.0);
    w /= w.x + w.y + w.z;
    float2 uvX = p.zy * t, uvY = p.xz * t, uvZ = p.xy * t;
    uint id = materials.x;
    float4 ah = w.x * SAMPLE_TEXTURE2D_ARRAY(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, uvX, id)
        + w.y * SAMPLE_TEXTURE2D_ARRAY(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, uvY, id)
        + w.z * SAMPLE_TEXTURE2D_ARRAY(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, uvZ, id);
    float4 nsX = SAMPLE_TEXTURE2D_ARRAY(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, uvX, id);
    float4 nsY = SAMPLE_TEXTURE2D_ARRAY(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, uvY, id);
    float4 nsZ = SAMPLE_TEXTURE2D_ARRAY(_NATerrainNormalSurface, sampler_NATerrainNormalSurface, uvZ, id);
    float3 normal = normalize(
        w.x * NAWhiteoutX(NAUnpackArrayNormal(nsX, props.y), m) +
        w.y * NAWhiteoutY(NAUnpackArrayNormal(nsY, props.y), m) +
        w.z * NAWhiteoutZ(NAUnpackArrayNormal(nsZ, props.y), m));
    normal.xz = mul(normal.xz, way);   // turned back
    float smoothness = dot(w, float3(nsX.b, nsY.b, nsZ.b));
    float occlusion = dot(w, float3(nsX.a, nsY.a, nsZ.a));
    float covered = 0.0;   // share of what grows over hewn rock
    [branch]
    if (hewn)
    {
        NATerrainLayer rock = NARoadHewnRock(materials, positionWS, n, above);
        ah = float4(rock.albedo, 1.0);
        covered = rock.height;
        normal = rock.normalWS;
        smoothness = rock.smoothness;
        occlusion = rock.occlusion;
    }

    // Metres across the side of the stone that is looked at, for marks on it: what depended on x and z alone would run down a
    // steep side in stripes.
    float3 absolutePosition = positionWS + _NAWorldOffset.xyz, size = abs(n);
    float3 across = float3(1.0, 0.0, 0.0), up = float3(0.0, 0.0, 1.0);
    if (size.y < 0.6)
    {
        up = float3(0.0, 1.0, 0.0);
        if (size.x > size.z) across = float3(0.0, 0.0, 1.0);
    }
    float2 mark = float2(dot(absolutePosition, across), dot(absolutePosition, up));

    // The pits and dents a mason and the weather leave, which the rock material is too large to have.
    float pitted = (1.0 - covered) * (1.0 - smoothstep(8.0, 25.0, distance(positionWS, GetCameraPositionWS())));
    [branch]
    if (pitted > 0.0)
    {
        const float STEP = 0.015625;
        float2 q = mark;
        float here = 0.7 * NARoadNoise(q, 0.13, 1801u) + 0.3 * NARoadNoise(q, 0.05, 1802u);
        float2 rise = float2(0.7 * NARoadNoise(q + float2(STEP, 0.0), 0.13, 1801u) + 0.3 * NARoadNoise(q + float2(STEP, 0.0), 0.05, 1802u),
            0.7 * NARoadNoise(q + float2(0.0, STEP), 0.13, 1801u) + 0.3 * NARoadNoise(q + float2(0.0, STEP), 0.05, 1802u)) - here;
        normal = normalize(normal - pitted * 0.016 / STEP * (rise.x * across + rise.y * up));

        // Strokes of the pick: short furrows here and there, slanting one way in one row and another in the next. Only close by, where
        // they are wider than a pixel.
        float close = 1.0 - smoothstep(3.0, 11.0, distance(positionWS, GetCameraPositionWS()));
        if (hewn && size.y < 0.6 && close > 0.0)
        {
            float row = floor(q.y / NA_STONE_STROKE_ROW + 0.8 * NARoadNoise(q, 0.6, 1805u));
            float slant = (NARuleHash01((uint)(int)row + 1806u) - 0.5) * 1.6;
            float furrow = (q.x + slant * q.y + 0.09 * NARoadNoise(q, 0.25, 1807u)) / NA_STONE_STROKE;
            float struck = step(0.55, NARuleLattice(int2((int)floor(furrow), (int)row), 1809u));
            float left = (1.0 - covered) * close * struck * NARuleSS(0.4, 0.7, NARoadNoise(q, 0.8, 1808u));
            normal = normalize(normal + left * NA_STONE_STROKE_SLOPE * sin(frac(furrow) * 6.2831853) * across);
            occlusion *= 1.0 - 0.25 * left * sin(frac(furrow) * 3.14159265);
        }
    }

    // The road's earth, as the terrain draws it.
    float4 soilProps = _NATerrainMaterialProps[2 * materials.y];
    float tile = 1.0 / soilProps.x;
    float2 soilUV = (positionWS.xz + float2(fmod(_NAWorldOffset.x, tile), fmod(_NAWorldOffset.z, tile))) * soilProps.x;
    float3 soil = SAMPLE_TEXTURE2D_ARRAY(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, soilUV, materials.y).rgb;
    float brightness = dot(soil, float3(0.299, 0.587, 0.114));
    soil = lerp(soil, brightness * NA_ROAD_DUST, 0.35);

    NARoadPlace place;
    float green = 0.0, rubbed = 0.0;
    if (NARoadAt(absoluteXZ, place))
    {
        float off;
        green = place.overgrowth;
        rubbed = (place.halfGauge > 0.05 ? place.ruts : 1.0) * NARoadTrack(place, absoluteXZ, off) * NARoadFall(-0.3, 0.0, place.edge);
    }
    rubbed *= smoothstep(0.5, 0.9, n.y);
    float ragged = above + 0.03 * (NARoadNoise(absoluteXZ, 0.09, 1803u) - 0.5) + 0.03 * (NARoadNoise(absoluteXZ, 0.3, 1804u) - 0.5);
    float low = NARoadFall(NA_STONE_SOIL_FULL, NA_STONE_SOIL_FROM, ragged);
    float3 albedo = ah.rgb;
    if (hewn)
    {
        // It keeps the rock's own colour. Only moss beside an overgrown road.
        float patches = 0.65 * NARoadNoise(mark, 0.55, 1793u) + 0.35 * NARoadNoise(mark, 0.13, 1794u);
        float moss = (1.0 - covered) * green * NARuleSS(0.88 - 0.32 * green, 0.98 - 0.32 * green, patches);
        albedo = lerp(albedo, float3(0.072, 0.082, 0.026) * lerp(0.6, 1.4, patches), 0.75 * moss);
        smoothness *= 1.0 - 0.7 * moss;
    }
    else NARoadStoneWear(mark, own, low, green, rubbed, soil, albedo, smoothness);
    [branch]
    if (!hewn)
    {
        float buried = NARoadFall(-0.004, 0.012, ragged);
        albedo = lerp(albedo, soil, buried);
        smoothness *= 1.0 - 0.7 * buried;
        occlusion *= lerp(NA_STONE_SOIL_AO, 1.0, smoothstep(-0.01, 0.045, above));
    }

    surface.albedo = (half3)albedo;
    surface.normalWS = (half3)normal;
    surface.metallic = (half)props.z;
    surface.smoothness = (half)smoothness;
    surface.occlusion = (half)occlusion;
    return surface;
}

#endif
