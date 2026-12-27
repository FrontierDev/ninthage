#ifndef NINTH_AGE_TERRAIN_ROAD_INCLUDED
#define NINTH_AGE_TERRAIN_ROAD_INCLUDED

// Roads as part of the ground. A tile that a road crosses has two road maps (RoadPaint in the editor): where the road's edge is,
// and how worn the road is. From them this file works out, for any place, how much of the ground is road, how it is worn into
// the ground, and what lies on it. The terrain draws it with its own materials; grass and stones keep off it.
// Include after TerrainRules.hlsl, and after sampler_linear_clamp is declared.

TEXTURE2D(_NATileRoad);          // RGBA16F: metres to the road's edge (below 0 on the road), half its width, half its wheel gauge (0 = no tracks), and 1 gravel, 0 earth, -1 cobbles
TEXTURE2D(_NATileRoadWear);      // RGBA8 linear: ruts, overgrowth, lost surface, potholes, each 0..1
TEXTURE2D(_NATileRoadStones);    // R8 with mips: distance to the edge of the nearest slab or kerb stone (RoadStones), 0.5 on it, 0 inside and 1 outside by NA_ROAD_SLAB_RANGE; white without any
TEXTURE2D(_NARoadCobbles);       // RGBA8 linear with mips, repeating: slope along X and Z, height 0..1, a number of each cobble's own
float4 _NATileRoadParams;        // tile min X, tile min Z, texel spacing, side; all zero when the tile has no road

#ifdef NA_ROAD_DECK
// On a bridge (RoadDeck.shader) the maps say nothing, because the ground under it is no road. The deck's mesh tells instead what they
// would hold, and these are set for each pixel before anything here is called.
static float2 NARoadDeckXZ;      // the pixel's place, which lies
static float NARoadDeckAside;    // so many metres left of the road's middle;
static float2 NARoadDeckLeft;    // which way is left
static float3 NARoadDeckRoad;    // as _NATileRoad: half its width, half its wheel gauge, what it is made of
static float4 NARoadDeckWear;    // as _NATileRoadWear
#endif

#define NA_ROAD_REACH 3.0        // metres beyond the edge that a road still changes anything
#define NA_ROAD_LIP 0.05         // metres the road lies below the turf beside it
#define NA_ROAD_RUT_DEPTH 0.13   // metres at full Ruts
#define NA_ROAD_RUT_WIDTH 0.17   // half the width of a wheel track
#define NA_ROAD_POTHOLE_DEPTH 0.10
#define NA_ROAD_SLAB_RANGE 0.125 // metres either side of a stone's edge that the map of stones tells apart
#define NA_ROAD_KERB_IN 0.32     // metres from the mapped edge of a cobbled road in to its kerb, where the cobbles end
#define NA_ROAD_COBBLES_METRES 4.0   // size of the picture of cobbles
#define NA_ROAD_COBBLES_SLOPE 1.5    // the steepest slope it holds

struct NARoadPlace
{
    float edge;        // metres to the road's ragged edge, below 0 on the road
    float middle;      // metres from its centre line
    float halfWidth;
    float halfGauge;
    float gravel;
    float cobbled;     // 0..1: cobbles between the kerbs
    float ruts;
    float overgrowth;
    float loss;
    float potholes;
};

struct NARoadSurface
{
    float share;       // 0..1: how much of the ground is road rather than what grows beside it
    float gravel;      // 0..1: loose gravel on it, else bare earth
    float packed;      // 0..1: trodden or rolled hard
    float damp;        // 0..1: standing wet
    float hollow;      // 0..1: how deep in a rut or pothole
    float slab;        // 0..1: how much of the place a slab or kerb stone covers
    float gap;         // metres to the nearest of them, NA_ROAD_SLAB_RANGE at most
    float cobbled;     // 0..1: laid with cobbles
    float soil;        // 0..1 of the cobbles' height: up to where earth covers them
    float green;       // 0..1: how much moss its stones have
};

float NARoadNoise(float2 positionXZ, float metres, uint seed) { return NARuleValueNoise(positionXZ / metres, seed); }
// 1 up to `from`, falling to 0 at `to`.
float NARoadFall(float from, float to, float x) { return 1.0 - NARuleSS(from, to, x); }

