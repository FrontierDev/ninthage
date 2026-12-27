#ifndef NINTH_AGE_TERRAIN_RULES_INCLUDED
#define NINTH_AGE_TERRAIN_RULES_INCLUDED

// Fixed painting rules for the ground. Callers decode the baked tile data and pass it in; this file reads no textures.
// Slots: 0 Rock face, 1 Scree, then 2 + GroundCover: 2 Grass, 3 Dirt, 4 Forest floor, 5 Sand, 6 Gravel, 7 Mud, 8 Snow, 9 Ice.

StructuredBuffer<uint> _NATerrainRegionTable;   // 65 uints per region, row 0 empty
StructuredBuffer<uint> _NATerrainRockTable;     // 16 uints per rock entry, row 0 empty
float4 _NATerrainRules0;  // RockSlopeStart, RockSlopeFull, RidgeRockSlopeStart, ScreeSlopeMin
float4 _NATerrainRules1;  // ScreeSlopeMax, ScreeDepositMetres, DirtSlopeStart, DirtSlopeFull
float4 _NATerrainRules2;  // DirtErodedMetres, MudSlopeMax, MudFlowKm2, GravelFlowKm2
float4 _NATerrainRules3;  // GravelSlopeMin, ShoreMetres, BarDepositMetres, SnowLineMetres
float4 _NATerrainRules4;  // SnowTemperatureC, VariantPatchMetres, RegionBorderMetres, unused

#define NA_RULE_SLOTS 10
#define NA_RULE_MISSING 0xFFFF            // material id meaning "nothing assigned" (drawn magenta)
#define NA_RULE_REGION_STRIDE 65
#define NA_RULE_ROCK_STRIDE 16
#define NA_RULE_VARIANTS 8
#define NA_RULE_CANDIDATES 24
#define NA_RULE_SLOPE_BREAKUP_DEGREES 10.0   // ragged slope edges: +-7.5 degrees of 20 m and 6 m noise

// Landform, from the tile form map. Relief shifts the slope the rock and dirt rules see (ridges and edges read steeper,
// hollows gentler), and scree collects in gully beds, chutes and ledges under cliffs.
#define NA_RULE_FORM_FINE_RANGE 1.5          // metres of fine relief at full R (TerrainTileForm.FINE_RANGE)
#define NA_RULE_FORM_BROAD_RANGE 6.0         // metres of broad relief at full G (TerrainTileForm.BROAD_RANGE)
#define NA_RULE_FORM_FINE_DEGREES 6.0        // slope degrees per metre of fine relief
#define NA_RULE_FORM_BROAD_DEGREES 2.0       // slope degrees per metre of broad relief
#define NA_RULE_FORM_BREAKUP_KEEP 0.35       // share of the slope noise kept when the landform drives the edges
#define NA_RULE_GULLY_FROM 0.8               // metres of broad hollow where gully-bed scree starts
#define NA_RULE_GULLY_FULL 3.5               // and where it is full
#define NA_RULE_HOLLOW_FROM 0.3              // metres of fine hollow (inside a broad hollow) where scree starts
#define NA_RULE_HOLLOW_FULL 1.0
#define NA_RULE_LEDGE_SHADE_FROM 0.3         // share of sky hidden where ledge scree starts
#define NA_RULE_LEDGE_SHADE_FULL 0.55
#define NA_RULE_LEDGE_SLOPE_FROM 20.0        // ledges: ground flatter than this degrees, fading out by NA_RULE_LEDGE_SLOPE_TO
#define NA_RULE_LEDGE_SLOPE_TO 30.0
#define NA_RULE_REPOSE_FROM 36.0             // true slope (degrees) where loose scree and gravel start giving way
#define NA_RULE_REPOSE_TO 42.0               // and where they are gone: steeper ground is bare rock
// Two-material ground: the main cover plus one overlay (rock, scree, snow). Dirt is no longer a slope class; it is a
// narrow fringe where scree gives way to the main cover. These shape the fringe across the scree weight (0..1).
#define NA_RULE_FRINGE_IN_FROM 0.03          // scree weight where the dirt fringe starts on the cover side
#define NA_RULE_FRINGE_IN_FULL 0.15          // and where it is full
#define NA_RULE_FRINGE_OUT_FROM 0.35         // scree weight where the fringe starts giving way to scree
#define NA_RULE_FRINGE_OUT_TO 0.6            // and where it is gone
#define NA_RULE_FRINGE_SHARE 0.7             // share of the remaining ground the fringe takes at full strength
// Loose rock gathers along the foot of bare rock: a band of scree that starts a few degrees below the rock slope and runs
// into the rock's own edge (the dirt fringe above then surrounds it). With a form map the band keeps to concave feet;
// without one every rock edge gets it.
#define NA_RULE_ROCKFOOT_DEGREES 6.0         // slope degrees below RockSlopeStart where the band starts
#define NA_RULE_ROCKFOOT_OUT_FROM 0.4        // rock weight where the band starts giving way to rock
#define NA_RULE_ROCKFOOT_OUT_TO 0.75         // and where it is gone
#define NA_RULE_ROCKFOOT_SHARE 0.85          // share of the ground the band takes at full strength
#define NA_RULE_FOOT_FROM 0.0                // metres of broad hollow (form map) where the band starts: planar slopes get none
#define NA_RULE_FOOT_FULL 1.5                // and where it is full

