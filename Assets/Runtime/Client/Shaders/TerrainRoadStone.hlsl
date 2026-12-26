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
#define NA_STONE_STROKE 0.075        // metres between the furrows a mason's pick left in it,
#define NA_STONE_STROKE_ROW 0.42     // and height of the rows they were cut in
#define NA_STONE_STROKE_SLOPE 0.22   // how steep their sides are

// The palette ids a stone needs: the local rock's Rock face (else Scree) material, and the earth of the road it lies in.
uint2 NARoadStoneMaterials(float2 centreLocal, float centreY)
{
    float2 absoluteXZ = _NATileOrigin.xy + centreLocal;
    int2 cell = (int2)round((absoluteXZ - _NATileIDOrigin.xy) / _NATileIDOrigin.z);
    uint4 ids = NALoadTileIDs(cell);
    uint soil = _NATileRoadMaterials.x >= 0.0 ? (uint)_NATileRoadMaterials.x : NARoadBiomeMaterial(ids.x, 3u);
    if (soil == NA_RULE_MISSING) soil = NARoadBiomeMaterial(ids.x, 7u);
    if (soil == NA_RULE_MISSING) soil = NARoadBiomeMaterial(ids.x, 6u);
    uint rock = NARuleStoneMaterial(float3(absoluteXZ.x, centreY, absoluteXZ.y), NADecodeRuleIDs(ids));
    if (rock == NA_RULE_MISSING) rock = soil;
    if (soil == NA_RULE_MISSING) soil = rock;
    return uint2(rock, soil);
}

// materials: from NARoadStoneMaterials; local: metres from the stone's middle, along the world's axes; n: its mesh normal;
// above: metres above the ground; own: a number 0..1 of the stone's own.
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
    float pitted = 1.0 - smoothstep(8.0, 25.0, distance(positionWS, GetCameraPositionWS()));
    [branch]
    if (pitted > 0.0)
    {
        const float STEP = 0.015625;
        float2 q = mark;
        float here = 0.7 * NARoadNoise(q, 0.13, 1801u) + 0.3 * NARoadNoise(q, 0.05, 1802u);
        float2 rise = float2(0.7 * NARoadNoise(q + float2(STEP, 0.0), 0.13, 1801u) + 0.3 * NARoadNoise(q + float2(STEP, 0.0), 0.05, 1802u),
            0.7 * NARoadNoise(q + float2(0.0, STEP), 0.13, 1801u) + 0.3 * NARoadNoise(q + float2(0.0, STEP), 0.05, 1802u)) - here;
        normal = normalize(normal - pitted * 0.016 / STEP * (rise.x * across + rise.y * up));

        // The furrows of the pick, slanting one way in one row and another in the next, and worn away in places.
        if (hewn && size.y < 0.6)
        {
            float row = floor(q.y / NA_STONE_STROKE_ROW + 0.35 * NARoadNoise(q, 0.9, 1805u));
            float slant = (NARuleHash01((uint)(int)row + 1806u) - 0.5) * 1.3;
            float furrow = (q.x + slant * q.y + 0.03 * NARoadNoise(q, 0.2, 1807u)) * 6.2831853 / NA_STONE_STROKE;
            float left = NARuleSS(0.42, 0.78, NARoadNoise(q, 1.7, 1808u)) * pitted;
            normal = normalize(normal + pitted * left * NA_STONE_STROKE_SLOPE * cos(furrow) * across);
            occlusion *= 1.0 - 0.25 * pitted * left * (0.5 - 0.5 * sin(furrow));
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
    NARoadStoneWear(mark, own, low, green, rubbed, soil, albedo, smoothness);
    float buried = NARoadFall(-0.004, 0.012, ragged);
    albedo = lerp(albedo, soil, buried);
    smoothness *= 1.0 - 0.7 * buried;
    occlusion *= lerp(NA_STONE_SOIL_AO, 1.0, smoothstep(-0.01, 0.045, above));

    surface.albedo = (half3)albedo;
    surface.normalWS = (half3)normal;
    surface.metallic = (half)props.z;
    surface.smoothness = (half)smoothness;
    surface.occlusion = (half)occlusion;
    return surface;
}

#endif