// False away from roads.
bool NARoadAt(float2 absoluteXZ, out NARoadPlace p)
{
    p = (NARoadPlace)0;
    if (_NATileRoadParams.w == 0.0) return false;
#ifdef NA_ROAD_DECK
    float4 road = float4(abs(NARoadDeckAside + dot(absoluteXZ - NARoadDeckXZ, NARoadDeckLeft)) - NARoadDeckRoad.x, NARoadDeckRoad);
    float4 wear = NARoadDeckWear;
#else
    float2 uv = ((absoluteXZ - _NATileRoadParams.xy) / _NATileRoadParams.z + 0.5) / _NATileRoadParams.w;
    float4 road = SAMPLE_TEXTURE2D_LOD(_NATileRoad, sampler_linear_clamp, uv, 0);
    if (road.r > NA_ROAD_REACH) return false;
    float4 wear = SAMPLE_TEXTURE2D_LOD(_NATileRoadWear, sampler_linear_clamp, uv, 0);
#endif
    p.middle = road.r + road.g;
    p.halfWidth = road.g;
    p.halfGauge = road.b;
    p.gravel = saturate(road.a);
    p.cobbled = saturate(-1.5 * road.a) * NARoadFall(-NA_ROAD_KERB_IN - 0.02, -NA_ROAD_KERB_IN + 0.02, road.r);
    p.ruts = wear.r;
    p.overgrowth = wear.g;
    p.loss = wear.b;
    p.potholes = wear.a;
    // No edge is a line: tufts reach in, feet and wheels stray out. An unkept road is more ragged.
    float ragged = 0.5 + 0.7 * p.overgrowth;
    p.edge = road.r + ragged * (0.75 * (NARoadNoise(absoluteXZ, 1.9, 1701u) - 0.5) + 0.45 * (NARoadNoise(absoluteXZ, 0.6, 1702u) - 0.5))
        + 0.2 * (NARoadNoise(absoluteXZ, 0.19, 1703u) - 0.5);
    return true;
}

// 1 in the wheel tracks, or along the trodden middle of a path. `off` is how many track widths away the nearer track is.
float NARoadTrack(NARoadPlace p, float2 absoluteXZ, out float off)
{
    float stray = NARoadNoise(absoluteXZ, 5.0, 1711u) - 0.5;
    if (p.halfGauge > 0.05)
    {
        // No two carts keep the same line: the track wanders, widens, and is faint in places.
        float wobble = NARoadNoise(absoluteXZ, 1.4, 1713u) - 0.5;
        off = (p.middle - p.halfGauge - 0.3 * stray - 0.14 * wobble) / (NA_ROAD_RUT_WIDTH * (1.0 + 0.7 * (NARoadNoise(absoluteXZ, 2.6, 1714u) - 0.4)));
        return (0.3 + 0.7 * NARuleSS(0.2, 0.55, NARoadNoise(absoluteXZ, 3.7, 1715u))) * exp(-0.4 * off * off * off * off);   // a flat bottom and steep sides, as a wheel cuts it
    }
    off = 100.0;
    return NARoadFall(0.25, 0.95, p.middle / max(p.halfWidth, 0.1) + 0.5 * stray);
}

// 1 at the bottom of a pothole.
float NARoadPothole(NARoadPlace p, float2 absoluteXZ)
{
    float n = 0.8 * NARoadNoise(absoluteXZ, 1.5, 1721u) + 0.2 * NARoadNoise(absoluteXZ, 0.4, 1722u);
    return NARuleSS(0.74 - 0.16 * p.potholes, 1.0 - 0.16 * p.potholes, n) * saturate(3.0 * p.potholes) * NARoadFall(-0.4, 0.0, p.edge);
}

// How the road is worn into the ground, in metres: 0 beside it, below 0 on it.
float NARoadHeight(float2 absoluteXZ)
{
    NARoadPlace p;
    if (!NARoadAt(absoluteXZ, p)) return 0.0;
    float on = NARoadFall(-0.18, 0.22, p.edge);
    float off;
    float track = NARoadTrack(p, absoluteXZ, off);
    float height = -NA_ROAD_LIP * on;
    if (p.halfGauge > 0.05)
    {
        float deep = p.ruts * NA_ROAD_RUT_DEPTH * (0.45 + 0.9 * NARoadNoise(absoluteXZ, 3.3, 1712u));
        float thrown = abs(off) - 2.1;   // the mud a wheel pushes up beside its track
        height += on * deep * (0.35 * exp(-1.4 * thrown * thrown) - track);
    }
    else height -= on * 0.05 * track;
    height -= NA_ROAD_POTHOLE_DEPTH * NARoadPothole(p, absoluteXZ);
    // A paved road has settled unevenly; on open ground there are the marks of feet, hooves and clods, smoothed out where it is packed.
    height += p.cobbled * 0.05 * NARoadNoise(absoluteXZ, 1.6, 1734u);
    on *= 1.0 - p.cobbled;
    height += on * (1.0 - 0.6 * track) * 0.036 * NARoadNoise(absoluteXZ, 0.42, 1731u);
    height += on * (0.016 * NARoadNoise(absoluteXZ, 0.17, 1732u) + 0.006 * NARoadNoise(absoluteXZ, 0.07, 1733u));
    return height;
}