// Ground cover, read by Auto-Paint into the tile's cover map. Grass grows only where the biome's Grass slot clearly
// shows and dies back before any rock or scree; stones lie where the geology's scree shows. Both follow the Texturing
// assignments with no per-material setting.
// Slots: rock face, scree, grass, dirt, forest floor, sand, gravel, mud, snow, ice.
#define NA_RULE_GRASS_FROM 0.5               // Grass slot score where blades start
#define NA_RULE_GRASS_FULL 0.85              // and where they are full
#define NA_RULE_GRASS_LOOSE_FROM 0.03        // rock + scree score where grass starts dying back
#define NA_RULE_GRASS_LOOSE_NONE 0.15        // and where none grows
static const float NA_RULE_STONE_COVER[NA_RULE_SLOTS] = { 0.0, 1.0, 0.008, 0.35, 0.02, 0.01, 0.6, 0.04, 0.005, 0.0 };   // lone stones in grass are rare

// Shores, from the tile shore map (NAApplyRuleShore). The same rules serve every kind of water: nothing that grows is left
// under water, coves and gentle ground collect sand, open and steeper shores gravel, still deep beds mud, and the bank the
// water has cut shows bare earth unless it was rock before.
#define NA_RULE_SHORE_BEACH_FROM 0.42        // share of the shore's reach on land where the beach starts giving way
#define NA_RULE_SHORE_BEACH_TO 0.62          // and where it is gone (WaterShore.BEACH_SHARE is where the bank starts to rise)
#define NA_RULE_SHORE_FRINGE_TO 0.9          // bare earth between the beach and the main cover ends here
#define NA_RULE_SHORE_FRINGE_SHARE 0.45      // share of the ground it takes
#define NA_RULE_SHORE_LOOSE_FROM 16.0        // degrees where sand and gravel start sliding off a beach
#define NA_RULE_SHORE_LOOSE_TO 26.0
#define NA_RULE_SHORE_BANK_FROM 13.0         // degrees where a cut bank starts showing earth
#define NA_RULE_SHORE_BANK_FULL 25.0
#define NA_RULE_SHORE_MUD_FROM 0.7           // metres of water where mud starts settling
#define NA_RULE_SHORE_MUD_FULL 2.0
#define NA_RULE_SHORE_MUD_SHARE 0.8
#define NA_RULE_SHORE_WET_FULL 0.08          // metres above the water that stay wet
#define NA_RULE_SHORE_WET_NONE 0.45          // and where the ground is dry
#define NA_RULE_SHORE_WET_FROM 0.15          // share of the shore's reach where wet ground starts drying whatever its height
#define NA_RULE_SHORE_WET_TO 0.4             // and where it is dry
// Marshes (TerrainTileShore writes them into the shore map: soil from NA_RULE_MARSH up). Pools and the hollows beside them are mud,
// everything that stands out of the water is green, with bare peat here and there.
#define NA_RULE_MARSH 2.0                    // must equal TerrainTileShore.MARSH
#define NA_RULE_MARSH_MUD_FULL -0.16         // metres above the pools' water where the ground is all mud
#define NA_RULE_MARSH_MUD_NONE 0.07          // and where it is all green
#define NA_RULE_MARSH_PEAT 0.55              // share of bare earth in the barest patches
#define NA_RULE_MARSH_DAMP_NONE 0.55         // metres above the water where marsh ground is only damp
#define NA_RULE_MARSH_SEDGE_FROM -0.3        // metres above the water where sedge and reeds start: they stand in the edges of pools
#define NA_RULE_MARSH_SEDGE_FULL 0.0
#define NA_RULE_BROOK_MUD_FROM 0.48          // noise 0..1 from which mud shows through the grass beside it, at the edge of its bank
#define NA_RULE_BROOK_MUD_SPARSE 0.18        // and how much more it takes far from the edge
#define NA_RULE_BROOK_RUSHES 1.9             // metres, about, from one clump of rushes beside it to the next
#define NA_RULE_SHORE_COVERS 0xE8u           // the Dirt, Sand, Gravel and Mud slots

struct NATerrainRuleFields
{
    float logArea; float deposition; float waterDistance; float ridge;
    // From the tile form map (NAApplyRuleForm); neutral when the caller has none.
    float fineRelief;    // metres above the 5 x 5 m mean (+ ridge or edge, - hollow)
    float broadRelief;   // metres above the 25 x 25 m mean (+ spur, - gully)
    float sky;           // 0..1 sky visibility
    float streak;        // 0..1 strongest hollow uphill
    float hasForm;       // 1 with a form map, else 0
    // From the tile shore map (NAApplyRuleShore); neutral when the caller has none.
    float shoreEdge;     // 0 at the waterline, 1 where the shore ends on land, below 0 under water, 2 away from water
    float shoreAbove;    // metres above the water surface, below 0 under it
    float shoreExposure; // 0 sheltered cove or narrow stream .. 1 headland
    float shoreSoil;     // 1 = soil banks, 0 = rock
    float shoreBedrock;  // 1 = a stony bed between low, upright banks, with the land's own cover up to their edge
    float marsh;         // 0 none .. 1 all marsh; shoreAbove is then the height above the water in its pools
};
struct NATerrainRuleIDs    { uint region; uint rockLow; uint rockHigh; float boundaryHeight; bool hasBoundary; };
struct NATerrainRuleResult
{
    uint  materials[3];   // palette IDs, NA_RULE_MISSING when unused or missing
    float weights[3];     // sum to 1 over used entries
    float slotScores[NA_RULE_SLOTS];
    uint  dominantSlot;
};

