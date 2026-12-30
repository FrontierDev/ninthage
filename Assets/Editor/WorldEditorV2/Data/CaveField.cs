using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// A cave's shape sampled on a grid: negative in the open air, positive in the rock, in about metres. Chambers and passages are
    /// joined with rounded creases, walls and roofs get noise that floors do not, and the rock is kept whole under the ground, but
    /// at the mouths, where a way out comes out through the land's face or up through its hole. Above the ground is open air. The
    /// cave's own part (<see cref="Open"/>) is kept apart, so the shell can tell the cave's surfaces from the land's (<see cref="Ours"/>).
    /// </summary>
    internal sealed class CaveField
    {
        private const float ROOF_LEAST = CaveGraph.ROOF_LEAST;   // metres of rock kept between the roof and the ground, away from the mouths
        private const float JOIN = 3f;              // metres of the rounded crease where chambers and passages meet
        internal const float ROCK = 50f;            // the value of solid rock far from any opening
        private const float NOISE_BROAD = 14f;      // metres across the broad bumps of the walls
        private const float NOISE_FINE = 5f;        // metres across the small ones
        private const float FINE_SHARE = 0.33f;     // how strong the small bumps are beside the broad ones
        private const float HOLE_PROUD = 0.5f;      // metres a hole's collar stands out of the land: enough to stay over the cut's 1 m steps everywhere
        private const float HOLE_DEEP = 0.5f;       // metres under the land a hole's collar lies past its edge: past the 1.5 m shell's stray on a slope
        private const float HOLE_TUCK = 1.5f;       // metres, at a hole collar's edge, over which it sinks back under the land: it starts past the cut,
                                                    // which is grown a cell (up to 1.4 m) round the opening
        private const float HOLE_ROUND = 1f;        // metres over which a hole's collar rolls over into its rim
        private const float HOLE_COVER = 1.5f;      // metres past the nearest cut cell a hole's collar stays full height: past the 1.5 m shell's stray
        private const float HOLE_REDO = 3f;         // metres under the land a hole's collar is laid again from the cut (CaveField.Recollar)
        private const float OPENING_ROUND = 1f;     // metres over which a hole's upright opening rounds into the way below it
        private const float STEEP_FROM = 0.7f, STEEP_FULL = 2.5f;   // metres up for each metre out: where the land's skin starts to go deeper, and where it is deepest
        private const float GROUND_SPAN = 3f;       // metres either side over which the ground is averaged for the depth a hole opens from
        private const float OURS = 0.3f;            // how much nearer open the cave's own air must be than the whole field's, for a surface to be the cave's
        private const float FLOOR_KEEP = 0.1f;      // share of the walls' noise a floor keeps,
        private const float SMOOTH_KEEP = 0f;       // a smooth chamber's floor,
        private const float ROUGH_KEEP = 0.75f;     // and a rough one's
        private const float JAG = 0.55f;            // metres a rough floor is broken up and down by besides, in sharp-edged blocks,
        private const float JAG_SIZE = 3.2f;        // this far across: low enough to walk over (the NavMesh agent climbs 0.75 m)
        private const float FINISH_REACH = 3f;      // metres beyond a chamber's walls over which its floor's finish fades into the passages

        internal readonly Vector3 Origin;
        internal readonly float Cell;
        internal readonly int X, Y, Z;
        internal readonly float[] Values;
        /// <summary>The cave's own open air, without the land's: Values is never above it. Null in a grid made by <see cref="Empty"/>.</summary>
        internal readonly float[] Open;
        /// <summary>How many grid columns had their roof lowered because the ground above was too close.</summary>
        internal int Shallow { get; private set; }

        private CaveField(Vector3 origin, float cell, int x, int y, int z, bool open)
        {
            Origin = origin;
            Cell = cell;
            X = x;
            Y = y;
            Z = z;
            Values = new float[x * y * z];
            Array.Fill(Values, ROCK);
            if (!open) return;
            Open = new float[x * y * z];
            Array.Fill(Open, ROCK);
        }

        internal int Index(int x, int y, int z) => (z * Y + y) * X + x;
        internal Vector3 At(int x, int y, int z) => Origin + new Vector3(x, y, z) * Cell;

        /// <summary>
        /// Samples a cave every <paramref name="cell"/> metres. With <paramref name="ground"/>, nothing opens above the ground but
        /// through the mouths (<paramref name="mouths"/>, if any), and away from them the roof stays ROOF_LEAST metres under it.
        /// The ground is the land as the mouths leave it (CaveGround.Predicted).
        /// </summary>
        internal static CaveField Build(Cave cave, float cell, GroundAt ground, CaveMouths mouths = null)
        {
            var extent = cave.Extent();
            if (mouths != null && ground != null)
                foreach (var mouth in mouths.All) extent.Encapsulate(mouth.SkinBounds());   // the land's skin up a face over an opening
            var low = new Vector3(Mathf.Floor(extent.min.x / cell), Mathf.Floor(extent.min.y / cell), Mathf.Floor(extent.min.z / cell)) * cell - Vector3.one * cell;
            var size = extent.max - low;
            var field = new CaveField(low, cell, Mathf.CeilToInt(size.x / cell) + 2, Mathf.CeilToInt(size.y / cell) + 2, Mathf.CeilToInt(size.z / cell) + 2, true);

            foreach (var chamber in cave.Chambers)
            {
                var warp = chamber.Irregular * CaveShape.WARP_SHARE * Mathf.Min(chamber.Size.x, chamber.Size.z);
                var reach = 0.5f * new Vector2(chamber.Size.x, chamber.Size.z).magnitude * (1f + chamber.Bulge) + JOIN + warp;
                field.Join(chamber.Floor - new Vector3(reach, JOIN + warp, reach), chamber.Floor + new Vector3(reach, chamber.Size.y + JOIN + warp, reach),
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
            if (ground != null) field.Cover(ground, mouths, cave.Roughness + 1f);
            else Array.Copy(field.Values, field.Open, field.Values.Length);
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
        // tenth (FLOOR_KEEP), so floors stay walkable; a smooth chamber's floor keeps none of it, and a rough chamber's keeps most of
        // it and is broken into low blocks as well (JAG).
        private void Roughen(Cave cave)
        {
            var rough = cave.Chambers.FindAll(chamber => chamber.Finish == CaveFloorFinish.Rough);
            var smooth = cave.Chambers.FindAll(chamber => chamber.Finish == CaveFloorFinish.Smooth);
            if (cave.Roughness <= 0f && rough.Count == 0) return;
            var seed = (uint)cave.Seed * 2654435761u + 97u;
            var scale = cave.Roughness / (1f + FINE_SHARE);
            // How much a place belongs to chambers of each finish: 1 inside or on their walls, fading over FINISH_REACH beyond.
            float Share(System.Collections.Generic.List<CaveChamber> chambers, Vector3 place)
            {
                var share = 0f;
                foreach (var chamber in chambers) share = Mathf.Max(share, Mathf.Clamp01(1f - CaveShape.Chamber(chamber, place) / FINISH_REACH));
                return share;
            }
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
                        var floor = Mathf.Clamp01((up - 0.3f) / 0.4f);
                        var place = At(x, y, z);
                        var floorKeep = FLOOR_KEEP;
                        var jag = 0f;
                        if (floor > 0f && (rough.Count > 0 || smooth.Count > 0))
                        {
                            var isRough = rough.Count > 0 ? Share(rough, place) : 0f;
                            var isSmooth = smooth.Count > 0 ? Share(smooth, place) : 0f;
                            floorKeep = Mathf.Lerp(Mathf.Lerp(FLOOR_KEEP, SMOOTH_KEEP, isSmooth), ROUGH_KEEP, isRough);
                            if (isRough > 0f)
                            {
                                // Ridged noise, quantised a little, so the floor breaks into blocks with edges, not into soft bumps.
                                var ridge = 1f - Mathf.Abs(Noise(place / JAG_SIZE, seed + 2u));
                                var block = Mathf.Round(ridge * 3f) / 3f;
                                jag = JAG * isRough * floor * (Mathf.Lerp(ridge, block, 0.6f) - 0.5f);
                            }
                        }
                        var keep = 1f - (1f - floorKeep) * floor;
                        push[i] = scale * keep * (Noise(place / NOISE_BROAD, seed) + FINE_SHARE * Noise(place / NOISE_FINE, seed + 1u)) - jag;
                    }
            for (var i = 0; i < Values.Length; i++) Values[i] += push[i];
        }

        // Nothing of the cave comes within ROOF_LEAST of the ground (square to it, so up a face too), so it never breaks out of the
        // land away from the mouths. The
        // land's surface itself is open air (SKIN under the ground), everywhere: the bake leaves that skin out of the shell but round
        // the cuts, so no wall of rock stands where one kind of column meets another. At every mouth only the way out's own air
        // comes through the land.
        private void Cover(GroundAt ground, CaveMouths mouths, float wallReach)
        {
            for (var z = 0; z < Z; z++)
                for (var x = 0; x < X; x++)
                {
                    var column = At(x, 0, z);
                    var mouth = mouths?.At(column.x, column.z);
                    if (!ground(column.x, column.z, out var height))
                    {
                        for (var y = 0; y < Y; y++) Open[Index(x, y, z)] = Values[Index(x, y, z)];
                        continue;
                    }
                    if (mouth != null && mouth.InGround)
                    {
                        // Over a hole in the ground, three kinds of air:
                        // - the way out's own air, walls and all (the field within wallReach of its smooth shape), which may come up
                        //   through the ground as it is;
                        // - the rest of the cave, kept ROOF_LEAST under the ground (averaged, so bumps do not matter) as anywhere else;
                        // - and over the way: its section at that depth, stood upright up to the sky. Where the way's roof comes within
                        //   ROOF_LEAST of the ground, the ground over it is opened to the way's full width, walls' bumps and all, so
                        //   no lip of land overhangs it and the opening is exactly as wide as the way under it.
                        // The terrain is cut wherever this air reaches the ground (CaveBake.Holes), so the cut and the opening agree.
                        // Round the opening the land's skin is a collar, as through a face: out of the land by PROUD over the cut's
                        // stepped edge (1 m cells, grown one), over the land's bumps filled in, and back under the land at its edge
                        // along a smooth line, so neither the terrain's steps nor the 1.5 m shell's edge show.
                        var smooth = Averaged(ground, column, height);
                        var reference = smooth - ROOF_LEAST;
                        var atReference = new Vector3(column.x, reference, column.z);
                        var wayAtReference = Mathf.Max(Mathf.Min(Column(x, z, reference), mouth.Air(atReference)), mouth.Air(atReference) - wallReach);
                        var rim = Mathf.Min(wayAtReference, mouth.Air(new Vector3(column.x, height, column.z)));   // metres from the opening, out over the land
                        var tuck = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(mouth.Collar - HOLE_TUCK, mouth.Collar, rim));
                        var top = Mathf.Lerp(Mathf.Max(height, smooth) + HOLE_PROUD, height - HOLE_DEEP, tuck);
                        for (var y = 0; y < Y; y++)
                        {
                            var i = Index(x, y, z);
                            var place = At(x, y, z);
                            var own = Mathf.Min(Values[i], mouth.Air(place));
                            var way = Mathf.Max(own, mouth.Air(place) - wallReach);
                            var rest = Mathf.Max(own, place.y - reference);
                            var upright = Mathf.Max(wayAtReference, reference - place.y);
                            var open = CaveShape.SmoothUnion(Mathf.Min(way, rest), upright, OPENING_ROUND);
                            Open[i] = open;
                            Values[i] = mouth.Collar > 0f
                                ? CaveShape.SmoothUnion(open, top - place.y, HOLE_ROUND)
                                : Mathf.Min(open, height - CaveMouth.SKIN - place.y);   // a hole in a slope: the skin just under the land
                        }
                        continue;
                    }
                    if (mouth != null)
                    {
                        // At a walked-in mouth the land is rock out to its own surface, as the export left it, and the way out's own
                        // air (walls and all: the field within wallReach of its smooth shape) comes out through it wherever it
                        // reaches it: an arch where the land stands over the way, a notch where the way's roof comes up past it. The
                        // rest of the cave is kept ROOF_LEAST under the ground as anywhere else. The rim is rounded over
                        // OPENING_ROUND. The terrain is cut where this air comes through the land (CaveBake.Holes), so the cut and the
                        // opening agree, and the land's skin, deeper on a steep face, carries the land's surface over the cut.
                        var skin = Mathf.Lerp(CaveMouth.SKIN, CaveMouth.STEEP_SKIN, Steepness(ground, column, height));
                        var across = Across(ground, column);
                        var collar = mouth.Collar;
                        var smooth = Averaged(ground, column, height);   // the collar fills the land's treads and hollows, so it has no ledges
                        for (var y = 0; y < Y; y++)
                        {
                            var i = Index(x, y, z);
                            var place = At(x, y, z);
                            var under = (height - place.y) / across;   // metres under the land, square to it
                            var own = Mathf.Min(Values[i], mouth.Air(place));
                            var way = Mathf.Max(own, mouth.Air(place) - wallReach);
                            var rest = Mathf.Max(own, ROOF_LEAST - under);
                            var open = Mathf.Min(way, rest);
                            Open[i] = open;
                            // The collar: out of the land by PROUD round the opening, over the land's treads and hollows filled in so it
                            // has no ledges, and back under the land as it is at its edge, a little deeper than the skin elsewhere, since
                            // the 1.5 m shell strays from the 1 m terrain and its edge must stay hidden.
                            var tuck = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(collar - CaveMouth.COLLAR_TUCK, collar, mouth.Air(place)));
                            var surface = (Mathf.Lerp(Mathf.Max(height, smooth), height, tuck) - place.y) / across;
                            Values[i] = CaveShape.SmoothUnion(open, surface - Mathf.Lerp(-CaveMouth.PROUD, skin + CaveMouth.COLLAR_DEEP, tuck), OPENING_ROUND);
                        }
                        continue;
                    }
                    var shallow = false;
                    var square = Across(ground, column);
                    for (var y = 0; y < Y; y++)
                    {
                        var i = Index(x, y, z);
                        var place = At(x, y, z);
                        var under = (height - place.y) / square;   // metres under the land, square to it, so a face counts as a roof
                        var closed = Mathf.Max(Values[i], ROOF_LEAST - under);   // never nearer the sky than this
                        if (closed > Values[i] && Values[i] < 0f) shallow = true;
                        Open[i] = closed;
                        Values[i] = Mathf.Min(closed, under - CaveMouth.SKIN);
                    }
                    if (shallow) Shallow++;
                }
        }

        /// <summary>
        /// Lays each hole's collar again from the terrain cells the bake cuts (<paramref name="cut"/>, CaveBake.Holes): out of the land
        /// by HOLE_PROUD to HOLE_COVER metres past the nearest cut cell, then back under it over HOLE_TUCK. Measured from the cut
        /// itself, not from the opening, the collar reaches past the cut's stepped edge whatever the opening's shape, so the edge is
        /// always under it. Only the top HOLE_REDO metres of each column change; holes in slopes (no collar) are left alone.
        /// </summary>
        internal void Recollar(GroundAt ground, CaveMouths mouths, ICollection<Vector2Int> cut)
        {
            if (ground == null || mouths == null || cut.Count == 0) return;
            var cells = new HashSet<Vector2Int>(cut);
            for (var z = 0; z < Z; z++)
                for (var x = 0; x < X; x++)
                {
                    var column = At(x, 0, z);
                    var mouth = mouths.At(column.x, column.z);
                    if (mouth == null || !mouth.InGround || mouth.Collar <= 0f || !ground(column.x, column.z, out var height)) continue;
                    var outside = FromCut(cells, column.x, column.z, HOLE_COVER + HOLE_TUCK + 1f);
                    var tuck = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(HOLE_COVER, HOLE_COVER + HOLE_TUCK, outside));
                    var top = Mathf.Lerp(Mathf.Max(height, Averaged(ground, column, height)) + HOLE_PROUD, height - HOLE_DEEP, tuck);
                    for (var y = 0; y < Y; y++)
                    {
                        var place = At(x, y, z);
                        if (place.y < height - HOLE_REDO) continue;
                        var i = Index(x, y, z);
                        Values[i] = CaveShape.SmoothUnion(Open[i], top - place.y, HOLE_ROUND);
                    }
                }
        }

        // Metres from a place out to the nearest of the cut cells (1 m squares), seen from above: 0 in one; reach when none is nearer.
        private static float FromCut(HashSet<Vector2Int> cells, float px, float pz, float reach)
        {
            var best = reach;
            for (var cz = Mathf.FloorToInt(pz - reach); cz <= Mathf.FloorToInt(pz + reach); cz++)
                for (var cx = Mathf.FloorToInt(px - reach); cx <= Mathf.FloorToInt(px + reach); cx++)
                {
                    if (!cells.Contains(new Vector2Int(cx, cz))) continue;
                    var dx = Mathf.Max(0f, Mathf.Max(cx - px, px - (cx + 1)));
                    var dz = Mathf.Max(0f, Mathf.Max(cz - pz, pz - (cz + 1)));
                    best = Mathf.Min(best, Mathf.Sqrt(dx * dx + dz * dz));
                }
            return best;
        }

        // How many metres down the land drops for each metre square to it at a column (1 on the flat, more on a slope): heights
        // under the land divided by this are distances to it, so a way just inside a cliff's face has its face as its roof, not the
        // tens of metres of cliff over it, and the rock is kept whole between them. Without this a field cell looking up a face
        // saw the sky over the land in front and the cave behind, and the face between them, thinner than a cell, was lost.
        private static float Across(GroundAt ground, Vector3 column)
        {
            if (!ground(column.x + 1f, column.z, out var east) || !ground(column.x - 1f, column.z, out var west)
                || !ground(column.x, column.z + 1f, out var north) || !ground(column.x, column.z - 1f, out var south)) return 1f;
            float gx = (east - west) * 0.5f, gz = (north - south) * 0.5f;
            return Mathf.Sqrt(1f + gx * gx + gz * gz);
        }

        // How steep the ground is at a column, 0 up to STEEP_FROM metres up for each metre out, 1 from STEEP_FULL (a cliff).
        private static float Steepness(GroundAt ground, Vector3 column, float height)
        {
            var rise = 0f;
            foreach (var (dx, dz) in new[] { (1f, 0f), (-1f, 0f), (0f, 1f), (0f, -1f) })
                if (ground(column.x + dx, column.z + dz, out var near)) rise = Mathf.Max(rise, Mathf.Abs(near - height));
            return Mathf.Clamp01((rise - STEEP_FROM) / (STEEP_FULL - STEEP_FROM));
        }

        // The ground's height at a column, averaged with four places GROUND_SPAN round it where they are known.
        private static float Averaged(GroundAt ground, Vector3 column, float height)
        {
            var sum = height;
            var count = 1;
            foreach (var (dx, dz) in new[] { (1f, 0f), (-1f, 0f), (0f, 1f), (0f, -1f) })
                if (ground(column.x + dx * GROUND_SPAN, column.z + dz * GROUND_SPAN, out var near))
                {
                    sum += near;
                    count++;
                }
            return sum / count;
        }

        // The field in a column at a height, blended from the two samples round it.
        private float Column(int x, int z, float y)
        {
            var p = (y - Origin.y) / Cell;
            var j = Mathf.Clamp(Mathf.FloorToInt(p), 0, Y - 2);
            return Mathf.Lerp(Values[Index(x, j, z)], Values[Index(x, j + 1, z)], Mathf.Clamp01(p - j));
        }

        /// <summary>
        /// Opens a sample to at least <paramref name="value"/>, in the cave's own air too: water cuts the rock (CaveWater).
        /// </summary>
        internal void Cut(int i, float value)
        {
            Values[i] = Mathf.Min(Values[i], value);
            if (Open != null) Open[i] = Mathf.Min(Open[i], value);
        }

        /// <summary>
        /// Whether the surface at a place is the cave's own (its walls, roofs and floors, and the water's cuts), not the land's
        /// skin. Decided by which of the two is open there, not by how near the ground the place is, so the
        /// land's skin is told apart however steep the ground.
        /// </summary>
        internal bool Ours(Vector3 place) => Open == null || Sample(Open, place) - Sample(Values, place) < OURS;

        /// <summary>The cave's own open air at a place, without the land's: below 0 in it.</summary>
        internal float OpenAt(Vector3 place) => Sample(Open ?? Values, place);

        /// <summary>
        /// An empty grid, all rock, over a box: for finer detail in part of a cave (the stream's channel), filled in by the caller
        /// from a coarser field.
        /// </summary>
        internal static CaveField Empty(Vector3 low, Vector3 high, float cell)
        {
            var origin = new Vector3(Mathf.Floor(low.x / cell), Mathf.Floor(low.y / cell), Mathf.Floor(low.z / cell)) * cell;
            var size = high - origin;
            return new CaveField(origin, cell, Mathf.CeilToInt(size.x / cell) + 2, Mathf.CeilToInt(size.y / cell) + 2, Mathf.CeilToInt(size.z / cell) + 2, false);
        }

        /// <summary>The cell nearest a place, clamped to the grid.</summary>
        internal Vector3Int CellOf(Vector3 place)
        {
            var p = (place - Origin) / Cell;
            return new Vector3Int(Mathf.Clamp(Mathf.RoundToInt(p.x), 0, X - 1), Mathf.Clamp(Mathf.RoundToInt(p.y), 0, Y - 1), Mathf.Clamp(Mathf.RoundToInt(p.z), 0, Z - 1));
        }

        /// <summary>The field at a place, blended from the eight samples round it; rock outside the grid.</summary>
        internal float Sample(Vector3 place) => Sample(Values, place);

        internal float Sample(float[] values, Vector3 place)
        {
            var p = (place - Origin) / Cell;
            int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y), z = Mathf.FloorToInt(p.z);
            if (x < 0 || y < 0 || z < 0 || x >= X - 1 || y >= Y - 1 || z >= Z - 1) return ROCK;
            float fx = p.x - x, fy = p.y - y, fz = p.z - z;
            float V(int dx, int dy, int dz) => values[Index(x + dx, y + dy, z + dz)];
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
