using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>The state a building is drawn in. Any plan can be built in any of them.</summary>
    internal enum StructureCondition { Standard, Weathered, Damaged, Ruined }

    /// <summary>
    /// Decay: the same plan built weathered (grime at the foot, and the material aged and mossy), damaged (holes through the roofs with
    /// rafters and boards showing, broken windows, missing merlons and finials, rubble at the foot) or ruined (roofs and timber gone,
    /// thick stone walls broken off to a ragged top with empty window holes, rubble inside and out). All of it follows from the plan's
    /// seed, so a building decays the same way every time.
    /// </summary>
    internal static partial class StructureMesher
    {
        /// <summary>The material's _Age and _Moss for a condition (Structure.shader reads both).</summary>
        internal static Vector2 ConditionLook(StructureCondition c)
        {
            switch (c)
            {
                case StructureCondition.Weathered: return new Vector2(0.7f, 0.55f);
                case StructureCondition.Damaged: return new Vector2(0.75f, 0.45f);
                case StructureCondition.Ruined: return new Vector2(0.95f, 0.85f);
                default: return new Vector2(0.2f, 0.2f);
            }
        }

        // A repeatable number in 0..1 from three integers.
        private static float Hash(int a, int b, int c)
        {
            unchecked
            {
                var h = (uint)(a * 73856093) ^ (uint)(b * 19349663) ^ (uint)(c * 83492791);
                h ^= h >> 13;
                h *= 0x5bd1e995;
                h ^= h >> 15;
                return (h & 0xFFFFFF) / 16777216f;
            }
        }

        #region Plans

        // A damaged building keeps its form but loses about half its finials.
        private static StructurePlan Damage(StructurePlan plan)
        {
            var p = plan.Clone();
            for (var i = 0; i < p.Blocks.Count; i++)
                if (Hash(p.Seed, i, 11) < 0.5f) p.Blocks[i].Finials = false;
            return p;
        }

        // What is left of a building: its stone walls. Roofs, tops, timber storeys, porches, sheds and pavilions are gone; a house that was all
        // timber keeps only its low stone footing.
        private static StructurePlan Ruins(StructurePlan plan)
        {
            var p = plan.Clone();
            foreach (var b in p.Blocks)
            {
                if (b.Open || b.Attach == Attach.Top) { b.Storeys = 0; continue; }
                b.Top = BlockTop.None;
                b.Dormers = 0;
                b.Chimneys = 0;
                b.Finials = false;
                b.FeatureGable = false;
                b.Arcade = false;
                b.GoldBand = false;
                b.Courses = false;
                if (b.Door == DoorKind.Hood || b.Door == DoorKind.Porch) b.Door = DoorKind.Plain;
                var stoneBelow = b.Lower == WallFinish.Ashlar || b.Lower == WallFinish.Rubble;
                if (b.Upper == WallFinish.Timbered || b.Upper == WallFinish.Plaster)
                {
                    if (stoneBelow && b.LowerStoreys > 0) b.Storeys = Mathf.Min(b.Storeys, b.LowerStoreys);
                    else
                    {
                        b.Storeys = 1;
                        b.StoreyHeight = 1.1f;
                        b.Windows = WindowForm.None;
                    }
                }

                if (!stoneBelow) b.Lower = WallFinish.Rubble;
                b.Upper = b.Lower;
                b.LowerStoreys = b.Storeys;
                b.Jetty = 0f;
            }

            return p;
        }

        #endregion

        #region Ruins

        // A ruined block: a stone foot, then each face as a thick wall broken off to a ragged line, with its windows and doors as empty holes
        // and its top showing the wall's thickness; rubble inside and out.
        private static void RuinBlock(StructureMeshData d, StructurePlan plan, List<Placed> all, int index)
        {
            var p = all[index];
            var b = p.B;
            var seed = (float)((plan.Seed * 31 + index * 7) % 97);
            var stone = b.Lower == WallFinish.Ashlar ? Surface(StructureLayer.ASHLAR, seed) : Surface(StructureLayer.STONE, seed);
            var rubble = Surface(StructureLayer.RUBBLE, seed + 5f);
            var n = p.Local.Count;
            var T = b.Shape == BlockShape.Polygon ? 0.6f : 0.5f;
            var sink = p.Foot <= 0.01f ? 0.5f : 0.1f;
            var wallFoot = p.Foot - sink;
            var span = p.WallTop - p.Foot;
            var backHidden = b.Shape == BlockShape.Box && b.Attach == Attach.Face;
            var isWall = b.Shape == BlockShape.Box && b.Depth < 3.2f && b.Width > 5f && b.Attach != Attach.Face;
            var key = plan.Seed * 131 + index;

            // the foot: a splayed base, or a plinth
            var batterH = Mathf.Min(b.Batter, span - 1.5f);
            if (batterH > 0.6f)
                StructureParts.Ring(d, p.World, new[] { new Vector2(b.BatterOut, wallFoot), new Vector2(b.BatterOut, p.Foot + 0.3f), new Vector2(0f, p.Foot + batterH) }, new[] { stone, stone });
            else if (b.Plinth > 0.05f)
                StructureParts.Ring(d, p.World, new[] { new Vector2(0.08f, wallFoot), new Vector2(0.08f, p.Floor0), new Vector2(0f, p.Floor0) }, new[] { stone, stone });

            // corners stand highest; the walls between them are broken down further
            var corner = new float[n];
            var spread = b.Shape == BlockShape.Polygon ? 0.2f : 0.4f;
            for (var i = 0; i < n; i++) corner[i] = p.Foot + span * (0.95f - spread - 0.15f * Hash(key, 0, 12) + spread * Hash(key, i, 1));
            var inner = new List<Vector2>(n);
            for (var i = 0; i < n; i++) inner.Add(StructureParts.Offset(p.Local, i, -T));

            for (var f = 0; f < n; f++)
            {
                if (backHidden && f == 2) continue;
                var a = p.Local[f];
                var c = p.Local[(f + 1) % n];
                var len = (c - a).magnitude;
                var dir = (c - a) / len;
                var along = p.D(dir.x, dir.y);
                var outward = Vector3.Cross(Vector3.up, along);
                var origin = p.W3(a, wallFoot);
                var shortFace = len < 2.2f;

                // the ragged line the wall is broken off at
                var m = Mathf.Max(2, Mathf.CeilToInt(len / 0.7f));
                var xs = new float[m + 1];
                var hs = new float[m + 1];
                for (var k = 0; k <= m; k++)
                {
                    var t = k / (float)m;
                    xs[k] = t * len;
                    var line = Mathf.Lerp(corner[f], corner[(f + 1) % n], t);
                    var dip = Mathf.Sin(Mathf.PI * t) * (0.25f + 0.5f * Hash(key, f, 2));     // worst in the middle of a face
                    var jag = Hash(key, f * 64 + k, 3) * 0.55f;
                    // a short face (a tower's) breaks only a little below its corners, or the corners would stand up as spikes
                    hs[k] = k == 0 || k == m ? line : line - Mathf.Min(span * 0.5f, len * 0.6f) * dip - jag * Mathf.Min(1f, len / 3f);
                }

                // the wall below the break is whole; openings reaching above it are lost in the fallen part, except a gate, which keeps it up
                var sound = float.MaxValue;
                foreach (var h in hs) sound = Mathf.Min(sound, h);
                sound = Mathf.Max(sound - 0.25f, p.Foot + 0.8f);
                var holes = new List<Opening>();
                var doorX = -10f;
                if (b.Door != DoorKind.None && (b.DoorFace == f || (b.Door == DoorKind.Passage && b.DoorFace >= 0 && (b.DoorFace + 2) % n == f)))
                {
                    var along0 = b.DoorFace == f ? b.DoorAlong : 1f - b.DoorAlong;
                    doorX = Mathf.Clamp(along0 * len, 0.95f, len - 0.95f);
                    var door = b.Door == DoorKind.Passage ? PassageOpening(b, p, doorX, wallFoot) : new Opening(doorX - 0.625f, p.Floor0 - wallFoot, 1.25f, 2.55f, T, OpeningKind.Hole, (int)b.DoorHead);
                    holes.Add(new Opening(door.X, door.Y, door.Wide, door.High, T, OpeningKind.Hole, door.Arch));
                    sound = Mathf.Max(sound, wallFoot + door.Y + door.High + 0.45f);
                }

                for (var k = 0; k <= m; k++) hs[k] = Mathf.Max(hs[k], sound + 0.1f + 0.3f * Hash(key, f * 64 + k, 4));
                var face = new FaceSpot { All = all, Index = index, Origin = p.W3(a, 0f), Along = along, Out = outward, Len = len, Keep = KeepOut(p, f, len, doorX, isWall) };
                var windows = new List<Opening>();
                for (var k = 0; k < b.Storeys; k++)
                {
                    var sill = p.Floor0 + k * b.StoreyHeight + b.WindowSill;
                    if (batterH > 0.6f && sill < p.Foot + batterH + 0.2f) continue;
                    var high = WindowHigh(b, p, k, sill, Mathf.Min(b.StoreyHeight * b.WindowHeight, 2.4f));
                    Windows(windows, b, face, f, k, sill, wallFoot, high, k == 0 ? doorX : -10f, shortFace, (int)b.WindowHead);
                }

                foreach (var o in windows)
                    if (wallFoot + o.Y + o.High < sound - 0.15f) holes.Add(new Opening(o.X, o.Y, o.Wide, o.High, T, OpeningKind.Hole, o.Arch));

                Wall(d, origin, along, len, sound - wallFoot, stone, stone, holes);
                var uvo = new Vector3(origin.x, 0f, origin.z);
                Vector3 Out(int k, float y) => origin + along * xs[k] + Vector3.up * (y - wallFoot);
                for (var k = 0; k < m; k++)
                    d.Polygon(new[] { Out(k, sound), Out(k + 1, sound), Out(k + 1, hs[k + 1]), Out(k, hs[k]) }, outward, uvo, along, Vector3.up, stone);

                // the inner face, the same holes seen from inside, and the broken top between the faces
                var ia = inner[f];
                var ic = inner[(f + 1) % n];
                var innerLen = (ic - ia).magnitude;
                var shift = Vector2.Dot(ia - a, dir);
                var back = new List<Opening>();
                foreach (var o in holes) back.Add(new Opening(innerLen - (o.X - shift) - o.Wide, o.Y, o.Wide, o.High, 0f, OpeningKind.Hole, o.Arch));
                Wall(d, p.W3(ic, wallFoot), -along, innerLen, sound - wallFoot, stone, stone, back);
                Vector3 In(int k, float y) => p.W3(ia + dir * Mathf.Clamp(xs[k] - shift, 0f, innerLen), y);
                for (var k = 0; k < m; k++)
                {
                    if (Mathf.Abs(Mathf.Clamp(xs[k + 1] - shift, 0f, innerLen) - Mathf.Clamp(xs[k] - shift, 0f, innerLen)) > 0.01f)
                        d.Polygon(new[] { In(k, sound), In(k + 1, sound), In(k + 1, hs[k + 1]), In(k, hs[k]) }, -outward, uvo, -along, Vector3.up, stone);
                    // the broken top slopes with the ragged line, and near a corner its inner edge is shorter: two triangles, each with its own normal
                    Cap(d, Out(k, hs[k]), Out(k + 1, hs[k + 1]), In(k + 1, hs[k + 1]), rubble);
                    Cap(d, Out(k, hs[k]), In(k + 1, hs[k + 1]), In(k, hs[k]), rubble);
                }
            }

            // fallen stone: heaps against the walls, inside and out
            var centre = new Vector2(p.O.x, p.O.z);
            var heaps = Mathf.Clamp(Mathf.RoundToInt(n * 1.5f), 3, 10);
            for (var h = 0; h < heaps; h++)
            {
                var i = (int)(Hash(key, h, 5) * n) % n;
                var w0 = p.World[i];
                var w1 = p.World[(i + 1) % n];
                var onWall = Vector2.Lerp(w0, w1, 0.2f + 0.6f * Hash(key, h, 6));
                var inside = Hash(key, h, 7) < 0.55f;
                var spot = inside ? Vector2.Lerp(onWall, centre, 0.15f + 0.1f * Hash(key, h, 8)) : onWall + (onWall - centre).normalized * (0.6f + T);
                Heap(d, new Vector3(spot.x, p.Foot, spot.y), 0.8f + 0.9f * Hash(key, h, 9), 5 + (int)(Hash(key, h, 10) * 5), key * 17 + h, rubble);
            }
        }

        // One upward-facing triangle of a wall's broken top.
        private static void Cap(StructureMeshData d, Vector3 a, Vector3 b, Vector3 c, StructureSurface s)
        {
            var n = Vector3.Cross(b - a, c - a);
            if (n.magnitude < 1e-4f) return;
            n = n.normalized;
            if (n.y < 0f) n = -n;
            var u = (b - a).magnitude > 1e-4f ? (b - a).normalized : (c - a).normalized;
            u = (u - n * Vector3.Dot(u, n)).normalized;
            d.Polygon(new[] { a, b, c }, n, a, u, Vector3.Cross(n, u), s);
        }

        // A heap of fallen blocks: a few flat-lying stones of different sizes, the bigger ones lower.
        private static void Heap(StructureMeshData d, Vector3 at, float radius, int count, int key, StructureSurface s)
        {
            for (var j = 0; j < count; j++)
            {
                var ang = Hash(key, j, 1) * Mathf.PI * 2f;
                var r = radius * Mathf.Sqrt(Hash(key, j, 2));
                var size = Mathf.Lerp(0.55f, 0.25f, r / radius) * (0.7f + 0.6f * Hash(key, j, 3));
                var yaw = Hash(key, j, 4) * Mathf.PI;
                var outward = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw));
                var along = Vector3.Cross(outward, Vector3.up);
                var c = at + new Vector3(Mathf.Cos(ang) * r, 0f, Mathf.Sin(ang) * r);
                var y0 = at.y - 0.1f + (j % 3) * 0.12f * (1f - r / radius);
                var depth = size * (0.6f + 0.6f * Hash(key, j, 5));
                var high = size * (0.45f + 0.3f * Hash(key, j, 6));
                StructureParts.Prism(d, c - along * (size * 0.5f) - outward * (depth * 0.5f), outward, along, size,
                    new[] { new Vector2(0f, y0), new Vector2(depth, y0), new Vector2(depth, y0 + high), new Vector2(0f, y0 + high) }, s);
            }
        }

        #endregion

        #region Weathering and damage

        // After the blocks are built: grime at the foot of every weathered, damaged or ruined building; for a damaged one, holes through the
        // roofs and rubble (broken windows, fallen merlons and finials are the parts' business: StructureAssembly).
        private static void Decay(StructureMeshData d, StructurePlan plan, List<Placed> all)
        {
            var c = plan.Condition;
            if (c == StructureCondition.Standard) return;
            var ground = float.MaxValue;
            foreach (var p in all)
                if (!p.Skip) ground = Mathf.Min(ground, p.Foot);
            var grime = c == StructureCondition.Weathered ? 0.45f : c == StructureCondition.Damaged ? 0.5f : 0.6f;
            for (var v = 0; v < d.VertexCount; v++)
            {
                var layer = d.Uv1[v].x;
                if (layer > 2.5f && layer < 99f) continue;   // stone, rubble and plaster only
                var col = d.Colors[v];
                col.w = Mathf.Max(col.w, grime * Mathf.Clamp01(1f - (d.Positions[v].y - ground) / 2.2f));
                d.Colors[v] = col;
            }

            if (c != StructureCondition.Damaged) return;
            RoofHoles(d, plan);
            var key = plan.Seed * 977;
            for (var i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p.Skip || p.B.Open || p.B.Attach == Attach.Top) continue;
                var centre = new Vector2(p.O.x, p.O.z);
                for (var h = 0; h < 2; h++)
                {
                    if (Hash(key, i, h) > 0.6f) continue;
                    var k = (int)(Hash(key, i * 8 + h, 1) * p.World.Count) % p.World.Count;
                    var spot = Vector2.Lerp(p.World[k], p.World[(k + 1) % p.World.Count], 0.25f + 0.5f * Hash(key, i * 8 + h, 2));
                    spot += (spot - centre).normalized * 0.9f;
                    Heap(d, new Vector3(spot.x, p.Foot, spot.y), 0.6f + 0.4f * Hash(key, i * 8 + h, 3), 4 + (int)(Hash(key, i * 8 + h, 4) * 4), key + i * 8 + h,
                        Surface(StructureLayer.RUBBLE, 7f));
                }
            }
        }

        // Holes through the roofs: the tiles or slates round a few spots are gone, some of the boards under them too, and the rafters show.
        private static void RoofHoles(StructureMeshData d, StructurePlan plan)
        {
            var roofs = new List<int>();
            var rest = new List<int>();
            var lo = float.MaxValue;
            var hi = float.MinValue;
            for (var t = 0; t < d.TriangleCount; t++)
            {
                var v = d.Indices[t * 3];
                var layer = d.Uv1[v].x;
                var isRoof = layer > 4.5f && layer < 8.5f && d.Normals[v].y > 0.25f && d.Normals[v].y < 0.97f;
                (isRoof ? roofs : rest).Add(t);
                if (!isRoof) continue;
                for (var j = 0; j < 3; j++)
                {
                    var y = d.Positions[d.Indices[t * 3 + j]].y;
                    lo = Mathf.Min(lo, y);
                    hi = Mathf.Max(hi, y);
                }
            }

            if (roofs.Count == 0) return;

            // small pieces, so a hole can have a ragged edge
            var tris = new List<int>();
            foreach (var t in roofs) { tris.Add(d.Indices[t * 3]); tris.Add(d.Indices[t * 3 + 1]); tris.Add(d.Indices[t * 3 + 2]); }
            tris = Subdivide(d, tris, 0.5f);

            // the spots: high on the roofs, apart from each other
            var area = 0f;
            for (var t = 0; t < tris.Count; t += 3) area += TriArea(d, tris, t);
            var count = Mathf.Clamp(Mathf.RoundToInt(area / 45f), 1, 4);
            var spots = new List<Vector4>();
            var key = plan.Seed * 613;
            for (var tries = 0; tries < 40 && spots.Count < count; tries++)
            {
                var t = ((int)(Hash(key, tries, 1) * (tris.Count / 3)) % (tris.Count / 3)) * 3;
                var c = Centroid(d, tris, t);
                if (c.y < lo + 0.35f * (hi - lo) || c.y > lo + 0.75f * (hi - lo)) continue;
                var apart = true;
                foreach (var s in spots)
                    if ((new Vector3(s.x, s.y, s.z) - c).magnitude < 3.5f) apart = false;
                if (apart) spots.Add(new Vector4(c.x, c.y, c.z, 0.8f + 0.8f * Hash(key, tries, 2)));
            }

            var kept = new List<int>();
            var timber = Surface(StructureLayer.PLANK, 13f);
            var boards = new List<int>();
            for (var t = 0; t < tris.Count; t += 3)
            {
                var c = Centroid(d, tris, t);
                var gone = false;
                foreach (var s in spots)
                {
                    var ragged = 0.7f + 0.6f * Hash(Mathf.FloorToInt(c.x * 3f), Mathf.FloorToInt(c.y * 3f), Mathf.FloorToInt(c.z * 3f));
                    if ((new Vector3(s.x, s.y, s.z) - c).magnitude < s.w * ragged) gone = true;
                }

                if (!gone) { kept.Add(tris[t]); kept.Add(tris[t + 1]); kept.Add(tris[t + 2]); continue; }
                if (Hash(Mathf.FloorToInt(c.x * 5f), Mathf.FloorToInt(c.z * 5f), key) < 0.5f) { boards.Add(tris[t]); boards.Add(tris[t + 1]); boards.Add(tris[t + 2]); }
            }

            var indices = new List<int>();
            foreach (var t in rest) { indices.Add(d.Indices[t * 3]); indices.Add(d.Indices[t * 3 + 1]); indices.Add(d.Indices[t * 3 + 2]); }
            indices.AddRange(kept);
            d.Indices.Clear();
            d.Indices.AddRange(indices);

            // boards a little under the roof where some tiles fell
            for (var j = 0; j < boards.Count; j += 3)
            {
                var nrm = d.Normals[boards[j]];
                var pts = new[] { d.Positions[boards[j]] - nrm * 0.06f, d.Positions[boards[j + 1]] - nrm * 0.06f, d.Positions[boards[j + 2]] - nrm * 0.06f };
                var tan = new Vector3(d.Tangents[boards[j]].x, d.Tangents[boards[j]].y, d.Tangents[boards[j]].z);
                d.Polygon(pts, nrm, pts[0], tan, Vector3.Cross(nrm, tan), timber);
            }

            // rafters down the slope through each hole
            foreach (var s in spots)
            {
                var c = new Vector3(s.x, s.y, s.z);
                var nearest = -1;
                var best = float.MaxValue;
                for (var t = 0; t < kept.Count; t += 3)
                {
                    var dist = (Centroid(d, kept, t) - c).sqrMagnitude;
                    if (dist < best) { best = dist; nearest = kept[t]; }
                }

                if (nearest < 0) continue;
                var nrm = d.Normals[nearest];
                var down = (Vector3.down - nrm * Vector3.Dot(Vector3.down, nrm)).normalized;
                var across = Vector3.Cross(nrm, down).normalized;
                for (var x = -s.w; x <= s.w + 1e-3f; x += 0.5f)
                {
                    var reach = Mathf.Sqrt(Mathf.Max(0f, s.w * s.w - x * x)) * 0.9f;
                    var mid = c + across * x - nrm * 0.18f;
                    StructureParts.Beam(d, mid - down * reach, mid + down * reach, 0.1f, 0.12f, nrm, timber);
                }
            }
        }

        // Splits triangles (vertex index triples into d) until no edge is longer than most, halving the longest edge each time. New vertices
        // take the mean of their edge's ends.
        private static List<int> Subdivide(StructureMeshData d, List<int> tris, float most)
        {
            var done = new List<int>();
            var stack = new List<int>(tris);
            var guard = 0;
            while (stack.Count > 0 && guard++ < 200000)
            {
                var c2 = stack[stack.Count - 1];
                var c1 = stack[stack.Count - 2];
                var c0 = stack[stack.Count - 3];
                stack.RemoveRange(stack.Count - 3, 3);
                var l01 = (d.Positions[c1] - d.Positions[c0]).magnitude;
                var l12 = (d.Positions[c2] - d.Positions[c1]).magnitude;
                var l20 = (d.Positions[c0] - d.Positions[c2]).magnitude;
                var longest = Mathf.Max(l01, Mathf.Max(l12, l20));
                if (longest <= most) { done.Add(c0); done.Add(c1); done.Add(c2); continue; }
                if (l01 >= l12 && l01 >= l20) { var m = Mid(d, c0, c1); stack.AddRange(new[] { c0, m, c2, m, c1, c2 }); }
                else if (l12 >= l20) { var m = Mid(d, c1, c2); stack.AddRange(new[] { c0, c1, m, c0, m, c2 }); }
                else { var m = Mid(d, c2, c0); stack.AddRange(new[] { c0, c1, m, m, c1, c2 }); }
            }

            return done;
        }

        private static int Mid(StructureMeshData d, int a, int b)
        {
            d.Positions.Add((d.Positions[a] + d.Positions[b]) * 0.5f);
            d.Normals.Add(d.Normals[a]);
            d.Tangents.Add(d.Tangents[a]);
            d.Uv0.Add((d.Uv0[a] + d.Uv0[b]) * 0.5f);
            d.Uv1.Add(d.Uv1[a]);
            d.Colors.Add((d.Colors[a] + d.Colors[b]) * 0.5f);
            return d.Positions.Count - 1;
        }

        private static Vector3 Centroid(StructureMeshData d, List<int> tris, int t) => (d.Positions[tris[t]] + d.Positions[tris[t + 1]] + d.Positions[tris[t + 2]]) / 3f;

        private static float TriArea(StructureMeshData d, List<int> tris, int t) =>
            Vector3.Cross(d.Positions[tris[t + 1]] - d.Positions[tris[t]], d.Positions[tris[t + 2]] - d.Positions[tris[t]]).magnitude * 0.5f;

        #endregion
    }
}