// Inverse of the 3.4an.11 field encodings: area is log10 of square metres / 8, deposition is 128 + d * 31.75,
// distance is metres, ridge strength is already 0..1.
NATerrainRuleFields NADecodeRuleFields(float4 rgba)
{
    NATerrainRuleFields f;
    f.logArea = rgba.r * 8.0;
    f.deposition = (rgba.g * 255.0 - 128.0) / 31.75;
    f.waterDistance = rgba.b * 255.0;
    f.ridge = rgba.a;
    f.fineRelief = 0.0;
    f.broadRelief = 0.0;
    f.sky = 1.0;
    f.streak = 0.0;
    f.hasForm = 0.0;
    f.shoreEdge = 2.0;
    f.shoreAbove = 1000.0;
    f.shoreExposure = 0.0;
    f.shoreSoil = 0.0;
    f.shoreBedrock = 0.0;
    f.marsh = 0.0;
    return f;
}

// Adds a tile form map texel (RGBA8 read as 0..1, TerrainTileForm encodings) to decoded fields.
void NAApplyRuleForm(inout NATerrainRuleFields f, float4 form)
{
    f.fineRelief = (form.r - 0.5) * 2.0 * NA_RULE_FORM_FINE_RANGE;
    f.broadRelief = (form.g - 0.5) * 2.0 * NA_RULE_FORM_BROAD_RANGE;
    f.sky = form.b;
    f.streak = form.a;
    f.hasForm = 1.0;
}

// Adds a tile shore map texel (RGBAFloat: water surface, edge, exposure, soil or below 0 bedrock; TerrainTileShore) for ground at this height.
void NAApplyRuleShore(inout NATerrainRuleFields f, float4 shore, float height)
{
    if (shore.g >= 1.0) return;   // away from water
    f.shoreAbove = height - shore.r;
    f.marsh = saturate(shore.a - NA_RULE_MARSH);
    if (shore.a >= NA_RULE_MARSH) return;   // a marsh, not a shore
    f.shoreEdge = shore.g;
    f.shoreExposure = shore.b;
    f.shoreSoil = saturate(shore.a);
    f.shoreBedrock = saturate(-shore.a);
}

NATerrainRuleIDs NADecodeRuleIDs(uint4 raw)
{
    NATerrainRuleIDs ids;
    ids.region = raw.x;
    ids.rockLow = raw.y;
    ids.rockHigh = raw.z;
    ids.boundaryHeight = raw.w / 10.0 - 1000.0;
    ids.hasBoundary = raw.w != 0;
    return ids;
}

uint NARuleHash(uint x)
{
    x ^= x >> 16; x *= 0x7feb352dU;
    x ^= x >> 15; x *= 0x846ca68bU;
    x ^= x >> 16;
    return x;
}

float NARuleHash01(uint x) { return (NARuleHash(x) >> 8) * (1.0 / 16777216.0); }

float NARuleLattice(int2 cell, uint seed)
{
    return NARuleHash01(NARuleHash((uint)cell.x * 0x9E3779B1U + seed * 0x85EBCA6BU) ^ ((uint)cell.y * 0xC2B2AE35U));
}

// Value noise in [0, 1) with smoothstep-faded cells.
float NARuleValueNoise(float2 p, uint seed)
{
    float2 cell = floor(p);
    float2 f = p - cell;
    float2 u = f * f * (3.0 - 2.0 * f);
    int2 c = (int2)cell;
    float a = NARuleLattice(c, seed);
    float b = NARuleLattice(c + int2(1, 0), seed);
    float d = NARuleLattice(c + int2(0, 1), seed);
    float e = NARuleLattice(c + int2(1, 1), seed);
    return lerp(lerp(a, b, u.x), lerp(d, e, u.x), u.y);
}

// Smoothstep that tolerates equal edges.
float NARuleSS(float a, float b, float x)
{
    float t = saturate((x - a) / max(b - a, 1e-4));
    return t * t * (3.0 - 2.0 * t);
}

float2 NARuleBorderJitter(float2 positionXZ)
{
    float border = _NATerrainRules4.z;
    float2 q = positionXZ / max(border * 2.0, 1.0);
    return float2(NARuleValueNoise(q, 101u) - 0.5, NARuleValueNoise(q + 17.31, 202u) - 0.5) * border;
}

// Ragged noise shared by the shore materials and the wet band, -0.5 .. 0.5.
float NARuleShoreRagged(float2 positionXZ)
{
    return 0.65 * NARuleValueNoise(positionXZ / 6.0, 411u) + 0.35 * NARuleValueNoise(positionXZ / 1.7, 412u) - 0.5;
}

// How muddy the turf beside an upland stream is, 0..1: patches that lie closer the closer to the edge of its bank they are (near 0..1).
// The ground, the banks and the grass on them share it.
float NARuleBrookMud(float2 positionXZ, float near)
{
    float patches = 0.5 * NARuleValueNoise(positionXZ / 1.7, 417u) + 0.32 * NARuleValueNoise(positionXZ / 0.55, 418u) + 0.18 * NARuleValueNoise(positionXZ / 0.17, 419u);
    float from = NA_RULE_BROOK_MUD_FROM + NA_RULE_BROOK_MUD_SPARSE * (1.0 - near) - 0.22 * near * near;
    return NARuleSS(from - 0.07, from + 0.07, patches);
}

// How wet the ground is: 0 dry .. 0.5 wet at the waterline .. 1 under water. Stored in the weights map's alpha.
float NARuleShoreWetness(NATerrainRuleFields f, float2 positionXZ)
{
    if (f.marsh > 0.0)
    {
        float over = f.shoreAbove + 0.12 * NARuleShoreRagged(positionXZ);
        return f.marsh * (0.5 * lerp(1.0, 0.35, NARuleSS(0.0, NA_RULE_MARSH_DAMP_NONE, over)) + 0.5 * (1.0 - NARuleSS(-0.2, -0.03, f.shoreAbove)));
    }
    if (f.shoreEdge >= 1.0) return 0.0;
    float above = f.shoreAbove + 0.25 * NARuleShoreRagged(positionXZ);
    // On flat ground the height alone would leave whole meadows wet, so it also ends some way from the water.
    float wet = (1.0 - NARuleSS(NA_RULE_SHORE_WET_FULL, NA_RULE_SHORE_WET_NONE, above)) * (1.0 - NARuleSS(NA_RULE_SHORE_WET_FROM, NA_RULE_SHORE_WET_TO, f.shoreEdge));
    // Turf and stones beside an upland brook stay dry: the shine of wet ground would be as broad as the brook itself.
    return (0.5 * wet + 0.5 * (1.0 - NARuleSS(-0.25, -0.05, f.shoreAbove))) * (1.0 - f.shoreBedrock);
}

