using System;
using System.Collections.Generic;
using System.IO;
using Game.Client.Rendering;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Editor.TreeStudio
{
    /// <summary>Writes the table that the grass renderer draws ground flowers and mushrooms from, and builds patches of them for the studio's view.</summary>
    internal static class GroundFloraBaker
    {
        internal const string FOLDER = "Assets/Generated/GroundPlants";
        internal const string MISSING = "A shader is missing. GroundFlora.shader and GroundFloraPreview.shader have to be in the project.";

        private const string TABLE_PATH = FOLDER + "/GroundFloraTable.asset";
        private const string MATERIAL_PATH = FOLDER + "/mat_ground_flora.mat";
        private const string SHADER = "Ninth Age/Ground Flora", PREVIEW_SHADER = "Hidden/Ninth Age/Ground Flora Preview";
        private const int PATCH_PLANTS = 16;
        private const float PATCH_METRES = 0.11f;   // room for each of them

        private static readonly int NUMBERS_ID = Shader.PropertyToID("_FloraNumbers"), WIND_ID = Shader.PropertyToID("_WindStrength");

        internal static bool Saved => AssetDatabase.LoadAssetAtPath<GroundFloraTable>(TABLE_PATH) != null;

        #region Table

        /// <summary>Writes every kind and where it grows. Returns what went wrong, or null.</summary>
        internal static string Save(IReadOnlyList<GroundSpecies> species)
        {
            var shader = Shader.Find(SHADER);
            if (shader == null) return MISSING;
            Directory.CreateDirectory(FOLDER);
            AssetDatabase.Refresh();
            var material = AssetDatabase.LoadAssetAtPath<Material>(MATERIAL_PATH);
            if (material == null)
            {
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, MATERIAL_PATH);
            }
            var table = AssetDatabase.LoadAssetAtPath<GroundFloraTable>(TABLE_PATH);
            if (table == null)
            {
                table = ScriptableObject.CreateInstance<GroundFloraTable>();
                AssetDatabase.CreateAsset(table, TABLE_PATH);
            }

            var kinds = new Vector4[species.Count * GroundRecipe.STRIDE];
            var homes = new int[(StudioHomes.BIOMES.Length + 1) * GroundFloraTable.BIOME_STRIDE];
            string problem = null;
            for (var i = 0; i < species.Count; i++)
            {
                species[i].Pack(kinds, i * GroundRecipe.STRIDE);
                foreach (var name in species[i].Homes.Biomes)
                {
                    var biome = Array.IndexOf(StudioHomes.BIOMES, name) + 1;
                    if (biome == 0) continue;
                    var at = biome * GroundFloraTable.BIOME_STRIDE;
                    if (homes[at] == GroundFloraTable.BIOME_STRIDE - 1)
                    {
                        problem = $"{name} has more than {GroundFloraTable.BIOME_STRIDE - 1} kinds of ground plants. {species[i].name} was left out there.";
                        continue;
                    }
                    homes[at + ++homes[at]] = i;
                }
            }
            table.EditorAssign(kinds, homes, material);
            EditorUtility.SetDirty(table);
            var tables = AssetDatabase.LoadAssetAtPath<TerrainPaintTables>(TerrainChunkExport.TABLES_PATH);
            if (tables == null) problem ??= "They are saved. They show up in the world once a terrain tile has been exported.";
            else problem ??= Attach(tables);
            AssetDatabase.SaveAssets();
            return problem;
        }

        /// <summary>
        /// Lets the terrain tiles find the table, and tells it which biome each of their paint regions is in. Also runs whenever the
        /// tiles' own tables are written. Returns what went wrong, or null.
        /// </summary>
        internal static string Attach(TerrainPaintTables tables)
        {
            var table = AssetDatabase.LoadAssetAtPath<GroundFloraTable>(TABLE_PATH);
            if (table == null) return null;   // nothing was saved yet
            if (tables.GroundFlora != table)
            {
                tables.EditorAssignGroundFlora(table);
                EditorUtility.SetDirty(tables);
            }
            var fields = WaterWind.Fields(out var problem);
            if (fields == null) return problem;
            BiomeRegionGrid regions;
            try
            {
                regions = TerrainTextureStore.Open(fields.SourceKey)?.Regions;
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException)
            {
                return $"The Texturing stage's file could not be read: {e.Message}";
            }
            if (regions == null) return "The World Editor's Texturing stage has no saved regions, so nobody can tell which biome a place is in.";
            if ((regions.RegionCount + 1) * TerrainPaintTables.REGION_STRIDE != tables.RegionTable.Length)
                return "The Texturing regions have changed since the terrain tiles were exported. Export them again, then save here.";
            var biomes = new byte[regions.RegionCount + 1];
            for (var id = 1; id <= regions.RegionCount; id++)
                biomes[id] = (byte)(Array.IndexOf(StudioHomes.BIOMES, fields.BiomeName(regions.GetRegion((ushort)id).BiomeID)) + 1);
            table.EditorAssignRegions(biomes);
            EditorUtility.SetDirty(table);
            return null;
        }

        #endregion

        #region Preview

        /// <summary>A material that shows one kind in the studio, or null when its shader is missing. It is not saved.</summary>
        internal static Material NewMaterial(GroundSpecies species)
        {
            var shader = Shader.Find(PREVIEW_SHADER);
            if (shader == null) return null;
            var material = new Material(shader) { name = species.name, hideFlags = HideFlags.HideAndDontSave };
            Colour(material, species);
            return material;
        }

        internal static void Colour(Material material, GroundSpecies species)
        {
            var numbers = new Vector4[GroundRecipe.STRIDE];
            species.Pack(numbers, 0);
            material.SetVectorArray(NUMBERS_ID, numbers);
            material.SetFloat(WIND_ID, 0.3f * (1f - species.Recipe.Stiff));
        }

        /// <summary>A patch of one kind: up close first, then as it is drawn farther off.</summary>
        internal static GameObject Build(GroundSpecies species, Material material)
        {
            var root = new GameObject(species.name);
            var group = root.AddComponent<LODGroup>();
            var levels = new LOD[GroundFloraTable.LEVELS + 1];
            for (var level = 0; level < GroundFloraTable.LEVELS; level++)
            {
                var part = new GameObject($"Level {level}");
                part.transform.SetParent(root.transform, false);
                part.AddComponent<MeshFilter>().sharedMesh = BuildPatch(species.Recipe, level);
                var renderer = part.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                levels[level] = new LOD(0.5f / (level + 1), new Renderer[] { renderer });
            }
            // The view has three levels, and these plants two.
            levels[GroundFloraTable.LEVELS] = new LOD(0.01f, levels[GroundFloraTable.LEVELS - 1].renderers);
            group.SetLODs(levels);
            return root;
        }

        // Every vertex holds what the grass renderer would give its plant, and the shader does the rest.
        internal static Mesh BuildPatch(GroundRecipe recipe, int level)
        {
            var one = GroundFloraTable.Indices(level);
            var vertices = new List<Vector3>();
            var plants = new List<Vector4>();
            var stands = new List<Vector4>();
            var indices = new List<int>();
            var rng = new TreeRng(77);
            var radius = Mathf.Sqrt(PATCH_PLANTS) * Mathf.Max(PATCH_METRES, recipe.HeadRadius * 2.2f) * 0.56f;
            for (var plant = 0; plant < PATCH_PLANTS; plant++)
            {
                float angle = plant * 2.39996f, far = radius * Mathf.Sqrt((plant + 0.3f) / PATCH_PLANTS) * Mathf.Lerp(1f, 0.6f, recipe.Cluster);
                var way = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                var root = new Vector3(way.x * far, 0f, way.y * far);
                var size = Mathf.Lerp(1f - 0.55f * recipe.Uneven, 1f + 0.35f * recipe.Uneven, rng.Value());
                var bend = way * (recipe.Lean * rng.Range(0.3f, 1f));
                var stand = new Vector4(bend.x, bend.y, rng.Value(), recipe.Height * size);
                var own = rng.Value();
                var numbers = new Dictionary<ushort, int>();
                foreach (var id in one)
                {
                    if (!numbers.TryGetValue(id, out var index))
                    {
                        numbers[id] = index = vertices.Count;
                        vertices.Add(root);
                        plants.Add(new Vector4(id, own, size, level));
                        stands.Add(stand);
                    }
                    indices.Add(index);
                }
            }
            var mesh = new Mesh { name = $"Ground plants {level}", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, plants);
            mesh.SetUVs(1, stands);
            mesh.SetTriangles(indices, 0);
            var wide = 2f * (radius + recipe.HeadRadius * 1.35f + recipe.Height * 0.4f);
            var spike = recipe.Form == GroundForm.Spike ? 2f + 6f * recipe.Cup : 1.2f + Mathf.Max(0f, recipe.Cup);
            var tall = 1.35f * (recipe.Height + recipe.HeadRadius * spike);
            mesh.bounds = new Bounds(new Vector3(0f, tall * 0.5f, 0f), new Vector3(wide, tall, wide));
            return mesh;
        }

        #endregion
    }
}
