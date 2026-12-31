#ifndef NINTH_AGE_GROUND_FLORA_INCLUDED
#define NINTH_AGE_GROUND_FLORA_INCLUDED

// Ground flowers and mushrooms: small plants that are only seen, never picked. GrassGeneration.compute chooses where they stand and
// the vertex shader builds each one from the numbers of its kind, so they have no meshes, textures or objects.

// One plant, written by the compute shader.
struct FloraPlant
{
    float4 rootHeight;  // terrain-local xyz, height of the stem
    uint kindSeed;      // its kind in the lower 16 bits, a number of its own in the upper 16
    uint sizeWide;      // size of its head against the kind's, how much wider it is drawn far off
    uint bend;          // XZ direction it bends towards, times the angle at its top in radians
    uint turn;          // which way it is turned in turns, unused
};

// The numbers of a kind, FLORA_STRIDE vectors each (GroundFloraTable).
#define FLORA_STRIDE 10
struct FloraKind
{
    float form, height, headRadius, stemRadius;     // form: 0 flower, 1 cap, 2 spike, 3 ball; metres
    float petals, pointed, cup, heart;              // how many; 0 round .. 1 sharp; how far the head is cupped or domed; heart against the head
    float layers, nod, lean, leafLength;            // rings of petals; 0 looks up .. 1 hangs; radians; metres
    float3 foot; float stripe;                      // colours from the middle of the head to its rim; a line down each petal
    float3 middle; float spots;                     // 0..1: spots on a cap, in the colour of the heart
    float3 rim;
    float3 heartColour;
    float3 stem;
    float3 under;                                   // the gills of a cap, the leaves of a flower
};

FloraKind FloraRead(float4 v[FLORA_STRIDE])
{
    FloraKind k;
    k.form = v[0].x; k.height = v[0].y; k.headRadius = v[0].z; k.stemRadius = v[0].w;
    k.petals = v[1].x; k.pointed = v[1].y; k.cup = v[1].z; k.heart = v[1].w;
    k.layers = v[2].x; k.nod = v[2].y; k.lean = v[2].z; k.leafLength = v[2].w;
    k.foot = v[3].rgb; k.stripe = v[3].w;
    k.middle = v[4].rgb; k.spots = v[4].w;
    k.rim = v[5].rgb;
    k.heartColour = v[6].rgb;
    k.stem = v[7].rgb;
    k.under = v[8].rgb;
    return k;
}

uint FloraPack(float2 v) { return f32tof16(v.x) | (f32tof16(v.y) << 16); }
float2 FloraUnpack(uint v) { return float2(f16tof32(v & 0xFFFFu), f16tof32(v >> 16)); }

// ---- shape ----

// A vertex is a number: which part (0 head, 1 stem, 2 leaf), row and column, as GroundFloraTable.Indices counts them.
#define FLORA_HEAD 0u
#define FLORA_STEM 1u
#define FLORA_LEAF 2u

// Segments round the head, rows from its middle to its rim, joints up the stem, by level.
static const float3 FLORA_DETAIL[2] = { float3(12, 3, 2), float3(5, 2, 1) };

// A place on the head in its own frame, Y along its axis, for a head of radius 1. u: 0 in the middle or on top .. 1 at the rim or foot.
float3 FloraHeadAt(FloraKind k, float u, float around)
{
    float r, y;
    if (k.form < 0.5)                       // flower: a disc, cup or bell
    {
        r = u * (1.0 - 0.45 * max(k.cup, 0.0) * u);
        y = k.cup * u * sqrt(u) * 1.1;
    }
    else if (k.form < 1.5)                  // cap: a dome
    {
        r = sin(u * 1.5708);
        y = max(k.cup, 0.1) * (cos(u * 1.5708) - 0.12 * smoothstep(0.7, 1.0, u));
    }
    else if (k.form < 2.5)                  // spike: a column that thins out towards its top
    {
        r = 0.35 * sqrt(u) + 0.65 * sin(3.1416 * saturate(0.05 + 0.85 * u));
        y = (2.0 + 6.0 * max(k.cup, 0.0)) * (1.0 - u);
    }
    else                                    // ball
    {
        r = sin(3.1416 * u);
        y = 1.0 + cos(3.1416 * u) * lerp(1.0, 0.7, saturate(-k.cup));
    }
    float s, c;
    sincos(around, s, c);
    return float3(r * c, y, r * s);
}