// How much of a place slabs and kerb stones cover (x) and the metres to the nearest one (y). `across` and `down` are the change of
// position from one pixel to the next, zero where there are no pixels.
float2 NARoadSlabs(float2 absoluteXZ, float2 across, float2 down)
{
    float2 uv = (absoluteXZ - _NATileRoadParams.xy) / 256.0;
    uv = (uv * 2047.0 + 0.5) / 2048.0;
    float side = SAMPLE_TEXTURE2D_GRAD(_NATileRoadStones, sampler_linear_clamp, uv, across / 256.0, down / 256.0).r;
    float gap = (2.0 * side - 1.0) * NA_ROAD_SLAB_RANGE;
    // Further off a pixel holds stones and joints both, in the shares the averaged distance tells.
    float wide = clamp(0.5 * sqrt(length(across) * length(down)), 0.008, NA_ROAD_SLAB_RANGE);
    return float2(saturate(0.5 - 0.5 * gap / wide), gap);
}

NARoadSurface NARoadSurfaceAt(float2 absoluteXZ, float2 across, float2 down)
{
    NARoadSurface s = (NARoadSurface)0;
    NARoadPlace p;
    if (!NARoadAt(absoluteXZ, p)) return s;
    float2 slabs = NARoadSlabs(absoluteXZ, across, down);
    s.slab = slabs.x;
    s.gap = slabs.y;
    float off;
    float track = NARoadTrack(p, absoluteXZ, off);
    float clump = 0.55 * NARoadNoise(absoluteXZ, 1.3, 1741u) + 0.45 * NARoadNoise(absoluteXZ, 0.33, 1742u);

    // The turf frays into tufts and single roots at the edge.
    float tufts = 0.6 * NARoadNoise(absoluteXZ, 0.11, 1743u) + 0.4 * NARoadNoise(absoluteXZ, 0.055, 1744u) - 0.5;
    s.share = NARoadFall(-0.34, 0.42, p.edge + 0.55 * tufts);
    // Grass comes back where wheels and feet do not go: between the tracks first, then outside them.
    float idle;
    if (p.halfGauge > 0.05)
        idle = max(NARoadFall(p.halfGauge - 0.5, p.halfGauge - 0.2, p.middle), 0.65 * NARuleSS(p.halfGauge + 0.35, p.halfGauge + 0.9, p.middle));
    else
        idle = 0.6 * NARuleSS(0.45, 1.0, p.middle / max(p.halfWidth, 0.1));
    // Nothing wears the joints between slabs, so they are green nearly everywhere.
    idle = max(idle, 0.8 * NARoadFall(0.03, 0.115, s.gap) * (1.0 - 0.45 * track));
    float grown = 1.15 * p.overgrowth * idle;
    s.share *= 1.0 - 0.95 * NARuleSS(1.0 - grown - 0.24, 1.0 - grown + 0.24, clump + 0.45 * tufts + 0.12);

    // Gravel is trodden into the earth, more here and less there, thrown out of the wheel tracks, and gone altogether in
    // patches. At these shares the height blend lets the taller stones stand out of the earth. Even a dirt path has a few
    // stones, kicked to its sides.
    float bare = NARuleSS(0.78 - 0.5 * p.loss, 0.98 - 0.5 * p.loss, 0.7 * NARoadNoise(absoluteXZ, 2.7, 1751u) + 0.3 * NARoadNoise(absoluteXZ, 0.5, 1752u));
    float bed = lerp(0.42, 0.24, p.loss) + 0.3 * (NARoadNoise(absoluteXZ, 1.1, 1753u) - 0.5) + 0.2 * (NARoadNoise(absoluteXZ, 0.28, 1754u) - 0.5);
    float kicked = 0.3 * NARuleSS(0.5, 0.95, 0.6 * NARoadNoise(absoluteXZ, 0.9, 1755u) + 0.4 * NARoadNoise(absoluteXZ, 0.2, 1756u)) * (1.0 - 0.7 * track);
    s.gravel = max(p.gravel * bed * (1.0 - 0.65 * track) * (1.0 - bare), kicked);
    // Cobbles stand in earth: more of it here, less there, up to their tops in the hollows, and all of it where they are lost.
    s.cobbled = p.cobbled;
    s.green = p.overgrowth;
    s.soil = 0.3 + 0.5 * (NARoadNoise(absoluteXZ, 1.2, 1757u) - 0.5) + 0.35 * (NARoadNoise(absoluteXZ, 0.31, 1758u) - 0.5) - 0.1 * track
        + 1.3 * NARuleSS(0.86 - 0.5 * p.loss, 0.96 - 0.5 * p.loss, 0.7 * NARoadNoise(absoluteXZ, 2.7, 1751u) + 0.3 * NARoadNoise(absoluteXZ, 0.5, 1752u))
        + saturate(2.5 * p.potholes) * NARoadPothole(p, absoluteXZ);
    s.gravel *= 1.0 - 0.8 * p.cobbled;
    float on = NARoadFall(-0.35, 0.1, p.edge);
    s.packed = on * track;
    float pothole = NARoadPothole(p, absoluteXZ);
    s.hollow = saturate(max(pothole, on * track * p.ruts));
    s.damp = saturate(0.6 * pothole + 0.6 * on * track * p.ruts * NARuleSS(0.45, 0.75, NARoadNoise(absoluteXZ, 8.0, 1761u)));
    return s;
}