float NARuleSlopeDegrees(float3 normalWS) { return degrees(acos(saturate(normalWS.y))); }

// The rock entry below or above the boundary height; the change dithers within 0.5 m of it.
uint NARuleRockEntry(float3 positionWS, NATerrainRuleIDs ids)
{
    if (!ids.hasBoundary) return ids.rockLow;
    float d = positionWS.y - ids.boundaryHeight;
    if (d <= -0.5) return ids.rockLow;
    if (d >= 0.5) return ids.rockHigh;
    float h = NARuleHash01(asuint(positionWS.x) * 73856093U ^ asuint(positionWS.y) * 19349663U ^ asuint(positionWS.z) * 83492791U);
    return h < d + 0.5 ? ids.rockHigh : ids.rockLow;
}

uint NARuleVariantWord(uint slot, uint variant, uint regionBase, uint rockBase)
{
    return slot < 2
        ? _NATerrainRockTable[rockBase + slot * NA_RULE_VARIANTS + variant]
        : _NATerrainRegionTable[regionBase + 1 + (slot - 2) * NA_RULE_VARIANTS + variant];
}

// Fallback chains, four per slot: a slot number, 20 for "the main cover", 255 for the end.
static const uint NA_RULE_CHAINS[40] =
{
    1, 6, 3, 20,        // rock face -> scree -> gravel -> dirt -> main
    6, 3, 20, 255,      // scree
    20, 255, 255, 255,  // grass
    20, 255, 255, 255,  // dirt
    20, 255, 255, 255,  // forest floor
    6, 3, 20, 255,      // sand
    3, 20, 255, 255,    // gravel
    3, 20, 255, 255,    // mud
    9, 20, 255, 255,    // snow -> ice -> main
    8, 20, 255, 255     // ice -> snow -> main
};

// The slot that receives a slot's score: the first filled slot along its chain, or NA_RULE_SLOTS when none is filled.
uint NARuleTarget(uint slot, uint filled, uint mainSlot)
{
    if (filled & (1u << slot)) return slot;
    for (uint i = 0; i < 4; i++)
    {
        uint c = NA_RULE_CHAINS[slot * 4 + i];
        if (c == 255) break;
        uint t = c == 20 ? mainSlot : c;
        if (filled & (1u << t)) return t;
    }
    return NA_RULE_SLOTS;
}

void NARuleAccumulate(inout uint ids[NA_RULE_CANDIDATES], inout float weights[NA_RULE_CANDIDATES], inout uint count, uint id, float w)
{
    if (w <= 0.0) return;
    for (uint i = 0; i < count; i++)
        if (ids[i] == id) { weights[i] += w; return; }
    ids[count] = id;
    weights[count] = w;
    count++;
}

