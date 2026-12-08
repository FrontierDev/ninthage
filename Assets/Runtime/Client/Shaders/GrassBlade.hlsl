#ifndef NINTH_AGE_GRASS_BLADE_INCLUDED
#define NINTH_AGE_GRASS_BLADE_INCLUDED

struct GrassBlade
{
    float4 rootHeight; // terrain-local xyz, blade height
    float4 shape;      // full base width, cos azimuth, sin azimuth, bend
};

#endif
