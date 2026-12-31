using System;
using System.Collections.Generic;
using System.IO;
using Game.Editor.TreeStudio;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Bakes what the far objects (Game.Client.Rendering.FarObjects) draw beyond the loaded chunks:
    /// <list type="bullet">
    /// <item>Every placed prefab instance of MIN_HEIGHT metres or more that has a LODGroup (studio trees, big bushes and
    /// boulders), read from each exported chunk scene. A scene is opened only when it changed since the last bake (its
    /// list is kept in Library/FarObjects).</item>
    /// <item>One tile file per 1024 m (the level 0 far terrain grid): place, prototype and scale of each object, 8 bytes.</item>
    /// <item>For each prototype (prefab), an impostor: VIEWS x VIEWS views over the upper hemisphere (hemi-octahedral), each
    /// FRAME pixels, of its albedo and its normal, drawn with the prefab's own materials' FarCapture pass (no lighting, no
    /// wind) at twice the size and halved. A prototype is captured again only when its prefab changed. All of them go into
    /// two flipbook PNGs imported as texture arrays (BC7): FarObjects_Albedo (sRGB, alpha = coverage, mips keep
    /// coverage) and FarObjects_Normal (linear, normal * 0.5 + 0.5).</item>
    /// <item>An index (prototype sizes, tile list) and the material, all in the Addressables group World_Far.</item>
    /// </list>
    /// </summary>
    internal static class FarObjectsBake
    {
        internal const string FOLDER = FarTerrainBake.FOLDER + "/Objects";
        internal const string INDEX_PATH = FOLDER + "/FarObjects.index.bytes";
        internal const string MATERIAL_PATH = FOLDER + "/FarObjects.mat";
        internal const string ALBEDO_PATH = FOLDER + "/FarObjects_Albedo.png";
        internal const string NORMAL_PATH = FOLDER + "/FarObjects_Normal.png";
        internal const string SHADER_NAME = "Ninth Age/Far Objects";
        internal const string CAPTURE_PASS = "FarCapture";
        internal const string INDEX_ADDRESS = "FarObjects/Index";          // Game.Client.Rendering.FarObjects reads these
        internal const string MATERIAL_ADDRESS = "FarObjects/Material";
        internal const string TILE_ADDRESS = "FarObjects/T_{0}_{1}";
        internal const int INDEX_MAGIC = 0x58424F46;   // "FOBX"
        internal const int TILE_MAGIC = 0x4A424F46;    // "FOBJ"
        internal const int VERSION = 1;
        internal const int VIEWS = 8;                  // views per side of the hemi-octahedral grid; FarObjects.shader NA_FAR_VIEWS
        internal const int FRAME = 64;                 // pixels per view
        internal const int ATLAS = VIEWS * FRAME;      // 512, one texture array slice per prototype
        internal const int TILE_METRES = 1024;
        internal const float MIN_HEIGHT = 3f;          // metres; smaller things are not seen past the loaded chunks
        private const int SUPER = 2;                   // views are drawn this many times larger, then averaged down
        private const int COLUMNS = 16;                // prototypes per flipbook row
        private const int MOST_PROTOTYPES = 512;       // 16 x 32 slices of 512: a 8192 x 16384 flipbook, the largest texture
        private const float POSITION_STEPS = 64f;      // FarObjects.POSITION_STEPS
        private const float SCALE_STEPS = 4096f;       // FarObjects.SCALE_STEPS
        private const int HEADER_BYTES = 5 * sizeof(int);
        private const int DILATE_PASSES = 6;
        private const string CACHE_FOLDER = "Library/FarObjects";

        [Serializable]
        private sealed class ChunkList
        {
            public string key;
            public List<string> prefabs = new List<string>();   // GUIDs, one per object
            public List<Vector4> objects = new List<Vector4>(); // world x, y, z, scale
        }

        [Serializable]
        private sealed class ProtoRecord
        {
            public string key;
            public float radius;
            public Vector3 centre;
            public bool tall;    // MIN_HEIGHT or more, and something drew
        }

        [MenuItem("Window/Terrain Far/Bake Far Objects")]
        private static void BakeMenu() => Debug.Log(Bake(false));

        [MenuItem("Window/Terrain Far/Rebake All Far Objects")]
        private static void RebakeMenu() => Debug.Log(Bake(true));

        internal static string TilePath(int tx, int ty) => $"{FOLDER}/FarObjects_{tx}_{ty}.bytes";

        internal static string Bake(bool force)
        {
            var chunks = new List<(int, int)>(TerrainChunkExport.ReadExportedHashes().Keys);
            if (chunks.Count == 0) return "Far objects: the export holds no tiles.";
            chunks.Sort();
            Directory.CreateDirectory(FOLDER);
            Directory.CreateDirectory(CACHE_FOLDER);

            // 1. What each chunk holds, from its scene when it changed.
            var lists = new Dictionary<(int, int), ChunkList>();
            int opened = 0, done = 0;
            var cancelled = false;
            try
            {
                foreach (var chunk in chunks)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Far objects", $"Chunk {chunk.Item1}, {chunk.Item2}  ({done + 1} of {chunks.Count})", (float)done / chunks.Count))
                    {
                        cancelled = true;
                        break;
                    }
                    done++;
                    var scenePath = TerrainChunkExport.ScenePath(chunk.Item1, chunk.Item2);
                    if (!File.Exists(scenePath)) continue;
                    var key = AssetDatabase.GetAssetDependencyHash(scenePath).ToString() + VERSION;
                    var cachePath = $"{CACHE_FOLDER}/World_{chunk.Item1}_{chunk.Item2}.json";
                    var list = File.Exists(cachePath) ? JsonUtility.FromJson<ChunkList>(File.ReadAllText(cachePath)) : null;
                    if (force || list == null || list.key != key)
                    {
                        list = ReadScene(scenePath);
                        list.key = key;
                        File.WriteAllText(cachePath, JsonUtility.ToJson(list));
                        opened++;
                    }
                    lists[chunk] = list;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            if (cancelled) return $"Far objects: cancelled after {opened} scene(s) read (nothing written).";

            // 2. The prototypes, captured when their prefab changed.
            var guids = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var list in lists.Values) guids.UnionWith(list.prefabs);
            var records = new Dictionary<string, ProtoRecord>();
            var captured = 0;
            var held = TerrainFaces.Hold();   // the rocks' materials draw from the terrain's arrays
            var tileIds = Shader.GetGlobalVector("_NATileIDOrigin");
            var tileControl = Shader.GetGlobalVector("_NATileControlParams");
            Shader.SetGlobalVector("_NATileIDOrigin", Vector4.zero);       // so a rock wears its own material, not a tile's
            Shader.SetGlobalVector("_NATileControlParams", Vector4.zero);
            try
            {
                var n = 0;
                foreach (var guid in guids)
                {
                    n++;
                    if (EditorUtility.DisplayCancelableProgressBar("Far objects", $"Impostor {n} of {guids.Count}", (float)n / guids.Count))
                    {
                        cancelled = true;
                        break;
                    }
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    var prefab = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    if (prefab == null) continue;
                    var key = AssetDatabase.GetAssetDependencyHash(path).ToString() + VERSION;
                    var recordPath = $"{CACHE_FOLDER}/proto_{guid}.json";
                    var record = File.Exists(recordPath) ? JsonUtility.FromJson<ProtoRecord>(File.ReadAllText(recordPath)) : null;
                    if (force || record == null || record.key != key || (record.tall && !File.Exists(ProtoImage(guid, false))))
                    {
                        record = Capture(prefab, guid);
                        record.key = key;
                        File.WriteAllText(recordPath, JsonUtility.ToJson(record));
                        captured++;
                    }
                    if (record.tall) records[guid] = record;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                Shader.SetGlobalVector("_NATileIDOrigin", tileIds);
                Shader.SetGlobalVector("_NATileControlParams", tileControl);
                if (held) TerrainFaces.Release();
            }
            if (cancelled) return $"Far objects: cancelled after {captured} impostor(s) (nothing written).";
            if (records.Count == 0) return "Far objects: no placed tree or rock is tall enough to need an impostor.";
            if (records.Count > MOST_PROTOTYPES) return $"Far objects: {records.Count} prototypes, more than the {MOST_PROTOTYPES} the atlases hold.";

            // 3. Prototype numbers, atlases, tiles, index, material, Addressables.
            var protos = new List<string>(records.Keys);
            var number = new Dictionary<string, int>();
            for (var i = 0; i < protos.Count; i++) number[protos[i]] = i;
            WriteAtlas(protos, false, ALBEDO_PATH);
            WriteAtlas(protos, true, NORMAL_PATH);

            var tiles = new Dictionary<(int, int), List<(ushort, ushort, ushort, ushort)>>();
            var objects = 0;
            foreach (var list in lists.Values)
                for (var i = 0; i < list.prefabs.Count; i++)
                {
                    if (!number.TryGetValue(list.prefabs[i], out var proto)) continue;
                    var o = list.objects[i];
                    int tx = Mathf.FloorToInt((o.x - Game.Client.Rendering.FarTerrain.WORLD_OFFSET) / TILE_METRES), ty = Mathf.FloorToInt((o.z - Game.Client.Rendering.FarTerrain.WORLD_OFFSET) / TILE_METRES);
                    var lx = (o.x - Game.Client.Rendering.FarTerrain.WORLD_OFFSET - tx * TILE_METRES) * POSITION_STEPS;
                    var lz = (o.z - Game.Client.Rendering.FarTerrain.WORLD_OFFSET - ty * TILE_METRES) * POSITION_STEPS;
                    if (!tiles.TryGetValue((tx, ty), out var records2)) tiles[(tx, ty)] = records2 = new List<(ushort, ushort, ushort, ushort)>();
                    records2.Add(((ushort)Mathf.Clamp(Mathf.RoundToInt(lx), 0, ushort.MaxValue), (ushort)Mathf.Clamp(Mathf.RoundToInt(lz), 0, ushort.MaxValue),
                        (ushort)proto, (ushort)Mathf.Clamp(Mathf.RoundToInt(o.w * SCALE_STEPS), 1, ushort.MaxValue)));
                    objects++;
                }
            foreach (var path in Directory.GetFiles(FOLDER, "FarObjects_*.bytes"))
            {
                var name = Path.GetFileNameWithoutExtension(path).Split('_');
                if (name.Length == 3 && int.TryParse(name[1], out var x) && int.TryParse(name[2], out var y) && !tiles.ContainsKey((x, y)))
                    AssetDatabase.DeleteAsset(path.Replace('\\', '/'));
            }
            foreach (var (tile, list) in tiles) WriteTile(tile.Item1, tile.Item2, list);
            WriteIndex(protos, records, tiles);
            AssetDatabase.Refresh();
            ImportAtlas(ALBEDO_PATH, true, protos.Count);
            ImportAtlas(NORMAL_PATH, false, protos.Count);
            var material = EnsureMaterial();
            var registered = Register(tiles.Keys);
            return $"Far objects: {opened} scene(s) read, {captured} impostor(s) captured, {protos.Count} prototype(s), {objects} object(s) in {tiles.Count} tile(s), "
                + $"{registered} in Addressables group {FarTerrainBake.GROUP}" + (material ? "." : $". The shader '{SHADER_NAME}' is missing, so there is no material yet.");
        }

        // Every prefab instance with a LODGroup in a chunk scene (instances inside other instances are not looked into).
        private static ChunkList ReadScene(string scenePath)
        {
            var list = new ChunkList();
            var scene = SceneManager.GetSceneByPath(scenePath);
            var wasOpen = scene.IsValid() && scene.isLoaded;
            if (!wasOpen) scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            try
            {
                var stack = new Stack<Transform>();
                foreach (var root in scene.GetRootGameObjects()) stack.Push(root.transform);
                while (stack.Count > 0)
                {
                    var t = stack.Pop();
                    if (PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject))
                    {
                        var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(t.gameObject);
                        if (source != null && source.GetComponent<LODGroup>() != null
                            && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out var guid, out long _))
                        {
                            list.prefabs.Add(guid);
                            var p = t.position;
                            list.objects.Add(new Vector4(p.x, p.y, p.z, t.lossyScale.y));
                            continue;
                        }
                    }
                    for (var i = 0; i < t.childCount; i++) stack.Push(t.GetChild(i));
                }
            }
            finally
            {
                if (!wasOpen) EditorSceneManager.CloseScene(scene, true);
            }
            return list;
        }

        private static string ProtoImage(string guid, bool normal) => $"{CACHE_FOLDER}/proto_{guid}_{(normal ? "n" : "a")}.png";

        // The direction view (i, j) of the hemi-octahedral grid looks from (toward the camera), y up. Grid points span
        // the whole square, so its edge is the horizon; VIEWS is even, so no view looks straight down.
        internal static Vector3 ViewDirection(int i, int j)
        {
            float u = i / (VIEWS - 1f) * 2f - 1f, v = j / (VIEWS - 1f) * 2f - 1f;
            float x = (u - v) * 0.5f, z = (u + v) * 0.5f;
            return new Vector3(x, 1f - Mathf.Abs(x) - Mathf.Abs(z), z).normalized;
        }

        // Draws one prefab's impostor views with its materials' FarCapture pass and writes the two cached images.
        private static ProtoRecord Capture(GameObject prefab, string guid)
        {
            var record = new ProtoRecord();
            var instance = UnityEngine.Object.Instantiate(prefab);
            instance.hideFlags = HideFlags.HideAndDontSave;
            instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            instance.transform.localScale = Vector3.one;
            var albedoTarget = RenderTexture.GetTemporary(FRAME * SUPER, FRAME * SUPER, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var normalTarget = RenderTexture.GetTemporary(FRAME * SUPER, FRAME * SUPER, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var read = new Texture2D(FRAME * SUPER, FRAME * SUPER, TextureFormat.RGBA32, false, true);
            try
            {
                // The middle level of detail, or the only one.
                var group = instance.GetComponent<LODGroup>();
                var lods = group.GetLODs();
                var renderers = lods.Length > 0 ? lods[Mathf.Min(1, lods.Length - 1)].renderers : instance.GetComponentsInChildren<Renderer>();
                var draws = new List<(Renderer, Material, int, int)>();
                var bounds = new Bounds();
                var any = false;
                foreach (var renderer in renderers)
                {
                    if (renderer == null || renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly) continue;
                    var materials = renderer.sharedMaterials;
                    var drew = false;
                    for (var s = 0; s < materials.Length; s++)
                    {
                        var material = materials[s];
                        var pass = material == null ? -1 : material.FindPass(CAPTURE_PASS);
                        if (pass < 0) continue;
                        draws.Add((renderer, material, s, pass));
                        drew = true;
                    }
                    if (!drew) continue;
                    if (any) bounds.Encapsulate(renderer.bounds);
                    else bounds = renderer.bounds;
                    any = true;
                }
                if (!any || bounds.size.y < MIN_HEIGHT) return record;
                record.tall = true;
                record.centre = bounds.center;
                record.radius = bounds.extents.magnitude;

                var albedo = new Color32[ATLAS * ATLAS];
                var normal = new Color32[ATLAS * ATLAS];
                var r = record.radius;
                var projection = Matrix4x4.Ortho(-r, r, -r, r, 0.01f, 4f * r);
                using var command = new CommandBuffer { name = "Far object capture" };
                for (var j = 0; j < VIEWS; j++)
                    for (var i = 0; i < VIEWS; i++)
                    {
                        var d = ViewDirection(i, j);
                        var forward = -d;
                        var up = Mathf.Abs(d.y) > 0.999f ? Vector3.forward : Vector3.up;
                        var cameraToWorld = Matrix4x4.TRS(bounds.center + d * (2f * r), Quaternion.LookRotation(forward, up), Vector3.one);
                        var view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * cameraToWorld.inverse;
                        command.Clear();
                        command.SetRenderTarget(new RenderTargetIdentifier[] { albedoTarget, normalTarget }, albedoTarget.depthBuffer);
                        command.ClearRenderTarget(true, true, Color.clear);
                        command.SetViewProjectionMatrices(view, projection);
                        foreach (var (renderer, material, submesh, pass) in draws) command.DrawRenderer(renderer, material, submesh, pass);
                        Graphics.ExecuteCommandBuffer(command);
                        Place(albedoTarget, read, albedo, i, j);
                        Place(normalTarget, read, normal, i, j);
                    }
                Dilate(albedo);
                Dilate(normal, albedo);
                // Albedo is drawn linear; the image is sRGB.
                for (var k = 0; k < albedo.Length; k++)
                    albedo[k] = new Color32(Gamma(albedo[k].r), Gamma(albedo[k].g), Gamma(albedo[k].b), albedo[k].a);
                WritePng(ProtoImage(guid, false), albedo, ATLAS, ATLAS);
                WritePng(ProtoImage(guid, true), normal, ATLAS, ATLAS);
                return record;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(read);
                RenderTexture.ReleaseTemporary(albedoTarget);
                RenderTexture.ReleaseTemporary(normalTarget);
                UnityEngine.Object.DestroyImmediate(instance);
            }
        }

        // Reads a drawn view and averages it down SUPER x SUPER into view (i, j) of an atlas, colour weighted by coverage.
        private static void Place(RenderTexture target, Texture2D read, Color32[] atlas, int i, int j)
        {
            var previous = RenderTexture.active;
            RenderTexture.active = target;
            read.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
            RenderTexture.active = previous;
            var pixels = read.GetPixels32();
            var side = FRAME * SUPER;
            for (var y = 0; y < FRAME; y++)
                for (var x = 0; x < FRAME; x++)
                {
                    float r = 0f, g = 0f, b = 0f, a = 0f;
                    for (var sy = 0; sy < SUPER; sy++)
                        for (var sx = 0; sx < SUPER; sx++)
                        {
                            var p = pixels[(y * SUPER + sy) * side + x * SUPER + sx];
                            var w = p.a / 255f;
                            r += p.r * w; g += p.g * w; b += p.b * w; a += w;
                        }
                    var inv = a > 0f ? 1f / a : 0f;
                    atlas[(j * FRAME + y) * ATLAS + i * FRAME + x] = new Color32((byte)(r * inv), (byte)(g * inv), (byte)(b * inv),
                        (byte)Mathf.RoundToInt(a / (SUPER * SUPER) * 255f));
                }
        }

        // Spreads colour into uncovered texels from covered neighbours in the same view, so filtering and mips don't
        // bring in black at the edges. Coverage (alpha) is left alone; mask, when given, says which texels are covered.
        private static void Dilate(Color32[] atlas, Color32[] mask = null)
        {
            mask ??= atlas;
            var filled = new bool[atlas.Length];
            for (var k = 0; k < atlas.Length; k++) filled[k] = mask[k].a > 0;
            var next = new bool[atlas.Length];
            for (var pass = 0; pass < DILATE_PASSES; pass++)
            {
                Array.Copy(filled, next, filled.Length);
                for (var y = 0; y < ATLAS; y++)
                    for (var x = 0; x < ATLAS; x++)
                    {
                        var k = y * ATLAS + x;
                        if (filled[k]) continue;
                        int r = 0, g = 0, b = 0, n = 0;
                        for (var dy = -1; dy <= 1; dy++)
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                int nx = x + dx, ny = y + dy;
                                if (nx < 0 || ny < 0 || nx >= ATLAS || ny >= ATLAS || nx / FRAME != x / FRAME || ny / FRAME != y / FRAME) continue;
                                var m = ny * ATLAS + nx;
                                if (!filled[m]) continue;
                                r += atlas[m].r; g += atlas[m].g; b += atlas[m].b; n++;
                            }
                        if (n == 0) continue;
                        atlas[k] = new Color32((byte)(r / n), (byte)(g / n), (byte)(b / n), atlas[k].a);
                        next[k] = true;
                    }
                Array.Copy(next, filled, filled.Length);
            }
        }

        private static byte Gamma(byte linear) => (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.LinearToGammaSpace(linear / 255f) * 255f), 0, 255);

        private static void WritePng(string path, Color32[] pixels, int width, int height)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
            texture.SetPixels32(pixels);
            File.WriteAllBytes(path, texture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(texture);
        }

        // All prototypes' cached images in one flipbook, COLUMNS across, prototype 0 at the top left (the texture array
        // importer numbers slices left to right, top to bottom).
        private static void WriteAtlas(List<string> protos, bool normal, string path)
        {
            var columns = Mathf.Min(COLUMNS, protos.Count);
            var rows = (protos.Count + columns - 1) / columns;
            var pixels = new Color32[columns * ATLAS * rows * ATLAS];
            var width = columns * ATLAS;
            var image = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                for (var p = 0; p < protos.Count; p++)
                {
                    if (!image.LoadImage(File.ReadAllBytes(ProtoImage(protos[p], normal))) || image.width != ATLAS || image.height != ATLAS) continue;
                    var source = image.GetPixels32();
                    int x0 = p % columns * ATLAS, y0 = (rows - 1 - p / columns) * ATLAS;
                    for (var y = 0; y < ATLAS; y++) Array.Copy(source, y * ATLAS, pixels, (y0 + y) * width + x0, ATLAS);
                }
                WritePng(path, pixels, width, rows * ATLAS);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(image);
            }
        }

        private static void ImportAtlas(string path, bool albedo, int protos)
        {
            if (!(AssetImporter.GetAtPath(path) is TextureImporter importer)) return;
            var columns = Mathf.Min(COLUMNS, protos);
            var settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);
            settings.textureShape = TextureImporterShape.Texture2DArray;
            settings.flipbookColumns = columns;
            settings.flipbookRows = (protos + columns - 1) / columns;
            settings.sRGBTexture = albedo;
            settings.mipmapEnabled = true;
            settings.mipMapsPreserveCoverage = albedo;
            settings.alphaTestReferenceValue = 0.5f;
            settings.alphaIsTransparency = false;
            settings.wrapMode = TextureWrapMode.Clamp;
            settings.filterMode = FilterMode.Trilinear;
            settings.npotScale = TextureImporterNPOTScale.None;
            importer.SetTextureSettings(settings);
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.maxTextureSize = 16384;
            importer.SaveAndReimport();
        }

        // Header: TILE_MAGIC, VERSION, tx, ty, count (ints); then per object ushort x, z (tile-local metres x 64),
        // prototype, scale (x 4096). Little endian.
        private static void WriteTile(int tx, int ty, List<(ushort, ushort, ushort, ushort)> records)
        {
            var bytes = new byte[HEADER_BYTES + records.Count * 8];
            Buffer.BlockCopy(new[] { TILE_MAGIC, VERSION, tx, ty, records.Count }, 0, bytes, 0, HEADER_BYTES);
            var at = HEADER_BYTES;
            foreach (var (x, z, proto, scale) in records)
            {
                BitConverter.TryWriteBytes(new Span<byte>(bytes, at, 2), x);
                BitConverter.TryWriteBytes(new Span<byte>(bytes, at + 2, 2), z);
                BitConverter.TryWriteBytes(new Span<byte>(bytes, at + 4, 2), proto);
                BitConverter.TryWriteBytes(new Span<byte>(bytes, at + 6, 2), scale);
                at += 8;
            }
            File.WriteAllBytes(TilePath(tx, ty), bytes);
        }

        // INDEX_MAGIC, VERSION, prototype count (ints); per prototype radius, centre x, y, z (floats); tile count; per
        // tile x, y, object count (ints).
        private static void WriteIndex(List<string> protos, Dictionary<string, ProtoRecord> records, Dictionary<(int, int), List<(ushort, ushort, ushort, ushort)>> tiles)
        {
            using var writer = new BinaryWriter(new FileStream(INDEX_PATH, FileMode.Create, FileAccess.Write));
            writer.Write(INDEX_MAGIC);
            writer.Write(VERSION);
            writer.Write(protos.Count);
            foreach (var guid in protos)
            {
                var record = records[guid];
                writer.Write(record.radius);
                writer.Write(record.centre.x);
                writer.Write(record.centre.y);
                writer.Write(record.centre.z);
            }
            writer.Write(tiles.Count);
            foreach (var (tile, list) in tiles)
            {
                writer.Write(tile.Item1);
                writer.Write(tile.Item2);
                writer.Write(list.Count);
            }
        }

        private static bool EnsureMaterial()
        {
            var shader = Shader.Find(SHADER_NAME);
            if (shader == null) return false;
            var material = AssetDatabase.LoadAssetAtPath<Material>(MATERIAL_PATH);
            if (material == null)
            {
                material = new Material(shader) { name = "FarObjects", enableInstancing = false };
                AssetDatabase.CreateAsset(material, MATERIAL_PATH);
            }
            material.SetTexture("_FarObjectAlbedo", AssetDatabase.LoadAssetAtPath<Texture2DArray>(ALBEDO_PATH));
            material.SetTexture("_FarObjectNormal", AssetDatabase.LoadAssetAtPath<Texture2DArray>(NORMAL_PATH));
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssets();
            return true;
        }

        // Adds the index, material and tiles to World_Far (made by the far heights bake), tiles packed 8 x 8 a bundle.
        private static int Register(IEnumerable<(int, int)> tiles)
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings
                ?? throw new InvalidOperationException("The Addressables settings are not set up.");
            var group = settings.FindGroup(FarTerrainBake.GROUP)
                ?? throw new InvalidOperationException($"Bake the far heights first: the Addressables group '{FarTerrainBake.GROUP}' does not exist.");
            var count = 0;
            void Add(string path, string address, string label)
            {
                var guid = AssetDatabase.AssetPathToGUID(path);
                if (string.IsNullOrEmpty(guid)) return;
                var entry = settings.CreateOrMoveEntry(guid, group, false, false);
                entry.SetAddress(address, false);
                entry.labels.Clear();
                settings.AddLabel(label, false);
                entry.SetLabel(label, true, false, false);
                count++;
            }
            Add(INDEX_PATH, INDEX_ADDRESS, "FarObjectsIndex");
            Add(MATERIAL_PATH, MATERIAL_ADDRESS, "FarObjectsIndex");
            foreach (var (x, y) in tiles)
                Add(TilePath(x, y), string.Format(TILE_ADDRESS, x, y), $"FarObjects_{Mathf.FloorToInt(x / 8f)}_{Mathf.FloorToInt(y / 8f)}");
            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, true);
            AssetDatabase.SaveAssets();
            return count;
        }
    }
}
