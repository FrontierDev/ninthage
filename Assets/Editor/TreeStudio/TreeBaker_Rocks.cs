using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Game.Client.Rendering;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Game.Editor.TreeStudio
{
    // Boulders and rock formations: one material and one small mesh a level. The near one is the collider too.
    internal static partial class TreeBaker
    {
        internal const int ROCK_BUILD = 1;           // raise it when the same settings give other rocks
        internal const string ROCK_FOLDER = "Assets/Generated/Rocks";
        private const string GROUND_LAYER = "Terrain";   // players stand on what is on it
        private const string STONE_PICTURES = ROCK_FOLDER + "/tex_rock_relief_1.asset";   // raise the number when RockRelief draws other pictures
        private const float ROCK_MID = 9f, ROCK_FAR = 24f, ROCK_CULL = 90f;   // distances at which levels end, in times the rock's longest side
        private const float ROCK_MID_LEAST = 12f, ROCK_FAR_LEAST = 30f, ROCK_CULL_LEAST = 60f;   // and no nearer than this, in metres

        private static readonly int RELIEF = Shader.PropertyToID("_RockRelief");
        private static readonly int PICTURE = Shader.PropertyToID("_Picture");
        private static readonly int OVERGROWN = Shader.PropertyToID("_Overgrown");
        private static readonly int ROCK_MATERIAL = Shader.PropertyToID("_RockMaterial");
        private static readonly int GROUND_MATERIAL = Shader.PropertyToID("_GroundMaterial");

        private static readonly VertexAttributeDescriptor[] ROCK_LAYOUT =
        {
            new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4),
            new(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4)
        };

        // 20 bytes, in the order of ROCK_LAYOUT.
        [StructLayout(LayoutKind.Sequential)]
        private struct RockVertex
        {
            public Vector3 Position;
            public sbyte NormalX, NormalY, NormalZ, NormalW;
            public Color32 Baked;
        }

        /// <summary>A new material that is not saved anywhere, or null when the rock shader is missing.</summary>
        internal static Material NewRockMaterial(RockSpecies species)
        {
            var shader = Shader.Find("Ninth Age/Rock");
            if (shader == null) return null;
            var material = new Material(shader);
            material.SetTexture(RELIEF, Relief(STONE_PICTURES, RockRelief.PICTURES, RockRelief.Build, "Drawing the pictures of broken stone, only this once"));
            Colour(material, species);
            return material;
        }

        internal static void Colour(Material rock, RockSpecies species)
        {
            rock.SetFloat(PICTURE, (int)species.Recipe.Surface);
            rock.SetFloat(OVERGROWN, species.Overgrown);
        }

        /// <summary>Names the rock and the ground to wear where there is no terrain tile, by their ids in the terrain's palette.</summary>
        internal static void Wear(Material rock, int face, int ground)
        {
            rock.SetFloat(ROCK_MATERIAL, face);
            rock.SetFloat(GROUND_MATERIAL, ground);
        }

        /// <summary>Works out the meshes of several rocks at once, on all processor cores.</summary>
        internal static RockMeshData[][] RockMeshes(IReadOnlyList<(RockRecipe Recipe, RockSize Size)> rocks)
        {
            var meshes = new RockMeshData[rocks.Count][];
            Parallel.For(0, rocks.Count, i => meshes[i] = RockMesher.Build(rocks[i].Recipe, rocks[i].Size));
            return meshes;
        }

        /// <summary>Builds one rock in the open scene, with meshes that are not saved anywhere.</summary>
        internal static GameObject Build(RockMeshData[] levels, string name, Material material)
        {
            var root = new GameObject(name);
            var lods = new LOD[levels.Length];
            var longest = 0f;
            for (var i = 0; i < lods.Length; i++)
            {
                var mesh = ToMesh($"LOD{i}", levels[i]);
                if (i == 0) longest = Mathf.Max(mesh.bounds.size.x, Mathf.Max(mesh.bounds.size.y, mesh.bounds.size.z));
                lods[i] = new LOD(0.5f / (i + 1), new[] { AddRenderer(root.transform, mesh, ShadowCastingMode.On, material) }) { fadeTransitionWidth = FADE_WIDTH };
            }
            SetLevels(root, lods, new[] { Mathf.Max(ROCK_MID_LEAST, ROCK_MID * longest), Mathf.Max(ROCK_FAR_LEAST, ROCK_FAR * longest), Mathf.Max(ROCK_CULL_LEAST, ROCK_CULL * longest) });
            return root;
        }

        /// <summary>Lets a rock wear the rock and the ground of the terrain tile it stands on.</summary>
        internal static TerrainRock FollowGround(GameObject rock)
        {
            var follower = rock.AddComponent<TerrainRock>();
            follower.EditorAssign(rock.GetComponentsInChildren<Renderer>());
            return follower;
        }

        /// <summary>Saves every rock of the species in its three sizes, as for trees. Players bump into them, and can stand on them.</summary>
        internal static string Save(RockSpecies species)
        {
            var made = NewRockMaterial(species);
            if (made == null) return null;
            var folder = $"{ROCK_FOLDER}/{species.name}";
            var material = Store(made, $"{folder}/mat_rock_{species.name}.mat");
            var rocks = new List<(RockRecipe, RockSize)>();
            var names = new List<string>();
            foreach (RockSize size in Enum.GetValues(typeof(RockSize)))
                for (var i = 0; i < species.Variants; i++)
                {
                    rocks.Add((species.Rock(size, i), size));
                    names.Add($"rock_{species.name}_{size.ToString().ToLowerInvariant()}_{i + 1}");
                }
            var meshes = RockMeshes(rocks);
            for (var i = 0; i < meshes.Length; i++) SavePrefab(Build(meshes[i], names[i], material), folder, FinishRock, true);
            FinishSaving(species);
            return folder;
        }

        private static void FinishRock(GameObject rock)
        {
            FollowGround(rock);
            rock.AddComponent<MeshCollider>().sharedMesh = rock.transform.Find(MAIN_MESH).GetComponent<MeshFilter>().sharedMesh;
            var layer = LayerMask.NameToLayer(GROUND_LAYER);
            if (layer < 0) return;
            foreach (var part in rock.GetComponentsInChildren<Transform>()) part.gameObject.layer = layer;
        }

        private static Mesh ToMesh(string name, RockMeshData data)
        {
            var vertices = new RockVertex[data.VertexCount];
            for (var i = 0; i < vertices.Length; i++)
            {
                var normal = data.Normals[i].normalized;
                var baked = data.Colors[i];
                vertices[i] = new RockVertex
                {
                    Position = data.Positions[i],
                    NormalX = Signed(normal.x),
                    NormalY = Signed(normal.y),
                    NormalZ = Signed(normal.z),
                    Baked = new Color(baked.x, baked.y, baked.z, baked.w)
                };
            }
            return ToMesh(name, vertices, ROCK_LAYOUT, data.Indices);
        }

        private static Mesh ToMesh<TVertex>(string name, TVertex[] vertices, VertexAttributeDescriptor[] layout, IReadOnlyList<int> corners) where TVertex : struct
        {
            var indices = new ushort[corners.Count];
            for (var i = 0; i < indices.Length; i++) indices[i] = checked((ushort)corners[i]);
            var mesh = new Mesh { name = name };
            mesh.SetVertexBufferParams(vertices.Length, layout);
            mesh.SetVertexBufferData(vertices, 0, 0, vertices.Length);
            mesh.SetIndexBufferParams(indices.Length, IndexFormat.UInt16);
            mesh.SetIndexBufferData(indices, 0, 0, indices.Length);
            mesh.subMeshCount = 1;
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, indices.Length));
            mesh.RecalculateBounds();
            return mesh;
        }

        // The pictures that all rocks or all logs share, one behind the other. They are made the first time they are needed.
        private static Texture2DArray Relief(string path, int pictures, Func<int, byte[]> draw, string says)
        {
            var saved = AssetDatabase.LoadAssetAtPath<Texture2DArray>(path);
            if (saved != null) return saved;
            Texture2DArray relief = null;
            try
            {
                for (var i = 0; i < pictures; i++)
                {
                    EditorUtility.DisplayProgressBar("Tree Studio", says, (float)i / pictures);
                    var picture = MakeTexture(RockRelief.SIDE, RockRelief.SIDE, TextureFormat.RGBA32, TextureFormat.BC7, draw(i));
                    relief ??= new Texture2DArray(RockRelief.SIDE, RockRelief.SIDE, pictures, picture.format, picture.mipmapCount, true)
                    {
                        wrapMode = TextureWrapMode.Repeat,
                        filterMode = FilterMode.Trilinear,
                        anisoLevel = 4
                    };
                    for (var mip = 0; mip < picture.mipmapCount; mip++) relief.SetPixelData(picture.GetPixelData<byte>(mip), mip, i);
                    Object.DestroyImmediate(picture);
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            relief.Apply(false, false);
            return Store(relief, path);
        }
    }
}
