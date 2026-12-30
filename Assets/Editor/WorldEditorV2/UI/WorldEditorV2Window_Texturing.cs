using System;
using System.Collections.Generic;
using Game.Client.Rendering;
using Game.Editor.WorldEditorV2.Data;
using SlotVariant = Game.Editor.WorldEditorV2.Data.TerrainTextureDocument.SlotVariant;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] TEXTURE_PAGES = { "Geology", "Biomes", "Paint" };
        private static readonly string[] TEXTURE_BIOME_COLOURS = { "Biome", "Region", "Overrides" };
        private TerrainTextureDocument _textureDocument;
        private string _textureError, _textureStatus;
        private bool _textureBlocked, _textureSaved, _showTextureOverlay = true;
        private int _textureSavedVersion, _texturePage, _textureProvince = -1;
        private int _textureRock = -1;          // selected rock on the Geology page; -1 = none
        private int _textureMapPage = 0;        // map view: 0 Geology, 1 Biomes, 2 Paint
        private Texture2D _textureOverlay;
        private ushort _textureRegion, _textureBiome;
        private int _textureBiomeColour;
        private BiomeRegionBuilder.Settings _textureRegionSettings = BiomeRegionBuilder.Settings.Default;
        private bool _showTextureRegionSettings;
        private int _textureOverlayVersion;
        private BiomeRegionGrid _textureBiomeCountGrid;
        private readonly Dictionary<ushort, int> _textureBiomeCounts = new();
        private GUIStyle _textureRegionLabel;
        private string _textureSlotScope = "";
        private TerrainTextureDocument _textureArrayDocument;
        private int _textureArrayVersion = -1;
        private string _textureArrayStatus = "Not built";
        private int _textureArrayPackable, _textureArrayGuids;
        private readonly List<TerrainMaterialArrayBuilder.Skipped> _textureArraySkipped = new();
        private readonly HashSet<string> _texturePending = new();   // slots showing an empty "Add variant" row
        private string _ruleStatus = "Not baked", _ruleStatusKey, _ruleError;
        private int _ruleLandTiles, _ruleRockEntries, _ruleMissing, _ruleStamp;
        private long _ruleDiskBytes;

        private bool TextureStage => _selectedStage == PipelineStage.Texturing;
        private bool TextureDirty => _textureDocument != null && _textureDocument.Version != _textureSavedVersion;

        // Texturing is the only stage with a document that is saved by hand, so it owns the window's unsaved-changes flag.
        private void SyncUnsaved()
        {
            if (hasUnsavedChanges != TextureDirty) hasUnsavedChanges = TextureDirty;
        }

        public override void SaveChanges()
        {
            SaveTextures();
            base.SaveChanges();
        }

        private bool InspectorFoldout(ref bool open, string label)
        {
            var rect = GUILayoutUtility.GetRect(_inspectorContentWidth, EditorGUIUtility.singleLineHeight, GUILayout.ExpandWidth(false));
            open = EditorGUI.Foldout(rect, open, label, true);
            return open;
        }
        private bool TextureRegionsStale => _textureDocument?.Regions != null
            && _textureDocument.RegionEnvironmentHash != AppliedEnvironmentKey;
        private bool TextureClickReady => TextureStage && _inspectorTab == 0 && _textureDocument != null
            && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode;

        private void ReleaseTextures()
        {
            ReleaseTexturePaint();
            if (_textureOverlay != null) DestroyImmediate(_textureOverlay);
            _textureOverlay = null;
            _textureDocument = null;
            _textureError = _textureStatus = null;
            _textureBlocked = _textureSaved = false;
            _textureSavedVersion = 0;
            _textureProvince = _textureRock = -1;
            _textureRegion = _textureBiome = 0;
            _texturePending.Clear();
            EditorApplication.projectChanged -= InvalidateTextureArrayStatus;
            _textureArrayDocument = null;
            _textureArrayVersion = -1;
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
                EditorApplication.projectChanged += InvalidateTextureArrayStatus;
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

        private static TerrainMaterial LoadMaterial(string guid)
            => guid.Length == 0 ? null : AssetDatabase.LoadAssetAtPath<TerrainMaterial>(AssetDatabase.GUIDToAssetPath(guid));

        private static string MaterialGuid(TerrainMaterial material)
            => material == null ? "" : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(material));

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
            var geology = _geologyApplied;
            var grid = geology.Regions;
            var width = grid.Width;
            var depth = grid.Depth;
            var provinceColours = new Color32[geology.ProvinceCount];
            var hasRock = new bool[geology.ProvinceCount];
            for (var i = 0; i < provinceColours.Length; i++)
            {
                var formationID = geology.GetProvince(i).FormationID;
                provinceColours[i] = GeologyPreview.Category(formationID);
                if (_textureRock < 0) continue;
                var formation = geology.GetFormation(formationID);
                for (var layer = 0; layer < formation.LayerCount; layer++)
                    if (formation.GetLayer(layer).RockID == _textureRock) hasRock[i] = true;
            }
            var pixels = new Color32[width * depth];
            for (var z = 0; z < depth; z++)
                for (var x = 0; x < width; x++)
                {
                    var id = grid.IDAt(x, z);
                    var colour = provinceColours[id];
                    var edge = x > 0 && grid.IDAt(x - 1, z) != id || x < width - 1 && grid.IDAt(x + 1, z) != id
                        || z > 0 && grid.IDAt(x, z - 1) != id || z < depth - 1 && grid.IDAt(x, z + 1) != id;
                    if (edge)
                        colour = new Color32((byte)(colour.r * .45f), (byte)(colour.g * .45f), (byte)(colour.b * .45f), 255);
                    else
                    {
                        var dim = _textureProvince >= 0 ? id != _textureProvince : _textureRock >= 0 && !hasRock[id];
                        colour.a = (byte)(dim ? 70 : 150);
                    }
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
            var biomes = new ushort[regions.RegionCount + 1];
            for (ushort id = 1; id <= regions.RegionCount; id++)
            {
                biomes[id] = regions.GetRegion(id).BiomeID;
                if (_textureBiomeColour == 0) colours[id] = AppliedEnvironment.BiomeColour(biomes[id]);
                else if (_textureBiomeColour == 1) colours[id] = GeologyPreview.Category(id);
                else colours[id] = document.RegionSlots.ContainsKey(id) ? new Color32(225, 170, 60, 255) : new Color32(110, 110, 110, 255);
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
                    else
                    {
                        var dim = _textureRegion != 0 ? id != _textureRegion : _textureBiome != 0 && biomes[id] != _textureBiome;
                        colour.a = (byte)(dim ? 70 : 150);
                    }
                    pixels[z * width + x] = colour;
                }
            _textureOverlay = MakeTextureOverlay(width, depth, pixels);
        }

        private void DrawTextureOverlay(Func<double, double, Vector2> toGUI)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (_textureMapPage == 2)
            {
                DrawTexturePaintOverlay(toGUI);
                return;
            }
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
            if (_textureMapPage == 2)
            {
                TexturePaintClick(x, z);
                return;
            }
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
            _textureRock = -1;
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
                        "Discard the unreadable texture file and start with no texture assignments?", "Discard", "Cancel"))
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
                EnsureTextureArrayStatus();
                if (_textureArrayGuids > 0 && _textureArrayStatus != "Up to date")
                    HydrologyCaption("Material arrays are out of date. Build them in Diagnostics.");
                if (_textureMapPage == 1 && _textureBiomeColour == 2 && _textureDocument.Version != _textureOverlayVersion
                    && GUIUtility.hotControl == 0)
                    RefreshTextureOverlay();
                if (_texturePage == 0) DrawTextureGeologyPage();
                else if (_texturePage == 1) DrawTextureBiomePage();
                else DrawTexturePaintPage();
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

        private static void DrawTextureThumbnail(Texture texture, float size)
        {
            var rect = GUILayoutUtility.GetRect(size, size, GUILayout.Width(size), GUILayout.Height(size));
            if (texture != null) EditorGUI.DrawPreviewTexture(rect, texture);
            else
            {
                EditorGUI.DrawRect(rect, new Color(.3f, .3f, .3f));
                GUI.Label(rect, "—", EditorStyles.centeredGreyMiniLabel);
            }
        }

        // own: this card's list (empty = inherit on an override card). inherited/inheritedFrom: null on a rock or biome card.
        // Returns the new list to store (empty clears), or null when unchanged.
        private SlotVariant[] DrawMaterialSlot(string label, IReadOnlyList<SlotVariant> own,
            IReadOnlyList<SlotVariant> inherited, string inheritedFrom)
        {
            var width = _inspectorContentWidth;
            var overrideCard = inherited != null;
            var inheriting = overrideCard && own.Count == 0;
            var editable = !inheriting;
            var shown = inheriting ? inherited : own;
            var key = _textureSlotScope + "/" + label;
            SlotVariant[] result = null;

            EditorGUILayout.BeginHorizontal(GUILayout.Width(width), GUILayout.ExpandWidth(false));
            var labelWidth = Mathf.Min(90f, width * .35f);
            EditorGUILayout.LabelField(label, EditorStyles.boldLabel, GUILayout.Width(labelWidth));
            if (inheriting)
            {
                EditorGUILayout.LabelField("From " + inheritedFrom, EditorStyles.miniLabel, GUILayout.Width(Mathf.Max(20f, width - labelWidth - 70f)));
                if (GUILayout.Button("Override", EditorStyles.miniButton, GUILayout.Width(62f))) result = ToArray(inherited);
            }
            else if (overrideCard)
            {
                GUILayout.Space(Mathf.Max(0f, width - labelWidth - 62f - 8f));
                if (GUILayout.Button("Reset", EditorStyles.miniButton, GUILayout.Width(62f)))
                {
                    _texturePending.Remove(key);
                    result = Array.Empty<SlotVariant>();
                }
            }
            EditorGUILayout.EndHorizontal();

            var list = new List<SlotVariant>(shown);
            var pending = editable && _texturePending.Contains(key);
            var total = 0;
            foreach (var variant in list) total += variant.Weight;
            var removeAt = -1;
            var replaceAt = -1;
            var replacement = default(SlotVariant);
            var appended = false;
            var appendedVariant = default(SlotVariant);
            var dropPending = false;
            var rowWidth = Mathf.Max(60f, width - 46f);
            using (new EditorGUI.DisabledScope(!editable))
            {
                var rows = list.Count + (pending ? 1 : 0);
                for (var i = 0; i < rows; i++)
                {
                    var isPending = i == list.Count;
                    var variant = isPending ? default : list[i];
                    var material = isPending ? null : LoadMaterial(variant.MaterialGuid);
                    EditorGUILayout.BeginHorizontal(GUILayout.Width(width), GUILayout.ExpandWidth(false));
                    DrawTextureThumbnail(material != null ? material.Albedo : null, 40f);
                    EditorGUILayout.BeginVertical(GUILayout.Width(rowWidth));
                    EditorGUI.BeginChangeCheck();
                    var picked = EditorGUILayout.ObjectField(material, typeof(TerrainMaterial), false, GUILayout.Width(rowWidth)) as TerrainMaterial;
                    if (EditorGUI.EndChangeCheck())
                    {
                        var guid = MaterialGuid(picked);
                        if (picked == null)
                        {
                            if (isPending) dropPending = true;
                            else removeAt = i;
                        }
                        else if (guid.Length != 0 && !list.Exists(existing => existing.MaterialGuid == guid))
                        {
                            if (isPending)
                            {
                                appended = true;
                                appendedVariant = new SlotVariant(guid, 50);
                                dropPending = true;
                            }
                            else
                            {
                                replaceAt = i;
                                replacement = new SlotVariant(guid, variant.Weight);
                            }
                        }
                    }
                    EditorGUILayout.BeginHorizontal();
                    if (isPending)
                    {
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(22f))) dropPending = true;
                    }
                    else
                    {
                        var weight = EditorGUILayout.IntSlider(variant.Weight, 1, 100, GUILayout.Width(120f));
                        if (weight != variant.Weight)
                        {
                            replaceAt = i;
                            replacement = new SlotVariant(variant.MaterialGuid, (byte)weight);
                        }
                        GUILayout.Label(Mathf.RoundToInt(100f * variant.Weight / total) + "%", EditorStyles.miniLabel, GUILayout.Width(36f));
                        if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(22f))) removeAt = i;
                    }
                    EditorGUILayout.EndHorizontal();
                    if (!isPending && material == null) HydrologyCaption("Missing asset");
                    EditorGUILayout.EndVertical();
                    EditorGUILayout.EndHorizontal();
                }
            }
            if (shown.Count == 0 && !pending) HydrologyCaption("Not assigned");
            var addVariant = editable && !pending && list.Count < TerrainTextureDocument.MAX_VARIANTS
                && GUILayout.Button("Add variant", EditorStyles.miniButton, GUILayout.Width(90f));
            if (addVariant) _texturePending.Add(key);
            if (dropPending) _texturePending.Remove(key);
            var changed = false;
            if (replaceAt >= 0) { list[replaceAt] = replacement; changed = true; }
            if (removeAt >= 0) { list.RemoveAt(removeAt); changed = true; }
            if (appended) { list.Add(appendedVariant); changed = true; }
            return result ?? (changed ? list.ToArray() : null);
        }

        private static SlotVariant[] ToArray(IReadOnlyList<SlotVariant> list)
        {
            var copy = new SlotVariant[list.Count];
            for (var i = 0; i < copy.Length; i++) copy[i] = list[i];
            return copy;
        }

        private float BeginTextureCard(string title)
        {
            var outer = _inspectorContentWidth;
            EditorGUILayout.BeginVertical(EditorStyles.helpBox, GUILayout.Width(outer), GUILayout.ExpandWidth(false));
            _inspectorContentWidth = Mathf.Max(60f, outer - 14f);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel, GUILayout.Width(_inspectorContentWidth));
            return outer;
        }

        private void EndTextureCard(float outer)
        {
            _inspectorContentWidth = outer;
            EditorGUILayout.EndVertical();
        }

        // A full-width toggle button with a colour swatch. Returns true when clicked.
        private bool DrawTextureSelectButton(Color32 swatch, string text, bool selected)
        {
            var clicked = GUILayout.Toggle(selected, "      " + text, GUI.skin.button, GUILayout.Width(_inspectorContentWidth)) != selected;
            var rect = GUILayoutUtility.GetLastRect();
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(new Rect(rect.x + 5f, rect.y + 4f, 12f, rect.height - 8f), swatch);
            return clicked;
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

        private static int CountAssigned(SlotVariant[][] slots)
        {
            var count = 0;
            if (slots != null)
                foreach (var slot in slots)
                    if (slot.Length != 0) count++;
            return count;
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
            if (_textureRock >= geology.RockCount) _textureRock = -1;

            DrawInspectorHeading("1. Rocks");
            for (var i = 0; i < geology.RockCount; i++)
            {
                var rock = geology.GetRock(i);
                document.RockSlots.TryGetValue(rock.Name, out var slots);
                if (DrawTextureSelectButton(GeologyPreview.RockColour(rock),
                        $"{rock.Name} · {CountAssigned(slots)}/{TerrainTextureDocument.ROCK_SURFACES}", _textureRock == i))
                {
                    _textureRock = _textureRock == i ? -1 : i;
                    _textureProvince = -1;
                    RefreshTextureOverlay();
                }
                if (_textureRock != i) continue;
                var outer = BeginTextureCard(rock.Name);
                for (var s = 0; s < TerrainTextureDocument.ROCK_SURFACES; s++)
                {
                    var surface = (TerrainTextureDocument.RockSurface)s;
                    _textureSlotScope = "rock:" + rock.Name;
                    var picked = DrawMaterialSlot(TerrainTextureDocument.ROCK_SURFACE_NAMES[s], document.RockSlot(rock.Name, surface), null, null);
                    if (picked != null) document.SetRockSlot(rock.Name, surface, picked);
                }
                EndTextureCard(outer);
            }

            DrawInspectorHeading("2. Selected province");
            if (document.ProvinceSlots.Count > 0 && !string.Equals(document.ProvinceGeologyHash, _geologyHash, StringComparison.Ordinal))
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
                for (var s = 0; s < TerrainTextureDocument.ROCK_SURFACES; s++)
                {
                    var surface = (TerrainTextureDocument.RockSurface)s;
                    var effective = document.EffectiveRockSlot(_geologyHash, _textureProvince, rock.Name, surface, out var overridden);
                    _textureSlotScope = "province:" + _textureProvince + ":" + rock.Name;
                    var picked = DrawMaterialSlot(TerrainTextureDocument.ROCK_SURFACE_NAMES[s], overridden ? effective : Array.Empty<SlotVariant>(),
                        document.RockSlot(rock.Name, surface), rock.Name);
                    if (picked == null) continue;
                    try { document.SetProvinceSlot(_geologyHash, _textureProvince, rock.Name, surface, picked); }
                    catch (InvalidOperationException exception) { _textureError = exception.Message; }
                }
            }
        }

        private void GenerateBiomeRegions()
        {
            if (AppliedEnvironment == null || !EdenCurrent || _textureDocument == null) return;
            var document = _textureDocument;
            if (document.RegionSlots.Count > 0
                && !EditorUtility.DisplayDialog("Generate biome regions",
                    $"Replace the biome regions and clear {document.RegionSlots.Count} region assignments?", "Replace", "Cancel"))
                return;
            try
            {
                var result = BiomeRegionBuilder.Build(_worldEden.Grid, _provider.Definition, AppliedEnvironment, _textureRegionSettings,
                    (label, p) =>
                    {
                        if (EditorUtility.DisplayCancelableProgressBar("Biome regions", label, p)) throw new OperationCanceledException();
                    });
                document.ReplaceRegions(result.Grid, AppliedEnvironmentKey);
                _texturePending.Clear();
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
            if (InspectorFoldout(ref _showTextureRegionSettings, "Border refinement"))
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
                document.BiomeSlots.TryGetValue(biome.ID, out var slots);
                if (DrawTextureSelectButton(biome.Colour,
                        $"{biome.Name} · {count} regions · {CountAssigned(slots)}/{TerrainTextureDocument.GROUND_COVERS}", _textureBiome == biome.ID))
                {
                    _textureBiome = _textureBiome == biome.ID ? (ushort)0 : biome.ID;
                    _textureRegion = 0;
                    RefreshTextureOverlay();
                }
                if (_textureBiome != biome.ID) continue;
                var outer = BeginTextureCard(biome.Name);
                var mainCover = EditorGUILayout.Popup("Main cover", (int)document.MainCover(biome.ID, biome.Name),
                    TerrainTextureDocument.GROUND_COVER_NAMES, GUILayout.Width(_inspectorContentWidth));
                document.SetMainCover(biome.ID, biome.Name, (TerrainTextureDocument.GroundCover)mainCover);
                for (var c = 0; c < TerrainTextureDocument.GROUND_COVERS; c++)
                {
                    var cover = (TerrainTextureDocument.GroundCover)c;
                    _textureSlotScope = "biome:" + biome.ID;
                    var picked = DrawMaterialSlot(TerrainTextureDocument.GROUND_COVER_NAMES[c], document.BiomeSlot(biome.ID, cover), null, null);
                    if (picked != null) document.SetBiomeSlot(biome.ID, cover, picked);
                }
                EndTextureCard(outer);
            }

            DrawInspectorHeading("3. Selected region");
            if (regions == null || _textureRegion == 0)
            {
                HydrologyCaption("Click a biome region on the map.");
                return;
            }
            var region = regions.GetRegion(_textureRegion);
            var biomeName = environment.BiomeName(region.BiomeID);
            DrawInspectorMetric("Biome", biomeName);
            DrawInspectorMetric("Region", "#" + region.ID);
            DrawInspectorMetric("Area", $"{region.Cells * regions.CellAreaM2 / 1e6:N1} km²");
            HydrologyCaption($"Main cover: {TerrainTextureDocument.GROUND_COVER_NAMES[(int)document.MainCover(region.BiomeID, biomeName)]} (from {biomeName})");
            for (var c = 0; c < TerrainTextureDocument.GROUND_COVERS; c++)
            {
                var cover = (TerrainTextureDocument.GroundCover)c;
                var effective = document.EffectiveRegionSlot(region.ID, cover, out var overridden);
                _textureSlotScope = "region:" + region.ID;
                var picked = DrawMaterialSlot(TerrainTextureDocument.GROUND_COVER_NAMES[c], overridden ? effective : Array.Empty<SlotVariant>(),
                    document.BiomeSlot(region.BiomeID, cover), biomeName);
                if (picked != null) document.SetRegionSlot(region.ID, cover, picked);
            }
            using (new EditorGUI.DisabledScope(!document.RegionSlots.ContainsKey(region.ID)))
                if (HydrologyButton("Use biome textures for all"))
                    for (var c = 0; c < TerrainTextureDocument.GROUND_COVERS; c++)
                        document.SetRegionSlot(region.ID, (TerrainTextureDocument.GroundCover)c, Array.Empty<SlotVariant>());
        }

        private void InvalidateTextureArrayStatus() => _textureArrayVersion = -1;

        // Cached by document version; cleared on EditorApplication.projectChanged.
        private void EnsureTextureArrayStatus()
        {
            var document = _textureDocument;
            if (document == null || ReferenceEquals(_textureArrayDocument, document) && _textureArrayVersion == document.Version) return;
            _textureArrayDocument = document;
            _textureArrayVersion = document.Version;
            _textureArraySkipped.Clear();
            var guids = new List<string>(document.MaterialGuids());
            _textureArrayGuids = guids.Count;
            var packable = TerrainMaterialArrayBuilder.PackableGuids(guids, _textureArraySkipped);
            _textureArrayPackable = packable.Count;
            var palette = AssetDatabase.LoadAssetAtPath<TerrainMaterialPalette>(TerrainMaterialArrayBuilder.PalettePath(document.SourceKey));
            _textureArrayStatus = palette == null ? "Not built"
                : palette.ContentHash == TerrainMaterialArrayBuilder.ContentHash(packable) ? "Up to date" : "Out of date";
        }

        private void BuildTextureArrays()
        {
            var document = _textureDocument;
            try
            {
                var (_, skipped) = TerrainMaterialArrayBuilder.Build(document.SourceKey, document.MaterialGuids());
                _textureError = null;
                _textureStatus = $"Built material arrays; {skipped.Count} skipped.";
            }
            catch (OperationCanceledException) { _textureStatus = "Build cancelled."; }
            catch (Exception exception) { _textureError = exception.Message; }
            InvalidateTextureArrayStatus();
        }

        private void DrawTextureArraySection(TerrainTextureDocument document)
        {
            EnsureTextureArrayStatus();
            DrawInspectorHeading("Material arrays");
            DrawInspectorMetric("Materials used", $"{_textureArrayPackable} / {TerrainMaterialPalette.MAX_MATERIALS}");
            foreach (var skipped in _textureArraySkipped)
            {
                var path = AssetDatabase.GUIDToAssetPath(skipped.Guid);
                DrawInspectorMetric("Skipped", (path.Length == 0 ? skipped.Guid : System.IO.Path.GetFileNameWithoutExtension(path)) + ": " + skipped.Reason);
            }
            var megabytes = _textureArrayPackable * 2.0 * TerrainMaterialArrayBuilder.SLICE_SIZE * TerrainMaterialArrayBuilder.SLICE_SIZE * 4 / 3 / (1024 * 1024);
            DrawInspectorMetric("Estimated GPU memory", $"{megabytes:N1} MB");
            DrawInspectorMetric("Palette", TerrainMaterialArrayBuilder.PalettePath(document.SourceKey));
            DrawInspectorMetric("Status", _textureArrayStatus);
            using (new EditorGUI.DisabledScope(TextureDirty || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton("Build material arrays")) BuildTextureArrays();
            if (TextureDirty) HydrologyCaption("Save the texture assignments first.");
        }

        // What the baker reads and the status check needs; null when all of it is present.
        private string RuleInputsMissing(TerrainTextureDocument document)
        {
            if (document.Regions == null) return "Generate biome regions first.";
            if (!EdenCurrent) return "Run EDEN erosion first.";
            if (!HydrologyCurrent) return "Run Hydrology first.";
            if (_geologyBlocked || _geologyApplied == null || _geologyField == null || _geologyHash == null) return "Save valid geology first.";
            if (AppliedEnvironment == null) return "Apply the Azgaar environment first.";
            return null;
        }

        private string RuleInputsBlocker(TerrainTextureDocument document)
            => RuleInputsMissing(document)
               ?? (TextureDirty ? "Save the texture assignments first."
                   : _textureArrayStatus != "Up to date" ? "Build the material arrays first." : null);

        // Cached by the inputs that decide the status; refreshed after every bake.
        private void EnsureRuleStatus(TerrainTextureDocument document)
        {
            EnsureTextureArrayStatus();
            var missing = RuleInputsMissing(document);
            var palette = AssetDatabase.LoadAssetAtPath<TerrainMaterialPalette>(TerrainMaterialArrayBuilder.PalettePath(document.SourceKey));
            var key = $"{document.Version}|{_worldEden?.GenerationID}|{_geologyHash}|{palette?.ContentHash}|{missing}|{_ruleStamp}";
            if (_ruleStatusKey != null && GUIUtility.hotControl != 0) return;   // no rehashing while a slider is dragged
            if (key == _ruleStatusKey) return;
            _ruleStatusKey = key;
            _ruleError = null;
            _ruleLandTiles = _ruleRockEntries = _ruleMissing = 0;
            _ruleDiskBytes = 0;
            try
            {
                TerrainRuleBake.Describe(document.SourceKey, out _ruleLandTiles, out _ruleDiskBytes);
                var data = TerrainRuleBake.Open(document.SourceKey);
                if (data != null)
                {
                    _ruleRockEntries = data.RockTable.Length / TerrainRuleBake.ROCK_STRIDE - 1;
                    _ruleMissing = data.MissingVariants;
                }
                if (missing != null || palette == null) { _ruleStatus = data == null ? "Not baked" : "Cannot check"; return; }
                _ruleStatus = TerrainRuleBake.GetStatus(document.SourceKey,
                    TerrainRuleBake.InputKey(_worldEden, _drainageFields, _geologyHash, document),
                    TerrainRuleBake.TablesKey(document, palette.ContentHash)) switch
                {
                    TerrainRuleBake.BakeStatus.UpToDate => "Up to date",
                    TerrainRuleBake.BakeStatus.TablesOutOfDate => "Tables out of date",
                    TerrainRuleBake.BakeStatus.InputsOutOfDate => "Inputs out of date",
                    _ => "Not baked"
                };
            }
            catch (Exception exception) { _ruleError = exception.Message; _ruleStatus = "Not baked"; }
        }

        private void BakeRuleInputs(TerrainTextureDocument document)
        {
            var palette = AssetDatabase.LoadAssetAtPath<TerrainMaterialPalette>(TerrainMaterialArrayBuilder.PalettePath(document.SourceKey));
            try
            {
                var result = TerrainRuleBake.Bake(_worldEden, _drainageFields, _geologyField, _geologyApplied, _geologyHash,
                    AppliedEnvironment, document, palette,
                    (fraction, text) => EditorUtility.DisplayCancelableProgressBar("Baking rule inputs", text, fraction));
                _textureError = null;
                _textureStatus = result.Cancelled ? "Bake cancelled."
                    : result.TilesBuilt ? $"Baked {result.LandTiles:N0} land tiles and the tables in {result.Seconds:N1} s."
                    : result.TablesBuilt ? $"Rebuilt the tables in {result.Seconds:N1} s."
                    : "Rule inputs are already up to date.";
            }
            catch (Exception exception) { _textureError = exception.Message; }
            finally { EditorUtility.ClearProgressBar(); }
            _ruleStamp++;
        }

        private void DrawRuleInputsSection(TerrainTextureDocument document)
        {
            EnsureRuleStatus(document);
            DrawInspectorHeading("Rule inputs");
            DrawInspectorMetric("Status", _ruleStatus);
            DrawInspectorMetric("Land tiles", _ruleLandTiles.ToString("N0"));
            DrawInspectorMetric("Disk size", $"{_ruleDiskBytes / (1024.0 * 1024.0):N1} MB");
            DrawInspectorMetric("Regions", document.Regions == null ? "None" : document.Regions.RegionCount.ToString("N0"));
            DrawInspectorMetric("Rock entries", _ruleRockEntries.ToString("N0"));
            DrawInspectorMetric("Variants missing from palette", _ruleMissing.ToString("N0"));
            if (_ruleError != null) EditorGUILayout.HelpBox(_ruleError, MessageType.Error);
            var blocker = RuleInputsBlocker(document);
            using (new EditorGUI.DisabledScope(blocker != null || IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
                if (HydrologyButton("Bake rule inputs")) BakeRuleInputs(document);
            if (blocker != null) HydrologyCaption(blocker);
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
            if (GeologySaved)
            {
                var assigned = 0;
                var incomplete = new List<string>();
                for (var i = 0; i < _geologyApplied.RockCount; i++)
                {
                    var name = _geologyApplied.GetRock(i).Name;
                    document.RockSlots.TryGetValue(name, out var slots);
                    var count = CountAssigned(slots);
                    assigned += count;
                    if (count < TerrainTextureDocument.ROCK_SURFACES) incomplete.Add(name);
                }
                DrawInspectorMetric("Rock slots assigned", $"{assigned}/{_geologyApplied.RockCount * TerrainTextureDocument.ROCK_SURFACES}"
                    + (incomplete.Count == 0 ? "" : " · empty slot: " + string.Join(", ", incomplete)));
            }
            var overrides = 0;
            foreach (var slots in document.ProvinceSlots.Values) overrides += CountAssigned(slots);
            var stale = document.ProvinceSlots.Count > 0
                && !string.Equals(document.ProvinceGeologyHash, _geologyHash, StringComparison.Ordinal);
            DrawInspectorMetric("Province overrides", overrides + (stale ? " (stale)" : ""));
            if (AppliedEnvironment != null)
            {
                var biomes = 0;
                var biomeAssigned = 0;
                for (var i = 0; i < AppliedEnvironment.BiomeCount; i++)
                {
                    var biome = AppliedEnvironment.GetBiome(i);
                    if (biome.ID == 0) continue;
                    biomes++;
                    document.BiomeSlots.TryGetValue(biome.ID, out var slots);
                    biomeAssigned += CountAssigned(slots);
                }
                DrawInspectorMetric("Biome slots assigned", $"{biomeAssigned}/{biomes * TerrainTextureDocument.GROUND_COVERS}");
            }
            var regions = document.Regions;
            DrawInspectorMetric("Regions", regions == null ? "None" : regions.RegionCount + (TextureRegionsStale ? " (stale)" : ""));
            if (regions != null) DrawInspectorMetric("Region overrides", document.RegionSlots.Count.ToString());
            DrawTextureArraySection(document);
            DrawRuleInputsSection(document);
        }
    }
}
