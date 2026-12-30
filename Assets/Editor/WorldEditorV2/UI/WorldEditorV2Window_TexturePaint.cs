using System;
using System.IO;
using System.Runtime.InteropServices;
using Game.Client.Rendering;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private const string PAINT_SHADER_PATH = "Assets/Shaders/WorldEditorV2TerrainPaintPreview.compute";
        private const int PAINT_AREA_TILES = 32, PAINT_PIXELS = 1024, PAINT_CLOSEUP_PIXELS = 256, PAINT_SAMPLE_FLOATS = 20;
        private const double PAINT_AREA_METRES = PAINT_AREA_TILES * (double)TerrainRuleBake.TILE_METRES;   // 8192
        private const double PAINT_DEBOUNCE_SECONDS = 0.2d;
        private static readonly string[] PAINT_MODES = { "Slots", "Materials" };
        private static readonly Color32[] PAINT_SLOT_COLOURS =
        {
            new Color32(120, 120, 125, 255), new Color32(160, 150, 135, 255), new Color32(90, 160, 70, 255),
            new Color32(130, 95, 60, 255), new Color32(50, 95, 45, 255), new Color32(225, 205, 140, 255),
            new Color32(150, 150, 150, 255), new Color32(70, 55, 40, 255), new Color32(245, 248, 255, 255),
            new Color32(170, 215, 240, 255)
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct PaintIDTexel { public uint X, Y; }

        private TerrainRuleData _paintData;
        private TerrainMaterialPalette _paintPalette;
        private ComputeShader _paintShader;
        private ComputeBuffer _paintTileIndex, _paintTileFields, _paintTileIDs, _paintHeights, _paintColours,
            _paintTileSizes, _paintRegionTable, _paintRockTable, _paintSampleBuffer;
        private RenderTexture _paintPreview, _paintCloseup;
        private bool _paintArea, _paintDirty, _paintTickHooked, _paintCloseupShown, _paintHasSample;
        private int _paintTileX0, _paintTileZ0, _paintTilesX, _paintTilesZ, _paintMode, _paintDataStamp = -1;
        private int _paintCloseupTileX, _paintCloseupTileZ;
        private double _paintDirtyAt, _paintSampleX, _paintSampleZ;
        private string _paintPaletteHash;
        private readonly float[] _paintSample = new float[PAINT_SAMPLE_FLOATS];
        private bool _paintFoldRock = true, _paintFoldSoil, _paintFoldSnow, _paintFoldVariety;

        private static string PaintSlotName(int slot)
            => slot < TerrainTextureDocument.ROCK_SURFACES
                ? TerrainTextureDocument.ROCK_SURFACE_NAMES[slot]
                : TerrainTextureDocument.GROUND_COVER_NAMES[slot - TerrainTextureDocument.ROCK_SURFACES];

        private static void ReleasePaintBuffer(ref ComputeBuffer buffer)
        {
            buffer?.Release();
            buffer = null;
        }

        private static void ReleasePaintTarget(ref RenderTexture target)
        {
            if (target == null) return;
            target.Release();
            DestroyImmediate(target);
            target = null;
        }

        private void ReleaseTexturePaintBuffers()
        {
            ReleasePaintBuffer(ref _paintTileIndex); ReleasePaintBuffer(ref _paintTileFields); ReleasePaintBuffer(ref _paintTileIDs);
            ReleasePaintBuffer(ref _paintHeights); ReleasePaintBuffer(ref _paintColours); ReleasePaintBuffer(ref _paintTileSizes);
            ReleasePaintBuffer(ref _paintRegionTable); ReleasePaintBuffer(ref _paintRockTable); ReleasePaintBuffer(ref _paintSampleBuffer);
        }

        // Releases every GPU object and drops the loaded data; called when the page closes, the window closes or the inputs change.
        private void ReleaseTexturePaint()
        {
            ReleaseTexturePaintBuffers();
            ReleasePaintTarget(ref _paintPreview);
            ReleasePaintTarget(ref _paintCloseup);
            _paintData = null; _paintPalette = null; _paintShader = null; _paintPaletteHash = null;
            _paintArea = _paintDirty = _paintCloseupShown = _paintHasSample = false;
            _paintDataStamp = -1;
            if (_paintTickHooked)
            {
                EditorApplication.update -= TexturePaintTick;
                _paintTickHooked = false;
            }
        }

        private void PaintMarkDirty(double at)
        {
            _paintDirty = true;
            _paintDirtyAt = at;
        }

        private double PaintAreaX => _worldEden.Grid.MinX + _paintTileX0 * (double)TerrainRuleBake.TILE_METRES;
        private double PaintAreaZ => _worldEden.Grid.MinZ + _paintTileZ0 * (double)TerrainRuleBake.TILE_METRES;

        // Redraws the preview once the inputs have been still for 0.2 s; also releases everything when the page is left.
        private void TexturePaintTick()
        {
            if (!TextureStage || _textureMapPage != 2 || _textureDocument == null || _worldEden == null)
            {
                ReleaseTexturePaint();
                return;
            }
            if (!_paintDirty || _paintData == null || !_paintArea
                || EditorApplication.timeSinceStartup - _paintDirtyAt < PAINT_DEBOUNCE_SECONDS) return;
            _paintDirty = false;
            try { RenderTexturePaint(); _textureError = null; }
            catch (Exception exception) { _textureError = exception.Message; }
            Repaint();
        }

        // ---- map ----

        private void TexturePaintClick(double x, double z)
        {
            if (_paintData == null || _paintPalette == null || _worldEden == null) return;
            try
            {
                var inside = _paintArea
                    && x >= PaintAreaX && x < PaintAreaX + _paintTilesX * (double)TerrainRuleBake.TILE_METRES
                    && z >= PaintAreaZ && z < PaintAreaZ + _paintTilesZ * (double)TerrainRuleBake.TILE_METRES;
                if (inside) TexturePaintSample(x, z);
                else SetTexturePaintArea(x, z);
                _textureError = null;
            }
            catch (Exception exception) { _textureError = exception.Message; }
            Repaint();
        }

        // 8192 m square centred on the click, snapped to whole tiles and clamped to the world.
        private void SetTexturePaintArea(double x, double z)
        {
            var grid = _worldEden.Grid;
            var tile = (double)TerrainRuleBake.TILE_METRES;
            _paintTileX0 = Math.Clamp((int)Math.Floor((x - grid.MinX) / tile) - PAINT_AREA_TILES / 2, 0, Math.Max(0, _paintData.TilesX - PAINT_AREA_TILES));
            _paintTileZ0 = Math.Clamp((int)Math.Floor((z - grid.MinZ) / tile) - PAINT_AREA_TILES / 2, 0, Math.Max(0, _paintData.TilesZ - PAINT_AREA_TILES));
            _paintTilesX = Math.Min(PAINT_AREA_TILES, _paintData.TilesX - _paintTileX0);
            _paintTilesZ = Math.Min(PAINT_AREA_TILES, _paintData.TilesZ - _paintTileZ0);
            _paintArea = true;
            _paintHasSample = false;
            _paintCloseupShown = false;
            ReleasePaintTarget(ref _paintCloseup);
            ReleaseTexturePaintBuffers();
            PaintMarkDirty(0d);
        }

        private void DrawTexturePaintOverlay(Func<double, double, Vector2> toGUI)
        {
            if (!_paintArea || _worldEden == null) return;
            double x0 = PaintAreaX, z0 = PaintAreaZ;
            var topLeft = toGUI(x0, z0 + PAINT_AREA_METRES);
            var bottomRight = toGUI(x0 + PAINT_AREA_METRES, z0);
            if (!float.IsFinite(topLeft.x) || !float.IsFinite(topLeft.y) || !float.IsFinite(bottomRight.x) || !float.IsFinite(bottomRight.y)) return;
            var rect = Rect.MinMaxRect(topLeft.x, topLeft.y, bottomRight.x, bottomRight.y);
            if (_showTextureOverlay && _paintPreview != null) GUI.DrawTexture(rect, _paintPreview, ScaleMode.StretchToFill, true);
            Handles.DrawSolidRectangleWithOutline(rect, Color.clear, Color.white);
            if (!_paintHasSample) return;
            var point = toGUI(_paintSampleX, _paintSampleZ);
            if (float.IsFinite(point.x) && float.IsFinite(point.y))
                using (new Handles.DrawingScope(Color.white)) Handles.DrawWireDisc(point, Vector3.forward, 6f);
        }

        // ---- GPU ----

        private static RenderTexture CreatePaintTarget(int size)
        {
            var target = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32)
            { enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            target.Create();
            return target;
        }

        // Fills the buffers for the chosen area: its tiles, eroded heights plus one sample of margin, the tables and the palette.
        private void EnsurePaintBuffers()
        {
            if (_paintHeights != null) return;
            if (_paintShader == null) _paintShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(PAINT_SHADER_PATH);
            var shader = _paintShader;
            if (shader == null) throw new InvalidOperationException("The terrain paint preview shader is missing.");
            try { BuildPaintBuffers(shader); }
            catch { ReleaseTexturePaintBuffers(); throw; }
        }

        private void BuildPaintBuffers(ComputeShader shader)
        {
            var data = _paintData;
            var palette = _paintPalette;
            var grid = _worldEden.Grid;
            var side = data.FieldSide;
            var texels = side * side;
            const int idTexels = TerrainRuleBake.ID_SIDE * TerrainRuleBake.ID_SIDE;

            var index = new int[data.TilesX * data.TilesZ];
            Array.Fill(index, -1);
            var fieldBytes = new byte[texels * 4];
            var idShorts = new ushort[idTexels * 4];
            var fieldWords = new uint[_paintTilesX * _paintTilesZ * texels];
            var idWords = new PaintIDTexel[_paintTilesX * _paintTilesZ * idTexels];
            var loaded = 0;
            for (var tz = 0; tz < _paintTilesZ; tz++)
                for (var tx = 0; tx < _paintTilesX; tx++)
                {
                    int worldTileX = _paintTileX0 + tx, worldTileZ = _paintTileZ0 + tz;
                    if (!data.TryReadTile(worldTileX, worldTileZ, fieldBytes, idShorts)) continue;
                    index[worldTileZ * data.TilesX + worldTileX] = loaded;
                    Buffer.BlockCopy(fieldBytes, 0, fieldWords, loaded * texels * 4, fieldBytes.Length);
                    for (var t = 0; t < idTexels; t++)
                        idWords[loaded * idTexels + t] = new PaintIDTexel
                        {
                            X = idShorts[4 * t] | (uint)idShorts[4 * t + 1] << 16,
                            Y = idShorts[4 * t + 2] | (uint)idShorts[4 * t + 3] << 16
                        };
                    loaded++;
                }

            var spacing = grid.Spacing;
            double areaX = PaintAreaX, areaZ = PaintAreaZ;
            var sx0 = Math.Max(0, (int)Math.Floor((areaX - grid.MinX) / spacing) - 1);
            var sz0 = Math.Max(0, (int)Math.Floor((areaZ - grid.MinZ) / spacing) - 1);
            var sx1 = Math.Min(grid.Width - 1, (int)Math.Ceiling((areaX + _paintTilesX * (double)TerrainRuleBake.TILE_METRES - grid.MinX) / spacing) + 1);
            var sz1 = Math.Min(grid.Depth - 1, (int)Math.Ceiling((areaZ + _paintTilesZ * (double)TerrainRuleBake.TILE_METRES - grid.MinZ) / spacing) + 1);
            int width = sx1 - sx0 + 1, depth = sz1 - sz0 + 1;
            var heights = new float[width * depth];
            var rows = Math.Max(1, ResampledHeightfields.MAX_READ_SAMPLES / width);
            var chunk = new float[width * rows];
            var chunkTypes = new byte[width * rows];
            var scratch = new byte[ResampledHeightfields.BLOCK_SIZE * 4];
            for (var z = sz0; z <= sz1; z += rows)
            {
                var count = Math.Min(rows, sz1 - z + 1);
                grid.ReadRegionInto(sx0, z, width, count, chunk, chunkTypes, scratch);
                Buffer.BlockCopy(chunk, 0, heights, (z - sz0) * width * 4, width * count * 4);
            }

            var materials = Math.Max(1, palette.MaterialCount);
            var sizes = new float[materials];
            for (var i = 0; i < palette.MaterialCount; i++) sizes[i] = palette.GetProperties(i).TileSize;

            _paintTileIndex = new ComputeBuffer(index.Length, sizeof(int));
            _paintTileIndex.SetData(index);
            _paintTileFields = new ComputeBuffer(Math.Max(1, loaded) * texels, sizeof(uint));
            if (loaded > 0) _paintTileFields.SetData(fieldWords, 0, 0, loaded * texels);
            _paintTileIDs = new ComputeBuffer(Math.Max(1, loaded) * idTexels, Marshal.SizeOf<PaintIDTexel>());
            if (loaded > 0) _paintTileIDs.SetData(idWords, 0, 0, loaded * idTexels);
            _paintHeights = new ComputeBuffer(heights.Length, sizeof(float));
            _paintHeights.SetData(heights);
            _paintColours = new ComputeBuffer(materials, 4 * sizeof(float));
            _paintTileSizes = new ComputeBuffer(materials, sizeof(float));
            _paintTileSizes.SetData(sizes);
            _paintRegionTable = new ComputeBuffer(data.RegionTable.Length, sizeof(uint));
            _paintRegionTable.SetData(data.RegionTable);
            _paintRockTable = new ComputeBuffer(data.RockTable.Length, sizeof(uint));
            _paintRockTable.SetData(data.RockTable);
            _paintSampleBuffer = new ComputeBuffer(PAINT_SAMPLE_FLOATS, sizeof(float));

            shader.SetVector("_World", new Vector4((float)grid.MinX, (float)grid.MinZ, spacing, side));
            shader.SetInts("_Tiles", data.TilesX, data.TilesZ, 0, 0);
            shader.SetInts("_HeightRect", sx0, sz0, width, depth);
            foreach (var kernel in new[] { shader.FindKernel("Preview"), shader.FindKernel("Sample") })
            {
                shader.SetBuffer(kernel, "_TileIndex", _paintTileIndex);
                shader.SetBuffer(kernel, "_TileFields", _paintTileFields);
                shader.SetBuffer(kernel, "_TileIDs", _paintTileIDs);
                shader.SetBuffer(kernel, "_Heights", _paintHeights);
                shader.SetBuffer(kernel, "_MaterialColours", _paintColours);
                shader.SetBuffer(kernel, "_MaterialTileSize", _paintTileSizes);
                shader.SetBuffer(kernel, "_NATerrainRegionTable", _paintRegionTable);
                shader.SetBuffer(kernel, "_NATerrainRockTable", _paintRockTable);
                shader.SetTexture(kernel, "_AlbedoHeight", palette.AlbedoHeight);
            }

            var average = shader.FindKernel("AverageColours");
            shader.SetTexture(average, "_AlbedoHeight", palette.AlbedoHeight);
            shader.SetBuffer(average, "_MaterialColoursOut", _paintColours);
            shader.SetInt("_MaterialCount", palette.MaterialCount);
            shader.Dispatch(average, (palette.MaterialCount + 63) / 64, 1, 1);
        }

        // PaintRules packed as in TerrainRules.hlsl.
        private void SetPaintRuleUniforms(ComputeShader shader)
        {
            var r = _textureDocument.Rules;
            shader.SetVector("_NATerrainRules0", new Vector4(r.RockSlopeStart, r.RockSlopeFull, r.RidgeRockSlopeStart, r.ScreeSlopeMin));
            shader.SetVector("_NATerrainRules1", new Vector4(r.ScreeSlopeMax, r.ScreeDepositMetres, r.DirtSlopeStart, r.DirtSlopeFull));
            shader.SetVector("_NATerrainRules2", new Vector4(r.DirtErodedMetres, r.MudSlopeMax, r.MudFlowKm2, r.GravelFlowKm2));
            shader.SetVector("_NATerrainRules3", new Vector4(r.GravelSlopeMin, r.ShoreMetres, r.BarDepositMetres, r.SnowLineMetres));
            shader.SetVector("_NATerrainRules4", new Vector4(r.SnowTemperatureC, r.VariantPatchMetres, r.RegionBorderMetres, 0f));
        }

        private void DispatchPaintPreview(RenderTexture target, int mode, double x0, double z0, double metresPerPixel)
        {
            var shader = _paintShader;
            var kernel = shader.FindKernel("Preview");
            SetPaintRuleUniforms(shader);
            shader.SetInt("_Mode", mode);
            shader.SetVector("_Rect", new Vector4((float)x0, (float)z0, (float)metresPerPixel, 0f));
            shader.SetTexture(kernel, "_Output", target);
            shader.Dispatch(kernel, target.width / 8, target.height / 8, 1);
        }

        private void RenderTexturePaint()
        {
            EnsurePaintBuffers();
            if (_paintPreview == null) _paintPreview = CreatePaintTarget(PAINT_PIXELS);
            DispatchPaintPreview(_paintPreview, _paintMode, PaintAreaX, PaintAreaZ, PAINT_AREA_METRES / PAINT_PIXELS);
            if (!_paintCloseupShown) return;
            if (_paintCloseup == null) _paintCloseup = CreatePaintTarget(PAINT_CLOSEUP_PIXELS);
            var grid = _worldEden.Grid;
            DispatchPaintPreview(_paintCloseup, 2, grid.MinX + _paintCloseupTileX * (double)TerrainRuleBake.TILE_METRES,
                grid.MinZ + _paintCloseupTileZ * (double)TerrainRuleBake.TILE_METRES, 1d);
        }

        // Evaluates the rules at the clicked point with a 1 m pixel centred on it.
        private void TexturePaintSample(double x, double z)
        {
            EnsurePaintBuffers();
            var shader = _paintShader;
            var kernel = shader.FindKernel("Sample");
            SetPaintRuleUniforms(shader);
            shader.SetVector("_Rect", new Vector4((float)(x - 0.5d), (float)(z - 0.5d), 1f, 0f));
            shader.SetInts("_SamplePixel", 0, 0, 0, 0);
            shader.SetBuffer(kernel, "_SampleOut", _paintSampleBuffer);
            shader.Dispatch(kernel, 1, 1, 1);
            _paintSampleBuffer.GetData(_paintSample);
            _paintHasSample = _paintSample[14] + _paintSample[15] + _paintSample[16] > 0f;   // all zero: no tile or water
            if (!_paintHasSample)
            {
                _textureStatus = "There is no land at that point.";
                return;
            }
            _paintSampleX = x;
            _paintSampleZ = z;
            if (!_paintCloseupShown) return;
            SetPaintCloseupTile();
            PaintMarkDirty(0d);
        }

        private void SetPaintCloseupTile()
        {
            var grid = _worldEden.Grid;
            _paintCloseupTileX = (int)Math.Floor((_paintSampleX - grid.MinX) / TerrainRuleBake.TILE_METRES);
            _paintCloseupTileZ = (int)Math.Floor((_paintSampleZ - grid.MinZ) / TerrainRuleBake.TILE_METRES);
        }

        // ---- page ----

        private void DrawTexturePaintPage()
        {
            var document = _textureDocument;
            EnsureRuleStatus(document);
            var missing = RuleInputsMissing(document);
            if (missing != null) { ReleaseTexturePaint(); HydrologyCaption(missing); return; }
            if (_ruleError != null) { ReleaseTexturePaint(); EditorGUILayout.HelpBox(_ruleError, MessageType.Error); return; }
            var palette = AssetDatabase.LoadAssetAtPath<TerrainMaterialPalette>(TerrainMaterialArrayBuilder.PalettePath(document.SourceKey));
            string blocked = null;
            if (_ruleStatus == "Not baked") blocked = "Bake rule inputs in Diagnostics first.";
            else if (_ruleStatus == "Inputs out of date") blocked = "Rule inputs are out of date. Bake them in Diagnostics.";
            else if (palette == null || palette.AlbedoHeight == null) blocked = "Build material arrays in Diagnostics first.";
            if (blocked != null) { ReleaseTexturePaint(); HydrologyCaption(blocked); return; }
            if (_ruleStatus == "Tables out of date")
                HydrologyCaption("Slot changes since the last bake are not shown. Bake rule inputs to see them.");

            if (_paintData == null || _paintDataStamp != _ruleStamp || _paintPaletteHash != palette.ContentHash)
            {
                ReleaseTexturePaintBuffers();   // the inputs changed
                try { _paintData = TerrainRuleBake.Open(document.SourceKey); }
                catch (Exception exception)
                {
                    _paintData = null;
                    EditorGUILayout.HelpBox(exception.Message, MessageType.Error);
                    return;
                }
                _paintDataStamp = _ruleStamp;
                _paintPaletteHash = palette.ContentHash;
                if (_paintArea) PaintMarkDirty(0d);
            }
            _paintPalette = palette;
            if (!_paintTickHooked)
            {
                EditorApplication.update += TexturePaintTick;
                _paintTickHooked = true;
            }

            DrawPaintRules(document);
            DrawPaintPreviewSection();
            DrawPaintSampleSection(document);
            DrawPaintCloseupSection();
        }

        private bool PaintRuleSlider(float[] values, int index, string label, float min, float max)
        {
            var next = TextureSetting(label, null, values[index], min, max);
            if (next == values[index]) return false;
            values[index] = next;
            return true;
        }

        private void DrawPaintRules(TerrainTextureDocument document)
        {
            DrawInspectorHeading("1. Rules");
            var v = document.Rules.ToArray();
            var changed = false;
            if (InspectorFoldout(ref _paintFoldRock, "Rock and scree"))
            {
                changed |= PaintRuleSlider(v, 0, "Rock slope start (°)", 0f, 90f);
                changed |= PaintRuleSlider(v, 1, "Rock slope full (°)", 0f, 90f);
                changed |= PaintRuleSlider(v, 2, "Ridge rock slope start (°)", 0f, 90f);
                changed |= PaintRuleSlider(v, 3, "Scree slope min (°)", 0f, 90f);
                changed |= PaintRuleSlider(v, 4, "Scree slope max (°)", 0f, 90f);
                changed |= PaintRuleSlider(v, 5, "Scree deposit (m)", 0f, 4f);
            }
            if (InspectorFoldout(ref _paintFoldSoil, "Soil"))
            {
                changed |= PaintRuleSlider(v, 6, "Dirt slope start (°)", 0f, 90f);
                changed |= PaintRuleSlider(v, 7, "Dirt slope full (°)", 0f, 90f);
                changed |= PaintRuleSlider(v, 8, "Dirt eroded (m)", 0f, 4f);
                changed |= PaintRuleSlider(v, 9, "Mud slope max (°)", 0f, 30f);
                changed |= PaintRuleSlider(v, 10, "Mud flow (km²)", 0.001f, 100f);
                changed |= PaintRuleSlider(v, 11, "Gravel flow (km²)", 0.001f, 100f);
                changed |= PaintRuleSlider(v, 12, "Gravel slope min (°)", 0f, 30f);
                changed |= PaintRuleSlider(v, 13, "Shore (m)", 0f, 255f);
                changed |= PaintRuleSlider(v, 14, "Bar deposit (m)", 0f, 4f);
            }
            if (InspectorFoldout(ref _paintFoldSnow, "Snow and ice"))
            {
                changed |= PaintRuleSlider(v, 15, "Snow line (m)", -500f, 9000f);
                changed |= PaintRuleSlider(v, 16, "Snow temperature (°C)", -40f, 20f);
            }
            if (InspectorFoldout(ref _paintFoldVariety, "Variety"))
            {
                changed |= PaintRuleSlider(v, 17, "Variant patch size (m)", 4f, 400f);
                changed |= PaintRuleSlider(v, 18, "Region border (m)", 0f, 256f);
            }
            if (changed) document.SetRules(new TerrainTextureDocument.PaintRules(v));
            if (HydrologyButton("Defaults") && document.SetRules(TerrainTextureDocument.PaintRules.Default)) changed = true;
            if (changed) PaintMarkDirty(EditorApplication.timeSinceStartup);
        }

        private void DrawPaintPreviewSection()
        {
            DrawInspectorHeading("2. Preview");
            if (!_paintArea)
            {
                HydrologyCaption("Click the map to choose the area to preview.");
                return;
            }
            var half = TerrainRuleBake.TILE_METRES / 2d;
            DrawInspectorMetric("Area", $"{(PaintAreaX + _paintTilesX * half) / 1000d:N1}, {(PaintAreaZ + _paintTilesZ * half) / 1000d:N1} km");
            var mode = GUILayout.Toolbar(_paintMode, PAINT_MODES, GUILayout.Width(_inspectorContentWidth));
            if (mode != _paintMode)
            {
                _paintMode = mode;
                PaintMarkDirty(EditorApplication.timeSinceStartup);
            }
            if (_paintMode != 0) return;
            for (var slot = 0; slot < PAINT_SLOT_COLOURS.Length; slot++)
            {
                EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth));
                EditorGUI.DrawRect(GUILayoutUtility.GetRect(14f, 14f, GUILayout.Width(14f)), PAINT_SLOT_COLOURS[slot]);
                GUILayout.Label(PaintSlotName(slot), GUILayout.Width(Mathf.Max(40f, _inspectorContentWidth - 20f)));
                EditorGUILayout.EndHorizontal();
            }
        }

        private void DrawPaintSampleSection(TerrainTextureDocument document)
        {
            DrawInspectorHeading("3. Sample");
            if (!_paintHasSample)
            {
                HydrologyCaption("Click inside the preview to sample a point.");
                return;
            }
            DrawInspectorMetric("Slope", $"{_paintSample[17]:N1}°");
            var region = (ushort)_paintSample[18];
            DrawInspectorMetric("Region", region == 0 ? "None"
                : $"{AppliedEnvironment.BiomeName(document.Regions.GetRegion(region).BiomeID)} #{region}");
            var entry = (int)_paintSample[19];
            if (entry == 0) DrawInspectorMetric("Rock", "None");
            else
            {
                var (province, rock) = _paintData.RockEntries[entry - 1];
                DrawInspectorMetric("Rock", province < 0 ? $"{rock} (rock default)" : $"{rock} in province {province}");
            }
            for (var slot = 0; slot < PAINT_SLOT_COLOURS.Length; slot++)
            {
                var score = _paintSample[slot];
                if (score < 0.01f) continue;
                EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth));
                GUILayout.Label(PaintSlotName(slot), GUILayout.Width(Mathf.Max(40f, _inspectorContentWidth - 60f - 40f - 12f)));
                GUILayout.Label(score.ToString("0.00"), GUILayout.Width(36f));
                var bar = GUILayoutUtility.GetRect(60f, 12f, GUILayout.Width(60f));
                EditorGUI.DrawRect(bar, new Color(0.2f, 0.2f, 0.2f));
                EditorGUI.DrawRect(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(score), bar.height), PAINT_SLOT_COLOURS[slot]);
                EditorGUILayout.EndHorizontal();
            }
            for (var k = 0; k < 3; k++)
            {
                var weight = _paintSample[14 + k];
                if (weight <= 0f) continue;
                var id = (int)_paintSample[11 + k];
                DrawInspectorMetric(k == 0 ? "Materials" : "",
                    (id == 0xFFFF ? "Nothing assigned" : Path.GetFileNameWithoutExtension(
                        AssetDatabase.GUIDToAssetPath(_paintPalette.GetMaterialGuid(id)))) + $"  {weight * 100f:N0}%");
            }
        }

        private void DrawPaintCloseupSection()
        {
            DrawInspectorHeading("4. Tile close-up");
            using (new EditorGUI.DisabledScope(!_paintHasSample))
                if (HydrologyButton("Show the sampled tile at 1 m"))
                {
                    _paintCloseupShown = true;
                    SetPaintCloseupTile();
                    PaintMarkDirty(0d);
                }
            if (!_paintCloseupShown) return;
            var size = _inspectorContentWidth;
            var rect = GUILayoutUtility.GetRect(size, size, GUILayout.Width(size), GUILayout.Height(size));
            if (Event.current.type == EventType.Repaint && _paintCloseup != null)
                GUI.DrawTexture(rect, _paintCloseup, ScaleMode.StretchToFill, false);
            HydrologyCaption($"Tile {_paintCloseupTileX}, {_paintCloseupTileZ}. Albedo only, no lighting.");
            if (!HydrologyButton("Close")) return;
            _paintCloseupShown = false;
            ReleasePaintTarget(ref _paintCloseup);
        }
    }
}
