#ifndef NINTH_AGE_TERRAIN_ROAD_STONE_INCLUDED
#define NINTH_AGE_TERRAIN_ROAD_STONE_INCLUDED

// The look of a road's separate stones, slabs and kerbs (RoadStones in the editor): the local rock, turned and shifted on each
// stone so that no two show the same piece of it, worn (NARoadStoneWear), with the road's earth against its sides.
// The upright banks of upland streams (TerrainTileStreamBanks in the editor) are peat under the turf of the land behind them.
// Include after TerrainArraySurface.hlsl and TerrainRoad.hlsl.

#define NA_STONE_UV_SCALE 2.0        // stones read the rock material at this many times its tile density
#define NA_STONE_SOIL_FROM 0.05      // metres above the ground at which the earth against a stone ends, and where it is thickest
#define NA_STONE_SOIL_FULL 0.004
#define NA_STONE_SOIL_AO 0.5         // occlusion where a stone meets the ground
#define NA_STONE_HEWN 2.0            // what the rock of hewn cuts has added to its own number (HEWN in RoadCutting)
#define NA_STONE_STREAM 4.0          // what the banks of streams have instead (STREAM in TerrainTileStreamBanks), plus how wet they are, 0..0.9
#define NA_STONE_PEAT_FULL -0.3      // on those, how far out of its cover bare peat is (PEAT there), at the edge of the turf,
#define NA_STONE_PEAT_NONE -1.2      // and the turf where it meets the land (GROWN there)
#define NA_STONE_PEAT float3(0.55, 0.46, 0.38)      // peat's colour as a share of the local earth's
#define NA_STONE_PEAT_FACE 3.2       // how much lighter its upright face is, which gets little light under the turf
#define NA_STONE_MUD_LUMPS 0.07      // metres from the hollows of trodden mud to the top of its lumps
#define NA_STONE_COVER_RAGGED 0.45    // metres by which the edge of what lies over it wanders,
#define NA_STONE_COVER_EDGE 0.16      // and over which the rock comes out of it
#define NA_STONE_STROKE 0.075        // metres between the furrows a mason's pick left in it,
#define NA_STONE_STROKE_ROW 0.42     // and height of the rows they were cut in
#define NA_STONE_STROKE_SLOPE 0.22   // how steep their sides are

// The palette ids a stone needs: the local rock's Rock face (else Scree) material, and the earth of the road it lies in. Of a
// stream's bank (own as in NARoadStoneSurface), the region's Mud.
uint2 NARoadStoneMaterials(float2 centreLocal, float centreY, float own)
{
    float2 absoluteXZ = _NATileOrigin.xy + centreLocal;
    int2 cell = (int2)round((absoluteXZ - _NATileIDOrigin.xy) / _NATileIDOrigin.z);
    uint4 ids = NALoadTileIDs(cell);
    uint soil = NA_RULE_MISSING;
    if (own >= NA_STONE_STREAM - 0.5) soil = NARoadBiomeMaterial(ids.x, 7u);
    // A tile without roads has streams, but no road materials.
    if (soil == NA_RULE_MISSING) soil = _NATileRoadParams.w > 0.0 && _NATileRoadMaterials.x >= 0.0 ? (uint)_NATileRoadMaterials.x : NARoadBiomeMaterial(ids.x, 3u);
    if (soil == NA_RULE_MISSING) soil = NARoadBiomeMaterial(ids.x, 7u);
    if (soil == NA_RULE_MISSING) soil = NARoadBiomeMaterial(ids.x, 6u);
    uint rock = NARuleStoneMaterial(float3(absoluteXZ.x, centreY, absoluteXZ.y), NADecodeRuleIDs(ids));
    if (rock == NA_RULE_MISSING) rock = soil;
    if (soil == NA_RULE_MISSING) soil = rock;
    return uint2(rock, soil);
}

// The lumps of trodden mud, 0..1.
float NAStoneMud(float2 positionXZ)
{
    return 0.5 * NARoadNoise(positionXZ, 0.42, 1813u) + 0.32 * NARoadNoise(positionXZ, 0.16, 1814u) + 0.18 * NARoadNoise(positionXZ, 0.07, 1815u);
}

// The rock of a hewn cut, drawn by what draws the ground and the cliffs: the local rock where it is bare, and where earth and grass
// lie over it, exactly the painted ground, so that no edge shows between the two. painted: metres from here to the place whose ground
// that is; bare: metres the rock stands out of it. rock: how much of it shows, 0..1.
NATerrainArraySurface NARoadHewnRock(float3 positionWS, float3 n, float2 painted, float bare, out float rock)
{
    float3 absolutePosition = positionWS + _NAWorldOffset.xyz;
    float patches = 0.6 * NARuleValueNoise(absolutePosition.xz / 0.9 + absolutePosition.y, 1811u) + 0.4 * NARuleValueNoise(absolutePosition.xz / 0.27 + absolutePosition.y, 1812u);
    rock = smoothstep(0.0, NA_STONE_COVER_EDGE, bare + NA_STONE_COVER_RAGGED * (patches - 0.5) * smoothstep(-0.1, 0.1, bare));
    return NASampleArraySurface(positionWS, n, true, painted, rock);
}

