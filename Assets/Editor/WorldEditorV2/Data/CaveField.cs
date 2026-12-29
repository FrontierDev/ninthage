using System;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// A cave's shape sampled on a grid: negative in the open air, positive in the rock, in about metres. Chambers and passages are
    /// joined with rounded creases, walls and roofs get noise that floors do not, and the rock is kept whole under the ground, but
    /// for the mouth: there the approach is cut open to the sky, and a crag may rise out of the land. Above the ground is open air.
    /// </summary>
    internal sealed class CaveField
    {
        internal const float COVER = 6f;            // metres of rock kept between the roof and the ground above
        private const float ROOF_LEAST = 2f;        // metres of rock kept over the entrance passage too, away from the mouth's region
        private const float JOIN = 3f;              // metres of the rounded crease where chambers and passages meet
        internal const float ROCK = 50f;            // the value of solid rock far from any opening
        private const float NOISE_BROAD = 14f;      // metres across the broad bumps of the walls
        private const float NOISE_FINE = 5f;        // metres across the small ones
        private const float FINE_SHARE = 0.33f;     // how strong the small bumps are beside the broad ones
        private const float ENTRANCE_KEEP = 1f;     // metres round the entrance passage that the ground does not close

        internal readonly Vector3 Origin;
        internal readonly float Cell;
        internal readonly int X, Y, Z;
        internal readonly float[] Values;
        /// <summary>How many grid columns had rock put back because the ground above was too close.</summary>
        internal int Shallow { get; private set; }

        private CaveField(Vector3 origin, float cell, int x, int y, int z)
        {
            Origin = origin;
            Cell = cell;
            X = x;
            Y = y;
            Z = z;
            Values = new float[x * y * z];
            Array.Fill(Values, ROCK);
        }

        internal int Index(int x, int y, int z) => (z * Y + y) * X + x;
        internal Vector3 At(int x, int y, int z) => Origin + new Vector3(x, y, z) * Cell;

        /// <summary>
        /// Samples a cave every <paramref name="cell"/> metres. With <paramref name="ground"/>, nothing opens above the ground but the
        /// mouth's approach (<paramref name="mouth"/>, if any), and away from the entrance passage the roof stays <see cref="COVER"/>
        /// metres under it.
        /// </summary>
        internal static CaveField Build(Cave cave, float cell, WaterGround ground, CaveMouth mouth = null)
        {
            var extent = cave.Extent();
            if (mouth != null && ground != null)
            {
                // The grid reaches over the mouth's region and up to its ground, so the cut's walls are whole.
                var region = mouth.Region;
                var top = mouth.Lip.y;
                for (var z = region.yMin; z <= region.yMax; z += 4f)
                    for (var x = region.xMin; x <= region.xMax; x += 4f)
                        if (ground.Height(x, z, out var height)) top = Mathf.Max(top, height);
                extent.Encapsulate(new Vector3(region.xMin, mouth.Lip.y - 4f, region.yMin));
                extent.Encapsulate(new Vector3(region.xMax, top + 3f, region.yMax));
            }
            var low = new Vector3(Mathf.Floor(extent.min.x / cell), Mathf.Floor(extent.min.y / cell), Mathf.Floor(extent.min.z / cell)) * cell - Vector3.one * cell;
            var size = extent.max - low;
            var field = new CaveField(low, cell, Mathf.CeilToInt(size.x / cell) + 2, Mathf.CeilToInt(size.y / cell) + 2, Mathf.CeilToInt(size.z / cell) + 2);

            foreach (var chamber in cave.Chambers)
            {
                var reach = 0.5f * new Vector2(chamber.Size.x, chamber.Size.z).magnitude * (1f + chamber.Bulge) + JOIN;
                field.Join(chamber.Floor - new Vector3(reach, JOIN, reach), chamber.Floor + new Vector3(reach, chamber.Size.y + JOIN, reach),
                    place => CaveShape.Chamber(chamber, place));
            }
            foreach (var passage in cave.Passages)
            {
                if (passage.Sections.Count < 2) continue;
                var bounds = new Bounds(passage.Sections[0].Floor, Vector3.zero);
                foreach (var section in passage.Sections)
                {
                    var reach = Mathf.Max(section.Width, section.Height) + JOIN;
                    bounds.Encapsulate(section.Floor - new Vector3(reach, JOIN, reach));
                    bounds.Encapsulate(section.Floor + new Vector3(reach, section.Height + JOIN, reach));
                }
                field.Join(bounds.min, bounds.max, place => CaveShape.Passage(passage, place));
            }
            field.Roughen(cave);
            if (ground != null) field.Cover(cave, ground, mouth);
            return field;
        }

        // Joins one piece of open air into the grid, over the cells of a box round it.
        private void Join(Vector3 low, Vector3 high, Func<Vector3, float> distance)
        {
            int x0 = Mathf.Max(0, Mathf.FloorToInt((low.x - Origin.x) / Cell)), x1 = Mathf.Min(X - 1, Mathf.CeilToInt((high.x - Origin.x) / Cell));
            int y0 = Mathf.Max(0, Mathf.FloorToInt((low.y - Origin.y) / Cell)), y1 = Mathf.Min(Y - 1, Mathf.CeilToInt((high.y - Origin.y) / Cell));
            int z0 = Mathf.Max(0, Mathf.FloorToInt((low.z - Origin.z) / Cell)), z1 = Mathf.Min(Z - 1, Mathf.CeilToInt((high.z - Origin.z) / Cell));
            for (var z = z0; z <= z1; z++)
                for (var y = y0; y <= y1; y++)
                    for (var x = x0; x <= x1; x++)
                    {
                        var i = Index(x, y, z);
                        Values[i] = CaveShape.SmoothUnion(Values[i], distance(At(x, y, z)), JOIN);
                    }
        }

        // Pushes walls and roofs in and out by the cave's roughness. Where the open air lies above (a floor), the noise fades to a
        // tenth, so floors stay walkable.
        private void Roughen(Cave cave)
        {
            if (cave.Roughness <= 0f) return;
            var seed = (uint)cave.Seed * 2654435761u + 97u;
            var scale = cave.Roughness / (1f + FINE_SHARE);
            var push = new float[Values.Length];
            for (var z = 1; z < Z - 1; z++)
                for (var y = 1; y < Y - 1; y++)
                    for (var x = 1; x < X - 1; x++)
                    {
                        var i = Index(x, y, z);
                        if (Values[i] > 2f * cave.Roughness + 2f) continue;   // deep in the rock: the surface is not near
                        var gx = Values[Index(x + 1, y, z)] - Values[Index(x - 1, y, z)];
                        var gy = Values[Index(x, y + 1, z)] - Values[Index(x, y - 1, z)];
                        var gz = Values[Index(x, y, z + 1)] - Values[Index(x, y, z - 1)];
                        var up = Mathf.Clamp01(-gy / (Mathf.Sqrt(gx * gx + gy * gy + gz * gz) + 1e-4f));
                        var keep = 1f - 0.9f * Mathf.Clamp01((up - 0.3f) / 0.4f);
                        var place = At(x, y, z);
                        push[i] = scale * keep * (Noise(place / NOISE_BROAD, seed) + FINE_SHARE * Noise(place / NOISE_FINE, seed + 1u));
                    }
            for (var i = 0; i < Values.Length; i++) Values[i] += push[i];
        }

        // Nothing of the cave comes within ROOF_LEAST of the ground, so it never breaks out of the land away from the mouth, and away
        // from the entrance passage the roof stays COVER metres under it (CaveBury lowers the cave so this seldom has to press). The
        // land's surface itself is open air (SKIN under the ground), everywhere: the bake leaves that skin out of the shell but
        // round the mouth, so no wall of rock stands where one kind of column meets another. Over the mouth's region the approach
        // is cut down into the rock, and the crag, if any, rises out of the land.
        private void Cover(Cave cave, WaterGround ground, CaveMouth mouth)
        {
            var entrance = cave.Entrance >= 0 && cave.Entrance < cave.Passages.Count ? cave.Passages[cave.Entrance] : null;
            for (var z = 0; z < Z; z++)
                for (var x = 0; x < X; x++)
                {
                    var column = At(x, 0, z);
                    if (!ground.Height(column.x, column.z, out var height)) continue;
                    if (mouth != null && mouth.InRegion(column))
                    {
                        // Under the crag's walls the land's skin goes deeper, so their foot reaches well under the terrain.
                        var near = Mathf.Clamp01(mouth.CragRock(new Vector3(column.x, height, column.z)) / 3f);
                        var skin = Mathf.Lerp(CaveMouth.CRAG_SKIN, CaveMouth.SKIN, near);
                        for (var y = 0; y < Y; y++)
                        {
                            var i = Index(x, y, z);
                            var place = At(x, y, z);
                            var crag = -mouth.CragRock(place);                         // above 0 in the crag's rock
                            var land = Mathf.Max(height - skin - place.y, crag);
                            var cut = Mathf.Max(mouth.Cut(place, height), crag);       // the cut never takes the brow
                            Values[i] = Mathf.Min(Values[i], Mathf.Min(land, cut));
                        }
                        continue;
                    }
                    var shallow = false;
                    for (var y = 0; y < Y; y++)
                    {
                        var i = Index(x, y, z);
                        var place = At(x, y, z);
                        var closed = Mathf.Max(Values[i], place.y - (height - ROOF_LEAST));   // never nearer the sky than this, not even the entrance
                        if (place.y > height - COVER && Values[i] < 0f && (entrance == null || CaveShape.Passage(entrance, place) > ENTRANCE_KEEP))
                        {
                            closed = Mathf.Max(closed, place.y - (height - COVER));
                            shallow = true;
                        }
                        Values[i] = Mathf.Min(closed, height - CaveMouth.SKIN - place.y);
                    }
                    if (shallow) Shallow++;
                }
        }

        /// <summary>
        /// An empty grid, all rock, over a box: for finer detail in part of a cave (the stream's channel), filled in by the caller
        /// from a coarser field.
        /// </summary>
        internal static CaveField Empty(Vector3 low, Vector3 high, float cell)
        {
            var origin = new Vector3(Mathf.Floor(low.x / cell), Mathf.Floor(low.y / cell), Mathf.Floor(low.z / cell)) * cell;
            var size = high - origin;
            return new CaveField(origin, cell, Mathf.CeilToInt(size.x / cell) + 2, Mathf.CeilToInt(size.y / cell) + 2, Mathf.CeilToInt(size.z / cell) + 2);
        }

        /// <summary>The cell nearest a place, clamped to the grid.</summary>
        internal Vector3Int CellOf(Vector3 place)
        {
            var p = (place - Origin) / Cell;
            return new Vector3Int(Mathf.Clamp(Mathf.RoundToInt(p.x), 0, X - 1), Mathf.Clamp(Mathf.RoundToInt(p.y), 0, Y - 1), Mathf.Clamp(Mathf.RoundToInt(p.z), 0, Z - 1));
        }

        /// <summary>The field at a place, blended from the eight samples round it; rock outside the grid.</summary>
        internal float Sample(Vector3 place)
        {
            var p = (place - Origin) / Cell;
            int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y), z = Mathf.FloorToInt(p.z);
            if (x < 0 || y < 0 || z < 0 || x >= X - 1 || y >= Y - 1 || z >= Z - 1) return ROCK;
            float fx = p.x - x, fy = p.y - y, fz = p.z - z;
            float V(int dx, int dy, int dz) => Values[Index(x + dx, y + dy, z + dz)];
            var a = Mathf.Lerp(Mathf.Lerp(V(0, 0, 0), V(1, 0, 0), fx), Mathf.Lerp(V(0, 1, 0), V(1, 1, 0), fx), fy);
            var b = Mathf.Lerp(Mathf.Lerp(V(0, 0, 1), V(1, 0, 1), fx), Mathf.Lerp(V(0, 1, 1), V(1, 1, 1), fx), fy);
            return Mathf.Lerp(a, b, fz);
        }

        /// <summary>Smooth value noise, -1..1, with bumps about 1 apart.</summary>
        internal static float Noise(Vector3 p, uint seed)
        {
            int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y), z = Mathf.FloorToInt(p.z);
            float fx = Smooth(p.x - x), fy = Smooth(p.y - y), fz = Smooth(p.z - z);
            var a = Mathf.Lerp(Mathf.Lerp(Hash(x, y, z, seed), Hash(x + 1, y, z, seed), fx), Mathf.Lerp(Hash(x, y + 1, z, seed), Hash(x + 1, y + 1, z, seed), fx), fy);
            var b = Mathf.Lerp(Mathf.Lerp(Hash(x, y, z + 1, seed), Hash(x + 1, y, z + 1, seed), fx), Mathf.Lerp(Hash(x, y + 1, z + 1, seed), Hash(x + 1, y + 1, z + 1, seed), fx), fy);
            return Mathf.Lerp(a, b, fz) * 2f - 1f;
        }

        private static float Smooth(float t) => t * t * (3f - 2f * t);

        private static float Hash(int x, int y, int z, uint seed)
        {
            var h = unchecked((uint)x * 0x8da6b343u ^ (uint)y * 0xd8163841u ^ (uint)z * 0xcb1ab31fu ^ seed);
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            h ^= h >> 15;
            return (h & 0xffffffu) / 16777215f;
        }
    }
}
