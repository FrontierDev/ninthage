using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private enum MountainTool { Regions, Select, Place, Move }
        private readonly List<AuthoredMountain> _mountainDraft = new();
        private MountainTool _mountainTool;
        private int _selectedMountainId;
        private int _nextMountainId = 1;
        private bool _mountainDraftDirty;
        private string _mountainOpenError;

        private bool MountainBusy => IsBusy || _regionalPreviewActive || EditorApplication.isPlayingOrWillChangePlaymode;
        private bool MountainLocked => _sceneService != null && _sceneService.HasAuthoredOutput;
        private bool CanEditMountains => _processedProvider != null && !MountainBusy && !MountainLocked;

        private int SelectedMountainIndex()
        {
            for (var i = 0; i < _mountainDraft.Count; i++)
                if (_mountainDraft[i].Id == _selectedMountainId) return i;
            return -1;
        }

        private void ResetMountainDraft(RegionalSynthesisDefinition settings)
        {
            _mountainDraft.Clear();
            _nextMountainId = 1;
            _selectedMountainId = 0;
            _mountainTool = MountainTool.Regions;
            if (settings != null && settings.IsAuthoredMountainPlan)
                for (var i = 0; i < settings.AuthoredMountainCount; i++)
                {
                    var m = settings.GetAuthoredMountain(i);
                    _mountainDraft.Add(m);
                    if (m.Id >= _nextMountainId)
                        _nextMountainId = m.Id == int.MaxValue ? int.MaxValue : m.Id + 1;
                }
            _mountainDraftDirty = false;
            hasUnsavedChanges = false;
        }

        private void MarkMountainDraftDirty()
        {
            _mountainDraftDirty = true;
            saveChangesMessage = "Apply the current mountain edits to this world before closing?";
            hasUnsavedChanges = true;
        }

        /// <inheritdoc/>
        public override void SaveChanges()
        {
            if (_mountainDraftDirty)
            {
                if (!CanEditMountains) throw new InvalidOperationException("Mountain edits cannot be applied now.");
                ApplyMountainSnapshot(_mountainDraft.ToArray());
            }
            base.SaveChanges();
        }

        /// <inheritdoc/>
        public override void DiscardChanges()
        {
            ResetMountainDraft(_regionalSettings);
            base.DiscardChanges();
        }

        private bool HasSummit(AuthoredMountain candidate)
        {
            foreach (var m in _mountainDraft)
                if (m.Id != candidate.Id && m.X == candidate.X && m.Z == candidate.Z)
                    return true;
            return false;
        }

        // Called only by the viewport's consumed left-click in a mountain tool mode.
        private void OnMountainMapClick(int hitId, double x, double z)
        {
            if (MountainBusy) return;
            if (_mountainTool == MountainTool.Select)
            {
                _selectedMountainId = hitId;
                Repaint();
                return;
            }
            if (!CanEditMountains) return;
            try
            {
                if (_mountainTool == MountainTool.Place)
                {
                    if (_mountainDraft.Count >= AuthoredMountain.MAX_COUNT || _nextMountainId == int.MaxValue)
                        throw new InvalidOperationException("Mountain collection is full.");
                    var mountain = AuthoredMountain.Create(_processedProvider, _nextMountainId, x, z);
                    if (HasSummit(mountain))
                        throw new InvalidOperationException("A mountain already has a summit at this position.");
                    _nextMountainId++;
                    _mountainDraft.Add(mountain);
                    _selectedMountainId = mountain.Id;
                }
                else if (_mountainTool == MountainTool.Move)
                {
                    var index = SelectedMountainIndex();
                    if (index < 0) return;
                    var mountain = _mountainDraft[index].MoveTo(_processedProvider, x, z);
                    if (HasSummit(mountain))
                        throw new InvalidOperationException("A mountain already has a summit at this position.");
                    _mountainDraft[index] = mountain;
                }
                else return;
                _mountainTool = MountainTool.Select;
                MarkMountainDraftDirty();
                _error = null;
            }
            catch (Exception exception)
            {
                EditorUtility.DisplayDialog("Mountain summit", exception.Message, "OK");
            }
            Repaint();
        }

        private static float DrawMountainValue(string label, float value, float min, float max)
        {
            EditorGUILayout.LabelField(label, EditorStyles.wordWrappedLabel);
            return EditorGUILayout.Slider(value, min, max);
        }

        private void DrawSelectedMountain()
        {
            var index = SelectedMountainIndex();
            if (index < 0) return;
            var m = _mountainDraft[index];
            var world = _processedProvider.Definition;
            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField($"Mountain {m.Id}", EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"X {world.MinX + m.X:F0} m  Z {world.MinZ + m.Z:F0} m", EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField($"Base summit: {m.BaseHeight:F0} m", EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField($"Available uplift: {Mathf.Min(m.Uplift, world.MaxHeight - m.BaseHeight):F0} m",
                EditorStyles.wordWrappedLabel);
            using (new EditorGUI.DisabledScope(!CanEditMountains))
            {
                EditorGUI.BeginChangeCheck();
                var diameter = DrawMountainValue("Base diameter (m)", m.Diameter, 400f, 1800f);
                var uplift = DrawMountainValue("Summit uplift (m)", m.Uplift, 0f, 500f);
                var elongation = DrawMountainValue("Elongation", m.Elongation, 1f, 3f);
                var rotation = DrawMountainValue("Orientation (degrees)", m.Rotation, 0f, 360f);
                var profile = DrawMountainValue("Slope profile (broad to sharp)", m.Profile, 0.5f, 3f);
                var irregularity = DrawMountainValue("Footprint irregularity", m.Irregularity, 0f, 1f);
                var along = DrawMountainValue("Base shift along major axis", m.AlongBias, -1f, 1f);
                var cross = DrawMountainValue("Base shift across major axis", m.CrossBias, -1f, 1f);
                var depth = DrawMountainValue("Height mask depth (m)", m.MaskDepth, 40f, 400f);
                var incision = DrawMountainValue("Shoulder incision (m)", m.Incision, 0f, 120f);
                if (EditorGUI.EndChangeCheck())
                {
                    _mountainDraft[index] = m.WithShape(diameter, uplift, elongation, rotation,
                        profile, irregularity, along, cross, depth, incision);
                    MarkMountainDraftDirty();
                    Repaint();
                }
                if (GUILayout.Button("Move summit on map"))
                {
                    _viewport.CancelInteraction();
                    _mountainTool = MountainTool.Move;
                }
                if (GUILayout.Button("Delete mountain…") &&
                    EditorUtility.DisplayDialog("Delete mountain", $"Remove mountain {m.Id} from the draft?",
                        "Delete", "Cancel"))
                {
                    _mountainDraft.RemoveAt(index);
                    _selectedMountainId = 0;
                    _mountainTool = MountainTool.Select;
                    MarkMountainDraftDirty();
                    Repaint();
                }
            }
        }

        private void DrawMountainTools()
        {
            EditorGUILayout.LabelField("Map tool", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(MountainBusy))
            {
                if (GUILayout.Toggle(_mountainTool == MountainTool.Regions, "Select regions", "Button")
                    && _mountainTool != MountainTool.Regions)
                {
                    _viewport.CancelInteraction();
                    _mountainTool = MountainTool.Regions;
                }
                if (GUILayout.Toggle(_mountainTool == MountainTool.Select, "Select mountains", "Button")
                    && _mountainTool != MountainTool.Select)
                {
                    _viewport.CancelInteraction();
                    _mountainTool = MountainTool.Select;
                }
                using (new EditorGUI.DisabledScope(!CanEditMountains))
                    if (GUILayout.Toggle(_mountainTool == MountainTool.Place, "Place summit", "Button")
                        && _mountainTool != MountainTool.Place)
                    {
                        _viewport.CancelInteraction();
                        _mountainTool = MountainTool.Place;
                    }
            }
            if (_mountainTool == MountainTool.Place)
                EditorGUILayout.LabelField("Click elevated land to place a summit.", EditorStyles.wordWrappedLabel);
            else if (_mountainTool == MountainTool.Move)
                EditorGUILayout.LabelField("Click elevated land to move the selected summit.", EditorStyles.wordWrappedLabel);
            else if (_mountainTool == MountainTool.Select)
                EditorGUILayout.LabelField("Click a summit marker to edit its shape.", EditorStyles.wordWrappedLabel);
            else
                EditorGUILayout.LabelField("Select one or more regions for preview.", EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("Gold markers: summits. Selected outline: unmasked base.", EditorStyles.wordWrappedLabel);
        }

        private string MountainGenerationBlock()
        {
            if (_processedProvider == null) return "Process the world first.";
            if (_mountainOpenError != null) return _mountainOpenError;
            if (_mountainDraftDirty) return "Apply or revert the mountain edits first.";
            if (_regionalSettings == null || _regionalProvider == null) return "Apply mountains first (an empty collection is allowed).";
            if (!_regionalSettings.DeviceMatches) return "Graphics device differs; cached preview remains available.";
            return null;
        }

        private void DrawMountainAuthoring()
        {
            if (_processedProvider == null)
            {
                EditorGUILayout.HelpBox("Process the world first.", MessageType.Info);
                return;
            }
            var current = _regionalSettings;
            var legacy = current != null && !current.IsAuthoredMountainPlan;
            EditorGUILayout.LabelField("Mountains", EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"{_mountainDraft.Count} authored summits", EditorStyles.wordWrappedLabel);
            if (legacy)
                EditorGUILayout.HelpBox($"Current revision: {current.Algorithm}. Manual mountains use a new revision. Existing mountains are not imported automatically.",
                    MessageType.Info);
            if (_mountainOpenError != null)
                EditorGUILayout.HelpBox(_mountainOpenError, MessageType.Warning);
            if (MountainLocked)
                EditorGUILayout.HelpBox("Locked by authored chunks. Archive all chunks in World Management before changing mountains.", MessageType.Info);
            if (_mountainDraftDirty)
                EditorGUILayout.HelpBox("Unapplied edits. Apply before generating terrain or changing the world source.", MessageType.Info);
            else if (current != null && current.IsAuthoredMountainPlan)
                EditorGUILayout.LabelField("Applied", EditorStyles.wordWrappedLabel);

            DrawSelectedMountain();
            EditorGUILayout.Space(8f);
            var applyLabel = legacy ? "Switch to authored mountains…"
                : _mountainOpenError != null ? "Replace invalid regional settings…" : "Apply mountains";
            var needsApply = current == null || legacy || _mountainDraftDirty || !current.DeviceMatches;
            using (new EditorGUI.DisabledScope(!CanEditMountains || !needsApply))
                if (GUILayout.Button(applyLabel)) QueueApplyMountains();
            using (new EditorGUI.DisabledScope(MountainBusy || !_mountainDraftDirty))
                if (GUILayout.Button("Revert unapplied edits") &&
                    EditorUtility.DisplayDialog("Revert mountains", "Discard unapplied mountain edits?", "Revert", "Cancel"))
                    ResetMountainDraft(current);

            EditorGUILayout.Space(12f);
            EditorGUILayout.LabelField("Regional terrain", EditorStyles.boldLabel);
            var regions = _viewport.RegionSelection.OrderBy(r => r.y).ThenBy(r => r.x).ToArray();
            EditorGUILayout.LabelField($"{regions.Length} selected · 2 m samples", EditorStyles.wordWrappedLabel);
            var block = MountainGenerationBlock();
            if (block != null) EditorGUILayout.HelpBox(block, MessageType.Info);
            using (new EditorGUI.DisabledScope(MountainBusy || block != null || regions.Length == 0 || regions.Length > 4))
                if (GUILayout.Button(regions.Length == 1 ? "Generate & Preview" : "Generate selected regions"))
                    QueueAuthoredRegionBuild(regions, regions.Length == 1);
            using (new EditorGUI.DisabledScope(MountainBusy || block != null || SelectedMountainIndex() < 0
                || current == null || !current.IsAuthoredMountainPlan))
                if (GUILayout.Button("Preview summit region"))
                {
                    var m = _mountainDraft[SelectedMountainIndex()];
                    var world = _processedProvider.Definition;
                    var chunk = world.GetChunk(world.MinX + m.X, world.MinZ + m.Z);
                    var region = RegionalHeightmapProvider.GetRegion(world, chunk);
                    QueueAuthoredRegionBuild(new[] { region }, true);
                }
            using (new EditorGUI.DisabledScope(MountainBusy || regions.Length != 1
                || current == null || _regionalProvider == null || _mountainOpenError != null))
                if (GUILayout.Button("Preview committed region"))
                {
                    var region = regions[0];
                    QueueRegionalAction(() => OpenAuthoredRegionPreview(region));
                }
        }

        private void QueueApplyMountains()
        {
            if (!CanEditMountains) return;
            if (!EditorUtility.DisplayDialog("Apply mountains",
                "Commit the authored mountain collection as a new generation revision? Previous cached regions are retained. No detailed terrain is generated.",
                "Apply", "Cancel")) return;
            var snapshot = _mountainDraft.ToArray();
            QueueRegionalAction(() => ApplyMountainSnapshot(snapshot));
        }

        private void ApplyMountainSnapshot(AuthoredMountain[] snapshot)
        {
            if (_processedProvider == null || MountainLocked)
                throw new InvalidOperationException("Mountain settings cannot be applied now.");
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(RegionalSynthesisDefinition.AUTHORED_MOUNTAIN_SHADER_PATH);
            if (!SystemInfo.supportsComputeShaders || shader == null)
                throw new NotSupportedException("Authored mountain compute shader is unavailable.");
            var source = _processedProvider;
            if (_regionalSettings != null) _regionalSettings.ValidateCurrent(source);
            var selected = _selectedMountainId;
            var settings = RegionalSynthesisDefinition.CommitAuthoredMountains(source, snapshot);
            // Old settings must not be used once the new revision was published.
            ReleaseTerrainService();
            ReleaseRegional();
            try
            {
                _regionalProvider = new RegionalHeightmapProvider(source, settings, shader);
                _regionalSettings = settings;
                ResetMountainDraft(settings);
                _selectedMountainId = selected;
                if (SelectedMountainIndex() >= 0) _mountainTool = MountainTool.Select;
                _error = null;
                OpenTerrainService();
            }
            catch
            {
                ReleaseTerrainService();
                OpenRegional();
                OpenTerrainService();
                throw;
            }
            Repaint();
        }

        private void QueueAuthoredRegionBuild(Vector2Int[] regions, bool previewAfterBuild)
        {
            if (regions.Length == 0 || regions.Length > 4 || (previewAfterBuild && regions.Length != 1)) return;
            if (MountainGenerationBlock() != null) return;
            QueueRegionalAction(() =>
            {
                var block = MountainGenerationBlock();
                if (block != null) throw new InvalidOperationException(block);
                _regionalSettings.ValidateCurrent(_processedProvider);
                using var verifier = new RegionalHeightmapProvider(_processedProvider, _regionalSettings, null);
                for (var i = 0; i < regions.Length; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Regional terrain", $"Building region {regions[i]}", (float)i / regions.Length))
                        throw new OperationCanceledException($"Canceled after {i} regions; completed cores remain available.");
                    _regionalProvider.GetOrBuild(regions[i], out _);
                    var path = Path.Combine(RegionalSynthesisDefinition.DATA_PATH, "regions", _regionalSettings.Revision,
                        FormattableString.Invariant($"Region_{regions[i].x}_{regions[i].y}.bin"));
                    if (!File.Exists(path) || !verifier.TryRead(regions[i], out _, out _))
                        throw new IOException($"Regional core is missing; recover '{path}'.");
                }
                if (previewAfterBuild) OpenAuthoredRegionPreview(regions[0]);
                else EditorUtility.DisplayDialog("Regional terrain", $"Built or reused {regions.Length} regions.", "OK");
            });
        }

        private void OpenAuthoredRegionPreview(Vector2Int region)
        {
            _regionalSettings.ValidateCurrent(_processedProvider);
            var path = Path.Combine(RegionalSynthesisDefinition.DATA_PATH, "regions", _regionalSettings.Revision,
                FormattableString.Invariant($"Region_{region.x}_{region.y}.bin"));
            if (!File.Exists(path)) throw new IOException($"Regional core is missing; build or recover '{path}'.");
            using var reader = new RegionalHeightmapProvider(_processedProvider, _regionalSettings, null);
            if (!reader.TryRead(region, out var core, out var size))
                throw new InvalidOperationException($"Region {region} has not been built.");
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(DISPLAY_PATH);
            if (shader == null || !shader.isSupported) throw new NotSupportedException("The regional preview shader is unavailable.");
            Texture2D texture = null; Material material = null;
            try
            {
                texture = new Texture2D(size.x, size.y, TextureFormat.RFloat, false, true)
                { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                texture.SetPixelData(core, 0); texture.Apply(false, false);
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                material.SetFloat("_MinHeight", _processedProvider.Definition.MinHeight);
                material.SetFloat("_HeightRange", _processedProvider.Definition.MaxHeight - _processedProvider.Definition.MinHeight);
                material.SetFloat("_SeaLevel", _processedProvider.Processing.SeaLevel);
                material.SetFloat("_ContourInterval", 0f); material.SetFloat("_Hillshade", 1f);
                material.SetVector("_SampleStep", new Vector4(1f / size.x, 1f / size.y, 2f, 2f));
                material.SetVector("_UVScaleOffset", new Vector4((size.x - 1f) / size.x, (size.y - 1f) / size.y, 0.5f / size.x, 0.5f / size.y));
                ClearRegionalPreview();
                _regionalTexture = texture; _regionalMaterial = material; _regionalPreviewRegion = region;
                _regionalPreviewActive = true; texture = null; material = null;
            }
            finally { if (texture != null) DestroyImmediate(texture); if (material != null) DestroyImmediate(material); }
        }
    }
}