struct FloraVertex
{
    float3 position;    // from the root, world axes
    float3 normal;
    float part;
    float2 across;      // head: u, turns round it. stem: height 0..1, side -1..1. leaf: along 0..1, side -1..1
};

// toCamera: from the root to the camera, metres.
FloraVertex FloraBuild(FloraKind k, FloraPlant plant, uint id, uint level, float3 toCamera)
{
    float away = length(toCamera);
    toCamera /= max(away, 1e-3);
    FloraVertex o = (FloraVertex)0;
    uint part = id >> 10, row = (id >> 5) & 31u, column = id & 31u;
    float3 detail = FLORA_DETAIL[level];
    float2 sizeWide = FloraUnpack(plant.sizeWide), bend = FloraUnpack(plant.bend);
    float turn = FloraUnpack(plant.turn).x * 6.2831853, height = plant.rootHeight.w;
    float angle = max(length(bend), 1e-3);
    float3 towards = float3(bend.x, 0.0, bend.y) / angle;
    o.part = part;
    if (part == FLORA_LEAF)
    {
        // Two leaves from the foot, folded along their middle: foot, two sides, tip.
        float along = row == 0u ? 0.0 : (row == 1u ? 0.5 : 1.0), side = row == 1u ? (column % 2u == 0u ? -1.0 : 1.0) : 0.0, s, c;
        sincos(turn + (column >= 2u ? 2.6 : 0.0), s, c);
        float3 way = float3(c, 0.0, s), beside = float3(-s, 0.0, c);
        float size = k.leafLength * sizeWide.x;
        o.position = (way * along * 0.85 + float3(0.0, along * (1.0 - 0.45 * along) + 0.06 * abs(side), 0.0) + beside * side * 0.14) * size;
        o.normal = normalize(float3(0.0, 1.0, 0.0) - way * 0.4 + beside * side * 0.4);
        o.across = float2(along, side);
        return o;
    }
    // The stem is an arc of its full length, as a blade of grass is.
    float t = part == FLORA_STEM ? row / detail.z : 1.0, s1, c1;
    sincos(angle * t, s1, c1);
    float3 at = towards * ((1.0 - c1) * height / angle) + float3(0.0, s1 * height / angle, 0.0);
    float3 axis = towards * s1 + float3(0.0, c1, 0.0);
    if (part == FLORA_STEM)
    {
        float side = column == 0u ? -1.0 : 1.0;
        float3 right = normalize(cross(axis, toCamera) + float3(1e-4, 0.0, 0.0));
        float thick = k.stemRadius * sizeWide.x * lerp(1.0, sizeWide.y, 0.3) * (k.form > 0.5 && k.form < 1.5 ? lerp(1.25, 0.85, t) : lerp(1.0, 0.75, t));
        o.position = at + right * (side * thick);
        o.normal = normalize(toCamera - axis * dot(toCamera, axis) + right * (side * 0.8) + float3(0.0, 0.7, 0.0));
        o.across = float2(t, side);
        return o;
    }
    // The head's own frame: its axis goes on along the stem, or hangs over.
    float hang = k.nod * 2.6, sn, cn;
    sincos(hang, sn, cn);
    float3 over = normalize(towards * c1 - float3(0.0, s1, 0.0));
    float3 up = axis * cn + over * sn, side1 = over * cn - axis * sn, side2 = cross(up, side1);
    // Discs seen from the side vanish, so flowers turn a little towards whoever looks, more so far off.
    if (k.form < 0.5)
    {
        up = normalize(up + (toCamera + float3(0.0, 0.25, 0.0)) * (lerp(0.25, 1.1, smoothstep(3.0, 20.0, away)) * (1.0 - 0.8 * k.nod)));
        side1 = normalize(side1 - up * dot(side1, up));
        side2 = cross(up, side1);
    }
    float u = row / detail.y, round = column / detail.x, around = round * 6.2831853 + turn;
    float radius = k.headRadius * sizeWide.x * sizeWide.y;
    float3 p = FloraHeadAt(k, u, around);
    float v = max(u, 0.04);
    float3 du = FloraHeadAt(k, min(v + 0.03, 1.0), around) - FloraHeadAt(k, min(v + 0.03, 1.0) - 0.06, around);
    float3 da = float3(-sin(around), 0.0, cos(around));
    float3 n = normalize(cross(da, du) + float3(0.0, 1e-4, 0.0));
    o.position = at + (side1 * p.x + up * p.y + side2 * p.z) * radius;
    o.normal = normalize(side1 * n.x + up * n.y + side2 * n.z + float3(0.0, k.form > 1.5 ? 0.6 : 0.0, 0.0));
    o.across = float2(u, round);
    return o;
}

