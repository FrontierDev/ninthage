using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// The boulders standing in one tile's rivers, as a map the water shader reads to part the current round them. The map is SIDE
    /// texels wide with four half floats each. Its first SIDE rows hold one texel for each CELL-metre square of the tile: where that square's list
    /// begins (column, row) and how many boulders it has. The lists follow, two texels to a boulder: its middle in metres from the
    /// square's corner (X, Z) and the way the river runs there (X, Z); then half its size across and along the current, how far it
    /// parts the water, and how much room it has to do so. A square lists every boulder that reaches it, so the shader finds them
    /// all with one look-up.
    /// </summary>
    internal static class TerrainTileWaterRocks
    {
        internal const int SIDE = 128;                 // the water shader uses the same number
        private const float CELL = (float)TerrainChunkExport.CHUNK_METRES / SIDE;
        private const int MOST = 16;                   // boulders in one square's list; the smallest are left out past it
        // How far a boulder changes the water, in its own sizes. The water shader uses the same numbers.
        private const float TAIL = 3f;                 // half widths of slack water behind it
        private const float FRONT = 3f, BESIDE = 3f, BEHIND = 3f;
        private const float LEAST_ROOM = 0.45f;        // a boulder with less of the room it needs before the tile's edge is left out

        /// <summary>A boulder that breaks the surface of a river.</summary>
        internal readonly struct Rock
        {
            internal readonly Vector2 Place;           // the middle of its waterline, terrain-local X and Z
            internal readonly Vector2 Along;           // the way the river runs there
            internal readonly float Across, Length;    // half its size at the waterline, across and along the current
            internal readonly float Strength;          // 0 only just out of the water .. 1

            internal Rock(Vector2 place, Vector2 along, float across, float length, float strength) =>
                (Place, Along, Across, Length, Strength) = (place, along, across, length, strength);
        }

        /// <summary>The map for a tile's rocks, four values a texel, SIDE texels a row. Null when none of them can part the water.</summary>
        internal static ushort[] Build(IReadOnlyList<Rock> rocks)
        {
            var order = new List<(Rock Rock, float Room)>();
            foreach (var rock in rocks)
            {
                var room = Room(rock);
                if (room >= LEAST_ROOM) order.Add((rock, room));
            }
            if (order.Count == 0) return null;
            order.Sort((a, b) => a.Rock.Across != b.Rock.Across ? b.Rock.Across.CompareTo(a.Rock.Across)
                : a.Rock.Place.x != b.Rock.Place.x ? a.Rock.Place.x.CompareTo(b.Rock.Place.x) : a.Rock.Place.y.CompareTo(b.Rock.Place.y));

            var squares = new List<int>[SIDE * SIDE];
            for (var r = 0; r < order.Count; r++)
            {
                var (rock, room) = order[r];
                var reach = Mathf.Max(FRONT * rock.Length, Mathf.Max(BESIDE * rock.Across, Back(rock))) * room;
                int x0 = Square(rock.Place.x - reach), x1 = Square(rock.Place.x + reach), z0 = Square(rock.Place.y - reach), z1 = Square(rock.Place.y + reach);
                for (var z = z0; z <= z1; z++)
                    for (var x = x0; x <= x1; x++)
                    {
                        var from = new Vector2((x + 0.5f) * CELL, (z + 0.5f) * CELL) - rock.Place;
                        float along = Vector2.Dot(from, rock.Along), aside = Vector2.Dot(from, RiverCourse.Left(rock.Along));
                        const float HALF = 0.7072f * CELL;     // from a square's middle to its corner
                        if (along > Back(rock) * room + HALF || along < -FRONT * rock.Length * room - HALF || Mathf.Abs(aside) > BESIDE * rock.Across * room + HALF) continue;
                        var list = squares[z * SIDE + x] ??= new List<int>();
                        if (list.Count < MOST) list.Add(r);
                    }
            }

            var map = new List<ushort>(new ushort[SIDE * SIDE * 4]);
            for (var s = 0; s < squares.Length; s++)
            {
                if (squares[s] == null) continue;
                var first = map.Count / 4;
                map[4 * s] = Mathf.FloatToHalf(first % SIDE);
                map[4 * s + 1] = Mathf.FloatToHalf(first / SIDE);
                map[4 * s + 2] = Mathf.FloatToHalf(squares[s].Count);
                var corner = new Vector2(s % SIDE, s / SIDE) * CELL;
                foreach (var r in squares[s])
                {
                    var (rock, room) = order[r];
                    Add(rock.Place.x - corner.x, rock.Place.y - corner.y, rock.Along.x, rock.Along.y);
                    Add(rock.Across, rock.Length, rock.Strength, room);
                }
            }
            while (map.Count % (SIDE * 4) != 0) map.Add(0);
            return map.ToArray();

            void Add(float a, float b, float c, float d)
            {
                map.Add(Mathf.FloatToHalf(a));
                map.Add(Mathf.FloatToHalf(b));
                map.Add(Mathf.FloatToHalf(c));
                map.Add(Mathf.FloatToHalf(d));
            }
        }

        private static int Square(float metres) => Mathf.Clamp(Mathf.FloorToInt(metres / CELL), 0, SIDE - 1);

        private static float Back(Rock rock) => rock.Length + (TAIL + BEHIND) * rock.Across;

        // The share of the room a rock needs that it has inside its tile, 0..1. The next tile does not know this rock, so what it
        // does to the water has to end before the edge.
        private static float Room(Rock rock)
        {
            const float SIZE = TerrainChunkExport.CHUNK_METRES;
            var side = RiverCourse.Left(rock.Along);
            var room = 1f;
            Towards(Vector2.right, SIZE - rock.Place.x);
            Towards(Vector2.left, rock.Place.x);
            Towards(Vector2.up, SIZE - rock.Place.y);
            Towards(Vector2.down, rock.Place.y);
            return Mathf.Max(room, 0f);

            void Towards(Vector2 edge, float metres)
            {
                float along = Vector2.Dot(edge, rock.Along), aside = Vector2.Dot(edge, side) * BESIDE * rock.Across;
                along *= along > 0f ? Back(rock) : FRONT * rock.Length;
                room = Mathf.Min(room, metres / Mathf.Max(Mathf.Sqrt(along * along + aside * aside), 0.01f));
            }
        }
    }
}