NATerrainRuleResult NAEvaluateTerrainRules(float3 positionWS, float3 normalWS,
    NATerrainRuleFields f, NATerrainRuleIDs ids, uint maxMaterials)
{
    float4 r0 = _NATerrainRules0, r1 = _NATerrainRules1, r2 = _NATerrainRules2, r3 = _NATerrainRules3, r4 = _NATerrainRules4;
    float trueSlope = NARuleSlopeDegrees(normalWS);
    float s = trueSlope + lerp(1.0, NA_RULE_FORM_BREAKUP_KEEP, f.hasForm) * NA_RULE_SLOPE_BREAKUP_DEGREES
        * (NARuleValueNoise(positionWS.xz / 20.0, 401u) + 0.5 * NARuleValueNoise(positionWS.xz / 6.0, 402u) - 0.75);
    s += NA_RULE_FORM_FINE_DEGREES * f.fineRelief + NA_RULE_FORM_BROAD_DEGREES * f.broadRelief;   // zero without a form map

    uint regionBase = ids.region * NA_RULE_REGION_STRIDE;
    uint header = _NATerrainRegionTable[regionBase];
    uint mainSlot = 2 + min(header & 0xFFu, 7u);
    uint temperatureByte = (header >> 8) & 0xFFu;
    float temperature = temperatureByte == 0 ? 100.0 : (float)temperatureByte - 128.0;   // no header: treat as warm
    uint rockBase = NARuleRockEntry(positionWS, ids) * NA_RULE_ROCK_STRIDE;

    float rock = max(NARuleSS(r0.x, r0.y, s), f.ridge * NARuleSS(r0.z, r0.z + 10.0, s));
    float scree = NARuleSS(r0.w, r0.w + 5.0, s) * (1.0 - NARuleSS(r1.x - 5.0, r1.x, s))
        * NARuleSS(r1.y, r1.y + 0.2, f.deposition);
    // Landform scree: gully beds and the hollows in them, chutes running down them, and ledges under cliffs.
    float gully = NARuleSS(NA_RULE_GULLY_FROM, NA_RULE_GULLY_FULL, -f.broadRelief);
    float hollow = max(gully, NARuleSS(NA_RULE_HOLLOW_FROM, NA_RULE_HOLLOW_FULL, -f.fineRelief) * NARuleSS(0.0, 1.5, -f.broadRelief));
    float chute = f.streak * NARuleSS(-0.5, 1.0, -f.broadRelief);
    float ledge = NARuleSS(NA_RULE_LEDGE_SHADE_FROM, NA_RULE_LEDGE_SHADE_FULL, 1.0 - f.sky)
        * (1.0 - NARuleSS(NA_RULE_LEDGE_SLOPE_FROM, NA_RULE_LEDGE_SLOPE_TO, trueSlope));
    float onSlope = NARuleSS(r0.w - 5.0, r0.w, trueSlope) * (1.0 - NARuleSS(r1.x + 5.0, r1.x + 15.0, trueSlope));
    scree = max(scree, f.hasForm * max(max(hollow, chute) * onSlope, ledge)) * (1.0 - rock);
    // Loose stone can't lie steeper than its angle of repose: past it, scree hands its share to bare rock.
    float repose = NARuleSS(NA_RULE_REPOSE_FROM, NA_RULE_REPOSE_TO, trueSlope);
    rock += scree * repose;
    scree *= 1.0 - repose;
    float foot = lerp(1.0, NARuleSS(NA_RULE_FOOT_FROM, NA_RULE_FOOT_FULL, -f.broadRelief), f.hasForm);
    float rockFoot = NA_RULE_ROCKFOOT_SHARE * max(NARuleSS(r0.x - NA_RULE_ROCKFOOT_DEGREES, r0.x, s), rock)
        * (1.0 - NARuleSS(NA_RULE_ROCKFOOT_OUT_FROM, NA_RULE_ROCKFOOT_OUT_TO, rock)) * foot;
    scree = max(scree, rockFoot * (1.0 - rock));

    // Shores. shoreGround is beach and bed (sand, gravel, mud), shoreEarth the bare earth of a cut bank.
    float shoreGround = 0.0, shoreEarth = 0.0, shoreFallen = 0.0, shoreGravel = 0.0, shoreMud = 0.0;
    [branch]
    if (f.shoreEdge < 1.0)
    {
        float reach = 1.0 - NARuleSS(NA_RULE_SHORE_FRINGE_TO, 1.0, f.shoreEdge);
        float ragged = NARuleShoreRagged(positionWS.xz);
        // Between upright banks the bed ends sooner: from there on the ground steps up under their turf.
        float under = 1.0 - NARuleSS(-0.05 - 0.17 * f.shoreBedrock, 0.1 - 0.12 * f.shoreBedrock, f.shoreAbove + 0.15 * ragged * (1.0 - f.shoreBedrock));
        // A soil bank is steep only because water cut it: earth, not rock with scree at its foot.
        shoreFallen = (rock + scree) * f.shoreSoil * reach;
        // Beside upright banks the ground is steep only where it steps up behind them.
        float kept = 1.0 - max(f.shoreSoil, f.shoreBedrock) * reach;
        rock *= kept;
        scree *= kept;
        float place = f.shoreEdge + 0.3 * ragged;
        float beach = (1.0 - NARuleSS(NA_RULE_SHORE_BEACH_FROM, NA_RULE_SHORE_BEACH_TO, place))
            * (1.0 - NARuleSS(NA_RULE_SHORE_LOOSE_FROM, NA_RULE_SHORE_LOOSE_TO, trueSlope));
        shoreGround = max(beach, under);
        float fringe = NA_RULE_SHORE_FRINGE_SHARE * (1.0 - NARuleSS(NA_RULE_SHORE_BEACH_TO, NA_RULE_SHORE_FRINGE_TO, place));
        shoreEarth = reach * (1.0 - shoreGround) * max(fringe, NARuleSS(NA_RULE_SHORE_BANK_FROM, NA_RULE_SHORE_BANK_FULL, trueSlope));
        shoreGravel = NARuleSS(0.3, 0.7, 0.5 + 0.7 * (f.shoreExposure - 0.5) + (trueSlope - 8.0) / 25.0 + 0.6 * ragged);
        shoreMud = NA_RULE_SHORE_MUD_SHARE * NARuleSS(NA_RULE_SHORE_MUD_FROM, NA_RULE_SHORE_MUD_FULL, -f.shoreAbove + 0.8 * ragged)
            * (1.0 - NARuleSS(NA_RULE_SHORE_LOOSE_FROM, NA_RULE_SHORE_LOOSE_TO, trueSlope));

        [branch]
        if (f.shoreBedrock > 0.0)
        {
            // The bed is loose stones of the rock it has cut down to.
            shoreGround *= 1.0 - f.shoreBedrock;
            shoreEarth *= 1.0 - f.shoreBedrock;
            scree = max(scree, f.shoreBedrock * under * (1.0 - rock));
            // Beside it mud shows through the grass, on from that on its banks.
            float muddy = (1.0 - under) * reach * NARuleBrookMud(positionWS.xz, 0.25 * (1.0 - NARuleSS(0.3, 1.0, f.shoreEdge)));
            shoreGround = lerp(shoreGround, muddy, f.shoreBedrock);
            shoreMud = lerp(shoreMud, 1.0, f.shoreBedrock);
        }
    }
    float soil = saturate(1.0 - rock - scree - shoreFallen);

    float logMud = log10(max(r2.z, 1e-6) * 1e6), logGravel = log10(max(r2.w, 1e-6) * 1e6);
    float mudFlow = NARuleSS(logMud - 0.3, logMud + 0.3, f.logArea);
    float gravelFlow = NARuleSS(logGravel - 0.3, logGravel + 0.3, f.logArea);
    float mud = (1.0 - NARuleSS(r2.y, r2.y + 2.0, s)) * mudFlow;
    float sand = max((1.0 - NARuleSS(0.75 * r3.y, r3.y, f.waterDistance)) * (1.0 - NARuleSS(8.0, 12.0, s)),
        NARuleSS(r3.z, r3.z + 0.2, f.deposition) * mudFlow);
    float gravel = gravelFlow * NARuleSS(r3.x, r3.x + 2.0, s) * (1.0 - repose);
    // Dirt only as the fringe between scree and the main cover. Rock meets the cover directly; the Dirt slope and
    // eroded-depth paint rules are no longer read.
    float dirt = NA_RULE_FRINGE_SHARE * NARuleSS(NA_RULE_FRINGE_IN_FROM, NA_RULE_FRINGE_IN_FULL, scree)
        * (1.0 - NARuleSS(NA_RULE_FRINGE_OUT_FROM, NA_RULE_FRINGE_OUT_TO, scree));
    float cold = max(NARuleSS(r3.w - 50.0, r3.w + 50.0, positionWS.y), step(temperature, r4.x));
    float ice = cold * (1.0 - NARuleSS(5.0, 10.0, s)) * step(temperature, r4.x - 10.0);
    float snow = saturate(cold - ice);
    // Snow lies on a beach but not on wet ground.
    float dry = NARuleSS(NA_RULE_SHORE_WET_FULL, NA_RULE_SHORE_WET_NONE, f.shoreAbove);
    shoreGround *= 1.0 - cold * dry;
    shoreEarth *= 1.0 - cold * dry;
    float shore = shoreGround + shoreEarth;
    float inland = soil * (1.0 - shore);   // the soil the shore leaves to the other rules
    float soilSum = mud + sand + gravel + dirt + ice + snow;

    float scores[NA_RULE_SLOTS];
    for (uint k = 0; k < NA_RULE_SLOTS; k++) scores[k] = 0.0;
    scores[0] = rock;
    scores[1] = scree;
    scores[3] = inland * dirt + soil * shoreEarth + shoreFallen;
    scores[5] = inland * sand + soil * shoreGround * (1.0 - shoreMud) * (1.0 - shoreGravel);
    scores[6] = inland * gravel + soil * shoreGround * (1.0 - shoreMud) * shoreGravel;
    scores[7] = inland * mud + soil * shoreGround * shoreMud;
    scores[8] = inland * snow;
    scores[9] = inland * ice;
    scores[mainSlot] += inland * saturate(1.0 - soilSum);   // the main cover takes what the other soil scores leave

    if (f.marsh > 0.0)
    {
        float ragged = NARuleShoreRagged(positionWS.xz);
        float wetMud = 1.0 - NARuleSS(NA_RULE_MARSH_MUD_FULL, NA_RULE_MARSH_MUD_NONE, f.shoreAbove + 0.1 * ragged);
        float peat = NA_RULE_MARSH_PEAT * NARuleSS(0.62, 0.8, NARuleValueNoise(positionWS.xz / 11.0, 421u) + 0.25 * ragged);
        float covered = cold * dry;   // snow lies on everything out of the water
        for (uint m = 0; m < NA_RULE_SLOTS; m++) scores[m] *= 1.0 - f.marsh;
        scores[7] += f.marsh * wetMud;
        scores[2] += f.marsh * (1.0 - wetMud) * (1.0 - covered) * (1.0 - peat);
        scores[3] += f.marsh * (1.0 - wetMud) * (1.0 - covered) * peat;
        scores[8] += f.marsh * (1.0 - wetMud) * covered;
    }

    uint filled = 0;
    for (uint slot = 0; slot < NA_RULE_SLOTS; slot++)
        if (NARuleVariantWord(slot, 0, regionBase, rockBase) != 0) filled |= 1u << slot;
    // A biome with none of the shore materials gets the local rock's scree there rather than its main cover.
    if ((filled & NA_RULE_SHORE_COVERS) == 0 && (filled & 2u) != 0)
    {
        scores[1] += soil * shore + shoreFallen;
        scores[3] -= soil * shoreEarth + shoreFallen;
        scores[5] -= soil * shoreGround * (1.0 - shoreMud) * (1.0 - shoreGravel);
        scores[6] -= soil * shoreGround * (1.0 - shoreMud) * shoreGravel;
        scores[7] -= soil * shoreGround * shoreMud;
    }

    NATerrainRuleResult result = (NATerrainRuleResult)0;
    float after[NA_RULE_SLOTS + 1];
    for (uint a = 0; a < NA_RULE_SLOTS + 1; a++) after[a] = 0.0;
    for (uint b = 0; b < NA_RULE_SLOTS; b++) after[NARuleTarget(b, filled, mainSlot)] += scores[b];

    uint candidateIDs[NA_RULE_CANDIDATES];
    float candidateWeights[NA_RULE_CANDIDATES];
    for (uint z = 0; z < NA_RULE_CANDIDATES; z++) { candidateIDs[z] = 0; candidateWeights[z] = 0.0; }
    uint candidates = 0;
    float2 patchUV = positionWS.xz / max(r4.y, 1.0);
    for (uint c = 0; c < NA_RULE_SLOTS; c++)
    {
        result.slotScores[c] = after[c];
        float score = after[c];
        if (score <= 0.01) continue;
        uint count = 0;
        float total = 0.0;
        for (uint v = 0; v < NA_RULE_VARIANTS; v++)
        {
            uint word = NARuleVariantWord(c, v, regionBase, rockBase);
            if (word == 0) break;
            count++;
            total += (word >> 8) & 0xFFu;
        }
        float n = NARuleValueNoise(patchUV, c + 1);
        float cumulative = 0.0, lower = 0.0, upper = 1.0;
        uint pick = count - 1;
        for (uint p = 0; p < count; p++)
        {
            float previous = cumulative;
            cumulative += ((NARuleVariantWord(c, p, regionBase, rockBase) >> 8) & 0xFFu) / total;
            if (n < cumulative) { pick = p; lower = previous; upper = cumulative; break; }
            lower = previous; upper = 1.0;
        }
        uint other = pick;
        float share = 1.0;
        if (pick > 0 && n - lower < 0.08) { other = pick - 1; share = 0.5 + (n - lower) / 0.16; }
        else if (pick + 1 < count && upper - n < 0.08) { other = pick + 1; share = 0.5 + (upper - n) / 0.16; }
        NARuleAccumulate(candidateIDs, candidateWeights, candidates,
            NARuleVariantWord(c, pick, regionBase, rockBase) & 0xFFu, score * share);
        if (other != pick)
            NARuleAccumulate(candidateIDs, candidateWeights, candidates,
                NARuleVariantWord(c, other, regionBase, rockBase) & 0xFFu, score * (1.0 - share));
    }
    if (after[NA_RULE_SLOTS] > 0.01)
        NARuleAccumulate(candidateIDs, candidateWeights, candidates, NA_RULE_MISSING, after[NA_RULE_SLOTS]);

    uint dominant = 0;
    for (uint d = 1; d < NA_RULE_SLOTS; d++)
        if (after[d] > after[dominant]) dominant = d;
    result.dominantSlot = dominant;

    // Keep the largest few candidates and renormalise them.
    uint keep = clamp(maxMaterials, 1u, 3u);
    uint taken = 0;
    float sum = 0.0;
    for (uint m = 0; m < 3; m++) { result.materials[m] = NA_RULE_MISSING; result.weights[m] = 0.0; }
    for (uint t = 0; t < keep; t++)
    {
        int best = -1;
        float bestWeight = 0.0;
        for (uint i = 0; i < candidates; i++)
            if ((taken & (1u << i)) == 0 && candidateWeights[i] > bestWeight) { best = (int)i; bestWeight = candidateWeights[i]; }
        if (best < 0) break;
        taken |= 1u << best;
        result.materials[t] = candidateIDs[best];
        result.weights[t] = bestWeight;
        sum += bestWeight;
    }
    if (sum > 0.0)
        for (uint w = 0; w < 3; w++) result.weights[w] /= sum;
    else
        result.weights[0] = 1.0;
    return result;
}