// ---- surface ----

float FloraHash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }

// How far out a petal reaches at a place across it (0 in its middle .. 1 at its edge).
float FloraPetalReach(float x, float pointed) { return lerp(0.42 + 0.58 * sqrt(saturate(1.0 - x * x)), 1.0 - 0.8 * x, pointed); }

// The colour of a place on a plant. cut is below 0 where there is nothing between the petals. near: 1 up close .. 0 where details are too fine to draw.
float3 FloraSurface(FloraKind k, float part, float2 across, float own, bool under, float near, out float cut, out float thin)
{
    cut = 1.0;
    thin = 0.0;     // how much sun comes through
    if (part > 1.5)
    {
        thin = 1.0;
        return k.under * lerp(0.45, 1.1, across.x) * (0.9 + 0.2 * own);
    }
    if (part > 0.5)
    {
        thin = k.form > 0.5 && k.form < 1.5 ? 0.0 : 0.8;
        return k.stem * lerp(0.8, 1.4, across.x);
    }
    float u = across.x, round = across.y;
    if (k.form < 0.5)
    {
        thin = 1.0;
        float place = round * k.petals, x = abs(frac(place) - 0.5) * 2.0;
        float reach = FloraPetalReach(x, k.pointed), shade = 1.0;
        if (k.layers > 1.5 && u > reach * 0.97)     // the ring behind shows between the petals of the first
        {
            x = 1.0 - x;
            reach = FloraPetalReach(x, k.pointed) * 0.94;
            shade = 0.78;
        }
        cut = near > 0.5 ? max(reach - u, k.heart * 0.9 - u) : 0.9 - u;
        float t = saturate(u / max(reach, 0.2)) + (own - 0.5) * 0.15;
        float3 petal = lerp(lerp(k.foot, k.middle, smoothstep(0.2, 0.45, t)), k.rim, smoothstep(0.6, 0.9, t));
        petal = lerp(petal, k.foot, k.stripe * near * (1.0 - smoothstep(0.08, 0.3, x)) * (1.0 - 0.6 * u));
        petal *= shade * lerp(1.0, lerp(1.06, 0.8, x * x), near);
        return under ? petal * 0.85 : lerp(k.heartColour * lerp(0.75, 1.1, 1.0 - u / max(k.heart, 0.01)), petal, step(k.heart, u));
    }
    if (k.form < 1.5)
    {
        if (under) return k.under * lerp(0.85, lerp(0.5, 1.0, smoothstep(0.2, 0.7, abs(frac(round * 26.0) - 0.5) * 2.0)), near) * lerp(0.45, 0.9, u);
        float3 cap = lerp(lerp(k.foot, k.middle, smoothstep(0.05, 0.5, u + (own - 0.5) * 0.1)), k.rim, smoothstep(0.72, 0.98, u));
        if (k.spots > 0.0)
        {
            float s, c;
            sincos(round * 6.2831853, s, c);
            float2 p = float2(c, s) * u * 3.2 + own * 17.0, cell = floor(p);
            float best = 9.0;
            [unroll] for (int j = -1; j <= 1; j++)
            [unroll] for (int i = -1; i <= 1; i++)
            {
                float2 q = cell + float2(i, j);
                float2 d = q + 0.2 + 0.6 * float2(FloraHash(q), FloraHash(q + 7.7)) - p;
                best = min(best, length(d) / lerp(0.7, 1.3, FloraHash(q + 3.1)));
            }
            cap = lerp(cap, k.heartColour, (1.0 - smoothstep(0.2, 0.28, best / max(0.3 + k.spots, 0.3))) * lerp(0.35, 1.0, near));
        }
        return cap;
    }
    // Spikes and balls are made of small florets, in rows that are shifted against each other.
    thin = 0.9;
    float rows = k.form < 2.5 ? 9.0 : 6.0, line_ = floor(u * rows);
    float2 f = frac(float2(round * max(k.petals, 3.0) + 0.5 * fmod(line_, 2.0), u * rows)) - 0.5;
    float floret = saturate(1.0 - dot(f, f) * 3.2);
    float3 colour = lerp(lerp(k.rim, k.middle, smoothstep(0.1, 0.5, u)), k.foot, smoothstep(0.6, 1.0, u));
    return colour * lerp(1.0, lerp(0.5, 1.15, floret), near);
}

#endif
