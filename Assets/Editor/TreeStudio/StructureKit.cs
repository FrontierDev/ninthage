using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// The kit of small pieces blocks are built from: footprints, string courses, merlons, corbels, pitched roofs with flared eaves,
    /// finials, steps, arch sizes and gable timbers.
    /// </summary>
    internal static partial class StructureMesher
    {
        private const float MERLON_HIGH = 0.78f, MERLON_CAP = 0.12f, PARAPET_HIGH = 1.0f, CORBEL_OUT = 0.42f;

        #region Shared pieces

        /// <summary>Points of a regular footprint with a flat face towards -z, running the way StructureParts.Ring wants.</summary>
        private static List<Vector2> Polygon(int sides, float radius)
        {
            var list = new List<Vector2>();
            for (var i = 0; i < sides; i++)
            {
                var a = -Mathf.PI * 0.5f - Mathf.PI / sides + Mathf.PI * 2f * i / sides;
                list.Add(new Vector2(Mathf.Cos(a) * radius, Mathf.Sin(a) * radius));
            }

            return list;
        }

        private static List<Vector2> Rectangle(float x0, float z0, float x1, float z1) =>
            new List<Vector2> { new Vector2(x0, z0), new Vector2(x1, z0), new Vector2(x1, z1), new Vector2(x0, z1) };

        private static Vector3 Flat(Vector2 p, float y = 0f) => new Vector3(p.x, y, p.y);

        /// <summary>A projecting band round a footprint: a sloped underside, a face and a sloped top (a string course).</summary>
        private static void Course(StructureMeshData d, IList<Vector2> footprint, float y, float out_, float high, StructureSurface s)
        {
            StructureParts.Ring(d, footprint, new[] { new Vector2(0f, y), new Vector2(out_, y + Bevel(high)), new Vector2(out_, y + high - Bevel(high)), new Vector2(0f, y + high) },
                new[] { s, s, s });
        }

        /// <summary>The same band along one straight wall.</summary>
        private static void CourseAlong(StructureMeshData d, Vector3 origin, Vector3 outward, Vector3 along, float length, float y, float out_, float high, StructureSurface s)
        {
            StructureParts.Prism(d, origin, outward, along, length,
                new[] { new Vector2(-0.02f, y), new Vector2(out_, y + Bevel(high)), new Vector2(out_, y + high - Bevel(high)), new Vector2(-0.02f, y + high) }, s);
        }

        private static float Bevel(float high) => Mathf.Min(0.05f, high * 0.3f);

        /// <summary>A merlon whose top is bevelled all round, standing on y with its outer face on the line origin + along * t.</summary>
        private static void Merlon(StructureMeshData d, Vector3 origin, Vector3 outward, Vector3 along, float wide, float thick, float y, float high, StructureSurface s)
        {
            if (d.Shell)
            {
                // a part: the middle of its foot on the parapet's outer face
                d.Sockets.Add(new StructureSocket { Kind = StructurePartKind.Merlon, Position = origin + along * (wide * 0.5f) + Vector3.up * y, Forward = outward, Width = wide, Height = high, Depth = thick, Seed = s.Seed });
                return;
            }

            MerlonMesh(d, origin, outward, along, wide, thick, y, high, s);
        }

        internal static void MerlonMesh(StructureMeshData d, Vector3 origin, Vector3 outward, Vector3 along, float wide, float thick, float y, float high, StructureSurface s)
        {
            var c = MERLON_CAP;
            StructureParts.Prism(d, origin, outward, along, wide, new[]
            {
                new Vector2(0f, y), new Vector2(-thick, y), new Vector2(-thick, y + high), new Vector2(-thick + c, y + high + c), new Vector2(-c, y + high + c), new Vector2(0f, y + high),
            }, s);
        }

        /// <summary>A stone corbel under a parapet, sticking out CORBEL_OUT with a sloping underside.</summary>
        private static void Corbel(StructureMeshData d, Vector3 origin, Vector3 outward, Vector3 along, float wide, float top, StructureSurface s)
        {
            StructureParts.Prism(d, origin, outward, along, wide, new[]
            {
                new Vector2(-0.05f, top - 0.75f), new Vector2(0.08f, top - 0.75f), new Vector2(CORBEL_OUT, top - 0.2f), new Vector2(CORBEL_OUT, top), new Vector2(-0.05f, top),
            }, s);
        }

        /// <summary>
        /// A pitched roof over a rectangle: ridge along the unit vector ridge through centre (at eave height), walls halfSpan either side of
        /// the ridge and halfLength along it. The eave kicks out flatter past the walls. Gable walls fill the triangles at the ends asked for.
        /// </summary>
        private static float GableRoof(StructureMeshData d, Vector3 centre, Vector3 ridge, float halfLength, float halfSpan, float pitch, float overhang, float gableOver,
            float thick, StructureSurface roof, StructureSurface wood, StructureSurface gable, bool startGable, bool endGable, float kick = 0.45f)
        {
            var up = Vector3.up;
            var span = Vector3.Cross(up, ridge).normalized;
            var tan = Tan(pitch);
            var rise = halfSpan * tan;
            var drop = overhang * tan * kick;
            Vector3 L(float x, float y, float s) => centre + ridge * x + up * y + span * s;
            var x0 = halfLength + gableOver;
            foreach (var side in new[] { -1f, 1f })
            {
                var a = L(-x0, 0f, side * halfSpan);
                var b = L(x0, 0f, side * halfSpan);
                var c = L(x0, rise, 0f);
                var e = L(-x0, rise, 0f);
                var slope = (e - a).normalized;
                var n = Vector3.Cross(b - a, e - a);
                if (n.y < 0f) n = -n;
                d.Polygon(new[] { a, b, c, e }, n, a, ridge, slope, roof);
                // the kick: flatter, out past the wall
                var a2 = L(-x0, -drop, side * (halfSpan + overhang));
                var b2 = L(x0, -drop, side * (halfSpan + overhang));
                var slope2 = (a - a2).normalized;
                var n2 = Vector3.Cross(b2 - a2, a - a2);
                if (n2.y < 0f) n2 = -n2;
                d.Polygon(new[] { a2, b2, b, a }, n2, a2, ridge, slope2, roof);
                var t = new Vector3(0f, -thick, 0f);
                d.Polygon(new[] { a2, b2, b2 + t, a2 + t }, span * side, a2, ridge, up, wood, 0.6f);
                d.Polygon(new[] { a2 + t, b2 + t, L(x0, -thick, side * halfSpan), L(-x0, -thick, side * halfSpan) }, -up, Vector3.zero, ridge, span, wood, 0.5f);
                // boards up the ends of the roof
                foreach (var end in new[] { -1f, 1f })
                {
                    var p = L(end * x0, -drop, side * (halfSpan + overhang));
                    var m = L(end * x0, 0f, side * halfSpan);
                    var q = L(end * x0, rise, 0f);
                    var en = ridge * end;
                    d.Polygon(new[] { p, m, m + t, p + t }, en, p, (m - p).normalized, Vector3.Cross(en, (m - p).normalized), wood, 0.6f);
                    d.Polygon(new[] { m, q, q + t, m + t }, en, m, (q - m).normalized, Vector3.Cross(en, (q - m).normalized), wood, 0.6f);
                    // the underside of the roof where it reaches past the gable
                    if (gableOver > 0.01f)
                    {
                        var inner = end * halfLength;
                        d.Polygon(new[] { L(inner, -thick, side * halfSpan), L(end * x0, -thick, side * halfSpan), L(end * x0, rise - thick, 0f), L(inner, rise - thick, 0f) },
                            -up, L(inner, 0f, 0f), ridge, (L(0f, rise, 0f) - L(0f, 0f, side * halfSpan)).normalized, wood, 0.5f);
                    }
                }
            }

            // a ridge board
            StructureParts.Prism(d, L(-x0, rise, 0f), span, ridge, 2f * x0, new[] { new Vector2(-0.1f, -0.06f), new Vector2(0.1f, -0.06f), new Vector2(0.1f, 0.1f), new Vector2(-0.1f, 0.1f) }, wood);
            for (var g = 0; g < 2; g++)
            {
                if (g == 0 ? !startGable : !endGable) continue;
                var end = g == 0 ? -1f : 1f;
                var x = end * halfLength;
                d.Polygon(new[] { L(x, 0f, -halfSpan), L(x, 0f, halfSpan), L(x, rise, 0f) }, ridge * end, new Vector3(centre.x, 0f, centre.z), span, up, gable);
            }

            return rise;
        }

        /// <summary>A gold diamond standing on a gable's apex, facing along facing.</summary>
        private static void Finial(StructureMeshData d, Vector3 apex, Vector3 facing, float size, StructureSurface gold)
        {
            if (d.Shell)
            {
                var f = new Vector3(facing.x, 0f, facing.z);
                d.Sockets.Add(new StructureSocket { Kind = StructurePartKind.Finial, Position = apex, Forward = f.sqrMagnitude > 1e-6f ? f.normalized : Vector3.forward, Height = size, Seed = gold.Seed });
                return;
            }

            FinialMesh(d, apex, facing, size, gold);
        }

        internal static void FinialMesh(StructureMeshData d, Vector3 apex, Vector3 facing, float size, StructureSurface gold)
        {
            var across = Vector3.Cross(Vector3.up, facing).normalized;
            StructureParts.Prism(d, apex - facing * 0.06f - across * 0f, across, facing, 0.12f, new[]
            {
                new Vector2(0f, 0f), new Vector2(size * 0.35f, size * 0.55f), new Vector2(0f, size * 1.4f), new Vector2(-size * 0.35f, size * 0.55f),
            }, gold);
        }

        /// <summary>Steps up to a door: count stones, each rise high and tread deep, the top one against the wall.</summary>
        private static void Steps(StructureMeshData d, Vector3 doorFoot, Vector3 outward, Vector3 along, float wide, int count, float rise, float tread, StructureSurface s)
        {
            for (var i = 0; i < count; i++)
            {
                var o = doorFoot - along * (wide * 0.5f) + new Vector3(0f, -0.5f, 0f);
                var reach = tread * (count - i);
                StructureParts.Prism(d, o, outward, along, wide, new[] { new Vector2(-0.05f, 0f), new Vector2(reach, 0f), new Vector2(reach, 0.5f + rise * (i + 1) - rise * count), new Vector2(-0.05f, 0.5f + rise * (i + 1) - rise * count) }, s);
            }
        }

        #endregion

        #region Arches

        // Height of a pointed arch (apex = high, width = wide, equilateral) u metres in from its side.
        private static float ArchHeightAt(float wide, float high, float u)
        {
            var rise = wide * 0.866f;
            var fits = rise > high * 0.9f ? high * 0.9f / rise : 1f;
            var spring = high - rise * fits;
            var x = wide - u;   // distance from the far springing point, the centre of this side's arc
            var y = Mathf.Sqrt(Mathf.Max(0f, wide * wide - x * x));
            return spring + y * fits;
        }

        private static float HalfWidthAt(float wide, float high, float y)
        {
            var rise = wide * 0.866f;
            var fits = rise > high * 0.9f ? high * 0.9f / rise : 1f;
            var spring = high - rise * fits;
            if (y <= spring) return wide * 0.5f;
            var dy = (y - spring) / fits;
            var x = Mathf.Sqrt(Mathf.Max(0f, wide * wide - dy * dy));
            return x - wide * 0.5f;
        }

        #endregion

        #region Timber

        /// <summary>Timbers in a gable's triangle: a king post and two curved-looking braces (each two straight pieces).</summary>
        private static void GableTimber(StructureMeshData d, Vector3 eaveMid, Vector3 outward, float halfSpan, float rise, StructureSurface timber)
        {
            var along = Vector3.Cross(outward, Vector3.up) * -1f;
            var o = eaveMid + outward * 0.005f;
            Vector3 P(float s, float y) => o + along * s + Vector3.up * y;
            StructureParts.Beam(d, P(-halfSpan, 0.1f), P(halfSpan, 0.1f), 0.2f, 0.07f, outward, timber);
            StructureParts.Beam(d, P(0f, 0.1f), P(0f, rise - 0.15f), 0.2f, 0.07f, outward, timber);
            foreach (var side in new[] { -1f, 1f })
            {
                StructureParts.Beam(d, P(side * 0.12f, rise * 0.25f), P(side * halfSpan * 0.35f, rise * 0.55f), 0.16f, 0.07f, outward, timber);
                StructureParts.Beam(d, P(side * halfSpan * 0.35f, rise * 0.55f), P(side * halfSpan * 0.55f, rise * 0.42f), 0.16f, 0.07f, outward, timber);
                StructureParts.Beam(d, P(side * halfSpan * 0.55f, 0.15f), P(side * halfSpan * 0.55f, rise * 0.42f), 0.16f, 0.07f, outward, timber);
            }
        }

        #endregion
    }
}