// materials: from NARoadStoneMaterials; local: metres from the stone's middle, along the world's axes, on hewn rock from the place
// whose ground lies over it; n: its mesh normal; above: metres above the ground, on hewn rock out of what lies over it; own: a number 0..1 of the stone's own,
// with NA_STONE_HEWN added on hewn rock; on the banks of streams NA_STONE_STREAM and how wet it is.
NATerrainArraySurface NARoadStoneSurface(uint2 materials, float3 positionWS, float3 local, float3 n, float above, float own)
{
    NATerrainArraySurface surface;
    bool hewn = own >= NA_STONE_HEWN - 0.5;
    bool stream = own >= NA_STONE_STREAM - 0.5;
    float wet = stream ? saturate((own - NA_STONE_STREAM) / 0.9) : 0.0;
    if (stream) own = 0.0;
    else if (hewn) own -= NA_STONE_HEWN;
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
        float bareRock;
        surface = NARoadHewnRock(positionWS, n, -local.xz, above, bareRock);
        ah = float4(surface.albedo, 1.0);
        covered = 1.0 - bareRock;
        normal = surface.normalWS;
        smoothness = surface.smoothness;
        occlusion = surface.occlusion;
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
        if (hewn && !stream && size.y < 0.6 && close > 0.0)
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
    float3 soilPlace = positionWS + fmod(_NAWorldOffset.xyz, tile);
    float2 soilUV = (stream ? float2(dot(soilPlace, across), dot(soilPlace, up)) : soilPlace.xz) * soilProps.x;
    float3 soil = SAMPLE_TEXTURE2D_ARRAY(_NATerrainAlbedoHeight, sampler_NATerrainAlbedoHeight, soilUV, materials.y).rgb;
    float brightness = dot(soil, float3(0.299, 0.587, 0.114));
    if (!stream) soil = lerp(soil, brightness * NA_ROAD_DUST, 0.35);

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
        [branch]
        if (stream)
        {
            // Peat under the turf, crumbling and in faint layers.
            float crumbs = NARoadNoise(mark, 0.16, 1811u);
            float edge = saturate((above - NA_STONE_PEAT_NONE) / (NA_STONE_PEAT_FULL - NA_STONE_PEAT_NONE));
            float peat = covered * max(NARuleBrookMud(absoluteXZ, edge), NARuleSS(0.84, 0.98, edge + 0.2 * (crumbs - 0.5)));
            float layers = NARoadNoise(mark * float2(0.25, 1.0), 0.07, 1812u);
            float top = NARuleSS(0.6, 0.85, n.y);
            peat = max(peat, covered * NARuleSS(0.9, 1.0, wet));   // no turf under water
            albedo = lerp(albedo, soil * NA_STONE_PEAT * lerp(NA_STONE_PEAT_FACE, 1.0, top) * lerp(0.65, 1.35, 0.5 * crumbs + 0.5 * layers), peat);
            normal = normalize(lerp(normal, n, 0.7 * peat));
            smoothness = lerp(smoothness, 0.12, peat);
            occlusion *= 1.0 - 0.35 * peat * (1.0 - crumbs);
            // On top it is trodden mud: lumps, and between them wet hollows.
            float mud = peat * top * (1.0 - smoothstep(12.0, 30.0, distance(positionWS, GetCameraPositionWS())));
            [branch]
            if (mud > 0.0)
            {
                const float ACROSS = 0.03125;
                float lumps = NAStoneMud(absoluteXZ);
                float2 leans = float2(NAStoneMud(absoluteXZ + float2(ACROSS, 0.0)), NAStoneMud(absoluteXZ + float2(0.0, ACROSS))) - lumps;
                float hollow = mud * NARuleSS(0.58, 0.28, lumps);
                normal = normalize(lerp(normal - mud * NA_STONE_MUD_LUMPS / ACROSS * float3(leans.x, 0.0, leans.y), n, 0.8 * hollow));
                albedo *= lerp(1.15, 0.5, hollow * (1.0 - 0.3 * crumbs)) * mud + 1.0 - mud;
                smoothness = lerp(smoothness, 0.24, hollow);
            }
            // Darker and shining near the water.
            float soaked = wet * max(1.0 - covered, peat);
            albedo *= 1.0 - lerp(0.25, 0.45, top) * soaked;
            smoothness = lerp(smoothness, 0.72, 0.8 * soaked * (1.0 - peat * top));   // shine on its top glares
        }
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
