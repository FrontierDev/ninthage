using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Turns recipes into Unity objects: packed meshes, the two shared textures, materials, and a plant with its distance levels.
    /// The preview and the saved prefabs come from the same code, so they look the same.
    /// </summary>
    internal static partial class TreeBaker
    {
        internal const int BUILD = 2;                // raise it when the same settings give other trees: every species then asks to be saved again
        internal const int BUSH_BUILD = 1;           // the same for bushes
        internal const int WILD_BUILD = 1;           // and for invented trees and bushes
        internal const string FOLDER = "Assets/Generated/Trees", BUSH_FOLDER = "Assets/Generated/Bushes";
        internal const float MID_METRES = 70f;       // the middle level takes over here, for a camera of 60 degrees
        internal const float FAR_METRES = 150f;
        internal const float CULL_METRES = 800f;
        private const float YOUNG_MID_METRES = 40f, YOUNG_FAR_METRES = 90f, YOUNG_CULL_METRES = 350f;   // the same for saplings
        private const float BUSH_MID_METRES = 30f, BUSH_FAR_METRES = 70f, BUSH_CULL_METRES = 260f;       // and for bushes
        private const float FADE_WIDTH = 0.2f;       // share of a level's range spent fading into the next
        private const float REFERENCE_FOV = 60f;
        private const float SWAY_METRES = 1f;        // added to the mesh bounds, for wind
        private const string MAIN_MESH = "LOD0", SHADOW = "Shadow", ROOTS = "Roots";

        private static readonly int LEAF_MASK = Shader.PropertyToID("_LeafMask");
        private static readonly int BARK_MAP = Shader.PropertyToID("_BarkMap");
        private static readonly int DARK = Shader.PropertyToID("_DarkColor");
        private static readonly int MID = Shader.PropertyToID("_MidColor");
        private static readonly int LIGHT = Shader.PropertyToID("_LightColor");
        private static readonly int TIP = Shader.PropertyToID("_TipColor");
        private static readonly int WIND = Shader.PropertyToID("_WindStrength");

        private static readonly VertexAttributeDescriptor[] LAYOUT =
        {
            new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4),
            new(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
            new(VertexAttribute.TexCoord0, VertexAttributeFormat.Float16, 2),
            new(VertexAttribute.TexCoord1, VertexAttributeFormat.Float16, 2)
        };

        // 28 bytes, in the order of LAYOUT.
        [StructLayout(LayoutKind.Sequential)]
        private struct Vertex
        {
            public Vector3 Position;
            public sbyte NormalX, NormalY, NormalZ, NormalW;
            public Color32 Baked;
            public ushort U, V, Phase, Card;
        }

        /// <summary>The materials of one species: leaves, bark, and for trees the bark of the dead and fallen ones. Flowers and water plants have only the first.</summary>
        internal readonly struct Materials
        {
            public readonly Material Leaves, Bark, DeadBark;

            public Materials(Material leaves, Material bark, Material deadBark)
            {
                Leaves = leaves;
                Bark = bark;
                DeadBark = deadBark;
            }

            public bool Ready => Leaves != null;

            public IEnumerable<Material> All
            {
                get
                {
                    yield return Leaves;
                    if (Bark != null) yield return Bark;
                    if (DeadBark != null) yield return DeadBark;
                }
            }
        }

        #region Materials and textures

        /// <summary>New materials that are not saved anywhere, or an empty set when the tree shaders are missing.</summary>
        internal static Materials NewMaterials(PlantSpecies species)
        {
            if (species is BloomSpecies blooms) return NewFlowerMaterials(blooms);
            var leaves = Shader.Find("Ninth Age/Tree Foliage");
            var bark = Shader.Find("Ninth Age/Tree Bark");
            if (leaves == null || bark == null) return default;
            var materials = new Materials(new Material(leaves), new Material(bark), species is TreeSpecies ? new Material(bark) : null);
            materials.Leaves.SetTexture(LEAF_MASK, LeafMask(species, false));
            var map = SharedTexture("tex_tree_bark", MakeBark, false);
            materials.Bark.SetTexture(BARK_MAP, map);
            if (materials.DeadBark != null) materials.DeadBark.SetTexture(BARK_MAP, map);
            Colour(materials, species);
            return materials;
        }

        internal static void Colour(Materials materials, PlantSpecies species)
        {
            if (species is BloomSpecies blooms)
            {
                ColourFlowers(materials.Leaves, blooms);
                return;
            }
            materials.Leaves.SetColor(DARK, species.LeafDark);
            materials.Leaves.SetColor(MID, species.LeafMid);
            materials.Leaves.SetColor(LIGHT, species.LeafLight);
            materials.Leaves.SetColor(TIP, species.LeafTip);
            materials.Leaves.SetFloat(WIND, species.Wind);
            materials.Leaves.enableInstancing = true;
            ColourBark(materials.Bark, species.BarkDark, species.BarkLight, species.Wind);
            if (species.Invented != null)
            {
                materials.Leaves.SetColor(GLOW, species.Invented.Glow);
                materials.Leaves.SetFloat(GLOW_STRENGTH, species.Invented.GlowStrength);
                materials.Bark.SetColor(GLOW, species.Invented.Glow);
                materials.Bark.SetFloat(GLOW_STRENGTH, species.Invented.BarkGlow);
            }
            if (species is TreeSpecies trees) ColourBark(materials.DeadBark, trees.DeadBarkDark, trees.DeadBarkLight, trees.Wind);
        }

        private static void ColourBark(Material bark, Color dark, Color light, float wind)
        {
            bark.SetColor(DARK, dark);
            bark.SetColor(LIGHT, light);
            bark.SetFloat(WIND, wind);
            bark.enableInstancing = true;
        }

        // The texture every species shares. It is made the first time it is needed, and again when a species is saved.
        private static Texture2D SharedTexture(string name, System.Func<Texture2D> make, bool remake)
        {
            var path = $"{FOLDER}/{name}.asset";
            var saved = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            return saved != null && !remake ? saved : Store(make(), path);
        }

        // Invented plants have leaves of their own.
        private static Texture2D LeafMask(PlantSpecies species, bool remake) =>
            species.Invented != null ? SharedTexture("tex_wild_leaves", MakeWildLeafMask, remake) : SharedTexture("tex_tree_leaves", MakeLeafMask, remake);

        private static Texture2D MakeLeafMask() =>
            MakeTexture(LeafAtlas.WIDTH, LeafAtlas.HEIGHT, TextureFormat.RG16, TextureFormat.BC5, LeafAtlas.Build(7));

        private static Texture2D MakeWildLeafMask() =>
            MakeTexture(WildAtlas.SIZE, WildAtlas.SIZE, TextureFormat.RG16, TextureFormat.BC5, WildAtlas.Build(5));

        private static Texture2D MakeBark() =>
            MakeTexture(BarkTexture.WIDTH, BarkTexture.HEIGHT, TextureFormat.RGBA32, TextureFormat.BC7, BarkTexture.Build(3));

        private static Texture2D MakeTexture(int width, int height, TextureFormat from, TextureFormat to, byte[] pixels)
        {
            var texture = new Texture2D(width, height, from, true, true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4
            };
            texture.SetPixelData(pixels, 0);
            texture.Apply(true, false);
            EditorUtility.CompressTexture(texture, to, TextureCompressionQuality.Best);
            return texture;
        }

        #endregion

        #region Plants

        /// <summary>
        /// Builds one tree in the open scene, with meshes that are not saved anywhere. The LOD meshes carry the bark in sub-mesh 0
        /// and the leaves in sub-mesh 1 and cast no shadow; the hidden Shadow child casts it for all of them. The roots are a child of
        /// their own, so that <see cref="LayRoots"/> can tilt them with the ground; the far level has none. A fallen tree lies along
        /// its own X axis, and all of it is in that child.
        /// </summary>
        internal static GameObject Build(TreeRecipe recipe, string name, Materials materials)
        {
            var metres = recipe.Form == TreeForm.Sapling ? new[] { YOUNG_MID_METRES, YOUNG_FAR_METRES, YOUNG_CULL_METRES } : new[] { MID_METRES, FAR_METRES, CULL_METRES };
            return Build(TreeSkeleton.Build(recipe), name, materials, level => LodSettings.Of(recipe.Form, level), metres);
        }

        /// <summary>Builds one bush in the same way. It has no roots to tilt.</summary>
        internal static GameObject Build(BushRecipe recipe, string name, Materials materials) =>
            Build(TreeSkeleton.Build(recipe), name, materials, LodSettings.OfBush, new[] { BUSH_MID_METRES, BUSH_FAR_METRES, BUSH_CULL_METRES });

        private static GameObject Build(TreeSkeleton skeleton, string name, Materials materials, System.Func<int, LodSettings> levels, float[] metres)
        {
            var root = new GameObject(name);
            var bark = skeleton.Bare ? materials.DeadBark : materials.Bark;
            var lods = new LOD[metres.Length];
            var roots = new GameObject(ROOTS).transform;
            roots.SetParent(root.transform, false);
            var body = skeleton.Form == TreeForm.Fallen ? roots : root.transform;
            for (var i = 0; i < lods.Length; i++)
            {
                var level = levels(i);
                var wood = TreeMesher.BuildWood(skeleton, level);
                var renderer = skeleton.Bare
                    ? AddRenderer(body, ToMesh($"LOD{i}", wood), ShadowCastingMode.Off, bark)
                    : AddRenderer(body, ToMesh($"LOD{i}", wood, TreeMesher.BuildFoliage(skeleton, level)), ShadowCastingMode.Off, bark, materials.Leaves);
                var renderers = new List<Renderer> { renderer };
                var laid = TreeMesher.BuildRoots(skeleton, level);
                if (laid.VertexCount > 0) renderers.Add(AddRenderer(roots, ToMesh($"{ROOTS}{i}", laid), ShadowCastingMode.Off, bark));
                lods[i] = new LOD(0.5f / (i + 1), renderers.ToArray()) { fadeTransitionWidth = FADE_WIDTH };
            }
            AddRenderer(body, ToMesh(SHADOW, TreeMesher.BuildShadowProxy(skeleton)), ShadowCastingMode.ShadowsOnly, materials.Leaves);
            SetLevels(root, lods, metres);
            return root;
        }

        // Each level ends at the given distance.
        private static void SetLevels(GameObject root, LOD[] lods, float[] metres)
        {
            var group = root.AddComponent<LODGroup>();
            group.fadeMode = LODFadeMode.CrossFade;
            group.animateCrossFading = false;
            // The size comes from the renderers, so set them once, measure, then set the real switching heights.
            group.SetLODs(lods);
            group.RecalculateBounds();
            for (var i = 0; i < lods.Length; i++)
                lods[i].screenRelativeTransitionHeight = Mathf.Min(ScreenHeight(group.size, metres[i]), i > 0 ? 0.95f * lods[i - 1].screenRelativeTransitionHeight : 1f);
            group.SetLODs(lods);
        }

        /// <summary>
        /// Tilts the roots of a placed tree to lie along the ground. The trunk stays upright, unless the tree has fallen: then all of it tilts.
        /// </summary>
        internal static void LayRoots(GameObject tree, Vector3 groundNormal)
        {
            var roots = tree.transform.Find(ROOTS);
            if (roots != null) roots.rotation = Quaternion.FromToRotation(Vector3.up, groundNormal) * tree.transform.rotation;
        }

        /// <summary>How far a fallen tree reaches along its own X axis, in metres before scale. 0 for a tree that stands.</summary>
        internal static float LyingLength(GameObject tree)
        {
            var log = tree.transform.Find($"{ROOTS}/{MAIN_MESH}");
            return log != null ? log.GetComponent<MeshFilter>().sharedMesh.bounds.max.x : 0f;
        }

        private static TreeRootLayout Layout(TreeRecipe recipe, string name)
        {
            var roots = TreeSkeleton.Build(recipe).Roots;
            var layout = new TreeRootLayout { Tree = name, Roots = new TreeRootPath[roots.Count] };
            for (var i = 0; i < roots.Count; i++)
            {
                var points = new Vector4[roots[i].Points.Count];
                for (var k = 0; k < points.Length; k++)
                {
                    var point = roots[i].Points[k];
                    points[k] = new Vector4(point.x, point.y, point.z, roots[i].Radii[k]);
                }
                layout.Roots[i] = new TreeRootPath { Main = roots[i].Main, Points = points };
            }
            return layout;
        }

        // The LODGroup screen height at which a group of this size is the given distance away. Unity multiplies what it measures by the
        // Quality setting's LOD Bias, so that is in here too: the distances above are the real ones for the project as it is set now.
        private static float ScreenHeight(float size, float metres) =>
            Mathf.Min(0.99f, QualitySettings.lodBias * size * 0.5f / (metres * Mathf.Tan(REFERENCE_FOV * 0.5f * Mathf.Deg2Rad)));

        private static Renderer AddRenderer(Transform root, Mesh mesh, ShadowCastingMode shadows, params Material[] materials)
        {
            var part = new GameObject(mesh.name);
            part.transform.SetParent(root, false);
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = part.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            renderer.shadowCastingMode = shadows;
            return renderer;
        }

        // One sub-mesh for each part.
        private static Mesh ToMesh(string name, params TreeMeshData[] parts)
        {
            var vertices = new List<Vertex>();
            var indices = new List<ushort>();
            var ranges = new List<SubMeshDescriptor>();
            foreach (var part in parts)
            {
                int first = vertices.Count, start = indices.Count;
                for (var i = 0; i < part.VertexCount; i++) vertices.Add(Pack(part, i));
                foreach (var index in part.Indices) indices.Add(checked((ushort)(first + index)));
                ranges.Add(new SubMeshDescriptor(start, part.Indices.Count));
            }
            var mesh = new Mesh { name = name };
            mesh.SetVertexBufferParams(vertices.Count, LAYOUT);
            mesh.SetVertexBufferData(vertices, 0, 0, vertices.Count);
            mesh.SetIndexBufferParams(indices.Count, IndexFormat.UInt16);
            mesh.SetIndexBufferData(indices, 0, 0, indices.Count);
            mesh.subMeshCount = ranges.Count;
            for (var i = 0; i < ranges.Count; i++) mesh.SetSubMesh(i, ranges[i]);
            mesh.RecalculateBounds();
            var bounds = mesh.bounds;
            bounds.Expand(SWAY_METRES);
            mesh.bounds = bounds;
            return mesh;
        }

        private static Vertex Pack(TreeMeshData data, int i)
        {
            Vector3 normal = data.Normals[i].normalized;
            Vector4 baked = data.Colors[i];
            return new Vertex
            {
                Position = data.Positions[i],
                NormalX = Signed(normal.x),
                NormalY = Signed(normal.y),
                NormalZ = Signed(normal.z),
                Baked = new Color(baked.x, baked.y, baked.z, baked.w),
                U = Mathf.FloatToHalf(data.Uv0[i].x),
                V = Mathf.FloatToHalf(data.Uv0[i].y),
                Phase = Mathf.FloatToHalf(data.Uv1[i].x),
                Card = Mathf.FloatToHalf(data.Uv1[i].y)
            };
        }

        private static sbyte Signed(float value) => (sbyte)Mathf.RoundToInt(value * 127f);

        #endregion

        #region Saving

        /// <summary>
        /// Saves every tree of the species as a prefab, with its meshes and materials, and returns the folder, or null when
        /// the tree shaders are missing. Saving again writes over the same assets, so trees already placed in scenes change with them.
        /// </summary>
        internal static string Save(TreeSpecies species)
        {
            var made = NewMaterials(species);
            if (!made.Ready) return null;
            var folder = $"{FOLDER}/{species.name}";
            var materials = StoreMaterials(species, made, $"{folder}/mat_tree_{species.name}");
            var layouts = new List<TreeRootLayout>();
            foreach (TreeForm form in System.Enum.GetValues(typeof(TreeForm)))
                for (var i = 0; i < species.Count(form); i++)
                {
                    var name = form == TreeForm.Grown ? $"tree_{species.name}_{i + 1}" : $"tree_{species.name}_{form.ToString().ToLowerInvariant()}_{i + 1}";
                    var recipe = species.Tree(form, i);
                    if (form is TreeForm.Grown or TreeForm.Dead) layouts.Add(Layout(recipe, name));
                    SavePrefab(Build(recipe, name, materials), folder, tree => AddColliders(tree, recipe));
                }
            species.RootLayouts = layouts.ToArray();
            FinishSaving(species);
            return folder;
        }

        /// <summary>The same for a species of bush. Bushes have no colliders.</summary>
        internal static string Save(BushSpecies species)
        {
            var made = NewMaterials(species);
            if (!made.Ready) return null;
            var folder = $"{BUSH_FOLDER}/{species.name}";
            var materials = StoreMaterials(species, made, $"{folder}/mat_bush_{species.name}");
            for (var i = 0; i < species.Variants; i++) SavePrefab(Build(species.Bush(i), $"bush_{species.name}_{i + 1}", materials), folder, null);
            FinishSaving(species);
            return folder;
        }

        private static Materials StoreMaterials(PlantSpecies species, Materials made, string path)
        {
            LeafMask(species, true);
            SharedTexture("tex_tree_bark", MakeBark, true);
            return new Materials(Store(made.Leaves, $"{path}_leaves.mat"), Store(made.Bark, $"{path}_bark.mat"),
                made.DeadBark != null ? Store(made.DeadBark, $"{path}_bark_dead.mat") : null);
        }

        // Meshes that are colliders too stay readable, so that a placed one can be stretched.
        private static void SavePrefab(GameObject plant, string folder, System.Action<GameObject> addColliders, bool readable = false)
        {
            try
            {
                StoreMeshes(plant, $"{folder}/mesh_{plant.name}.asset", readable);
                addColliders?.Invoke(plant);
                PrefabUtility.SaveAsPrefabAsset(plant, $"{folder}/{plant.name}.prefab");
            }
            finally
            {
                Object.DestroyImmediate(plant);
            }
        }

        private static void FinishSaving(StudioEntry species)
        {
            species.MarkSaved();
            EditorUtility.SetDirty(species);
            AssetDatabase.SaveAssets();
        }

        // All meshes of a tree go into one file: LOD0 is the file's own mesh, the others lie inside it.
        private static void StoreMeshes(GameObject tree, string path, bool readable)
        {
            // The file has to exist before anything can go inside it.
            var filters = new List<MeshFilter>(tree.GetComponentsInChildren<MeshFilter>());
            var main = filters.FindIndex(filter => filter.sharedMesh.name == MAIN_MESH);
            (filters[0], filters[main]) = (filters[main], filters[0]);
            foreach (var filter in filters)
            {
                var made = filter.sharedMesh;
                var saved = SavedMesh(path, made.name);
                if (saved != null) saved = Overwrite(made, saved);
                else if (made.name == MAIN_MESH) saved = Store(made, path);
                else
                {
                    AssetDatabase.AddObjectToAsset(made, path);
                    saved = made;
                }
                // Scripts never read most of these meshes, so builds need not keep a second copy of them in memory.
                saved.UploadMeshData(!readable);
                EditorUtility.SetDirty(saved);
                filter.sharedMesh = saved;
            }
        }

        // Unity names the main mesh after its file, so that one is known by being the main one.
        private static Mesh SavedMesh(string path, string part)
        {
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
                if (asset is Mesh mesh && (AssetDatabase.IsMainAsset(mesh) ? part == MAIN_MESH : mesh.name == part)) return mesh;
            return null;
        }

        private static T Store<T>(T made, string path) where T : Object
        {
            var saved = AssetDatabase.LoadAssetAtPath<T>(path);
            if (saved == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                AssetDatabase.CreateAsset(made, path);
                saved = made;
            }
            else saved = Overwrite(made, saved);
            return saved;
        }

        // Keeps the saved asset, and so every reference to it, and gives it the new content.
        private static T Overwrite<T>(T made, T saved) where T : Object
        {
            var name = saved.name;
            EditorUtility.CopySerialized(made, saved);
            saved.name = name;
            EditorUtility.SetDirty(saved);
            Object.DestroyImmediate(made);
            return saved;
        }

        // Players bump into the trunk and walk under the crown. They climb over or go round a fallen tree.
        private static void AddColliders(GameObject tree, TreeRecipe recipe)
        {
            if (recipe.Form == TreeForm.Fallen)
            {
                AddLogColliders(tree.transform.Find(ROOTS), recipe);
                return;
            }
            if (recipe.Archetype == TreeArchetype.Invented)
            {
                AddTrunkColliders(tree.transform, recipe);
                return;
            }
            var collider = tree.AddComponent<CapsuleCollider>();
            collider.radius = recipe.TrunkRadius * 1.05f;
            collider.height = Mathf.Min(recipe.Height, Mathf.Max(4f, recipe.Height * recipe.TrunkFraction + 1f));
            collider.center = new Vector3(0f, collider.height * 0.5f - collider.radius, 0f);
        }

        // Invented trees can have several trunks, and trunks that wind: short pieces follow each one to above a player's head.
        private static void AddTrunkColliders(Transform parent, TreeRecipe recipe)
        {
            const float OVERHEAD = 4f, SHORTEST = 1.2f;   // metres
            foreach (var trunk in TreeSkeleton.Build(recipe).Branches)
            {
                if (!trunk.Trunk) continue;
                var from = 0;
                for (var i = 1; i < trunk.Points.Count && trunk.Points[from].y < OVERHEAD; i++)
                {
                    if (i < trunk.Points.Count - 1 && (trunk.Points[i] - trunk.Points[from]).magnitude < SHORTEST) continue;
                    AddCapsule(parent, trunk.Points[from], trunk.Points[i], Mathf.Max(trunk.Radii[from], trunk.Radii[i]) * 1.05f);
                    from = i;
                }
            }
        }

        private static void AddLogColliders(Transform parent, TreeRecipe recipe)
        {
            const int PIECES = 4;
            var skeleton = TreeSkeleton.Build(recipe);
            var from = skeleton.LogAt(0f, out var thick);
            if (skeleton.Stump != null) AddCapsule(parent, Vector3.down * recipe.TrunkRadius, Vector3.up * skeleton.CutAt, recipe.TrunkRadius * 1.1f);
            else AddCapsule(parent, from - Vector3.forward * recipe.TrunkRadius, from + Vector3.forward * recipe.TrunkRadius, recipe.TrunkRadius * 1.5f);
            for (var i = 1; i <= PIECES; i++)
            {
                var to = skeleton.LogAt(i / (float)PIECES, out var thin);
                AddCapsule(parent, from, to, (thick + thin) * 0.5f);
                from = to;
                thick = thin;
            }
        }

        private static void AddCapsule(Transform parent, Vector3 from, Vector3 to, float radius)
        {
            var part = new GameObject("Collider");
            part.transform.SetParent(parent, false);
            part.transform.localPosition = (from + to) * 0.5f;
            part.transform.localRotation = Quaternion.FromToRotation(Vector3.up, to - from);
            var collider = part.AddComponent<CapsuleCollider>();
            collider.radius = radius;
            collider.height = (to - from).magnitude + radius;
        }

        #endregion
    }
}
