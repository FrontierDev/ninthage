using Game.Editor.WorldEditorV2.Data;
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private enum FeatureTool { Select, AddPoint, AddPath, AddPolygon, MoveVertex, AppendVertex }
        private TerrainFeatureDocument _featureDocument;
        private string _featureError, _selectedFeatureID;
        private FeatureTool _featureTool;
        private TerrainFeatureGeometry _draftGeometry;
        private HydrologicalFeatureKind _draftHydrologyKind;
        private string _draftUpstreamID = "", _draftDownstreamID = "", _draftLakeID = "";
        private int _newHydrologyKind;
        private int _featureDrainageBackground;
        private readonly List<TerrainFeaturePosition> _featureDraft = new();
        private string _featureName = "";
        private int _featureVertex;
        private bool _featureEditing;
        private static readonly string[] FEATURE_MAP_VIEWS = { "Applied landforms", "Original heightmap" };
        private static readonly string[] FEATURE_FILTERS = { "All types", "Generic points", "Generic paths", "Generic polygons",
            "River sources", "River confluences", "River mouths", "River corridors", "Lakes", "Lake outlets", "Closed basins", "Drainage breaches" };
        private static readonly string[] HYDROLOGICAL_CREATION_TYPES = { "River source", "River confluence", "River mouth",
            "River corridor", "Lake", "Lake outlet", "Closed basin", "Drainage breach" };
        private static readonly string[] FEATURE_DRAINAGE_BACKGROUNDS = { "Elevation", "Contributing area",
            "Depression fill depth", "Flow direction", "Outlet catchments", "Filled depression IDs" };
        private bool _showTerrainFeatures = true, _showFeatureNames = true;
        private int _featureMapView, _featureFilter;
        private Vector2 _featureListScroll;
        private bool TerrainFeatureStage => _selectedStage == PipelineStage.TerrainFeatures;
        private bool CanEditTerrainFeatures => TerrainFeatureStage && _featureDocument != null
            && LandformCurrent && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode;
        private Texture2D TerrainFeatureMapPreview => _featureMapView == 1 ? null
            : HydrologyCurrent && _drainageViews != null && _featureDrainageBackground > 0
                ? _drainageViews[_featureDrainageBackground - 1]
            : _landformPreview != null ? _landformPreview : _resampledPreview != null ? _resampledPreview
            : _reconstructedPreview != null ? _reconstructedPreview
            : _dequantisedPreview != null ? _dequantisedPreview : _coastPreview;

        private static int FeatureCategory(TerrainFeatureGeometry geometry, HydrologicalFeatureKind kind)
            => kind == HydrologicalFeatureKind.None ? (int)geometry + 1 : (int)kind + 3;

        private static string FeatureTypeName(TerrainFeatureGeometry geometry, HydrologicalFeatureKind kind)
            => kind == HydrologicalFeatureKind.None ? $"Generic {geometry.ToString().ToLowerInvariant()}"
                : HydrologicalFeatureRules.Name(kind);

        private static Color HydrologicalColor(HydrologicalFeatureKind kind, TerrainFeatureGeometry geometry)
            => kind switch
            {
                HydrologicalFeatureKind.RiverSource => new Color(0.35f, 0.95f, 0.9f),
                HydrologicalFeatureKind.RiverConfluence => new Color(0.45f, 0.85f, 0.4f),
                HydrologicalFeatureKind.RiverMouth => new Color(0.35f, 0.65f, 1f),
                HydrologicalFeatureKind.RiverCorridor => new Color(0.25f, 0.8f, 1f),
                HydrologicalFeatureKind.Lake => new Color(0.35f, 0.55f, 1f),
                HydrologicalFeatureKind.LakeOutlet => new Color(0.7f, 0.85f, 1f),
                HydrologicalFeatureKind.ClosedBasin => new Color(0.75f, 0.55f, 1f),
                HydrologicalFeatureKind.DrainageBreach => new Color(1f, 0.55f, 0.3f),
                _ => FeatureColor(geometry)
            };

        private bool MatchesFeatureFilter(TerrainFeatureDefinition feature)
            => _featureFilter == 0 || FeatureCategory(feature.Geometry, feature.HydrologyKind) == _featureFilter;

        private void OpenTerrainFeatures()
        {
            _featureError = null;
            try { _featureDocument = TerrainFeatureDocument.Open(_provider.Definition, _provider.SourcePath); }
            catch (Exception exception) { _featureError = exception.Message; }
        }

        private void ReleaseTerrainFeatures()
        {
            ReleaseFeatureInspection();
            CancelFeatureDraft();
            _featureDocument = null;
            _selectedFeatureID = null;
            _featureError = null;
            _featureListScroll = Vector2.zero;
            _featureFilter = 0;
            _featureDrainageBackground = 0;
        }

        private void CancelFeatureDraft()
        {
            _featureTool = FeatureTool.Select;
            _featureDraft.Clear();
            _featureEditing = false;
            _featureName = "";
            _featureVertex = 0;
            _draftHydrologyKind = HydrologicalFeatureKind.None;
            _draftUpstreamID = _draftDownstreamID = _draftLakeID = "";
        }

        private TerrainFeatureDefinition SelectedTerrainFeature()
        {
            if (_featureDocument == null || _selectedFeatureID == null) return null;
            for (var i = 0; i < _featureDocument.Count; i++)
            {
                var feature = _featureDocument.GetFeature(i);
                if (feature.ID == _selectedFeatureID) return feature;
            }
            return null;
        }

        private void BeginFeature(TerrainFeatureGeometry geometry,
            HydrologicalFeatureKind kind = HydrologicalFeatureKind.None)
        {
            _profilePlacement = 0;
            CancelFeatureDraft();
            _selectedFeatureID = null;
            _draftGeometry = geometry;
            _draftHydrologyKind = kind;
            var category = FeatureCategory(geometry, kind);
            if (_featureFilter != 0 && _featureFilter != category)
            {
                _featureFilter = category;
                _featureListScroll = Vector2.zero;
            }
            _showTerrainFeatures = true;
            var suffix = 1;
            while (true)
            {
                var prefix = kind == HydrologicalFeatureKind.None ? geometry.ToString() : HydrologicalFeatureRules.Name(kind);
                _featureName = $"{prefix} {suffix++}";
                var used = false;
                for (var i = 0; i < _featureDocument.Count; i++)
                    if (string.Equals(_featureDocument.GetFeature(i).Name, _featureName,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        used = true;
                        break;
                    }
                if (!used) break;
            }
            _featureTool = geometry == TerrainFeatureGeometry.Point ? FeatureTool.AddPoint
                : geometry == TerrainFeatureGeometry.Path ? FeatureTool.AddPath : FeatureTool.AddPolygon;
            _featureError = null;
        }

        private void EditSelectedFeature(TerrainFeatureDefinition feature)
        {
            _profilePlacement = 0;
            CancelFeatureDraft();
            _featureEditing = true;
            _draftGeometry = feature.Geometry;
            _draftHydrologyKind = feature.HydrologyKind;
            _draftUpstreamID = feature.UpstreamID;
            _draftDownstreamID = feature.DownstreamID;
            _draftLakeID = feature.LakeID;
            _featureName = feature.Name;
            for (var i = 0; i < feature.VertexCount; i++) _featureDraft.Add(feature.GetVertex(i));
            _featureError = null;
        }

        private void SaveFeatureDraft()
        {
            try
            {
                var vertices = _featureDraft.ToArray();
                if (_featureEditing) _featureDocument.Replace(_selectedFeatureID, _featureName, vertices,
                    _draftHydrologyKind, _draftUpstreamID, _draftDownstreamID, _draftLakeID);
                else _selectedFeatureID = _featureDocument.Add(_featureName, _draftGeometry, vertices,
                    _draftHydrologyKind, _draftUpstreamID, _draftDownstreamID, _draftLakeID);
                if (_featureFilter != 0) _featureFilter = FeatureCategory(_draftGeometry, _draftHydrologyKind);
                CancelFeatureDraft();
                _featureError = null;
            }
            catch (Exception exception) { _featureError = exception.Message; }
            Repaint();
        }

        private void DeleteSelectedFeature(TerrainFeatureDefinition feature)
        {
            if (!EditorUtility.DisplayDialog("Delete terrain feature",
                $"Delete '{feature.Name}' from the authored document?", "Delete", "Cancel")) return;
            try
            {
                _featureDocument.Remove(feature.ID);
                _selectedFeatureID = null;
                _featureError = null;
            }
            catch (Exception exception) { _featureError = exception.Message; }
            Repaint();
        }

        private static Color FeatureColor(TerrainFeatureGeometry geometry)
            => geometry switch
        {
            TerrainFeatureGeometry.Point => new Color(1f, 0.78f, 0.28f),
            TerrainFeatureGeometry.Path => new Color(0.35f, 0.80f, 1f),
            _ => new Color(0.75f, 0.55f, 1f)
        };

        // Called only for a valid LMB mouse-down in the clipped map group.
        private void FeatureMapClick(double x, double z, double metresPerPoint)
        {
            if (!CanEditTerrainFeatures || !_featureDocument.Contains(x, z)) return;
            var point = new TerrainFeaturePosition(x, z);
            switch (_featureTool)
            {
                case FeatureTool.AddPoint:
                    if (_featureDraft.Count == 0) _featureDraft.Add(point);
                    else _featureDraft[0] = point;
                    break;
                case FeatureTool.AddPath:
                case FeatureTool.AddPolygon:
                case FeatureTool.AppendVertex:
                    if (_featureDraft.Count < TerrainFeatureDocument.MAX_VERTICES)
                        _featureDraft.Add(point);
                    break;
                case FeatureTool.MoveVertex:
                    _featureDraft[_featureVertex] = point;
                    _featureTool = FeatureTool.Select;
                    break;
                case FeatureTool.Select:
                    if (_featureEditing) return;
                    SelectFeatureAt(x, z, metresPerPoint);
                    break;
            }
            Repaint();
        }

        private static double SegmentDistanceSquared(double x, double z,
            TerrainFeaturePosition a, TerrainFeaturePosition b)
        {
            var dx = b.X - a.X;
            var dz = b.Z - a.Z;
            var length = dx * dx + dz * dz;
            var t = length == 0d ? 0d
                : Math.Clamp(((x - a.X) * dx + (z - a.Z) * dz) / length, 0d, 1d);
            var ox = x - a.X - t * dx;
            var oz = z - a.Z - t * dz;
            return ox * ox + oz * oz;
        }

        private void SelectFeatureAt(double x, double z, double metresPerPoint)
        {
            var tolerance = 12d * metresPerPoint;
            var best = tolerance * tolerance;
            string selected = null;
            // Last authored feature wins exact ties. Polygon outline only;
            // use inspector list to select its interior or overlapping feature.
            for (var i = _featureDocument.Count - 1; i >= 0; i--)
            {
                var feature = _featureDocument.GetFeature(i);
                if (!MatchesFeatureFilter(feature)) continue;
                for (var j = 0; j < feature.VertexCount; j++)
                {
                    var a = feature.GetVertex(j);
                    var b = j + 1 < feature.VertexCount ? feature.GetVertex(j + 1)
                        : feature.Geometry == TerrainFeatureGeometry.Polygon ? feature.GetVertex(0) : a;
                    var distance = SegmentDistanceSquared(x, z, a, b);
                    if (distance > best || distance == best && selected != null) continue;
                    best = distance;
                    selected = feature.ID;
                }
            }
            _selectedFeatureID = selected;
        }

        private static bool TryProject(TerrainFeaturePosition position,
            Func<double, double, Vector2> project, out Vector2 point)
        {
            point = default;
            if (!double.IsFinite(position.X) || !double.IsFinite(position.Z)) return false;
            point = project(position.X, position.Z);
            return float.IsFinite(point.x) && float.IsFinite(point.y);
        }

        private static void DrawFeatureGeometry(TerrainFeatureGeometry geometry, int count,
            Func<int, TerrainFeaturePosition> vertex, Func<double, double, Vector2> project,
            Color color, bool selected, int activeVertex)
        {
            var outline = new Color(0.06f, 0.08f, 0.10f, 0.95f);
            var width = selected ? 4f : 2.5f;

            // Draw all strokes before vertex symbols; a dark casing is readable
            // against both pale mountains and dark ocean on either background.
            for (var i = 0; i < count; i++)
            {
                if (i + 1 >= count && (geometry != TerrainFeatureGeometry.Polygon || count < 3)) continue;
                if (!TryProject(vertex(i), project, out var a)
                    || !TryProject(vertex((i + 1) % count), project, out var b)) continue;
                using (new Handles.DrawingScope(outline)) Handles.DrawLine(a, b, width + 3f);
                using (new Handles.DrawingScope(color)) Handles.DrawLine(a, b, width);
            }

            for (var i = 0; i < count; i++)
            {
                if (!TryProject(vertex(i), project, out var p)) continue;
                var pointFeature = geometry == TerrainFeatureGeometry.Point;
                var active = i == activeVertex;
                var radius = pointFeature ? (selected ? 9f : 7f) : active ? 7f : selected ? 5f : 3.5f;
                using (new Handles.DrawingScope(outline))
                    Handles.DrawSolidDisc(p, Vector3.forward, radius + 2f);
                if (selected || active)
                    using (new Handles.DrawingScope(Color.white))
                        Handles.DrawSolidDisc(p, Vector3.forward, radius + 0.5f);
                using (new Handles.DrawingScope(active ? Color.white : color))
                    Handles.DrawSolidDisc(p, Vector3.forward, selected || active ? radius - 1.5f : radius);
                if (pointFeature)
                    using (new Handles.DrawingScope(outline))
                        Handles.DrawSolidDisc(p, Vector3.forward, 2f);
            }
        }

        private static void DrawFeatureName(string name, TerrainFeaturePosition anchor,
            Func<double, double, Vector2> project, GUIStyle style, Color color, bool selected)
        {
            if (!TryProject(anchor, project, out var p)) return;
            var content = new GUIContent(name);
            var size = style.CalcSize(content);
            var rect = new Rect(p.x + 12f, p.y - 10f, size.x + 12f, 20f);
            EditorGUI.DrawRect(rect, new Color(0.05f, 0.07f, 0.09f, 0.92f));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 3f, rect.height), selected ? Color.white : color);
            GUI.Label(new Rect(rect.x + 7f, rect.y, rect.width - 9f, rect.height), content, style);
        }

        private void DrawTerrainFeatureOverlay(Func<double, double, Vector2> project)
        {
            if (_featureDocument == null || !_showTerrainFeatures) return;
            var labelStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                clipping = TextClipping.Clip
            };
            labelStyle.normal.textColor = Color.white;
            var selected = SelectedTerrainFeature();
            // First render ordinary geometry, then selected geometry or draft.
            for (var i = 0; i < _featureDocument.Count; i++)
            {
                var feature = _featureDocument.GetFeature(i);
                if (!MatchesFeatureFilter(feature) || feature.ID == _selectedFeatureID) continue;
                DrawFeatureGeometry(feature.Geometry, feature.VertexCount, feature.GetVertex,
                    project, HydrologicalColor(feature.HydrologyKind, feature.Geometry), false, -1);
                if (feature.HydrologyKind == HydrologicalFeatureKind.RiverCorridor)
                    DrawRiverGuideArrows(feature.VertexCount, feature.GetVertex, project, Color.white);
            }
            if (_showFeatureNames)
                for (var i = 0; i < _featureDocument.Count; i++)
                {
                    var feature = _featureDocument.GetFeature(i);
                    if (!MatchesFeatureFilter(feature) || feature.ID == _selectedFeatureID) continue;
                    DrawFeatureName(feature.Name, feature.GetVertex(0), project,
                        labelStyle, HydrologicalColor(feature.HydrologyKind, feature.Geometry), false);
                }

            if (selected != null && !_featureEditing && MatchesFeatureFilter(selected))
            {
                DrawFeatureGeometry(selected.Geometry, selected.VertexCount, selected.GetVertex,
                    project, HydrologicalColor(selected.HydrologyKind, selected.Geometry), true, -1);
                if (selected.HydrologyKind == HydrologicalFeatureKind.RiverCorridor)
                    DrawRiverGuideArrows(selected.VertexCount, selected.GetVertex, project, Color.white);
                DrawFeatureName(selected.Name, selected.GetVertex(0), project,
                    labelStyle, HydrologicalColor(selected.HydrologyKind, selected.Geometry), true);
            }
            if (_featureDraft.Count > 0)
            {
                DrawFeatureGeometry(_draftGeometry, _featureDraft.Count, i => _featureDraft[i],
                    project, Color.white, true, _featureEditing ? _featureVertex : -1);
                if (_draftHydrologyKind == HydrologicalFeatureKind.RiverCorridor)
                    DrawRiverGuideArrows(_featureDraft.Count, i => _featureDraft[i], project, Color.white);
                var draftName = _featureName + " (draft)";
                DrawFeatureName(draftName, _featureDraft[0], project,
                    labelStyle, Color.white, true);
            }
        }

        private static string HydrologicalIntent(HydrologicalFeatureKind kind) => kind switch
        {
            HydrologicalFeatureKind.RiverSource => "Intended river origin. No discharge or elevation assigned.",
            HydrologicalFeatureKind.RiverConfluence => "Required junction. Connect incoming and outgoing corridors separately.",
            HydrologicalFeatureKind.RiverMouth => "Intended drainage destination; water connection resolved later.",
            HydrologicalFeatureKind.RiverCorridor => "Directed guide, first vertex upstream to last downstream. Referenced endpoints are not snapped vertices.",
            HydrologicalFeatureKind.Lake => "Intended standing-water region; no water class, bed or level changed.",
            HydrologicalFeatureKind.LakeOutlet => "Intended outlet of the selected lake. Add downstream corridor separately.",
            HydrologicalFeatureKind.ClosedBasin => "Intended internally draining region; standing water not required.",
            HydrologicalFeatureKind.DrainageBreach => "Intended barrier-crossing location; no channel depth or terrain change.",
            _ => "Neutral geometry without hydrological meaning."
        };

        private string FeatureReferencePopup(string label, string current, Func<HydrologicalFeatureKind, bool> accepts)
        {
            var ids = new List<string> { "" };
            var names = new List<string> { "Select feature..." };
            for (var i = 0; i < _featureDocument.Count; i++)
            {
                var feature = _featureDocument.GetFeature(i);
                if (feature.ID == _selectedFeatureID || !accepts(feature.HydrologyKind)) continue;
                ids.Add(feature.ID);
                names.Add($"{feature.Name} [{HydrologicalFeatureRules.Name(feature.HydrologyKind)} · {feature.ID.Substring(0, 8)}]");
            }
            return ids[EditorGUILayout.Popup(label, Math.Max(0, ids.IndexOf(current)), names.ToArray())];
        }

        private string ReferenceName(string id)
        {
            for (var i = 0; i < _featureDocument.Count; i++)
            {
                var feature = _featureDocument.GetFeature(i);
                if (feature.ID == id) return feature.Name;
            }
            return "Not assigned";
        }

        private void DrawHydrologyDraftControls()
        {
            if (_featureEditing && SelectedTerrainFeature()?.HydrologyKind == HydrologicalFeatureKind.None)
            {
                var choices = new List<HydrologicalFeatureKind> { HydrologicalFeatureKind.None };
                var names = new List<string> { "Generic (no hydrological intent)" };
                for (var i = 1; i <= (int)HydrologicalFeatureKind.DrainageBreach; i++)
                {
                    var kind = (HydrologicalFeatureKind)i;
                    if (HydrologicalFeatureRules.Geometry(kind) != _draftGeometry) continue;
                    choices.Add(kind);
                    names.Add(HydrologicalFeatureRules.Name(kind));
                }
                var next = choices[EditorGUILayout.Popup("Hydrological type",
                    Math.Max(0, choices.IndexOf(_draftHydrologyKind)), names.ToArray())];
                if (next != _draftHydrologyKind)
                {
                    _draftHydrologyKind = next;
                    _draftUpstreamID = _draftDownstreamID = _draftLakeID = "";
                }
            }

            if (_draftHydrologyKind == HydrologicalFeatureKind.None) return;
            EditorGUILayout.LabelField(HydrologicalIntent(_draftHydrologyKind), EditorStyles.wordWrappedMiniLabel);
            if (_draftHydrologyKind == HydrologicalFeatureKind.RiverCorridor)
            {
                _draftUpstreamID = FeatureReferencePopup("Upstream", _draftUpstreamID, HydrologicalFeatureRules.IsUpstreamNode);
                _draftDownstreamID = FeatureReferencePopup("Downstream", _draftDownstreamID, HydrologicalFeatureRules.IsDownstreamNode);
                if (GUILayout.Button("Reverse guide vertices"))
                {
                    _featureDraft.Reverse();
                    if (_featureDraft.Count > 0) _featureVertex = _featureDraft.Count - 1 - _featureVertex;
                }
            }
            else if (_draftHydrologyKind == HydrologicalFeatureKind.LakeOutlet)
                _draftLakeID = FeatureReferencePopup("Owning lake", _draftLakeID, kind => kind == HydrologicalFeatureKind.Lake);
        }

        private bool HydrologyDraftReady => _draftHydrologyKind switch
        {
            HydrologicalFeatureKind.RiverCorridor => _draftUpstreamID.Length != 0 && _draftDownstreamID.Length != 0
                && _draftUpstreamID != _draftDownstreamID,
            HydrologicalFeatureKind.LakeOutlet => _draftLakeID.Length != 0,
            _ => true
        };

        private void DrawHydrologySelectedControls(TerrainFeatureDefinition feature)
        {
            if (feature.HydrologyKind == HydrologicalFeatureKind.None) return;
            EditorGUILayout.LabelField(HydrologicalIntent(feature.HydrologyKind), EditorStyles.wordWrappedMiniLabel);
            if (feature.HydrologyKind == HydrologicalFeatureKind.RiverCorridor)
            {
                DrawInspectorMetric("Upstream", ReferenceName(feature.UpstreamID));
                DrawInspectorMetric("Downstream", ReferenceName(feature.DownstreamID));
            }
            else if (feature.HydrologyKind == HydrologicalFeatureKind.LakeOutlet)
                DrawInspectorMetric("Owning lake", ReferenceName(feature.LakeID));
        }

        private static void DrawRiverGuideArrows(int count, Func<int, TerrainFeaturePosition> vertex,
            Func<double, double, Vector2> project, Color color)
        {
            using (new Handles.DrawingScope(color))
                for (var i = 1; i < count; i++)
                {
                    if (!TryProject(vertex(i - 1), project, out var a)
                        || !TryProject(vertex(i), project, out var b)) continue;
                    var delta = b - a;
                    if (delta.sqrMagnitude < 24f * 24f) continue;
                    var u = delta.normalized;
                    var normal = new Vector2(-u.y, u.x);
                    var tip = (a + b) * 0.5f + u * 4f;
                    var back = tip - u * 8f;
                    Handles.DrawLine(tip, back + normal * 4f, 2f);
                    Handles.DrawLine(tip, back - normal * 4f, 2f);
                }
        }

        private void DrawFeatureDraftControls()
        {
            DrawInspectorHeading(_featureEditing ? "Edit feature" : "New feature");
            _featureName = EditorGUILayout.TextField("Name", _featureName);
            DrawInspectorMetric("Type", FeatureTypeName(_draftGeometry, _draftHydrologyKind));
            DrawInspectorMetric("Geometry", _draftGeometry.ToString());
            DrawInspectorMetric("Vertices", _featureDraft.Count.ToString());
            if (_featureEditing)
            {
                if (_featureDraft.Count > 0)
                {
                    _featureVertex = EditorGUILayout.IntSlider("Vertex", _featureVertex, 0, _featureDraft.Count - 1);
                    var p = _featureDraft[_featureVertex];
                    EditorGUI.BeginChangeCheck();
                    var x = EditorGUILayout.DoubleField("World X (m)", p.X);
                    var z = EditorGUILayout.DoubleField("World Z (m)", p.Z);
                    if (EditorGUI.EndChangeCheck())
                        _featureDraft[_featureVertex] = new TerrainFeaturePosition(x, z);
                    if (GUILayout.Button("Move selected vertex on map")) _featureTool = FeatureTool.MoveVertex;
                    var minimum = _draftGeometry == TerrainFeatureGeometry.Point ? 1
                        : _draftGeometry == TerrainFeatureGeometry.Path ? 2 : 3;
                    using (new EditorGUI.DisabledScope(_featureDraft.Count <= minimum))
                        if (GUILayout.Button("Remove selected vertex"))
                        {
                            _featureDraft.RemoveAt(_featureVertex);
                            _featureVertex = Math.Min(_featureVertex, _featureDraft.Count - 1);
                            _featureTool = FeatureTool.Select;
                        }
                }
                if (_draftGeometry != TerrainFeatureGeometry.Point)
                    using (new EditorGUI.DisabledScope(_featureDraft.Count >= TerrainFeatureDocument.MAX_VERTICES))
                        if (GUILayout.Button("Append vertices on map")) _featureTool = FeatureTool.AppendVertex;
            }
            else
            {
                EditorGUILayout.LabelField(_draftGeometry == TerrainFeatureGeometry.Point
                    ? "Click the map to position the point."
                    : "Click the map for successive vertices. Save finishes the geometry; polygons close automatically.",
                    EditorStyles.wordWrappedLabel);
                using (new EditorGUI.DisabledScope(_featureDraft.Count == 0))
                    if (GUILayout.Button("Remove last vertex")) _featureDraft.RemoveAt(_featureDraft.Count - 1);
            }
            if (_featureTool == FeatureTool.MoveVertex || _featureTool == FeatureTool.AppendVertex)
                EditorGUILayout.LabelField(_featureTool == FeatureTool.MoveVertex
                    ? "Click the new position of the selected vertex."
                    : "Click successive positions to append vertices.", EditorStyles.wordWrappedMiniLabel);
            DrawHydrologyDraftControls();
            var required = _draftGeometry == TerrainFeatureGeometry.Point ? 1
                : _draftGeometry == TerrainFeatureGeometry.Path ? 2 : 3;
            using (new EditorGUI.DisabledScope(_featureDraft.Count < required || !HydrologyDraftReady))
                if (GUILayout.Button("Save feature")) SaveFeatureDraft();
            if (GUILayout.Button("Cancel draft")) CancelFeatureDraft();
        }

        private void DrawFeatureMapControls()
        {
            DrawInspectorHeading("Map view");
            var view = EditorGUILayout.Popup(Mathf.Clamp(_featureMapView, 0, 1), FEATURE_MAP_VIEWS);
            if (view != _featureMapView)
            {
                _featureMapView = view;
                Repaint();
            }
            if (_featureMapView == 1 && (_preview == null || !_preview.IsBuilt))
            {
                EditorGUILayout.HelpBox("Original heightmap preview is not ready.", MessageType.Info);
                using (new EditorGUI.DisabledScope(IsBusy || _preview == null))
                    if (GUILayout.Button("Build / retry original preview")) QueueBuild();
            }
            else if (_featureMapView == 1)
                EditorGUILayout.LabelField("Original imported elevations, before coastline conditioning or reconstruction.",
                    EditorStyles.wordWrappedMiniLabel);
            else
                EditorGUILayout.LabelField(_resampledPreview != null ? "Applied resampled elevation."
                    : _reconstructedPreview != null ? "Applied reconstructed elevation."
                    : _dequantisedPreview != null ? "Applied dequantised elevation."
                    : _coastPreview != null ? "Applied coastline elevation." : "Original heightmap fallback.",
                    EditorStyles.wordWrappedMiniLabel);

            if (_featureMapView == 0)
            {
                using (new EditorGUI.DisabledScope(!HydrologyCurrent))
                    _featureDrainageBackground = EditorGUILayout.Popup("Drainage background",
                        _featureDrainageBackground, FEATURE_DRAINAGE_BACKGROUNDS);
                if (_featureDrainageBackground != 0)
                    EditorGUILayout.LabelField(HydrologyCurrent
                        ? "Current analytical drainage background; authored geometry does not change it."
                        : "Drainage background unavailable or stale; showing elevation instead.",
                        EditorStyles.wordWrappedMiniLabel);
            }
            _showTerrainFeatures = EditorGUILayout.ToggleLeft("Show features", _showTerrainFeatures);
            using (new EditorGUI.DisabledScope(!_showTerrainFeatures))
                _showFeatureNames = EditorGUILayout.ToggleLeft("Show feature names", _showFeatureNames);
        }

        private void DrawFeatureList()
        {
            DrawInspectorHeading("Saved features");
            var nextFilter = EditorGUILayout.Popup("Feature type", _featureFilter, FEATURE_FILTERS);
            if (nextFilter != _featureFilter)
            {
                _featureFilter = nextFilter;
                _featureListScroll = Vector2.zero;
                var selected = SelectedTerrainFeature();
                if (selected != null && !MatchesFeatureFilter(selected)) _selectedFeatureID = null;
                Repaint();
            }

            var visible = 0;
            for (var i = 0; i < _featureDocument.Count; i++)
                if (MatchesFeatureFilter(_featureDocument.GetFeature(i))) visible++;
            EditorGUILayout.LabelField($"{visible:N0} of {_featureDocument.Count:N0} features", EditorStyles.miniLabel);

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            try
            {
                _featureListScroll.x = 0f;
                _featureListScroll = EditorGUILayout.BeginScrollView(_featureListScroll,
                    false, true, GUIStyle.none, GUI.skin.verticalScrollbar,
                    GUI.skin.scrollView, GUILayout.Height(196f), GUILayout.ExpandHeight(false));
                try
                {
                    if (visible == 0)
                        EditorGUILayout.LabelField("No matching features.", EditorStyles.wordWrappedMiniLabel);
                    var nameStyle = new GUIStyle(EditorStyles.label)
                    {
                        clipping = TextClipping.Clip,
                        fontStyle = FontStyle.Bold,
                        alignment = TextAnchor.MiddleLeft
                    };
                    var detailStyle = new GUIStyle(EditorStyles.miniLabel)
                    {
                        clipping = TextClipping.Clip,
                        alignment = TextAnchor.MiddleLeft
                    };
                    for (var i = 0; i < _featureDocument.Count; i++)
                    {
                        var feature = _featureDocument.GetFeature(i);
                        if (!MatchesFeatureFilter(feature)) continue;
                        var selected = feature.ID == _selectedFeatureID;
                        var rect = GUILayoutUtility.GetRect(1f, 34f, GUILayout.ExpandWidth(true));
                        if (Event.current.type == EventType.Repaint)
                        {
                            var background = selected ? new Color(0.22f, 0.36f, 0.50f, 0.80f)
                                : new Color(0.5f, 0.5f, 0.5f, i % 2 == 0 ? 0.09f : 0.03f);
                            EditorGUI.DrawRect(rect, background);
                            EditorGUI.DrawRect(new Rect(rect.x + 4f, rect.y + 7f, 4f, 20f),
                                HydrologicalColor(feature.HydrologyKind, feature.Geometry));
                            var contentX = rect.x + 14f;
                            var contentWidth = Mathf.Max(0f, rect.width - 19f);
                            GUI.Label(new Rect(contentX, rect.y + 1f, contentWidth, 17f),
                                feature.Name, nameStyle);
                            GUI.Label(new Rect(contentX, rect.y + 17f, contentWidth, 15f),
                                $"{FeatureTypeName(feature.Geometry, feature.HydrologyKind)}  •  {feature.VertexCount} {(feature.VertexCount == 1 ? "vertex" : "vertices")}",
                                detailStyle);
                        }
                        if (GUI.Button(rect, new GUIContent("", feature.Name), GUIStyle.none))
                        {
                            _selectedFeatureID = feature.ID;
                            Repaint();
                        }
                    }
                }
                finally { EditorGUILayout.EndScrollView(); }
            }
            finally { EditorGUILayout.EndVertical(); }
        }

        private void DrawTerrainFeatureControls()
        {
            DrawFeatureMapControls();
            if (!LandformCurrent)
                EditorGUILayout.HelpBox("Apply the current Reconstruction operations before editing features.", MessageType.Info);
            if (_featureDocument == null)
            {
                if (_provider != null && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode)
                    if (GUILayout.Button("Retry opening feature document")) OpenTerrainFeatures();
                return;
            }

            if (_featureDocument.ConvertedLegacyPoints != 0)
                EditorGUILayout.HelpBox($"{_featureDocument.ConvertedLegacyPoints:N0} former summit locations are now ordinary map points. No elevation constraints are applied. The original document is backed up when the next edit is saved.",
                    MessageType.Info);

            // During a draft the inspector stays focused on editing, rather
            // than permitting selection or filtering to lose the draft.
            if (_featureEditing || _featureTool != FeatureTool.Select)
            {
                using (new EditorGUI.DisabledScope(!CanEditTerrainFeatures))
                    DrawFeatureDraftControls();
                return;
            }

            DrawInspectorHeading("Create feature");
            using (new EditorGUI.DisabledScope(!CanEditTerrainFeatures))
            {
                EditorGUILayout.BeginHorizontal();
                try
                {
                    if (GUILayout.Button("Point", GUILayout.Height(28f))) BeginFeature(TerrainFeatureGeometry.Point);
                    if (GUILayout.Button("Path", GUILayout.Height(28f))) BeginFeature(TerrainFeatureGeometry.Path);
                    if (GUILayout.Button("Polygon", GUILayout.Height(28f))) BeginFeature(TerrainFeatureGeometry.Polygon);
                }
                finally { EditorGUILayout.EndHorizontal(); }
            }

            DrawInspectorHeading("Create hydrological feature");
            using (new EditorGUI.DisabledScope(!CanEditTerrainFeatures))
            {
                _newHydrologyKind = EditorGUILayout.Popup("Type", _newHydrologyKind, HYDROLOGICAL_CREATION_TYPES);
                var kind = (HydrologicalFeatureKind)(_newHydrologyKind + 1);
                EditorGUILayout.LabelField(HydrologicalIntent(kind), EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("Create " + HydrologicalFeatureRules.Name(kind)))
                    BeginFeature(HydrologicalFeatureRules.Geometry(kind), kind);
            }

            DrawFeatureProfileControls();

            // Browsing/filtering saved data remains available on stale results.
            DrawFeatureList();
            var selected = SelectedTerrainFeature();
            if (selected == null)
            {
                EditorGUILayout.LabelField("Select a feature in the list or on the map.", EditorStyles.wordWrappedMiniLabel);
                return;
            }

            DrawInspectorHeading("Selected feature");
            EditorGUILayout.LabelField(selected.Name, EditorStyles.wordWrappedLabel);
            DrawInspectorMetric("Type", FeatureTypeName(selected.Geometry, selected.HydrologyKind));
            DrawInspectorMetric("Geometry", selected.Geometry.ToString());
            DrawInspectorMetric("Vertices", selected.VertexCount.ToString());
            DrawHydrologySelectedControls(selected);
            if (selected.Geometry == TerrainFeatureGeometry.Point)
            {
                var p = selected.GetVertex(0);
                DrawInspectorMetric("World X", $"{p.X:F1} m");
                DrawInspectorMetric("World Z", $"{p.Z:F1} m");
            }
            using (new EditorGUI.DisabledScope(!CanEditTerrainFeatures))
            {
                EditorGUILayout.BeginHorizontal();
                try
                {
                    if (GUILayout.Button("Edit", GUILayout.Height(25f))) EditSelectedFeature(selected);
                    if (GUILayout.Button("Delete...", GUILayout.Height(25f))) DeleteSelectedFeature(selected);
                }
                finally { EditorGUILayout.EndHorizontal(); }
            }
        }

        private void DrawTerrainFeatureDiagnostics()
        {
            DrawInspectorHeading("Authored feature document");
            if (_featureDocument == null)
            {
                EditorGUILayout.LabelField("No loaded feature document.", EditorStyles.wordWrappedLabel);
                return;
            }
            var points = 0;
            var paths = 0;
            var polygons = 0;
            var hydrologicalCounts = new int[(int)HydrologicalFeatureKind.DrainageBreach + 1];
            for (var i = 0; i < _featureDocument.Count; i++)
            {
                var feature = _featureDocument.GetFeature(i);
                if (feature.HydrologyKind != HydrologicalFeatureKind.None)
                {
                    hydrologicalCounts[(int)feature.HydrologyKind]++;
                    continue;
                }
                switch (feature.Geometry)
                {
                    case TerrainFeatureGeometry.Point: points++; break;
                    case TerrainFeatureGeometry.Path: paths++; break;
                    case TerrainFeatureGeometry.Polygon: polygons++; break;
                }
            }
            DrawInspectorMetric("Revision", _featureDocument.Revision.ToString());
            DrawInspectorMetric("Generic points", points.ToString());
            DrawInspectorMetric("Generic paths", paths.ToString());
            DrawInspectorMetric("Generic polygons", polygons.ToString());
            for (var i = 1; i < hydrologicalCounts.Length; i++)
                DrawInspectorMetric(HydrologicalFeatureRules.Name((HydrologicalFeatureKind)i), hydrologicalCounts[i].ToString());
            EditorGUILayout.LabelField(_featureDocument.PathOnDisk, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("Saved hydrological intent is optional. It does not modify elevation, water or current analytical drainage.",
                EditorStyles.wordWrappedLabel);
        }
    }
}