// What a road leaves of the plants at a place (x), and how tall they are (y): none on it, trodden short beside it.
float2 NARoadPlants(float2 absoluteXZ)
{
    NARoadPlace p;
    if (!NARoadAt(absoluteXZ, p)) return 1.0;
    NARoadSurface s = NARoadSurfaceAt(absoluteXZ, 0.0, 0.0);
    float open = (1.0 - s.share) * NARuleSS(0.004, 0.02, s.gap) * (1.0 - s.cobbled * NARoadFall(0.75, 0.95, s.soil));
    float tall = NARuleSS(-0.2, 1.1, p.edge + 0.6 * (NARoadNoise(absoluteXZ, 0.8, 1771u) - 0.5));
    return float2(NARuleSS(0.45, 0.85, open), lerp(0.4, 1.0, tall));
}

// What makes stones of one rock differ, and what years outdoors put on them: some are darker or warmer than others (`own` 0..1),
// soil lies in what is low on them (`low`), lichen grows in spots and moss where nobody treads (`green`), and wheels and
// feet rub them pale and smooth (`rubbed`).
void NARoadStoneWear(float2 absoluteXZ, float own, float low, float green, float rubbed, float3 soil, inout float3 albedo, inout float smoothness)
{
    float luma = dot(albedo, float3(0.299, 0.587, 0.114));
    albedo = lerp(luma, albedo, 0.8) * lerp(0.7, 1.22, own) * lerp(float3(0.94, 0.99, 1.06), float3(1.09, 1.0, 0.87), frac(own * 7.0));
    float spots = 0.6 * NARoadNoise(absoluteXZ, 0.11, 1791u) + 0.4 * NARoadNoise(absoluteXZ, 0.035, 1792u);
    float patches = 0.65 * NARoadNoise(absoluteXZ, 0.55, 1793u) + 0.35 * NARoadNoise(absoluteXZ, 0.13, 1794u);
    albedo = lerp(albedo, luma * 0.5 + float3(0.20, 0.205, 0.165), 0.5 * NARuleSS(0.68, 0.73, spots) * (1.0 - rubbed));
    float dirty = saturate(0.22 + 0.9 * low + 0.7 * (patches - 0.45)) * (1.0 - 0.5 * rubbed);
    albedo = lerp(albedo, soil, 0.75 * dirty);
    float moss = green * (1.0 - 0.8 * rubbed) * NARuleSS(0.88 - 0.32 * green - 0.3 * low, 0.98 - 0.32 * green - 0.3 * low, patches + 0.45 * (spots - 0.5));
    albedo = lerp(albedo, float3(0.072, 0.082, 0.026) * lerp(0.5, 1.6, spots), 0.8 * moss);
    albedo *= 1.0 + 0.12 * rubbed;
    smoothness = lerp(smoothness, 0.42, 0.6 * rubbed) * (1.0 - 0.7 * max(moss, 0.6 * dirty));
}

// The palette id of a biome's material for a slot, or NA_RULE_MISSING when the biome has none.
uint NARoadBiomeMaterial(uint region, uint slot)
{
    uint word = _NATerrainRegionTable[region * NA_RULE_REGION_STRIDE + 1 + (slot - 2) * NA_RULE_VARIANTS];
    return word == 0 ? (uint)NA_RULE_MISSING : word & 0xFFu;
}

#endif
