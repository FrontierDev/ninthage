using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>The layers of "Ninth Age/Structure"; the numbers are the ones StructureSurface.hlsl reads from UV1.x.</summary>
    internal static class StructureLayer
    {
        internal const int STONE = 0, RUBBLE = 1, PLASTER = 2, PLANK = 3, LOG = 4, SHINGLE = 5, THATCH = 6, TILE = 7, SLATE = 8, TRIM = 9, GLASS = 10, IRON = 11;
        internal const int ASHLAR = 100;   // not a layer: coursed stone in big pale blocks (STONE with larger units)
    }

    /// <summary>What a face is made of: the layer, and the size of its stones, boards or tiles in metres.</summary>
    internal readonly struct StructureSurface
    {
        internal readonly int Layer;
        internal readonly float UnitHeight, UnitLength, Seed;

        internal StructureSurface(int layer, float unitHeight, float unitLength, float seed)
        {
            Layer = layer;
            UnitHeight = unitHeight;
            UnitLength = unitLength;
            Seed = seed;
        }

        /// <summary>The usual size of the units of a layer.</summary>
        internal static StructureSurface Of(int layer, float seed)
        {
            switch (layer)
            {
                case StructureLayer.STONE: return new StructureSurface(layer, 0.22f, 0.45f, seed);
                case StructureLayer.RUBBLE: return new StructureSurface(layer, 0f, 0.5f, seed);
                case StructureLayer.PLASTER: return new StructureSurface(layer, 0.22f, 0.34f, seed);
                case StructureLayer.PLANK: return new StructureSurface(layer, 0.6f, 0.16f, seed);
                case StructureLayer.LOG: return new StructureSurface(layer, 0.3f, 0f, seed);
                case StructureLayer.SHINGLE: return new StructureSurface(layer, 0.18f, 0.16f, seed);
                case StructureLayer.THATCH: return new StructureSurface(layer, 0.35f, 0f, seed);
                case StructureLayer.TILE: return new StructureSurface(layer, 0.2f, 0.22f, seed);
                case StructureLayer.SLATE: return new StructureSurface(layer, 0.18f, 0.3f, seed);
                case StructureLayer.ASHLAR: return new StructureSurface(StructureLayer.STONE, 0.34f, 0.66f, seed);
                case StructureLayer.GLASS: return new StructureSurface(layer, 0.16f, 0.11f, seed);
                case StructureLayer.IRON: return new StructureSurface(layer, 0.3f, 0.3f, seed);
                default: return new StructureSurface(StructureLayer.TRIM, 0.3f, 0.3f, seed);
            }
        }
    }

    /// <summary>
    /// A building's mesh as plain lists, in the contract StructureSurface.hlsl reads: UV0 = place on the face in metres (x along the
    /// face, y up it), UV1 = layer, unit height, unit length, seed; colour = open to the sky, edge (0.5 flat), unused, stain; tangent
    /// along UV0.x with w so that cross(normal, tangent) * w points along UV0.y. Triangles are wound so that cross(b - a, c - a)
    /// points out of the face (Unity's clockwise front faces).
    /// </summary>
    internal sealed class StructureMeshData
    {
        public readonly List<Vector3> Positions = new List<Vector3>();
        public readonly List<Vector3> Normals = new List<Vector3>();
        public readonly List<Vector4> Tangents = new List<Vector4>();
        public readonly List<Vector2> Uv0 = new List<Vector2>();
        public readonly List<Vector4> Uv1 = new List<Vector4>();
        public readonly List<Vector4> Colors = new List<Vector4>();
        public readonly List<int> Indices = new List<int>();

        /// <summary>True while building a shell: windows, doors, gates, dormers, chimneys, finials and merlons are not drawn but marked in
        /// Sockets for their parts. False while building a part's own mesh.</summary>
        public bool Shell = true;
        public readonly List<StructureSocket> Sockets = new List<StructureSocket>();

        public int VertexCount => Positions.Count;
        public int TriangleCount => Indices.Count / 3;

        /// <summary>Bytes once packed: float3 position, 4 byte normal, 4 byte tangent, float2 uv0, float4 uv1, 4 byte colour, 16-bit indices.</summary>
        public int PackedBytes() => VertexCount * 44 + Indices.Count * 2;

        /// <summary>
        /// A flat convex face. The points may run either way round. The place on it is measured from uvOrigin along uAxis and vAxis (the
        /// same frame for every piece of a wall, so stone courses carry on across the pieces).
        /// </summary>
        internal void Polygon(IList<Vector3> points, Vector3 normal, Vector3 uvOrigin, Vector3 uAxis, Vector3 vAxis, StructureSurface surface, float open = 1f, float edge = 0.5f)
        {
            var pts = new List<Vector3>(points.Count);
            foreach (var p in points)
                if (pts.Count == 0 || (p - pts[pts.Count - 1]).sqrMagnitude > 1e-8f) pts.Add(p);
            if (pts.Count > 1 && (pts[0] - pts[pts.Count - 1]).sqrMagnitude <= 1e-8f) pts.RemoveAt(pts.Count - 1);
            if (pts.Count < 3) return;

            // The face's own normal (Newell's method), turned to the side the caller asked for; the caller's axes are only hints, laid into
            // the face and made square, so the place on the face is always in true metres.
            var n = Vector3.zero;
            for (var i = 0; i < pts.Count; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % pts.Count];
                n += new Vector3((a.y - b.y) * (a.z + b.z), (a.z - b.z) * (a.x + b.x), (a.x - b.x) * (a.y + b.y));
            }

            if (n.sqrMagnitude < 1e-12f) return;
            n = n.normalized;
            if (Vector3.Dot(n, normal) < 0f) n = -n;
            var t = uAxis - n * Vector3.Dot(uAxis, n);
            if (t.sqrMagnitude < 1e-8f) t = vAxis - n * Vector3.Dot(vAxis, n);
            if (t.sqrMagnitude < 1e-8f) t = Mathf.Abs(n.y) < 0.9f ? Vector3.Cross(Vector3.up, n) : Vector3.Cross(n, Vector3.right);
            t = t.normalized;
            var v = Vector3.Cross(n, t);
            if (Vector3.Dot(v, vAxis) < 0f) v = -v;
            var w = Vector3.Dot(Vector3.Cross(n, t), v) >= 0f ? 1f : -1f;
            var first = Positions.Count;
            foreach (var p in pts)
            {
                Positions.Add(p);
                Normals.Add(n);
                Tangents.Add(new Vector4(t.x, t.y, t.z, w));
                Uv0.Add(new Vector2(Vector3.Dot(p - uvOrigin, t), Vector3.Dot(p - uvOrigin, v)));
                Uv1.Add(new Vector4(surface.Layer, surface.UnitHeight, surface.UnitLength, surface.Seed));
                Colors.Add(new Vector4(open, edge, 0f, 0f));
            }

            var flip = Vector3.Dot(Vector3.Cross(pts[1] - pts[0], pts[2] - pts[0]), n) < 0f;
            for (var i = 1; i < pts.Count - 1; i++)
            {
                Indices.Add(first);
                Indices.Add(first + (flip ? i + 1 : i));
                Indices.Add(first + (flip ? i : i + 1));
            }
        }

        /// <summary>A rectangle from a corner and two edges.</summary>
        internal void Rect(Vector3 corner, Vector3 edgeU, Vector3 edgeV, Vector3 normal, Vector3 uvOrigin, Vector3 uAxis, Vector3 vAxis, StructureSurface surface, float open = 1f)
        {
            Polygon(new[] { corner, corner + edgeU, corner + edgeU + edgeV, corner + edgeV }, normal, uvOrigin, uAxis, vAxis, surface, open);
        }

        /// <summary>
        /// A box with upright sides, whose top and sides wear their own surfaces. Every face is measured from the world's origin along
        /// the axes, so units line up with those of the walls beside it.
        /// </summary>
        internal void Box(Vector3 min, Vector3 max, StructureSurface sides, StructureSurface top, bool bottom = false)
        {
            var size = max - min;
            var o = Vector3.zero;
            Rect(new Vector3(min.x, min.y, min.z), new Vector3(size.x, 0f, 0f), new Vector3(0f, size.y, 0f), new Vector3(0f, 0f, -1f), o, Vector3.right, Vector3.up, sides);
            Rect(new Vector3(min.x, min.y, max.z), new Vector3(size.x, 0f, 0f), new Vector3(0f, size.y, 0f), new Vector3(0f, 0f, 1f), o, Vector3.right, Vector3.up, sides);
            Rect(new Vector3(min.x, min.y, min.z), new Vector3(0f, 0f, size.z), new Vector3(0f, size.y, 0f), new Vector3(-1f, 0f, 0f), o, Vector3.forward, Vector3.up, sides);
            Rect(new Vector3(max.x, min.y, min.z), new Vector3(0f, 0f, size.z), new Vector3(0f, size.y, 0f), new Vector3(1f, 0f, 0f), o, Vector3.forward, Vector3.up, sides);
            Rect(new Vector3(min.x, max.y, min.z), new Vector3(size.x, 0f, 0f), new Vector3(0f, 0f, size.z), Vector3.up, o, Vector3.right, Vector3.forward, top);
            if (bottom)
                Rect(new Vector3(min.x, min.y, min.z), new Vector3(size.x, 0f, 0f), new Vector3(0f, 0f, size.z), Vector3.down, o, Vector3.right, Vector3.forward, top);
        }
    }
}