// Region borders: warp the lookup position at two scales, then blend the two strongest regions of the 2 x 2 ID texels.
#define NA_BORDER_JITTER_SCALE 0.6
#define NA_BORDER_WARP_METRES 12.0
#define NA_BORDER_WARP_CELL_METRES 24.0
#define NA_BORDER_BLEND_START 0.35
#define NA_BORDER_BLEND_END 0.65

// The border warp: the lookup position moved at two scales, so region borders are ragged.
float2 NARuleWarpedXZ(float2 absoluteXZ)
{
    return absoluteXZ + NA_BORDER_JITTER_SCALE * NARuleBorderJitter(absoluteXZ)
        + NA_BORDER_WARP_METRES * (float2(NARuleValueNoise(absoluteXZ / NA_BORDER_WARP_CELL_METRES, 501u),
                                           NARuleValueNoise(absoluteXZ / NA_BORDER_WARP_CELL_METRES, 502u)) - 0.5);
}

// Material edges from the 1 m control map: the lookup position moved at two scales, so edges between materials are
// organic instead of following the texel grid. The terrain, the cliff meshes, grass and stones all use it, so blades and
// stones stop exactly where the texture changes.
#define NA_CONTROL_WARP_COARSE_METRES 3.0    // size of the large bends
#define NA_CONTROL_WARP_COARSE 1.0           // their displacement, metres peak to peak
#define NA_CONTROL_WARP_FINE_METRES 0.8      // size of the small ragged detail
#define NA_CONTROL_WARP_FINE 0.4             // its displacement, metres peak to peak
float2 NAControlWarpedXZ(float2 absoluteXZ)
{
    float2 coarse = float2(NARuleValueNoise(absoluteXZ / NA_CONTROL_WARP_COARSE_METRES, 901u),
                           NARuleValueNoise(absoluteXZ / NA_CONTROL_WARP_COARSE_METRES, 902u)) - 0.5;
    float2 fine = float2(NARuleValueNoise(absoluteXZ / NA_CONTROL_WARP_FINE_METRES, 903u),
                         NARuleValueNoise(absoluteXZ / NA_CONTROL_WARP_FINE_METRES, 904u)) - 0.5;
    return absoluteXZ + NA_CONTROL_WARP_COARSE * coarse + NA_CONTROL_WARP_FINE * fine;
}

