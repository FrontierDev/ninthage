using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] TEXTURE_PAGES = { "Geology", "Biomes", "Texture sets" };
        private TerrainTextureDocument _textureDocument;
        private string _textureError, _textureStatus;
        private bool _textureBlocked, _textureSaved, _showTextureOverlay = true;
        private int _textureSavedVersion, _texturePage, _textureProvince = -1;
        private byte _textureSet;              // selected set on the Texture sets page
        private int _textureMapPage = 0;       // last map view: 0 Geology, 1 Biomes (Texture sets keeps it)
        private Texture2D _textureOverlay;
        private Vector2 _textureSetScroll;
        private static readonly string[] TEXTURE_BIOME_COLOURS = { "Biome", "Region", "Texture set" };
        private ushort _textureRegion, _textureBiome;
        private int _textureBiomeColour;
        private BiomeRegionBuilder.Settings _textureRegionSettings = BiomeRegionBuilder.Settings.Default;
        private bool _showTextureRegionSettings;
        private Vector2 _textureRegionScroll;
        private int _textureOverlayVersion;
        private BiomeRegionGrid _textureBiomeCountGrid, _textureBiomeListGrid;
        private ushort _textureBiomeListBiome;
        private readonly Dictionary<ushort, int> _textureBiomeCounts = new();
        private readonly List<ushort> _textureBiomeList = new();
        private GUIStyle _textureRegionLabel;

        private bool TextureStage => _selectedStage == PipelineStage.Texturing;
        private bool TextureDirty => _textureDocument != null && _textureDocument.Version != _textureSavedVersion;
        private bool TextureRegionsStale => _textureDocument?.Regions != null
            && _textureDocument.RegionEnvironmentHash != AppliedEnvironmentKey;
        private bool TextureClickReady => TextureStage && _inspectorTab == 0 && _textureDocument != null
            && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode;

        private void ReleaseTextures()
        {
            if (_textureOverlay != null) DestroyImmediate(_textureOverlay);
            _textureOverlay = null;
            _textureDocument = null;
            _textureError = _textureStatus = null;
            _textureBlocked = _textureSaved = false;
            _textureSavedVersion = 0;
            _textureProvince = -1;
            _textureSet = 0;
            _textureRegion = _textureBiome = 0;
        }

        private void OpenTextures()
        {
            ReleaseTextures();
            if (_provider == null) return;
            try
            {
                var key = AzgaarEnvironmentalFields.TerrainKey(_provider.SourcePath);
                var saved = TerrainTextureStore.Open(key);
                _textureSaved = saved != null;
                _textureDocument = saved ?? new TerrainTextureDocument(key);
                _textureSavedVersion = _textureDocument.Version;
            }
            catch (Exception exception)
            {
                _textureDocument = null;
                _textureBlocked = true;
                _textureError = exception.Message;
            }
            RefreshTextureOverlay();
        }

        private void SaveTextures()
        {
            if (_textureDocument == null || !TextureDirty) return;
            try
            {
                TerrainTextureStore.Save(_textureDocument);
                _textureSavedVersion = _textureDocument.Version;
                _textureSaved = true;
                _textureError = null;
                _textureStatus = "Saved texture assignments.";
            }
            catch (Exception exception) { _textureError = exception.Message; }
        }

        private static TerrainLayer LoadLayer(string guid)
            => guid.Length == 0 ? null : AssetDatabase.LoadAssetAtPath<TerrainLayer>(AssetDatabase.GUIDToAssetPath(guid));

        private static string LayerGuid(TerrainLayer layer)
            => layer == null ? "" : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(layer));

        private void RefreshTextureOverlay()
        {
            if (_textureOverlay != null) DestroyImmediate(_textureOverlay);
            _textureOverlay = null;
            _textureOverlayVersion = _textureDocument?.Version ?? 0;
            if (_textureMapPage == 1)
            {
                RefreshRegionOverlay();
                return;
            }
            if (_textureMapPage != 0 || !GeologySaved) return;
            var grid = _geologyApplied.Regions;
            var width = grid.Width;
            var depth = grid.Depth;
            var pixels = new Color32[width * depth];
            for (var z = 0; z < depth; z++)
                for (var x = 0; x < width; x++)
                {
                    var id = grid.IDAt(x, z);
                    var colour = GeologyPreview.Category(id);
                    var edge = x > 0 && grid.IDAt(x - 1, z) != id || x < width - 1 && grid.IDAt(x + 1, z) != id
                        || z > 0 && grid.IDAt(x, z - 1) != id || z < depth - 1 && grid.IDAt(x, z + 1) != id;
                    if (edge)
                        colour = new Color32((byte)(colour.r * .45f), (byte)(colour.g * .45f), (byte)(colour.b * .45f), 255);
                    else colour.a = (byte)(_textureProvince >= 0 && id != _textureProvince ? 70 : 150);
                    pixels[z * width + x] = colour;
                }
            _textureOverlay = MakeTextureOverlay(width, depth, pixels);
        }

        private static Texture2D MakeTextureOverlay(int width, int depth, Color32[] pixels)
        {
            var texture = new Texture2D(width, depth, TextureFormat.RGBA32, false, true)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.SetPixels32(pixels);
            texture.Apply(false);
            return texture;
        }

        private void RefreshRegionOverlay()
        {
            var regions = _textureDocument?.Regions;
            if (regions == null || _textureBiomeColour == 0 && AppliedEnvironment == null) return;
            var document = _textureDocument;
            var colours = new Color32[regions.RegionCount + 1];
            for (ushort id = 1; id <= regions.RegionCount; id++)
            {
                if (_textureBiomeColour == 0) colours[id] = AppliedEnvironment.BiomeColour(regions.GetRegion(id).BiomeID);
                else if (_textureBiomeColour == 1) colours[id] = GeologyPreview.Category(id);
                else
                {
                    var set = document.EffectiveRegionSet(id, out _);
                    colours[id] = set == 0 ? new Color32(110, 110, 110, 255) : GeologyPreview.Category(set);
                }
            }
            var width = regions.Width;
            var depth = regions.Depth;
            var pixels = new Color32[width * depth];
            for (var z = 0; z < depth; z++)
                for (var x = 0; x < width; x++)
                {
                    var id = regions.IDAt(x, z);
                    if (id == 0) continue;
                    var colour = colours[id];
                    var edge = x > 0 && regions.IDAt(x - 1, z) != id || x < width - 1 && regions.IDAt(x + 1, z) != id
                        || z > 0 && regions.IDAt(x, z - 1) != id || z < depth - 1 && regions.IDAt(x, z + 1) != id;
                    if (edge)
                        colour = new Color32((byte)(colour.r * .45f), (byte)(colour.g * .45f), (byte)(colour.b * .45f), 255);
                    else colour.a = (byte)(_textureRegion != 0 && id != _textureRegion ? 70 : 150);
                    pixels[z * width + x] = colour;
                }
            _textureOverlay = MakeTextureOverlay(width, depth, pixels);
        }

        private void DrawTextureOverlay(Func<double, double, Vector2> toGUI)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (_textureMapPage == 1)
            {
                var regions = _textureDocument?.Regions;
                if (regions == null || _textureRegion == 0 || _textureRegion > regions.RegionCount || AppliedEnvironment == null) return;
                var region = regions.GetRegion(_textureRegion);
                var centre = toGUI(region.CentroidX, region.CentroidZ);
                if (!float.IsFinite(centre.x) || !float.IsFinite(centre.y)) return;
                _textureRegionLabel ??= new GUIStyle(EditorStyles.whiteBoldLabel) { alignment = TextAnchor.MiddleCenter };
                GUI.Label(new Rect(centre.x - 100f, centre.y - 10f, 200f, 20f),
                    AppliedEnvironment.BiomeName(region.BiomeID) + " #" + region.ID, _textureRegionLabel);
                return;
            }
            if (_textureMapPage != 0 || !GeologySaved
                || _textureProvince < 0 || _textureProvince >= _geologyApplied.ProvinceCount) return;
            var province = _geologyApplied.GetProvince(_textureProvince);
            var point = toGUI(province.X, province.Z);
            if (!float.IsFinite(point.x) || !float.IsFinite(point.y)) return;
            using (new Handles.DrawingScope(Color.white)) Handles.DrawWireDisc(point, Vector3.forward, 6f);
        }

        private void TextureMapClick(double x, double z, double metresPerPoint)
        {
            if (!TextureClickReady) return;
            if (_textureMapPage == 1)
            {
                var regions = _textureDocument.Regions;
                if (regions == null) return;
                _textureRegion = regions.RegionAt(x, z);
                if (_textureRegion != 0) _textureBiome = regions.GetRegion(_textureRegion).BiomeID;
                RefreshTextureOverlay();
                Repaint();
                return;
            }
            if (_textureMapPage != 0 || !GeologySaved) return;
            var geology = _geologyApplied;
            var selected = -1;
            if (geology.Contains(x, z))
            {
                var grid = geology.Regions;
                var gx = (int)Math.Clamp(Math.Floor((x - geology.MinX) / geology.Width * (grid.Width - 1) + .5d), 0d, grid.Width - 1d);
                var gz = (int)Math.Clamp(Math.Floor((z - geology.MinZ) / geology.Depth * (grid.Depth - 1) + .5d), 0d, grid.Depth - 1d);
                selected = grid.IDAt(gx, gz);
            }
            _textureProvince = selected;
            RefreshTextureOverlay();
            Repaint();
        }

        private void DrawTextureControls()
        {
            if (_textureBlocked)
            {
                HydrologyCaption("The saved texture file could not be opened. Saving is disabled.");
                if (HydrologyButton("Discard saved textures and start empty")
                    && EditorUtility.DisplayDialog("Discard saved textures",
                        "Discard the unreadable texture file and start with no texture sets?", "Discard", "Cancel"))
                {
                    var key = AzgaarEnvironmentalFields.TerrainKey(_provider.SourcePath);
                    ReleaseTextures();
                    _textureDocument = new TerrainTextureDocument(key);
                    _textureSavedVersion = _textureDocument.Version;
                    RefreshTextureOverlay();
                }
                return;
            }
            if (_textureDocument == null) return;
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (DrawTextureDocumentBar()) return;
                if (_textureMapPage == 1 && _textureBiomeColour == 2 && _textureDocument.Version != _textureOverlayVersion
                    && GUIUtility.hotControl == 0)
                    RefreshTextureOverlay();
                switch (_texturePage)
                {
                    case 0: DrawTextureGeologyPage(); break;
                    case 1: DrawTextureBiomePage(); break;
                    default: DrawTextureSetsPage(); break;
                }
            }
        }

        private bool DrawTextureDocumentBar()
        {
            const float button = 64f;
            var reverted = false;
            EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
            GUILayout.Label(TextureDirty ? "Unsaved changes" : _textureSaved ? "Saved" : "Not yet saved",
                GUILayout.Width(Mathf.Max(40f, _inspectorContentWidth - 2f * button - 8f)));
            using (new EditorGUI.DisabledScope(!TextureDirty))
            {
                if (GUILayout.Button("Save", EditorStyles.miniButton, GUILayout.Width(button))) SaveTextures();
                if (GUILayout.Button("Revert", EditorStyles.miniButton, GUILayout.Width(button))
                    && EditorUtility.DisplayDialog("Revert textures", "Discard unsaved texture changes?", "Revert", "Cancel"))
                {
                    OpenTextures();
                    reverted = true;
                }
            }
            EditorGUILayout.EndHorizontal();
            if (reverted) return true;

            _showTextureOverlay = EditorGUILayout.ToggleLeft("Overlay", _showTextureOverlay, GUILayout.Width(_inspectorContentWidth));
            if (!TextureDirty && !string.IsNullOrEmpty(_textureStatus)) HydrologyCaption(_textureStatus);
            return false;
        }

        private byte DrawTextureSetPopup(string label, byte current, string defaultLabel, float width = 0f)
        {
            var document = _textureDocument;
            var options = new string[document.Sets.Count + 1];
            options[0] = defaultLabel;
            var index = 0;
            for (var i = 0; i < document.Sets.Count; i++)
            {
                options[i + 1] = document.Sets[i].ID + ": " + document.Sets[i].Name;
                if (document.Sets[i].ID == current) index = i + 1;
            }
            var chosen = EditorGUILayout.Popup(label, index, options, GUILayout.Width(width > 0f ? width : _inspectorContentWidth));
            return chosen == 0 ? (byte)0 : document.Sets[chosen - 1].ID;
        }

        private void DrawTextureSetPreview(byte setID)
        {
            var set = setID == 0 ? null : _textureDocument.FindSet(setID);
            if (set == null)
            {
                HydrologyCaption("No texture set.");
                return;
            }
            EditorGUILayout.LabelField(set.Name, EditorStyles.boldLabel, GUILayout.Width(_inspectorContentWidth));
            foreach (var slot in set.Slots)
            {
                EditorGUILayout.LabelField(slot.Name, GUILayout.Width(_inspectorContentWidth));
                if (slot.LayerGuid.Length == 0)
                {
                    HydrologyCaption("Unassigned");
                    continue;
                }
                var layer = LoadLayer(slot.LayerGuid);
                if (layer == null)
                {
                    HydrologyCaption("Missing asset (" + slot.LayerGuid + ")");
                    continue;
                }
                EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth), GUILayout.ExpandWidth(false));
                DrawTextureThumbnail("Albedo", layer.diffuseTexture);
                DrawTextureThumbnail("Normal", layer.normalMapTexture);
                DrawTextureThumbnail("Mask", layer.maskMapTexture);
                EditorGUILayout.EndHorizontal();
                HydrologyCaption($"Tile {layer.tileSize.x:0.#} × {layer.tileSize.y:0.#} m · normal ×{layer.normalScale:0.##}"
                    + $" · metallic {layer.metallic:0.##} · smoothness {layer.smoothness:0.##}");
            }
        }

        private static void DrawTextureThumbnail(string label, Texture texture)
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(64f));
            var rect = GUILayoutUtility.GetRect(64f, 64f, GUILayout.Width(64f), GUILayout.Height(64f));
            if (texture != null) EditorGUI.DrawPreviewTexture(rect, texture);
            else
            {
                EditorGUI.DrawRect(rect, new Color(.3f, .3f, .3f));
                GUI.Label(rect, "—", EditorStyles.centeredGreyMiniLabel);
            }
            EditorGUILayout.LabelField(label, EditorStyles.miniLabel, GUILayout.Width(64f));
            EditorGUILayout.EndVertical();
        }

        private void DrawTextureSetsPage()
        {
            var document = _textureDocument;
            var width = _inspectorContentWidth;
            DrawInspectorHeading("1. Texture sets");
            var removeID = -1;
            var rows = document.Sets.Count;
            _textureSetScroll = EditorGUILayout.BeginScrollView(_textureSetScroll, GUILayout.Width(width),
                GUILayout.Height(Mathf.Min(220f, rows * 22f + 4f)));
            foreach (var set in document.Sets)
            {
                EditorGUILayout.BeginHorizontal();
                var name = EditorGUILayout.DelayedTextField(set.Name, GUILayout.Width(Mathf.Max(40f, width - 130f)));
                if (name != set.Name) document.RenameSet(set.ID, name);
                GUILayout.Label(set.Slots.Count + " slots", EditorStyles.miniLabel, GUILayout.Width(50f));
                var selected = GUILayout.Toggle(_textureSet == set.ID, "●", EditorStyles.miniButton, GUILayout.Width(22f));
                if (selected) _textureSet = set.ID;
                else if (_textureSet == set.ID) _textureSet = 0;
                if (GUILayout.Button("X", EditorStyles.miniButton, GUILayout.Width(22f))
                    && EditorUtility.DisplayDialog("Remove texture set",
                        "Remove the set and every assignment that uses it?", "Remove", "Cancel"))
                    removeID = set.ID;
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
            if (removeID >= 0)
            {
                document.RemoveSet((byte)removeID);
                if (_textureSet == removeID) _textureSet = 0;
            }
            if (HydrologyButton("Add set"))
            {
                var added = document.AddSet("Set " + (document.Sets.Count + 1));
                if (added == null) _textureError = "All 255 texture set IDs are in use.";
                else { _textureSet = added.ID; _textureError = null; }
            }

            var current = _textureSet == 0 ? null : document.FindSet(_textureSet);
            if (current != null)
            {
                DrawInspectorHeading("2. Slots of " + current.Name);
                var moveIndex = -1;
                var moveDelta = 0;
                var removeSlot = -1;
                var nameWidth = Mathf.Max(40f, width * .3f);
                var fieldWidth = Mathf.Max(40f, width - nameWidth - 3f * 22f - 12f);
                for (var i = 0; i < current.Slots.Count; i++)
                {
                    var slot = current.Slots[i];
                    EditorGUILayout.BeginHorizontal();
                    var slotName = EditorGUILayout.DelayedTextField(slot.Name, GUILayout.Width(nameWidth));
                    if (slotName != slot.Name) document.RenameSlot(current.ID, i, slotName);
                    EditorGUI.BeginChangeCheck();
                    var layer = EditorGUILayout.ObjectField(LoadLayer(slot.LayerGuid), typeof(TerrainLayer), false,
                        GUILayout.Width(fieldWidth)) as TerrainLayer;
                    if (EditorGUI.EndChangeCheck()) document.SetSlotLayer(current.ID, i, LayerGuid(layer));
                    if (GUILayout.Button("▲", EditorStyles.miniButton, GUILayout.Width(22f))) { moveIndex = i; moveDelta = -1; }
                    if (GUILayout.Button("▼", EditorStyles.miniButton, GUILayout.Width(22f))) { moveIndex = i; moveDelta = 1; }
                    if (GUILayout.Button("X", EditorStyles.miniButton, GUILayout.Width(22f))) removeSlot = i;
                    EditorGUILayout.EndHorizontal();
                }
                if (moveIndex >= 0) document.MoveSlot(current.ID, moveIndex, moveDelta);
                if (removeSlot >= 0) document.RemoveSlot(current.ID, removeSlot);
                using (new EditorGUI.DisabledScope(current.Slots.Count >= TerrainTextureDocument.MAX_SLOTS))
                    if (HydrologyButton("Add slot")) document.AddSlot(current.ID, "Slot " + (current.Slots.Count + 1));
                DrawTextureSetPreview(current.ID);
            }
            HydrologyCaption("A slot is one terrain layer: albedo (smoothness in alpha), normal and mask maps, tiling and surface values. "
                + "Name slots by use, such as Cliff, Scree, Grass, Dirt, Forest floor, Sand or Gravel.");
        }

        private void DrawTextureSwatchLabel(Color32 colour, string name)
        {
            EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth));
            var swatch = GUILayoutUtility.GetRect(12f, 12f, GUILayout.Width(12f), GUILayout.Height(12f));
            swatch.y += 3f;
            EditorGUI.DrawRect(swatch, colour);
            GUILayout.Label(name, GUILayout.Width(Mathf.Max(20f, _inspectorContentWidth - 18f)));
            EditorGUILayout.EndHorizontal();
        }

        private void DrawTextureGeologyPage()
        {
            if (!GeologySaved)
            {
                HydrologyCaption("Save geology first.");
                return;
            }
            var document = _textureDocument;
            var geology = _geologyApplied;
            if (_textureProvince >= geology.ProvinceCount) _textureProvince = -1;

            DrawInspectorHeading("1. Rocks");
            for (var i = 0; i < geology.RockCount; i++)
            {
                var rock = geology.GetRock(i);
                DrawTextureSwatchLabel(GeologyPreview.RockColour(rock), rock.Name);
                document.RockSets.TryGetValue(rock.Name, out var current);
                var chosen = DrawTextureSetPopup("", current, "None");
                if (chosen != current) document.SetRockSet(rock.Name, chosen);
            }

            DrawInspectorHeading("2. Selected province");
            if (document.ProvinceRockSets.Count > 0 && !string.Equals(document.ProvinceGeologyHash, _geologyHash, StringComparison.Ordinal))
            {
                HydrologyCaption("Province overrides were made for a different geology save and are ignored.");
                if (HydrologyButton("Clear province overrides")
                    && EditorUtility.DisplayDialog("Clear province overrides",
                        "Remove every province texture override?", "Clear", "Cancel"))
                    document.ClearProvinceOverrides();
            }
            if (_textureProvince < 0)
            {
                HydrologyCaption("Click a geological region on the map.");
                return;
            }
            var province = geology.GetProvince(_textureProvince);
            var formation = geology.GetFormation(province.FormationID);
            DrawInspectorMetric("Province", (_textureProvince + 1) + ": " + formation.Name);
            var seen = new HashSet<int>();
            for (var i = 0; i < formation.LayerCount; i++)
            {
                var rockID = formation.GetLayer(i).RockID;
                if (!seen.Add(rockID)) continue;
                var rock = geology.GetRock(rockID);
                DrawTextureSwatchLabel(GeologyPreview.RockColour(rock), rock.Name);
                var effective = document.EffectiveRockSet(_geologyHash, _textureProvince, rock.Name, out var overridden);
                document.RockSets.TryGetValue(rock.Name, out var rockDefault);
                var defaultName = rockDefault == 0 ? null : document.FindSet(rockDefault)?.Name;
                var chosen = DrawTextureSetPopup("", overridden ? effective : (byte)0, "Rock default (" + (defaultName ?? "none") + ")");
                if (chosen != (overridden ? effective : (byte)0))
                {
                    try { document.SetProvinceRockSet(_geologyHash, _textureProvince, rock.Name, chosen); }
                    catch (InvalidOperationException exception) { _textureError = exception.Message; }
                }
                if (overridden) HydrologyCaption("Override");
                DrawTextureSetPreview(effective);
            }
        }

        private void GenerateBiomeRegions()
        {
            if (AppliedEnvironment == null || !EdenCurrent || _textureDocument == null) return;
            var document = _textureDocument;
            if (document.RegionSets.Count > 0
                && !EditorUtility.DisplayDialog("Generate biome regions",
                    $"Replace the biome regions and clear {document.RegionSets.Count} region assignments?", "Replace", "Cancel"))
                return;
            try
            {
                var result = BiomeRegionBuilder.Build(_worldEden.Grid, _provider.Definition, AppliedEnvironment, _textureRegionSettings,
                    (label, p) =>
                    {
                        if (EditorUtility.DisplayCancelableProgressBar("Biome regions", label, p)) throw new OperationCanceledException();
                    });
                document.ReplaceRegions(result.Grid, AppliedEnvironmentKey);
                _textureRegion = _textureBiome = 0;
                _textureError = null;
                _textureStatus = $"Generated {result.Grid.RegionCount} biome regions; refined borders moved "
                    + $"{result.MovedNodes * result.Grid.CellAreaM2 / 1e6:N1} km²."
                    + (result.Converged ? "" : " Regularisation did not converge.");
                RefreshTextureOverlay();
            }
            catch (OperationCanceledException) { _textureStatus = "Region generation cancelled."; }
            catch (Exception exception) { _textureError = exception.Message; }
            finally { EditorUtility.ClearProgressBar(); }
        }

        private float TextureSetting(string label, string tooltip, float value, float min, float max)
            => EditorGUILayout.Slider(new GUIContent(label, tooltip), value, min, max, GUILayout.Width(_inspectorContentWidth));

        private void DrawTextureBiomePage()
        {
            var environment = AppliedEnvironment;
            if (environment == null)
            {
                HydrologyCaption("Save the environmental data first.");
                return;
            }
            var document = _textureDocument;
            var regions = document.Regions;
            if (regions != null && _textureRegion > regions.RegionCount) _textureRegion = 0;
            if (!EdenCurrent) HydrologyCaption("Run multiscale erosion first. Biome borders are refined to the eroded terrain.");

            DrawInspectorHeading("1. Biome regions");
            var s = _textureRegionSettings;
            var minArea = TextureSetting("Minimum region area (km²)", null, s.MinRegionKm2, 1f, 500f);
            var barrier = s.BarrierWeight;
            var ridge = s.RidgeSensitivity;
            var smooth = s.Smoothness;
            var band = s.BorderBand;
            var stiffness = s.Stiffness;
            var gap = s.MaxGapArea;
            if (ZoneFoldout(ref _showTextureRegionSettings, "Border refinement"))
            {
                barrier = TextureSetting("Barrier weight", null, barrier, 0f, 200f);
                ridge = TextureSetting("Ridge sensitivity", null, ridge, .5f, 2f);
                smooth = TextureSetting("Smoothness", null, smooth, 0f, 4f);
                band = TextureSetting("Border band (m)", "How far a refined border may move from its Azgaar position.", band, 250f, 4000f);
                stiffness = TextureSetting("Stiffness", "How strongly borders stay where Azgaar put them.", stiffness, 0f, 50f);
                gap = TextureSetting("Fill gaps up to (km²)", null, gap, 0f, 200f);
                if (HydrologyButton("Defaults")) _textureRegionSettings = BiomeRegionBuilder.Settings.Default;
                else _textureRegionSettings = new BiomeRegionBuilder.Settings(barrier, ridge, smooth, band, stiffness, gap, minArea);
            }
            else _textureRegionSettings = new BiomeRegionBuilder.Settings(barrier, ridge, smooth, band, stiffness, gap, minArea);
            using (new EditorGUI.DisabledScope(!EdenCurrent))
                if (HydrologyButton(regions != null ? "Regenerate biome regions" : "Generate biome regions")) GenerateBiomeRegions();
            if (TextureRegionsStale) HydrologyCaption("Environmental data changed after the regions were generated. Regenerate them.");
            if (regions != null)
            {
                DrawInspectorMetric("Regions", regions.RegionCount.ToString());
                DrawInspectorMetric("Grid", $"{regions.Width} × {regions.Depth}, {Math.Sqrt(regions.CellAreaM2):0.#} m cells");
            }
            HydrologyCaption("Azgaar biome borders are moved onto nearby crests and cliffs in the eroded terrain, as zone borders were refined. "
                + "Each connected area of a biome then becomes a region. Areas smaller than the minimum join the nearest large region of the same biome.");
            var colour = GUILayout.Toolbar(_textureBiomeColour, TEXTURE_BIOME_COLOURS, GUILayout.Width(_inspectorContentWidth));
            if (colour != _textureBiomeColour)
            {
                _textureBiomeColour = colour;
                RefreshTextureOverlay();
            }

            DrawInspectorHeading("2. Biomes");
            if (regions != null && !ReferenceEquals(_textureBiomeCountGrid, regions))
            {
                _textureBiomeCountGrid = regions;
                _textureBiomeCounts.Clear();
                for (ushort id = 1; id <= regions.RegionCount; id++)
                {
                    var biomeID = regions.GetRegion(id).BiomeID;
                    _textureBiomeCounts[biomeID] = _textureBiomeCounts.GetValueOrDefault(biomeID) + 1;
                }
            }
            for (var i = 0; i < environment.BiomeCount; i++)
            {
                var biome = environment.GetBiome(i);
                if (biome.ID == 0) continue;
                var count = regions != null ? _textureBiomeCounts.GetValueOrDefault(biome.ID) : 0;
                DrawTextureSwatchLabel(biome.Colour, $"{biome.Name} ({count} regions)");
                EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth));
                document.BiomeSets.TryGetValue(biome.ID, out var current);
                var chosen = DrawTextureSetPopup("", current, "None", Mathf.Max(40f, _inspectorContentWidth - 58f));
                if (chosen != current) document.SetBiomeSet(biome.ID, chosen);
                if (GUILayout.Toggle(_textureBiome == biome.ID, "Select", EditorStyles.miniButton, GUILayout.Width(52f))) _textureBiome = biome.ID;
                EditorGUILayout.EndHorizontal();
            }
            if (regions != null && _textureBiome != 0) DrawTextureBiomeRegions(regions);

            DrawInspectorHeading("3. Selected region");
            if (regions == null || _textureRegion == 0)
            {
                HydrologyCaption("Click a biome region on the map.");
                return;
            }
            var region = regions.GetRegion(_textureRegion);
            DrawInspectorMetric("Biome", environment.BiomeName(region.BiomeID));
            DrawInspectorMetric("Region", "#" + region.ID);
            DrawInspectorMetric("Area", $"{region.Cells * regions.CellAreaM2 / 1e6:N1} km²");
            var effective = document.EffectiveRegionSet(region.ID, out var overridden);
            document.BiomeSets.TryGetValue(region.BiomeID, out var biomeDefault);
            var defaultName = biomeDefault == 0 ? null : document.FindSet(biomeDefault)?.Name;
            var overrideSet = overridden ? effective : (byte)0;
            var picked = DrawTextureSetPopup("Texture set", overrideSet, "Biome default (" + (defaultName ?? "none") + ")");
            if (picked != overrideSet) document.SetRegionSet(region.ID, picked);
            if (overridden) HydrologyCaption("Override");
            DrawTextureSetPreview(document.EffectiveRegionSet(region.ID, out _));
            using (new EditorGUI.DisabledScope(!overridden))
                if (HydrologyButton("Use biome default")) document.SetRegionSet(region.ID, 0);
        }

        private void DrawTextureBiomeRegions(BiomeRegionGrid regions)
        {
            if (!ReferenceEquals(_textureBiomeListGrid, regions) || _textureBiomeListBiome != _textureBiome)
            {
                _textureBiomeListGrid = regions;
                _textureBiomeListBiome = _textureBiome;
                _textureBiomeList.Clear();
                for (ushort id = 1; id <= regions.RegionCount; id++)
                    if (regions.GetRegion(id).BiomeID == _textureBiome) _textureBiomeList.Add(id);
            }
            const float rowHeight = 20f;
            var height = Mathf.Min(200f, _textureBiomeList.Count * rowHeight + 4f);
            _textureRegionScroll = EditorGUILayout.BeginScrollView(_textureRegionScroll, GUILayout.Width(_inspectorContentWidth), GUILayout.Height(height));
            var first = Mathf.Clamp((int)(_textureRegionScroll.y / rowHeight), 0, _textureBiomeList.Count);
            var last = Mathf.Min(_textureBiomeList.Count, first + (int)(height / rowHeight) + 2);
            GUILayout.Space(first * rowHeight);
            for (var i = first; i < last; i++)
            {
                var region = regions.GetRegion(_textureBiomeList[i]);
                var effective = _textureDocument.EffectiveRegionSet(region.ID, out var overridden);
                var setName = overridden ? _textureDocument.FindSet(effective)?.Name ?? "biome default" : "biome default";
                var text = $"#{region.ID} · {region.Cells * regions.CellAreaM2 / 1e6:N0} km² · {setName}";
                if (GUILayout.Toggle(_textureRegion == region.ID, text, EditorStyles.miniButton, GUILayout.Height(rowHeight - 2f))
                    && _textureRegion != region.ID)
                {
                    _textureRegion = region.ID;
                    RefreshTextureOverlay();
                }
            }
            GUILayout.Space((_textureBiomeList.Count - last) * rowHeight);
            EditorGUILayout.EndScrollView();
        }

        private void DrawTextureDiagnostics()
        {
            var document = _textureDocument;
            DrawInspectorHeading("Texture assignments");
            if (document == null)
            {
                EditorGUILayout.HelpBox("No texture document is open.", MessageType.Info);
                return;
            }
            DrawInspectorMetric("Save path", TerrainTextureStore.StorePath(document.SourceKey));
            DrawInspectorMetric("State", TextureDirty ? "Unsaved changes" : _textureSaved ? "Saved" : "Not yet saved");
            var slots = 0;
            var unassigned = 0;
            foreach (var set in document.Sets)
                foreach (var slot in set.Slots)
                {
                    slots++;
                    if (slot.LayerGuid.Length == 0 || LoadLayer(slot.LayerGuid) == null) unassigned++;
                }
            DrawInspectorMetric("Sets / slots / unassigned or missing", $"{document.Sets.Count} / {slots} / {unassigned}");
            if (GeologySaved)
            {
                var names = new List<string>();
                for (var i = 0; i < _geologyApplied.RockCount; i++)
                {
                    var name = _geologyApplied.GetRock(i).Name;
                    if (!document.RockSets.TryGetValue(name, out var id) || id == 0) names.Add(name);
                }
                DrawInspectorMetric("Rocks without a set", names.Count == 0 ? "0" : names.Count + ": " + string.Join(", ", names));
            }
            var stale = document.ProvinceRockSets.Count > 0
                && !string.Equals(document.ProvinceGeologyHash, _geologyHash, StringComparison.Ordinal);
            DrawInspectorMetric("Province overrides", document.ProvinceRockSets.Count + (stale ? " (stale)" : ""));
            if (AppliedEnvironment != null)
            {
                var unset = 0;
                for (var i = 0; i < AppliedEnvironment.BiomeCount; i++)
                {
                    var biome = AppliedEnvironment.GetBiome(i);
                    if (biome.ID != 0 && (!document.BiomeSets.TryGetValue(biome.ID, out var set) || set == 0)) unset++;
                }
                DrawInspectorMetric("Biomes without a set", unset.ToString());
            }
            var regions = document.Regions;
            DrawInspectorMetric("Regions", regions == null ? "None" : regions.RegionCount + (TextureRegionsStale ? " (stale)" : ""));
            if (regions != null)
            {
                var none = 0;
                for (ushort id = 1; id <= regions.RegionCount; id++)
                    if (document.EffectiveRegionSet(id, out _) == 0) none++;
                DrawInspectorMetric("Region overrides", document.RegionSets.Count.ToString());
                DrawInspectorMetric("Regions without an effective set", none.ToString());
            }
        }
    }
}
