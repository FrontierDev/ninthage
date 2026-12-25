using System;
using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private static readonly string[] GEOLOGY_VIEWS =
        {
            "Imported elevation", "Geological province", "Formation", "Exposed bedrock",
            "Hydraulic erodibility", "Wind susceptibility", "Weathering susceptibility",
            "Rock competence", "Fracture susceptibility", "Bedding intensity", "Bedding dip",
            "Effective layer thickness"
        };
        private GeologyDocument _geologyApplied, _geologyDraft;
        private GeologyField _geologyField;
        private GeologyDocument.Settings _geologySettings = GeologyDocument.Settings.Default;
        private HeightmapTileProvider _geologyPreviewSource;
        private ContinentMaskSource _geologyPreviewMask;
        private Texture2D[] _geologyViews;
        private string _geologyKey, _geologyHash, _geologyError;
        private bool _geologyPending, _geologyBlocked, _geologyHasSample;
        private int _geologyView, _geologyPreviewWidth, _geologyPreviewDepth, _geologyLandCount;
        private double _geologyX, _geologyY, _geologyZ;
        private byte _geologyClass;
        private GeologyField.Sample _geologySample;
        private int _geologySelectedProvince = -1;
        private GeologyDocument _geologyProvinceEditOwner;
        private GeologyDocument.Province _geologyProvinceEdit;
        private bool _showGeologyAnchors = true;
        
        private bool GeologyStage => _selectedStage == PipelineStage.Geology;
        private bool GeologySaved => _geologyApplied != null && _geologyApplied.HasRegions
            && ReferenceEquals(_geologyApplied,_geologyDraft) && !_geologyBlocked;
        private bool GeologyPreviewCurrent => !_geologyBlocked && ImportComplete
            && _geologyField != null && ReferenceEquals(_geologyField.Document,_geologyDraft)
            && ReferenceEquals(_geologyPreviewSource,_provider) && ReferenceEquals(_geologyPreviewMask,_mask)
            && _geologyViews != null;
        private Texture2D GeologyMapPreview => _showGeologyStructure ? StructureMapPreview : GeologyPreviewCurrent && _geologyView > 0
            ? _geologyViews[_geologyView-1] : null;

        private bool GeologyProvinceSelected => GeologyPreviewCurrent
            && ReferenceEquals(_geologyProvinceEditOwner, _geologyDraft)
            && (uint)_geologySelectedProvince < (uint)_geologyDraft.ProvinceCount;
        private bool GeologyProvinceEditDirty => GeologyProvinceSelected
            && !_geologyProvinceEdit.Equals(_geologyDraft.GetProvince(_geologySelectedProvince));

        private void ResetGeologyProvinceEdit()
        {
            _geologySelectedProvince = -1;
            _geologyProvinceEditOwner = null;
            _geologyProvinceEdit = default;
        }
        private void SelectGeologyProvince(int id)
        {
            ResetGeologyProvinceEdit();
            if (!GeologyPreviewCurrent || (uint)id >= (uint)_geologyDraft.ProvinceCount) return;
            _geologySelectedProvince = id;
            _geologyProvinceEditOwner = _geologyDraft;
            _geologyProvinceEdit = _geologyDraft.GetProvince(id);
        }
        private bool ConfirmDiscardProvinceEdit()
            => !GeologyProvinceEditDirty || EditorUtility.DisplayDialog("Discard province edit",
                "Discard the unapplied province changes?", "Discard", "Cancel");

        private void ClearGeologyViews()
        {
            ResetGeologyProvinceEdit();
            DestroyDrainageViews(_geologyViews);
            _geologyViews = null;
            _geologyField = null;
            _geologyPreviewSource = null;
            _geologyPreviewMask = null;
            _geologyHasSample = false;
            _geologyPreviewWidth = _geologyPreviewDepth = _geologyLandCount = 0;
        }
        
        private void ReleaseGeology()
        {
            ReleaseGeologyStructure();
            ClearGeologyViews();
            _geologyApplied = _geologyDraft = null; _edenContext = null;
            _geologyKey = _geologyHash = _geologyError = null;
            _geologyBlocked = _geologyPending = false;
            _geologySettings = GeologyDocument.Settings.Default;
            _geologyView = 0;
            _showGeologyAnchors = true;
        }
        
        private void OpenGeology()
        {
            if (_provider == null) return;
            var previousHash = _geologyHash;
            try
            {
                var key = AzgaarEnvironmentalFields.TerrainKey(_provider.SourcePath);
                var document = GeologyStore.Open(_provider.Definition,key,out var hash);
                if (_geologyKey != key) ReleaseGeologyStructure();
                ClearGeologyViews();
                _geologyKey = key;
                _geologyHash = hash;
                _geologyApplied = _geologyDraft = document; _edenContext = null;
                _geologySettings = document != null ? document.Applied : GeologyDocument.Settings.Default;
                _geologyBlocked = false;
                _geologyError = null;
                _geologyView = 0;
            }
            catch (Exception e)
            {
                _geologyBlocked = true;
                _geologyError = e.Message;
            }
            finally
            {
                if (_geologyBlocked || previousHash != _geologyHash)
                {
                    ReleaseCoastline();
                    ReleaseWorldEden();
                }
            }
        }

        // Builds the map views and GeologyField from the saved document. Runs inside QueueGeology work
        // (or directly after OpenGeology in the same work item), never as its own queued item from there.
        private void BuildSavedGeologyViews()
        {
            if (_geologyBlocked || !ImportComplete || _geologyApplied == null || !_geologyApplied.HasRegions
                || !ReferenceEquals(_geologyApplied,_geologyDraft) || GeologyPreviewCurrent) return;
            BuildGeologyViews(_geologyDraft);
        }

        private void QueueGeology(Action work)
        {
            if (IsBusy || _provider == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var provider = _provider;
            var token = ++_actionToken;
            _geologyPending = true;
            _viewport?.CancelInteraction();
            EditorApplication.delayCall += () =>
            {
                if (this == null || token != _actionToken) return;
                try
                {
                    if (!_geologyPending || !ReferenceEquals(provider,_provider)
                        || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    work();
                    if (!_geologyBlocked) _geologyError = null;
                }
                catch (OperationCanceledException) { _geologyError = "Geology preview canceled."; }
                catch (Exception e) { _geologyError = e.Message; }
                finally
                {
                    EditorUtility.ClearProgressBar();
                    _geologyPending = false;
                    Repaint();
                }
            };
        }
        
        private void BuildGeologyViews(GeologyDocument document)
        {
            if (!document.HasRegions) throw new InvalidOperationException("Generate geological regions from the imported heightmap first.");
            var source = _provider;
            var mask = _mask;
            var field = new GeologyField(document);
            var pixels = GeologyPreview.Build(field,source,mask,p =>
            {
                if (EditorUtility.DisplayCancelableProgressBar("Geology","Build geological map views",p))
                    throw new OperationCanceledException();
            },out var width,out var depth,out var landCount);
            Texture2D[] views = null;
            try
            {
                views = CreateDerivedViews(pixels,width,depth);
                if (!ImportComplete || !ReferenceEquals(source,_provider) || !ReferenceEquals(mask,_mask)
                    || EditorApplication.isPlayingOrWillChangePlaymode)
                    throw new OperationCanceledException("Geology preview input changed.");
                ClearGeologyViews();
                _geologyDraft = document;
                _geologyField = field;
                _geologyPreviewSource = source;
                _geologyPreviewMask = mask;
                _geologyViews = views; views = null;
                _geologyPreviewWidth = width;
                _geologyPreviewDepth = depth;
                _geologyLandCount = landCount;
                if (_geologyView == 0) _geologyView = 3;
            }
            finally { DestroyDrainageViews(views); }
        }
        
        private void GenerateGeology()
        {
            if (_geologyBlocked || !ImportComplete || _geologyKey == null || !StructureCurrent) return;
            if (_geologyDraft != null && !EditorUtility.DisplayDialog("Regenerate geology",
                "Replace all geological region assignments and any staged edits using the original heightmap? Saved file is unchanged until Save.",
                "Regenerate","Cancel")) return;
            var settings = _geologySettings;
            var library = _geologyDraft;
            var guide = _geologyStructure;
            QueueGeology(() =>
            {
                if (!ReferenceEquals(guide,_geologyStructure) || !StructureCurrent
                    || AzgaarEnvironmentalFields.TerrainKey(_provider.SourcePath) != _geologyKey)
                    throw new InvalidOperationException("Structural guide or world source changed. Reopen the world and rebuild the guide.");
                void Progress(string label,float p)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Geology",label,p))
                        throw new OperationCanceledException();
                }
                var document = library == null
                    ? GeologyProvinceGenerator.Generate(_provider.Definition,_geologyKey,settings,guide,Progress)
                    : GeologyProvinceGenerator.Generate(_provider.Definition,library,settings,guide,Progress);
                BuildGeologyViews(document);
            });
        }
        
        private void SaveGeology()
        {
            if (!GeologyPreviewCurrent || GeologySaved || GeologyProvinceEditDirty || _checkpoints == null) return;
            var document = _geologyDraft;
            QueueGeology(() =>
            {
                if (!GeologyPreviewCurrent || !ReferenceEquals(document,_geologyDraft) || GeologyProvinceEditDirty || _checkpoints == null) return;
                if (AzgaarEnvironmentalFields.TerrainKey(_provider.SourcePath) != document.SourceKey)
                    throw new InvalidOperationException("World source changed. Reload the world.");
                var previousHash = _geologyHash;
                var hash = GeologyStore.Save(document,_geologyHash);
                _geologyApplied = document; _edenContext = null;
                _geologyHash = hash;
                if (previousHash != hash)
                {
                    ReleaseCoastline();
                    ReleaseWorldEden();
                }
            });
        }
        
        private void DiscardGeologyDraft()
        {
            var saved = _geologyApplied;
            QueueGeology(() =>
            {
                if (saved != null && saved.HasRegions)
                {
                    BuildGeologyViews(saved);
                    _geologySettings = saved.Applied;
                }
                else
                {
                    ClearGeologyViews();
                    _geologyDraft = saved;
                    _geologySettings = saved != null ? saved.Applied : GeologyDocument.Settings.Default;
                    _geologyView = 0;
                }
            });
        }

        private void GeologyClick(double x,double z,double metresPerPoint)
        {
            if (_showGeologyStructure)
            {
                StructureClick(x,z,metresPerPoint);
                return;
            }
            if (!GeologyStage || !GeologyPreviewCurrent || IsBusy
                || EditorApplication.isPlayingOrWillChangePlaymode || !_geologyDraft.Contains(x,z)) return;
            var id = _geologyField.ProvinceAt(x, z);
            if (id != _geologySelectedProvince)
            {
                if (!ConfirmDiscardProvinceEdit()) return;
                SelectGeologyProvince(id);
            }
            var world = _provider.Definition;
            var sourceX = (int)Math.Clamp(Math.Floor(
                (x - world.MinX) / world.Width * (world.SourceWidth - 1) + .5d),
                0d, world.SourceWidth - 1d);
            var sourceZ = (int)Math.Clamp(Math.Floor(
                (z - world.MinZ) / world.Depth * (world.SourceHeight - 1) + .5d),
                0d, world.SourceHeight - 1d);
            var mx = (int)((2L * sourceX * (_mask.Width - 1L)
                + world.SourceWidth - 1L) / (2L * (world.SourceWidth - 1L)));
            var mz = (int)((2L * sourceZ * (_mask.Height - 1L)
                + world.SourceHeight - 1L) / (2L * (world.SourceHeight - 1L)));
            var normalized = _provider.Sample(x,z);
            var height = world.MinHeight + normalized * ((double)world.MaxHeight - world.MinHeight);
            _geologyHasSample = _geologyField.TrySampleAt(x,height,z,out _geologySample);
            _geologyX=x; _geologyY=height; _geologyZ=z;
            _geologyClass = _mask.GetSample(mx,mz) == 0 ? CoastlineConditionedFields.OCEAN : CoastlineConditionedFields.LAND;
            Repaint();
        }
        
        private void DrawGeologyOverlay(Func<double,double,Vector2> project)
        {
            if (_showGeologyStructure)
            {
                DrawStructureOverlay(project);
                return;
            }
            if (!GeologyPreviewCurrent || Event.current.type != EventType.Repaint) return;
            if (_geologyHasSample)
            {
                var p = project(_geologyX, _geologyZ);
                if (float.IsFinite(p.x) && float.IsFinite(p.y))
                    using (new Handles.DrawingScope(Color.white)) Handles.DrawSolidDisc(p, Vector3.forward, 4f);
            }
            if (_showGeologyAnchors)
            {
                for (var i = 0; i < _geologyDraft.ProvinceCount; i++)
                {
                    var province = _geologyDraft.GetProvince(i);
                    var point = project(province.X, province.Z);
                    if (!float.IsFinite(point.x) || !float.IsFinite(point.y)) continue;
                    var selected = i == _geologySelectedProvince;
                    using (new Handles.DrawingScope(selected ? Color.white : (Color)GeologyPreview.Category(i)))
                    {
                        Handles.DrawWireDisc(point, Vector3.forward, selected ? 6f : 4f);
                        if (selected) Handles.DrawSolidDisc(point, Vector3.forward, 2f);
                    }
                }
            }
        }
        
        private void DrawGeologyHeader(float width)
        {
            var mode = GUILayout.Toolbar(_showGeologyStructure ? 1 : 0,
                new[] { "Geological model", "Structural guide" },GUILayout.Width(width));
            _showGeologyStructure = mode == 1;
            if (_showGeologyStructure)
            {
                using (new EditorGUI.DisabledScope(!StructureCurrent))
                    _structureView = EditorGUILayout.Popup(_structureView,STRUCTURE_VIEWS,GUILayout.Width(width));
            }
            else
            {
                using (new EditorGUI.DisabledScope(!GeologyPreviewCurrent))
                    _geologyView = EditorGUILayout.Popup(_geologyView,GEOLOGY_VIEWS,GUILayout.Width(width));
            }
        }
        
        private bool GeologyButton(string label)
            => GUILayout.Button(label,GUILayout.Width(_inspectorContentWidth),GUILayout.ExpandWidth(false));
        
        private void GeologyCaption(string label)
            => EditorGUILayout.LabelField(label,EditorStyles.wordWrappedMiniLabel,
                GUILayout.Width(_inspectorContentWidth),GUILayout.ExpandWidth(false));

        private void DrawGeologyControls()
        {
            if (_showGeologyStructure) { DrawStructureControls(); return; }
            DrawInspectorHeading("Geological model");
            DrawInspectorMetric("Saved document",_geologyApplied == null ? "Not saved" : _geologyApplied.HasRegions ? "Saved" : "Requires regeneration");
            if (_geologyDraft != null && !_geologyDraft.HasRegions)
                GeologyCaption("Saved geology uses the old seed-based assignment. Generate geological regions from the imported heightmap first. The existing file is unchanged until Save.");
            if (_geologyBlocked)
            {
                GeologyCaption("Saved geology could not be opened. Reload after repairing or moving the invalid file.");
                using (new EditorGUI.DisabledScope(IsBusy))
                    if (GeologyButton("Reload saved geology")
                        && (_geologyDraft == null || ReferenceEquals(_geologyApplied, _geologyDraft) && !GeologyProvinceEditDirty
                            || EditorUtility.DisplayDialog("Reload geology", "Discard unsaved geology?", "Reload", "Cancel")))
                        QueueGeology(() => { OpenGeology(); BuildSavedGeologyViews(); });
                return;
            }
            if (!ImportComplete || _checkpoints == null)
            {
                GeologyCaption("Import the heightmap and continent mask before generating geology.");
                return;
            }
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                var s = _geologySettings;
                var seed = EditorGUILayout.IntField("Seed",s.Seed);
                var spacing = EditorGUILayout.Slider("Lowland region spacing (m)",s.ProvinceSpacing,5000f,20000f);
                var elongation = EditorGUILayout.Slider("Directional growth preference",s.Elongation,1f,4f);
                var azimuth = EditorGUILayout.Slider("Fallback bedding azimuth (°)",s.Azimuth,0f,Mathf.Max(359.99f,s.Azimuth));
                var transition = EditorGUILayout.Slider("Contact blend width (m)",s.TransitionWidth,128f,512f);
                _geologySettings = new GeologyDocument.Settings(seed,spacing,elongation,azimuth,transition);
                GeologyCaption("Mountain systems are assigned as connected regions. Spacing controls lowland seeds; it does not split mountain ranges.");
                if (!StructureCurrent)
                {
                    GeologyCaption("Analyse the original heightmap in Structural guide before generating new provinces.");
                    if (GeologyButton("Open structural guide"))
                    {
                        _showGeologyStructure = true;
                    }
                }
                using (new EditorGUI.DisabledScope(!StructureCurrent))
                    if (GeologyButton("Generate geology")) GenerateGeology();
                if (_geologyDraft != null)
                {
                    if (!_geologySettings.Equals(_geologyDraft.Applied))
                        GeologyCaption("Generation settings changed. Generate to apply them; Save writes the existing document.");
                    DrawInspectorMetric("Draft", !_geologyDraft.HasRegions ? "Requires regeneration"
                        : GeologySaved ? (GeologyProvinceEditDirty ? "Saved; province edit unapplied" : "Saved") : "Unsaved");
                    DrawInspectorMetric("Provinces",_geologyDraft.ProvinceCount.ToString());
                    if (_geologyDraft.HasRegions)
                        DrawInspectorMetric("Region lattice",$"{_geologyDraft.Regions.Width} × {_geologyDraft.Regions.Depth}");
                    if (_geologyDraft.HasRegions && !GeologyPreviewCurrent && GeologyButton("Refresh geological maps"))
                    {
                        var document = _geologyDraft;
                        QueueGeology(() => BuildGeologyViews(document));
                    }
                    if (GeologyProvinceEditDirty) GeologyCaption("Apply or discard the selected province edit before saving.");
                    using (new EditorGUI.DisabledScope(!GeologyPreviewCurrent || GeologySaved || GeologyProvinceEditDirty))
                        if (GeologyButton("Save geological model")) SaveGeology();
                    using (new EditorGUI.DisabledScope(ReferenceEquals(_geologyApplied,_geologyDraft) && !GeologyProvinceEditDirty))
                        if (GeologyButton("Discard unsaved geology")
                            && (!GeologyProvinceEditDirty || EditorUtility.DisplayDialog("Discard geology", "Discard the staged province edit and any unsaved geology?", "Discard", "Cancel")))
                        {
                            if (ReferenceEquals(_geologyApplied,_geologyDraft)) SelectGeologyProvince(_geologySelectedProvince);
                            else DiscardGeologyDraft();
                        }
                }
                if (GeologyButton("Reload saved geology") && (_geologyDraft == null || ReferenceEquals(_geologyApplied,_geologyDraft) && !GeologyProvinceEditDirty
                    || EditorUtility.DisplayDialog("Reload geology","Discard unsaved geology?","Reload","Cancel")))
                    QueueGeology(() => { OpenGeology(); BuildSavedGeologyViews(); });
            }
            DrawGeologySample();
            DrawGeologyProvinceControls();
            GeologyCaption("Conceptual geology, not inferred actual rock. The approximately 128 m map can alias thin layers.");
            DrawGeologyLegend();
        }

        private void DrawGeologyProvinceControls()
        {
            if (!GeologyPreviewCurrent) return;
            DrawInspectorHeading("Province authoring");
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                _showGeologyAnchors = EditorGUILayout.ToggleLeft("Show geological reference points", _showGeologyAnchors);
                var labels = new string[_geologyDraft.ProvinceCount + 1];
                labels[0] = "Select province";
                for (var i = 0; i < _geologyDraft.ProvinceCount; i++)
                {
                    var p = _geologyDraft.GetProvince(i);
                    labels[i + 1] = $"{i + 1}: {_geologyDraft.GetFormation(p.FormationID).Name}";
                }
                var selected = GeologyProvinceSelected ? _geologySelectedProvince + 1 : 0;
                var next = EditorGUILayout.Popup("Province", selected, labels);
                if (next != selected && ConfirmDiscardProvinceEdit())
                {
                    SelectGeologyProvince(next - 1);
                    _geologyHasSample = false;
                }
                if (!GeologyProvinceSelected)
                {
                    GeologyCaption("Click a map region or select a province from the list.");
                    return;
                }

                var edit = _geologyProvinceEdit;
                var formations = new string[_geologyDraft.FormationCount];
                for (var i = 0; i < formations.Length; i++) formations[i] = _geologyDraft.GetFormation(i).Name;
                var formationID = EditorGUILayout.Popup("Formation", edit.FormationID, formations);
                DrawInspectorMetric("Reference X / Z", $"{edit.X:F1} / {edit.Z:F1} m");
                var y = EditorGUILayout.DoubleField("Reference Y (m)", edit.Y);
                y = double.IsFinite(y) ? Math.Clamp(y, -100000d, 100000d) : edit.Y;
                var azimuth = EditorGUILayout.Slider("Dip azimuth (°)", edit.DipAzimuth, 0f, Mathf.Max(359.99f, edit.DipAzimuth));
                var dip = EditorGUILayout.Slider("Dip (°)", edit.Dip, 0f, 80f);
                var wavelength = EditorGUILayout.Slider("Fold wavelength (m)", edit.FoldWavelength, 250f, 20000f);
                var maxAmplitude = (float)Math.Min(500d, .799d * wavelength / (2d * Math.PI));
                // Preserve valid untouched endpoint values from the saved model.
                var amplitude = wavelength == edit.FoldWavelength ? edit.FoldAmplitude : Mathf.Min(edit.FoldAmplitude, maxAmplitude);
                amplitude = EditorGUILayout.Slider("Fold amplitude (m)", amplitude, 0f,
                    Mathf.Max(maxAmplitude, wavelength == edit.FoldWavelength ? edit.FoldAmplitude : 0f));
                var phase = EditorGUILayout.Slider("Fold phase (cycles)", edit.Phase, 0f, .99999994f);
                _geologyProvinceEdit = new GeologyDocument.Province(formationID, edit.X, y, edit.Z, azimuth, dip, amplitude, wavelength, phase);

                var formation = _geologyDraft.GetFormation(formationID);
                DrawInspectorMetric("Bedding intensity", $"{formation.BeddingIntensity:F2}");
                DrawInspectorMetric("Sequence period", $"{formation.Period:F1} m");
                for (var i = 0; i < formation.LayerCount; i++)
                {
                    var layer = formation.GetLayer(i);
                    DrawInspectorMetric(_geologyDraft.GetRock(layer.RockID).Name, $"{layer.Thickness:F1} m");
                }
                if (formation.LayerCount == 1) GeologyCaption("Massive formation: orientation and fold parameters have no exposed bedding effect.");
                GeologyCaption("Formation and bedding edits apply to this assigned region; its geographical extent remains fixed.");
                if (GeologyProvinceEditDirty) GeologyCaption("Unapplied province edit. Map and point inspection still show the previous draft.");
                using (new EditorGUI.DisabledScope(!GeologyProvinceEditDirty))
                {
                    if (GeologyButton("Apply province edit")) ApplyGeologyProvinceEdit();
                    if (GeologyButton("Discard province edit")) SelectGeologyProvince(_geologySelectedProvince);
                }
            }
        }

        private void ApplyGeologyProvinceEdit()
        {
            if (!GeologyProvinceEditDirty || IsBusy) return;
            var document = _geologyDraft; var id = _geologySelectedProvince;
            var edit = _geologyProvinceEdit;
            QueueGeology(() =>
            {
                if (!GeologyPreviewCurrent || !ReferenceEquals(document, _geologyDraft)) return;
                var replacement = document.WithProvince(_provider.Definition, id, edit);
                BuildGeologyViews(replacement);
                SelectGeologyProvince(id);
            });
        }

        private void DrawGeologySample()
        {
            DrawInspectorHeading("Point inspection");
            GeologyCaption("Click the terrain map to inspect geology at the refined surface elevation.");
            if (!GeologyPreviewCurrent || !_geologyHasSample) return;
            var s = _geologySample; var document = _geologyField.Document;
            var formation = document.GetFormation(s.FormationID); var rock = document.GetRock(s.RockID);
            DrawInspectorMetric("World X / Y / Z", $"{_geologyX:N1} / {_geologyY:N1} / {_geologyZ:N1} m");
            DrawInspectorMetric("Surface", _geologyClass == CoastlineConditionedFields.LAND ? "Land" : "Water — bedrock beneath water");
            DrawInspectorMetric("Province", s.ProvinceID.ToString());
            DrawInspectorMetric("Formation / rock", $"{formation.Name} / {rock.Name}");
            DrawInspectorMetric("Stratigraphic coordinate", $"{s.StratigraphicCoordinate:F2} m");
            DrawInspectorMetric("Layer", (s.LayerID + 1).ToString());
            DrawInspectorMetric("Bedding", s.HasBedding
                ? $"{s.NominalThickness:F2} / {s.EffectiveThickness:F2} m nominal / effective; {s.DipAzimuth:F1}° azimuth, {s.Dip:F1}° dip"
                : "Massive");
            var m = s.Material;
            DrawInspectorMetric("Hydraulic / wind / weathering", $"{m.Hydraulic:F3} / {m.Wind:F3} / {m.Weathering:F3}");
            DrawInspectorMetric("Competence / fracture / bedding", $"{m.Competence:F3} / {m.Fracture:F3} / {m.BeddingIntensity:F3}");
            if (GeologyButton("Clear point")) _geologyHasSample = false;
        }

        private void GeologySwatch(Color32 colour, string label)
        {
            EditorGUILayout.BeginHorizontal(GUILayout.Width(_inspectorContentWidth));
            var rect = GUILayoutUtility.GetRect(16f, 16f, GUILayout.Width(16f), GUILayout.Height(16f));
            if (Event.current.type == EventType.Repaint) EditorGUI.DrawRect(rect, colour);
            GUILayout.Label(label, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.EndHorizontal();
        }

        private void DrawGeologyLegend()
        {
            if (!GeologyPreviewCurrent || _geologyView == 0) return;
            DrawInspectorHeading("Map legend");
            var document = _geologyField.Document;
            if (_geologyView == 1)
            {
                GeologyCaption($"{document.ProvinceCount} provinces; select a point to identify a province.");
                if (_geologyHasSample) GeologySwatch(GeologyPreview.Category(_geologySample.ProvinceID), $"Province {_geologySample.ProvinceID}");
            }
            else if (_geologyView == 2)
            {
                for (var i = 0; i < document.FormationCount; i++) GeologySwatch(GeologyPreview.Category(i), document.GetFormation(i).Name);
            }
            else if (_geologyView == 3)
            {
                for (var i = 0; i < document.RockCount; i++)
                { var rock = document.GetRock(i); GeologySwatch(GeologyPreview.RockColour(rock), rock.Name); }
            }
            else
            {
                GeologySwatch(new Color32(44, 80, 145, 255), _geologyView == 10 ? "0°" : _geologyView == 11 ? "0 m" : "0");
                GeologySwatch(new Color32(225, 203, 127, 255), _geologyView == 10 ? "45°" : _geologyView == 11 ? "100 m" : "0.5");
                GeologySwatch(new Color32(170, 61, 43, 255), _geologyView == 10 ? "90°" : _geologyView == 11 ? "≥200 m" : "1");
                if (_geologyView >= 10) GeologySwatch(new Color32(72, 76, 82, 255), "Massive");
            }
            GeologySwatch(GeologyPreview.WATER, "Water");
        }

        private void DrawGeologyDiagnostics()
        {
            if (_showGeologyStructure) { DrawStructureControls(); return; }
            DrawInspectorHeading("Geology diagnostics");
            GeologyCaption("Conceptual geology, not inferred actual rock. The approximately 128 m map can alias thin layers.");
            DrawInspectorMetric("Source key", _geologyKey ?? "Unavailable");
            DrawInspectorMetric("Saved hash", _geologyHash ?? "Not saved");
            DrawInspectorMetric("State", _geologyBlocked ? "Blocked" : _geologyDraft == null ? "No document"
                : !_geologyDraft.HasRegions ? "Requires regeneration" : GeologySaved ? "Saved" : "Unsaved draft");
            DrawInspectorMetric("Preview", GeologyPreviewCurrent ? "Current" : "Unavailable or stale");
            if (GeologyProvinceSelected)
            {
                var province = _geologyDraft.GetProvince(_geologySelectedProvince);
                DrawInspectorMetric("Selected province", $"{_geologySelectedProvince + 1}: {_geologyDraft.GetFormation(province.FormationID).Name}");
                DrawInspectorMetric("Province candidate", GeologyProvinceEditDirty ? "Unapplied" : "No pending edit");
            }
            if (_geologyDraft != null)
            {
                DrawInspectorMetric("Rocks / formations / provinces", $"{_geologyDraft.RockCount} / {_geologyDraft.FormationCount} / {_geologyDraft.ProvinceCount}");
                var s = _geologyDraft.Applied;
                DrawInspectorMetric("Generation", $"Seed {s.Seed}; lowland spacing {s.ProvinceSpacing:F0} m; directional preference {s.Elongation:F2}; fallback azimuth {s.Azimuth:F1}°");
                DrawInspectorMetric("Contact blend width", $"{s.TransitionWidth:F0} m");
            }
            if (GeologyPreviewCurrent)
            {
                DrawInspectorMetric("Preview dimensions", $"{_geologyPreviewWidth} × {_geologyPreviewDepth}; {_geologyLandCount:N0} land pixels");
                DrawInspectorMetric("Preview spacing X / Z", $"{_geologyDraft.Width / (_geologyPreviewWidth - 1):F1} / {_geologyDraft.Depth / (_geologyPreviewDepth - 1):F1} m");
            }
            DrawGeologyLegend();
        }
    }
}