// The three heaviest accumulated materials, renormalised; unused entries are NA_RULE_MISSING.
NATerrainRuleResult NASelectTopThree(uint ids[NA_RULE_CANDIDATES], float weights[NA_RULE_CANDIDATES], uint count)
{
    NATerrainRuleResult result = (NATerrainRuleResult)0;
    uint taken = 0;
    float sum = 0.0;
    [unroll]
    for (uint m = 0; m < 3; m++) { result.materials[m] = NA_RULE_MISSING; result.weights[m] = 0.0; }
    [unroll]
    for (uint k = 0; k < 3; k++)
    {
        int best = -1;
        float bestWeight = 0.0;
        for (uint c = 0; c < count; c++)
            if ((taken & (1u << c)) == 0 && weights[c] > bestWeight) { best = (int)c; bestWeight = weights[c]; }
        if (best < 0) break;
        taken |= 1u << best;
        result.materials[k] = ids[best];
        result.weights[k] = bestWeight;
        sum += bestWeight;
    }
    if (sum > 0.0)
        for (uint w = 0; w < 3; w++) result.weights[w] /= sum;
    else
        result.weights[0] = 1.0;
    return result;
}

// Blends two rule results: weights of equal material ids add, the top three are kept and renormalised.
// t weights a, 1 - t weights b.
NATerrainRuleResult NAMergeRuleResults(NATerrainRuleResult a, NATerrainRuleResult b, float t)
{
    uint ids[NA_RULE_CANDIDATES];
    float weights[NA_RULE_CANDIDATES];
    for (uint z = 0; z < NA_RULE_CANDIDATES; z++) { ids[z] = 0; weights[z] = 0.0; }
    uint count = 0;
    [unroll]
    for (uint i = 0; i < 3; i++)
    {
        NARuleAccumulate(ids, weights, count, a.materials[i], a.weights[i] * t);
        NARuleAccumulate(ids, weights, count, b.materials[i], b.weights[i] * (1.0 - t));
    }
    NATerrainRuleResult result = NASelectTopThree(ids, weights, count);
    result.dominantSlot = a.dominantSlot;
    [unroll]
    for (uint s = 0; s < NA_RULE_SLOTS; s++) result.slotScores[s] = lerp(b.slotScores[s], a.slotScores[s], t);
    return result;
}

