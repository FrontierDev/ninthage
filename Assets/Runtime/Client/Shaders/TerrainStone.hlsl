#ifndef NINTH_AGE_TERRAIN_STONE_INCLUDED
#define NINTH_AGE_TERRAIN_STONE_INCLUDED

// One scattered stone, written by StoneGeneration.compute and drawn by TerrainStones.shader.
struct TerrainStone
{
    float4 positionSize; // terrain-local xyz of the centre, size (metres across before stretch)
    float4 rotation;     // unit quaternion (xyz, w)
    float4 stretch;      // x, y, z scale multipliers; w = stone material id + 256 x ground material id (palette ids)
};

#endif
