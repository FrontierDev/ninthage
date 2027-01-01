using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>The kinds of kit part a shell has sockets for.</summary>
    internal enum StructurePartKind { Window, Door, Gate, Dormer, Chimney, Finial, Merlon }

    /// <summary>
    /// Where a kit part goes on a shell, in the shell's space. The part's origin goes on Position and its +z along Forward (level, out of
    /// the wall); +x is then to the right seen from outside. Windows, doors and gates: Position is the middle of the opening's foot on the
    /// wall's face, Width and Height the opening, Depth the recess (the wall's thickness for a gate). Merlons: the middle of the foot on the
    /// parapet's outer face, Depth the thickness. Dormers: the middle of the front wall's foot, Depth how far back it runs. Chimneys: the
    /// middle of the stack's foot inside the roof. Finials: the foot of the ornament.
    /// </summary>
    internal struct StructureSocket
    {
        public StructurePartKind Kind;
        public Vector3 Position;
        public Vector3 Forward;
        public float Width, Height, Depth;
        public WindowShape Shape;
        public WindowFrame Frame;
        public bool Gold;          // dormers: a gold finial
        public bool Wooden;        // dormers: plastered and timbered rather than stone
        public int Roof;           // dormers: the roof's layer
        public float Seed;
    }

    /// <summary>
    /// How one kind of kit part looks, whatever its size: what the studio's Parts tab edits. The size, head shape and frame come from the
    /// socket, so one recipe fits every window (or door, or merlon) of a building.
    /// </summary>
    internal sealed class StructurePartRecipe
    {
        public string Name = "Eldani";
        public StructurePartKind Kind;
        public bool Broken;                    // windows: dark, broken glass
        public int DoorStraps = 2;             // doors: iron straps across the leaf
        public bool Portcullis = true;         // gates: the portcullis and open leaves
        public float FinialScale = 1f;
        public float ChimneyCap = 0.35f;       // chimneys: the height of the pot on the cap
        public float Seed = 17f;               // one seed for every copy, so copies share one mesh

        public StructurePartRecipe Clone() => (StructurePartRecipe)MemberwiseClone();

        private static string R(float v) => (Mathf.Round(v * 20f) / 20f).ToString("F2");

        /// <summary>Everything the part's mesh depends on: parts with the same key are the same mesh.</summary>
        public string Key(StructureSocket s) =>
            $"{Name}|{s.Kind}|{s.Shape}|{s.Frame}|{s.Gold}|{s.Wooden}|{s.Roof}|{R(s.Width)}|{R(s.Height)}|{R(s.Depth)}|{Broken}|{DoorStraps}|{Portcullis}|{R(FinialScale)}|{R(ChimneyCap)}";

        /// <summary>The recipe a socket gets by default.</summary>
        public static StructurePartRecipe Default(StructurePartKind kind) => new StructurePartRecipe { Kind = kind };
    }

    /// <summary>A building as its shell and the parts in its sockets.</summary>
    internal sealed class StructureAssembly
    {
        public StructureMeshData Shell;
        public readonly List<StructureSocket> Sockets = new List<StructureSocket>();
        public readonly List<StructurePartRecipe> Parts = new List<StructurePartRecipe>();

        /// <summary>Builds the shell and fills its sockets. A damaged building has some windows broken and some merlons and finials fallen.</summary>
        public static StructureAssembly Of(StructurePlan plan)
        {
            var a = new StructureAssembly { Shell = StructureMesher.Build(plan) };
            var damaged = plan.Condition == StructureCondition.Damaged;
            foreach (var s in a.Shell.Sockets)
            {
                var r = StructurePartRecipe.Default(s.Kind);
                if (damaged)
                {
                    var h = Hash(s.Position, plan.Seed);
                    if (s.Kind == StructurePartKind.Merlon && h < 0.25f) continue;
                    if (s.Kind == StructurePartKind.Finial && h < 0.35f) continue;
                    if ((s.Kind == StructurePartKind.Window || s.Kind == StructurePartKind.Dormer) && h < 0.45f) r.Broken = true;
                }

                a.Sockets.Add(s);
                a.Parts.Add(r);
            }

            return a;
        }

        /// <summary>The shell and every part as one mesh (for checks and previews; the game keeps them apart).</summary>
        public StructureMeshData Merged(Dictionary<string, StructureMeshData> cache = null)
        {
            cache = cache ?? new Dictionary<string, StructureMeshData>();
            var m = new StructureMeshData { Shell = false };
            Append(m, Shell, Vector3.zero, Vector3.forward);
            for (var i = 0; i < Sockets.Count; i++) Append(m, PartMesh(Parts[i], Sockets[i], cache), Sockets[i].Position, Sockets[i].Forward);
            return m;
        }

        /// <summary>The mesh of one part, shared by every socket with the same key.</summary>
        public static StructureMeshData PartMesh(StructurePartRecipe r, StructureSocket s, Dictionary<string, StructureMeshData> cache)
        {
            var key = r.Key(s);
            if (!cache.TryGetValue(key, out var mesh)) cache[key] = mesh = StructureMesher.BuildPart(r, s);
            return mesh;
        }

        private static void Append(StructureMeshData dst, StructureMeshData src, Vector3 at, Vector3 forward)
        {
            var f = new Vector3(forward.x, 0f, forward.z).normalized;
            var right = Vector3.Cross(Vector3.up, f);
            Vector3 Turn(Vector3 v) => right * v.x + Vector3.up * v.y + f * v.z;
            var start = dst.VertexCount;
            for (var v = 0; v < src.VertexCount; v++)
            {
                dst.Positions.Add(at + Turn(src.Positions[v]));
                dst.Normals.Add(Turn(src.Normals[v]));
                var t = src.Tangents[v];
                var tt = Turn(new Vector3(t.x, t.y, t.z));
                dst.Tangents.Add(new Vector4(tt.x, tt.y, tt.z, t.w));
                dst.Uv0.Add(src.Uv0[v]);
                dst.Uv1.Add(src.Uv1[v]);
                dst.Colors.Add(src.Colors[v]);
            }

            foreach (var i in src.Indices) dst.Indices.Add(start + i);
        }

        private static float Hash(Vector3 p, int seed)
        {
            unchecked
            {
                var h = (uint)(Mathf.RoundToInt(p.x * 10f) * 73856093) ^ (uint)(Mathf.RoundToInt(p.y * 10f) * 19349663) ^ (uint)(Mathf.RoundToInt(p.z * 10f) * 83492791) ^ (uint)(seed * 2654435761u);
                h ^= h >> 13;
                h *= 0x5bd1e995;
                h ^= h >> 15;
                return (h & 0xFFFFFF) / 16777216f;
            }
        }
    }

    internal static partial class StructureMesher
    {
        /// <summary>A kit part's mesh in its own space (see <see cref="StructureSocket"/>), at the socket's size rounded to 5 cm.</summary>
        internal static StructureMeshData BuildPart(StructurePartRecipe r, StructureSocket s)
        {
            var d = new StructureMeshData { Shell = false };
            float Q(float v) => Mathf.Round(v * 20f) / 20f;
            var w = Q(s.Width);
            var h = Q(s.Height);
            var deep = Q(s.Depth);
            var stone = Surface(StructureLayer.ASHLAR, r.Seed);
            var plank = Surface(StructureLayer.PLANK, r.Seed + 1f);
            var iron = Surface(StructureLayer.IRON, r.Seed + 2f);
            var gold = Surface(StructureLayer.TRIM, r.Seed + 3f);
            switch (s.Kind)
            {
                case StructurePartKind.Window:
                    OpeningPart(d, OpeningKind.Window, s.Shape, s.Frame, w, h, deep, stone, plank);
                    break;
                case StructurePartKind.Door:
                    OpeningPart(d, OpeningKind.Door, s.Shape, s.Frame, w, h, deep, stone, plank);
                    // iron straps across the leaf, below where the head narrows
                    for (var k = 0; k < r.DoorStraps; k++)
                    {
                        var y = h * (0.2f + 0.45f * k / Mathf.Max(1, r.DoorStraps - 1));
                        StructureParts.Beam(d, new Vector3(-w * 0.44f, y, -deep + 0.01f), new Vector3(w * 0.44f, y, -deep + 0.01f), 0.07f, 0.025f, Vector3.forward, iron);
                    }

                    break;
                case StructurePartKind.Gate:
                    if (r.Portcullis) OpeningPart(d, OpeningKind.Passage, s.Shape, s.Frame, w, h, deep, stone, plank);
                    else OpeningPart(d, OpeningKind.Passage, s.Shape, s.Frame, w, h, 0.02f, stone, plank);
                    break;
                case StructurePartKind.Merlon:
                    MerlonMesh(d, new Vector3(w * 0.5f, 0f, 0f), Vector3.forward, Vector3.left, w, deep, 0f, h, stone);
                    break;
                case StructurePartKind.Finial:
                    FinialMesh(d, Vector3.zero, Vector3.forward, h * r.FinialScale, gold);
                    break;
                case StructurePartKind.Chimney:
                    ChimneyPart(d, h, r.ChimneyCap, Surface(StructureLayer.STONE, r.Seed + 8f));
                    break;
                case StructurePartKind.Dormer:
                    DormerPart(d, s, w, h, deep, r, gold);
                    break;
            }

            if (r.Broken)
                for (var v = 0; v < d.VertexCount; v++)
                    if (Mathf.Abs(d.Uv1[v].x - StructureLayer.GLASS) < 0.5f)
                    {
                        var u = d.Uv1[v];
                        u.x = StructureLayer.IRON;
                        d.Uv1[v] = u;
                    }

            return d;
        }

        // A capped stone stack standing on its foot (which is down inside the roof).
        private static void ChimneyPart(StructureMeshData d, float high, float pot, StructureSurface chim)
        {
            d.Box(new Vector3(-0.45f, 0f, -0.45f), new Vector3(0.45f, high, 0.45f), chim, chim);
            StructureParts.Ring(d, Rectangle(-0.45f, -0.45f, 0.45f, 0.45f),
                new[] { new Vector2(0f, high - 0.35f), new Vector2(0.1f, high - 0.3f), new Vector2(0.1f, high - 0.12f), new Vector2(0f, high - 0.1f) }, new[] { chim, chim, chim });
            if (pot > 0.01f) d.Box(new Vector3(-0.22f, high, -0.22f), new Vector3(0.22f, high + pot, 0.22f), chim, chim);
        }

        // A dormer: a front wall with a tall window, two short side walls running back into the roof, and a steep little gable roof.
        private static void DormerPart(StructureMeshData d, StructureSocket s, float dw, float dh, float dd, StructurePartRecipe r, StructureSurface gold)
        {
            var scale = dw / 1.3f;
            var wall = s.Wooden ? Surface(StructureLayer.PLASTER, r.Seed + 4f) : Surface(StructureLayer.ASHLAR, r.Seed);
            var timber = Surface(StructureLayer.PLANK, r.Seed + 1f);
            var roof = Surface(s.Roof, r.Seed + 5f);
            var win = new List<Opening> { new Opening(dw * 0.5f - 0.27f * scale, 0.85f * scale, 0.54f * scale, Mathf.Min(1.05f * scale, dh - 0.85f * scale - 0.08f), 0.15f, OpeningKind.Window, (int)s.Shape) };
            Wall(d, new Vector3(dw * 0.5f, 0f, 0f), Vector3.left, dw, dh, wall, timber, win);
            Wall(d, new Vector3(dw * 0.5f, 0f, -dd), Vector3.forward, dd, dh, wall, wall, new List<Opening>());
            Wall(d, new Vector3(-dw * 0.5f, 0f, 0f), Vector3.back, dd, dh, wall, wall, new List<Opening>());
            var rise = GableRoof(d, new Vector3(0f, dh, -0.5f * scale), Vector3.back, 0.5f * scale, dw * 0.5f, 56f, 0.22f, 0.18f, 0.1f, roof, gold, wall, true, false);
            if (s.Gold) FinialMesh(d, new Vector3(0f, dh + rise + 0.03f, 0.2f), Vector3.forward, 0.5f * r.FinialScale, gold);
        }
    }
}