// Evaluates the rules for the two strongest regions of the 2 x 2 ID texels and blends them. A texel's identity is its
// region and rock entries; its summed weight is that of every texel sharing them.
NATerrainRuleResult NAEvaluateRegionBlend(float3 position, float3 n, NATerrainRuleFields fields, uint4 texel[4], float texelWeight[4])
{
    float summed[4];
    uint first = 0;
    [unroll]
    for (uint i = 0; i < 4; i++)
    {
        summed[i] = 0.0;
        [unroll]
        for (uint j = 0; j < 4; j++)
            if (all(texel[j].xyz == texel[i].xyz)) summed[i] += texelWeight[j];
        if (summed[i] > summed[first]) first = i;
    }
    int second = -1;
    float secondWeight = 0.0;
    [unroll]
    for (uint k = 0; k < 4; k++)
        if (any(texel[k].xyz != texel[first].xyz) && summed[k] > secondWeight) { second = (int)k; secondWeight = summed[k]; }

    NATerrainRuleResult r = NAEvaluateTerrainRules(position, n, fields, NADecodeRuleIDs(texel[first]), 3);
    if (second >= 0)
    {
        float blend = smoothstep(NA_BORDER_BLEND_START, NA_BORDER_BLEND_END, summed[first]);
        if (blend < 1.0)
        {
            NATerrainRuleResult other = NAEvaluateTerrainRules(position, n, fields, NADecodeRuleIDs(texel[second]), 3);
            r = NAMergeRuleResults(r, other, blend);
        }
    }
    return r;
}

// How thickly sedge and reeds grow in a marsh: in tussocks, and out into the edges of its pools. None where the biome has no grass.
float NARuleSedge(NATerrainRuleResult r, NATerrainRuleFields f, float2 positionXZ)
{
    float clump = 0.6 * NARuleValueNoise(positionXZ / 2.3, 431u) + 0.4 * NARuleValueNoise(positionXZ / 7.0, 432u);
    return NARuleSS(NA_RULE_MARSH_SEDGE_FROM, NA_RULE_MARSH_SEDGE_FULL, f.shoreAbove - 0.25 * (1.0 - clump))
        * lerp(0.25, 1.0, NARuleSS(0.3, 0.6, clump)) * NARuleSS(0.02, 0.35, r.slotScores[2]);
}

// How much of the grass beside an upland stream is rushes, 0..1: in clumps along its banks, ending raggedly within the shore map's reach.
float NARuleRushes(NATerrainRuleFields f, float2 positionXZ)
{
    if (f.shoreBedrock <= 0.0) return 0.0;
    float clumps = 0.65 * NARuleValueNoise(positionXZ / NA_RULE_BROOK_RUSHES, 415u) + 0.35 * NARuleValueNoise(positionXZ / (3.5 * NA_RULE_BROOK_RUSHES), 416u);
    return f.shoreBedrock * lerp(0.7, 1.0, NARuleSS(0.3, 0.6, clumps)) * (1.0 - NARuleSS(0.6, 1.0, f.shoreEdge + 0.5 * (clumps - 0.5)));
}

// Grass and stone density (0..1) from a result's slot scores.
float2 NARuleCover(NATerrainRuleResult r)
{
    float stones = 0.0;
    [unroll]
    for (uint s = 0; s < NA_RULE_SLOTS; s++)
        stones += r.slotScores[s] * NA_RULE_STONE_COVER[s];
    float grass = smoothstep(NA_RULE_GRASS_FROM, NA_RULE_GRASS_FULL, r.slotScores[2])
        * (1.0 - smoothstep(NA_RULE_GRASS_LOOSE_FROM, NA_RULE_GRASS_LOOSE_NONE, r.slotScores[0] + r.slotScores[1]));
    return saturate(float2(grass, stones));
}

// The palette id stones wear here: the local rock's first Rock face material, else its first Scree material, else
// NA_RULE_MISSING (no stones).
uint NARuleStoneMaterial(float3 positionWS, NATerrainRuleIDs ids)
{
    uint rockBase = NARuleRockEntry(positionWS, ids) * NA_RULE_ROCK_STRIDE;
    uint word = _NATerrainRockTable[rockBase];
    if (word == 0) word = _NATerrainRockTable[rockBase + NA_RULE_VARIANTS];
    return word == 0 ? NA_RULE_MISSING : (word & 0xFFu);
}

#endif
