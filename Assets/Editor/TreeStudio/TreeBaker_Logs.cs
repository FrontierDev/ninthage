using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.TreeStudio
{
    // Logs, stumps and piles: one material and one small mesh a level. The near one is the collider too, as for rocks.
    internal static partial class TreeBaker
    {
        internal const int LOG_BUILD = 1;            // raise it when the same settings give other logs
        internal const string LOG_FOLDER = "Assets/Generated/Logs";
        private const string WOOD_PICTURES = LOG_FOLDER + "/tex_wood_relief_1.asset";   // raise the number when WoodRelief draws other pictures
        private const float LOG_MID = 4f, LOG_FAR = 10f, LOG_CULL = 40f;                // distances at which levels end, in times the log's longest side
        private const float LOG_MID_LEAST = 14f, LOG_FAR_LEAST = 35f, LOG_CULL_LEAST = 90f;   // and no nearer than this, in metres

        private static readonly int WOOD_RELIEF = Shader.PropertyToID("_WoodRelief");

        private static readonly VertexAttributeDescriptor[] LOG_LAYOUT =
        {
            new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4),
            new(VertexAttribute.Tangent, VertexAttributeFormat.SNorm8, 4),
            new(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
            new(VertexAttribute.TexCoord0, VertexAttributeFormat.UNorm16, 2)
        };

        // 28 bytes, in the order of LOG_LAYOUT.
        [StructLayout(LayoutKind.Sequential)]
        private struct LogVertex
        {
            public Vector3 Position;
            public sbyte NormalX, NormalY, NormalZ, NormalW;
            public sbyte TangentX, TangentY, TangentZ, TangentW;
            public Color32 Baked;
            public ushort U, V;
        }

        /// <summary>A new material that is not saved anywhere, or null when the log shader is missing.</summary>
        internal static Material NewLogMaterial(LogSpecies species)
        {
            var shader = Shader.Find("Ninth Age/Log");
            if (shader == null) return null;
            var material = new Material(shader);
            material.SetTexture(WOOD_RELIEF, Relief(WOOD_PICTURES, WoodRelief.PICTURES, WoodRelief.Build, "Drawing the pictures of bark and wood, only this once"));
            Colour(material, species);
            return material;
        }

        internal static void Colour(Material log, LogSpecies species)
        {
            log.SetFloat("_Bark", (int)species.Recipe.Bark);
            log.SetFloat("_BarkLost", species.BarkLost);
            log.SetFloat("_Mossy", species.Mossy);
            log.SetFloat("_CrackGlow", species.CrackGlow);
            log.SetFloat("_FungusGlow", species.FungusGlow);
            log.SetColor("_BarkDark", species.BarkDark);
            log.SetColor("_BarkLight", species.BarkLight);
            log.SetColor("_WoodColor", species.Wood);
            log.SetColor("_MossColor", species.Moss);
            log.SetColor("_FungusColor", species.Fungus);
            log.SetColor("_GlowColor", species.Glow);
        }

        /// <summary>Names the ground to wear where there is no terrain tile, by its id in the terrain's palette.</summary>
        internal static void LayOn(Material log, int ground) => log.SetFloat(GROUND_MATERIAL, ground);

        /// <summary>Builds one log, stump or pile in the open scene, with meshes that are not saved anywhere.</summary>
        internal static GameObject Build(LogRecipe recipe, LogForm form, string name, Material material)
        {
            var levels = LogMesher.Build(recipe, form);
            var root = new GameObject(name);
            var lods = new LOD[levels.Length];
            var longest = 0f;
            for (var i = 0; i < lods.Length; i++)
            {
                var mesh = ToMesh($"LOD{i}", levels[i]);
                if (i == 0) longest = Mathf.Max(mesh.bounds.size.x, Mathf.Max(mesh.bounds.size.y, mesh.bounds.size.z));
                lods[i] = new LOD(0.5f / (i + 1), new[] { AddRenderer(root.transform, mesh, ShadowCastingMode.On, material) }) { fadeTransitionWidth = FADE_WIDTH };
            }
            SetLevels(root, lods, new[] { Mathf.Max(LOG_MID_LEAST, LOG_MID * longest), Mathf.Max(LOG_FAR_LEAST, LOG_FAR * longest), Mathf.Max(LOG_CULL_LEAST, LOG_CULL * longest) });
            return root;
        }

        /// <summary>Saves every log of a wood in its five forms, as for trees. Players bump into them, and can stand on them.</summary>
        internal static string Save(LogSpecies species)
        {
            var made = NewLogMaterial(species);
            if (made == null) return null;
            var folder = $"{LOG_FOLDER}/{species.name}";
            var material = Store(made, $"{folder}/mat_log_{species.name}.mat");
            foreach (LogForm form in System.Enum.GetValues(typeof(LogForm)))
                for (var i = 0; i < species.Variants; i++)
                    SavePrefab(Build(species.Log(form, i), form, $"log_{species.name}_{form.ToString().ToLowerInvariant()}_{i + 1}", material), folder, FinishRock, true);
            FinishSaving(species);
            return folder;
        }

        private static Mesh ToMesh(string name, LogMeshData data)
        {
            var vertices = new LogVertex[data.VertexCount];
            for (var i = 0; i < vertices.Length; i++)
            {
                var normal = data.Normals[i];
                var tangent = data.Tangents[i];
                var baked = data.Colors[i];
                vertices[i] = new LogVertex
                {
                    Position = data.Positions[i],
                    NormalX = Signed(normal.x),
                    NormalY = Signed(normal.y),
                    NormalZ = Signed(normal.z),
                    TangentX = Signed(tangent.x),
                    TangentY = Signed(tangent.y),
                    TangentZ = Signed(tangent.z),
                    TangentW = Signed(tangent.w),
                    Baked = new Color(baked.x, baked.y, baked.z, baked.w),
                    U = Sixteenth(data.UVs[i].x),
                    V = Sixteenth(data.UVs[i].y)
                };
            }
            return ToMesh(name, vertices, LOG_LAYOUT, data.Indices);
        }

        private static ushort Sixteenth(float uv) => (ushort)Mathf.RoundToInt(Mathf.Clamp01(uv / LogMeshData.MOST_PICTURES) * ushort.MaxValue);
    }
}
