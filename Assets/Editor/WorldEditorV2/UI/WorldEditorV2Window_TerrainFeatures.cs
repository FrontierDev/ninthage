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
        private TerrainFeatureKind _draftKind;
        private MountainSummitSettings _draftSummit;
        private readonly List<TerrainFeaturePosition> _featureDraft = new();
        private string _featureName = "";
        private int _featureVertex;
        private bool _featureEditing;
        private static readonly string[] FEATURE_MAP_VIEWS = { "Resampled base", "Original heightmap",
            "Modified heightmap", "Elevation difference", "Constraint influence", "Slope", "Curvature" };
        private static readonly string[] FEATURE_FILTERS = { "All types", "Generic points", "Generic paths", "Generic polygons", "Mountain summits" };
        private bool _showTerrainFeatures = true, _showFeatureNames = true;
        private int _featureMapView, _featureFilter;
        private Vector2 _featureListScroll;
        private bool TerrainFeatureStage => _selectedStage == PipelineStage.TerrainFeatures;
        private bool CanEditTerrainFeatures => TerrainFeatureStage && _featureDocument != null
            && ResamplingCurrent && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode;
        private Texture2D TerrainFeatureMapPreview => _featureMapView == 1 ? null
            : _conditionedViews != null ? _conditionedViews[_featureMapView]
            : _resampledPreview != null ? _resampledPreview
            : _reconstructedPreview != null ? _reconstructedPreview
            : _dequantisedPreview != null ? _dequantisedPreview : _coastPreview;

        private static int FeatureCategory(TerrainFeatureKind kind, TerrainFeatureGeometry geometry)
            => kind == TerrainFeatureKind.MountainSummit ? 4 : (int)geometry + 1;

        private static string FeatureTypeName(TerrainFeatureKind kind, TerrainFeatureGeometry geometry)
            => kind == TerrainFeatureKind.MountainSummit ? "Mountain summit" : $"Generic {geometry.ToString().ToLowerInvariant()}";

        private bool MatchesFeatureFilter(TerrainFeatureDefinition feature)
            => _featureFilter == 0 || FeatureCategory(feature.Kind, feature.Geometry) == _featureFilter;

        private void OpenTerrainFeatures()
        {
            _featureError = null;
            try { _featureDocument = TerrainFeatureDocument.Open(_provider.Definition, _provider.SourcePath); }
            catch (Exception exception) { _featureError = exception.Message; }
        }

        private void ReleaseTerrainFeatures()
        {
            ReleaseFeatureConditioning();
            CancelFeatureDraft();
            _featureDocument = null;
            _selectedFeatureID = null;
            _featureError = null;
            _featureListScroll = Vector2.zero;
            _featureFilter = 0;
        }

        private void CancelFeatureDraft()
        {
            _featureTool = FeatureTool.Select;
            _featureDraft.Clear();
            _featureEditing = false;
            _featureName = "";
            _featureVertex = 0;
            _draftKind = TerrainFeatureKind.Generic;
            _draftSummit = default;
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

        private void BeginFeature(TerrainFeatureGeometry geometry, TerrainFeatureKind kind = TerrainFeatureKind.Generic)
        {
            _profilePlacement = 0;
            CancelFeatureDraft();
            _selectedFeatureID = null;
            _draftGeometry = geometry;
            _draftKind = kind;
            _draftSummit = kind == TerrainFeatureKind.MountainSummit
                ? MountainSummitSettings.CreateDefault(0f) : default;
            var category = FeatureCategory(kind, geometry);
            if (_featureFilter != 0 && _featureFilter != category)
            {
                _featureFilter = category;
                _featureListScroll = Vector2.zero;
            }
            _showTerrainFeatures = true;
            var suffix = 1;
            while (true)
            {
                var prefix = kind == TerrainFeatureKind.MountainSummit ? "Summit" : geometry.ToString();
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
            _draftKind = feature.Kind;
            _draftSummit = feature.Summit;
            _featureName = feature.Name;
            for (var i = 0; i < feature.VertexCount; i++) _featureDraft.Add(feature.GetVertex(i));
            _featureError = null;
        }

        private void SaveFeatureDraft()
        {
            try
            {
                var vertices = _featureDraft.ToArray();
                if (_draftKind == TerrainFeatureKind.MountainSummit)
                    ValidateSummitPlacement(vertices);
                if (_featureEditing) _featureDocument.Replace(_selectedFeatureID, _featureName, vertices, _draftSummit);
                else _selectedFeatureID = _featureDocument.Add(_featureName, _draftGeometry, vertices, _draftKind, _draftSummit);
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

        private static Color FeatureColor(TerrainFeatureKind kind, TerrainFeatureGeometry geometry)
            => kind == TerrainFeatureKind.MountainSummit ? new Color(1f, 0.52f, 0.23f) : geometry switch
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
                    if (_featureDraft.Count == 0)
                    {
                        if (_draftKind == TerrainFeatureKind.MountainSummit)
                        {
                            if (!TrySummitReferences(point, out var original, out _))
                            {
                                _featureError = "Original summit elevation is unavailable.";
                                return;
                            }
                            _draftSummit = MountainSummitSettings.CreateDefault(original);
                        }
                        _featureDraft.Add(point);
                    }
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

        private static void DrawFeatureGeometry(TerrainFeatureKind kind, TerrainFeatureGeometry geometry, int count,
            Func<int, TerrainFeaturePosition> vertex, Func<double, double, Vector2> project,
            Color color, bool selected, int activeVertex)
        {
            var outline = new Color(0.06f, 0.08f, 0.10f, 0.95f);
            if (kind == TerrainFeatureKind.MountainSummit && count == 1)
            {
                if (TryProject(vertex(0), project, out var centre))
                    DrawSummitMarker(centre, color, selected, outline);
                return;
            }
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

        private static void DrawSummitMarker(Vector2 centre, Color color, bool selected, Color outline)
        {
            var radius = selected ? 11f : 9f;
            void Triangle(float r, Color fill)
            {
                using (new Handles.DrawingScope(fill))
                    Handles.DrawAAConvexPolygon(
                        new Vector3(centre.x, centre.y - r, 0f),
                        new Vector3(centre.x - r, centre.y + r * 0.8f, 0f),
                        new Vector3(centre.x + r, centre.y + r * 0.8f, 0f));
            }
            Triangle(radius + 2.5f, outline);
            if (selected) Triangle(radius + 0.5f, Color.white);
            Triangle(selected ? radius - 1.5f : radius, color);
        }

        private static void DrawSummitRadii(TerrainFeaturePosition position, MountainSummitSettings summit,
            Func<double, double, Vector2> project)
        {
            if (!TryProject(position, project, out var centre)) return;
            void Ring(float metres, Color color)
            {
                if (!float.IsFinite(metres) || metres <= 0f || metres > MountainSummitSettings.MAX_INFLUENCE_RADIUS
                    || !TryProject(new TerrainFeaturePosition(position.X + metres, position.Z), project, out var edge))
                    return;
                var radius = Vector2.Distance(centre, edge);
                if (!float.IsFinite(radius) || radius <= 0f) return;
                // Draw in the existing GUI Handles scope. Use the same
                // thickness-capable DrawLine API as existing feature outlines.
                const int SEGMENTS = 64;
                for (var pass = 0; pass < 2; pass++)
                    using (new Handles.DrawingScope(pass == 0
                        ? new Color(0.06f, 0.08f, 0.10f, 0.85f) : color))
                    {
                        var previous = centre + new Vector2(radius, 0f);
                        for (var i = 1; i <= SEGMENTS; i++)
                        {
                            var angle = 2f * Mathf.PI * i / SEGMENTS;
                            var next = centre + radius * new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                            Handles.DrawLine(previous, next, pass == 0 ? 3f : 1.5f);
                            previous = next;
                        }
                    }
            }
            Ring(summit.InfluenceRadius, new Color(1f, 0.52f, 0.23f, 0.95f));
            Ring(summit.SummitRadius, Color.white);
        }

        private static string FeatureMapName(TerrainFeatureDefinition feature)
            => feature.Kind == TerrainFeatureKind.MountainSummit
                ? $"{feature.Name} · {feature.Summit.TargetElevation:F0} m" : feature.Name;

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
                DrawFeatureGeometry(feature.Kind, feature.Geometry, feature.VertexCount, feature.GetVertex,
                    project, FeatureColor(feature.Kind, feature.Geometry), false, -1);
            }
            if (_showFeatureNames)
                for (var i = 0; i < _featureDocument.Count; i++)
                {
                    var feature = _featureDocument.GetFeature(i);
                    if (!MatchesFeatureFilter(feature) || feature.ID == _selectedFeatureID) continue;
                    DrawFeatureName(FeatureMapName(feature), feature.GetVertex(0), project,
                        labelStyle, FeatureColor(feature.Kind, feature.Geometry), false);
                }

            if (selected != null && !_featureEditing && MatchesFeatureFilter(selected))
            {
                if (selected.Kind == TerrainFeatureKind.MountainSummit)
                    DrawSummitRadii(selected.GetVertex(0), selected.Summit, project);
                DrawFeatureGeometry(selected.Kind, selected.Geometry, selected.VertexCount, selected.GetVertex,
                    project, FeatureColor(selected.Kind, selected.Geometry), true, -1);
                DrawFeatureName(FeatureMapName(selected), selected.GetVertex(0), project,
                    labelStyle, FeatureColor(selected.Kind, selected.Geometry), true);
            }
            if (_featureDraft.Count > 0)
            {
                if (_draftKind == TerrainFeatureKind.MountainSummit)
                    DrawSummitRadii(_featureDraft[0], _draftSummit, project);
                DrawFeatureGeometry(_draftKind, _draftGeometry, _featureDraft.Count, i => _featureDraft[i],
                    project, _draftKind == TerrainFeatureKind.MountainSummit
                        ? FeatureColor(_draftKind, _draftGeometry) : Color.white,
                    true, _featureEditing ? _featureVertex : -1);
                var draftName = _draftKind == TerrainFeatureKind.MountainSummit
                    ? $"{_featureName} · {_draftSummit.TargetElevation:F0} m (draft)" : _featureName + " (draft)";
                DrawFeatureName(draftName, _featureDraft[0], project,
                    labelStyle, Color.white, true);
            }
        }

        // Bilinear references from immutable native arrays, not peak estimates.
        private bool TrySummitReferences(TerrainFeaturePosition position, out float original, out float reconstructed)
        {
            original = reconstructed = 0f;
            if (_reconstructedFields == null || !_featureDocument.Contains(position.X, position.Z)) return false;
            var field = _reconstructedFields;
            var source = field.Source;
            var u = Math.Clamp((position.X - source.MinX) / source.SpacingX, 0d, source.Width - 1d);
            var v = Math.Clamp((position.Z - source.MinZ) / source.SpacingZ, 0d, source.Depth - 1d);
            var x = Math.Min(source.Width - 2, (int)Math.Floor(u));
            var z = Math.Min(source.Depth - 2, (int)Math.Floor(v));
            var fx = u - x;
            var fz = v - z;
            double Bilinear(float a, float b, float c, float d)
            {
                var lower = a + ((double)b - a) * fx;
                var upper = c + ((double)d - c) * fx;
                return lower + (upper - lower) * fz;
            }
            original = (float)Bilinear(source.GetElevation(x, z), source.GetElevation(x + 1, z),
                source.GetElevation(x, z + 1), source.GetElevation(x + 1, z + 1));
            reconstructed = (float)Bilinear(field.GetElevation(x, z), field.GetElevation(x + 1, z),
                field.GetElevation(x, z + 1), field.GetElevation(x + 1, z + 1));
            return float.IsFinite(original) && float.IsFinite(reconstructed);
        }

        private void ValidateSummitPlacement(TerrainFeaturePosition[] vertices)
        {
            if (!CanEditTerrainFeatures || vertices.Length != 1 || !_draftSummit.IsValid
                || !_featureDocument.Contains(vertices[0].X, vertices[0].Z))
                throw new InvalidOperationException("Summit requires valid settings and a position within the current world.");
            var field = _resampledFields;
            var x = (int)Math.Clamp(Math.Floor((vertices[0].X - field.MinX) / field.Spacing + 0.5d), 0d, field.Width - 1d);
            var z = (int)Math.Clamp(Math.Floor((vertices[0].Z - field.MinZ) / field.Spacing + 0.5d), 0d, field.Depth - 1d);
            var height = new float[1];
            var type = new byte[1];
            field.ReadRegion(x, z, 1, 1, height, type);
            if (type[0] != CoastlineConditionedFields.LAND)
                throw new InvalidOperationException("The nearest current resampled sample is water. Place the summit on land.");
        }

        private void DrawSummitReferences(TerrainFeaturePosition position)
        {
            if (TrySummitReferences(position, out var original, out var reconstructed))
            {
                DrawInspectorMetric("Original elevation", $"{original:F1} m");
                DrawInspectorMetric("Reconstructed elevation", $"{reconstructed:F1} m");
                EditorGUILayout.LabelField(ElevationCurrent ? "Bilinear native-grid reference elevations."
                    : "Reference elevations from the last applied reconstruction (stale).",
                    EditorStyles.wordWrappedMiniLabel);
            }
            else EditorGUILayout.LabelField("Elevation references unavailable.", EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawSummitDraftSettings()
        {
            DrawInspectorHeading("Summit constraints");
            if (_featureDraft.Count != 1)
            {
                EditorGUILayout.LabelField("Place the summit on the map first. Target elevation starts at the original elevation.",
                    EditorStyles.wordWrappedMiniLabel);
                return;
            }
            DrawSummitReferences(_featureDraft[0]);
            var target = EditorGUILayout.FloatField("Target elevation (m)", _draftSummit.TargetElevation);
            var influence = EditorGUILayout.FloatField("Influence radius (m)", _draftSummit.InfluenceRadius);
            var radius = EditorGUILayout.FloatField("Summit radius (m)", _draftSummit.SummitRadius);
            EditorGUILayout.LabelField("Terrain preservation");
            var preservation = EditorGUILayout.Slider(_draftSummit.TerrainPreservation, 0f, 1f);
            if (GUILayout.Button("Use original elevation")
                && TrySummitReferences(_featureDraft[0], out var original, out _))
                target = Math.Clamp(original, MountainSummitSettings.MIN_ELEVATION, MountainSummitSettings.MAX_ELEVATION);
            _draftSummit = new MountainSummitSettings(target, influence, radius, preservation);
            if (!_draftSummit.IsValid)
                EditorGUILayout.HelpBox("Elevation: -10,000 to 10,000 m. Influence: 100–10,000 m. Summit radius: 16–2,000 m and smaller than influence radius. Preservation: 0–1.", MessageType.Warning);
            EditorGUILayout.LabelField("Outer orange ring: maximum influence extent. Inner white ring: summit neighbourhood. These are constraint bounds, not a mountain footprint or an elevation preview.",
                EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawFeatureDraftControls()
        {
            DrawInspectorHeading(_featureEditing ? "Edit feature" : "New feature");
            _featureName = EditorGUILayout.TextField("Name", _featureName);
            DrawInspectorMetric("Type", FeatureTypeName(_draftKind, _draftGeometry));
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
            var required = _draftGeometry == TerrainFeatureGeometry.Point ? 1
                : _draftGeometry == TerrainFeatureGeometry.Path ? 2 : 3;
            if (_draftKind == TerrainFeatureKind.MountainSummit) DrawSummitDraftSettings();
            using (new EditorGUI.DisabledScope(_featureDraft.Count < required
                || _draftKind == TerrainFeatureKind.MountainSummit && !_draftSummit.IsValid))
                if (GUILayout.Button("Save feature")) SaveFeatureDraft();
            if (GUILayout.Button("Cancel draft")) CancelFeatureDraft();
        }

        private void DrawFeatureMapControls()
        {
            DrawInspectorHeading("Map view");
            var available = _conditionedViews != null ? FEATURE_MAP_VIEWS
                : new[] { FEATURE_MAP_VIEWS[0], FEATURE_MAP_VIEWS[1] };
            var view = EditorGUILayout.Popup(Math.Min(_featureMapView, available.Length - 1), available);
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
            else if (_conditionedFields == null)
                EditorGUILayout.LabelField(_resampledPreview != null ? "Applied resampled elevation."
                    : _reconstructedPreview != null ? "Applied reconstructed elevation."
                    : _dequantisedPreview != null ? "Applied dequantised elevation."
                    : _coastPreview != null ? "Applied coastline elevation." : "Original heightmap fallback.",
                    EditorStyles.wordWrappedMiniLabel);
            DrawFeatureViewDescription();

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
                                FeatureColor(feature.Kind, feature.Geometry));
                            var contentX = rect.x + 14f;
                            var contentWidth = Mathf.Max(0f, rect.width - 19f);
                            GUI.Label(new Rect(contentX, rect.y + 1f, contentWidth, 17f),
                                feature.Name, nameStyle);
                            GUI.Label(new Rect(contentX, rect.y + 17f, contentWidth, 15f),
                                $"{FeatureTypeName(feature.Kind, feature.Geometry)}  •  {(feature.Kind == TerrainFeatureKind.MountainSummit ? $"{feature.Summit.TargetElevation:F0} m" : $"{feature.VertexCount} {(feature.VertexCount == 1 ? "vertex" : "vertices")}")}",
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
            if (!ResamplingCurrent)
                EditorGUILayout.HelpBox("Apply the current Reconstruction operations before editing features.", MessageType.Info);
            if (_featureDocument == null)
            {
                if (_provider != null && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode)
                    if (GUILayout.Button("Retry opening feature document")) OpenTerrainFeatures();
                return;
            }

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
                if (GUILayout.Button("Mountain summit", GUILayout.Height(28f)))
                    BeginFeature(TerrainFeatureGeometry.Point, TerrainFeatureKind.MountainSummit);
            }

            DrawFeatureApplicationControls();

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
            DrawInspectorMetric("Type", FeatureTypeName(selected.Kind, selected.Geometry));
            DrawInspectorMetric("Geometry", selected.Geometry.ToString());
            DrawInspectorMetric("Vertices", selected.VertexCount.ToString());
            if (selected.Geometry == TerrainFeatureGeometry.Point)
            {
                var p = selected.GetVertex(0);
                DrawInspectorMetric("World X", $"{p.X:F1} m");
                DrawInspectorMetric("World Z", $"{p.Z:F1} m");
                if (selected.Kind == TerrainFeatureKind.MountainSummit)
                {
                    DrawSummitReferences(p);
                    DrawInspectorMetric("Target elevation", $"{selected.Summit.TargetElevation:F1} m");
                    DrawInspectorMetric("Influence radius", $"{selected.Summit.InfluenceRadius:F0} m");
                    DrawInspectorMetric("Summit radius", $"{selected.Summit.SummitRadius:F0} m");
                    DrawInspectorMetric("Terrain preservation", $"{selected.Summit.TerrainPreservation:P0}");
                    EditorGUILayout.LabelField("Authored constraint. Inspect applied elevation and diagnostics separately.",
                        EditorStyles.wordWrappedMiniLabel);
                }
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
            DrawFeatureApplicationDiagnostics();
            DrawInspectorHeading("Authored feature document");
            if (_featureDocument == null)
            {
                EditorGUILayout.LabelField("No loaded feature document.", EditorStyles.wordWrappedLabel);
                return;
            }
            var points = 0;
            var paths = 0;
            var polygons = 0;
            var summits = 0;
            for (var i = 0; i < _featureDocument.Count; i++)
            {
                var feature = _featureDocument.GetFeature(i);
                if (feature.Kind == TerrainFeatureKind.MountainSummit)
                {
                    summits++;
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
            DrawInspectorMetric("Mountain summits", summits.ToString());
            EditorGUILayout.LabelField(_featureDocument.PathOnDisk, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("Saved generic geometry and summit constraints. Applied structural elevation is a separate session result; hydrology is not implemented.",
                EditorStyles.wordWrappedLabel);
        }
    }
}
