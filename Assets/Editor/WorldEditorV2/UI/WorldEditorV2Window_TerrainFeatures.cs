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
        private readonly List<TerrainFeaturePosition> _featureDraft = new();
        private string _featureName = "";
        private int _featureVertex;
        private bool _featureEditing;
        private bool _showTerrainFeatures = true;
        private bool TerrainFeatureStage => _selectedStage == PipelineStage.TerrainFeatures;
        private bool CanEditTerrainFeatures => TerrainFeatureStage && _featureDocument != null
            && ResamplingCurrent && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode;
        private Texture2D TerrainFeatureMapPreview => _resampledPreview != null ? _resampledPreview
            : _reconstructedPreview != null ? _reconstructedPreview
            : _dequantisedPreview != null ? _dequantisedPreview : _coastPreview;

        private void OpenTerrainFeatures()
        {
            _featureError = null;
            try { _featureDocument = TerrainFeatureDocument.Open(_provider.Definition, _provider.SourcePath); }
            catch (Exception exception) { _featureError = exception.Message; }
        }

        private void ReleaseTerrainFeatures()
        {
            CancelFeatureDraft();
            _featureDocument = null;
            _selectedFeatureID = null;
            _featureError = null;
        }

        private void CancelFeatureDraft()
        {
            _featureTool = FeatureTool.Select;
            _featureDraft.Clear();
            _featureEditing = false;
            _featureName = "";
            _featureVertex = 0;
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

        private void BeginFeature(TerrainFeatureGeometry geometry)
        {
            CancelFeatureDraft();
            _selectedFeatureID = null;
            _draftGeometry = geometry;
            _featureName = geometry.ToString();
            _featureTool = geometry == TerrainFeatureGeometry.Point ? FeatureTool.AddPoint
                : geometry == TerrainFeatureGeometry.Path ? FeatureTool.AddPath : FeatureTool.AddPolygon;
            _featureError = null;
        }

        private void EditSelectedFeature(TerrainFeatureDefinition feature)
        {
            CancelFeatureDraft();
            _featureEditing = true;
            _draftGeometry = feature.Geometry;
            _featureName = feature.Name;
            for (var i = 0; i < feature.VertexCount; i++) _featureDraft.Add(feature.GetVertex(i));
            _featureError = null;
        }

        private void SaveFeatureDraft()
        {
            try
            {
                var vertices = _featureDraft.ToArray();
                if (_featureEditing) _featureDocument.Replace(_selectedFeatureID, _featureName, vertices);
                else _selectedFeatureID = _featureDocument.Add(_featureName, _draftGeometry, vertices);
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

        private static Color FeatureColor(TerrainFeatureGeometry geometry) => geometry switch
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
            var tolerance = 8d * metresPerPoint;
            var best = tolerance * tolerance;
            string selected = null;
            // Last authored feature wins exact ties. Polygon outline only;
            // use inspector list to select its interior or overlapping feature.
            for (var i = _featureDocument.Count - 1; i >= 0; i--)
            {
                var feature = _featureDocument.GetFeature(i);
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

        private static void DrawFeatureGeometry(TerrainFeatureGeometry geometry, int count,
            Func<int, TerrainFeaturePosition> vertex, Func<double, double, Vector2> project,
            Color color, bool selected, int activeVertex)
        {
            using (new Handles.DrawingScope(color))
            {
                for (var i = 0; i < count; i++)
                {
                    var a = vertex(i);
                    var p = project(a.X, a.Z);
                    if (i + 1 < count || geometry == TerrainFeatureGeometry.Polygon && count >= 3)
                    {
                        var b = vertex((i + 1) % count);
                        var q = project(b.X, b.Z);
                        Handles.DrawLine(p, q, selected ? 3f : 1.5f);
                    }
                    var radius = i == activeVertex ? 5f : selected ? 4f : 3f;
                    EditorGUI.DrawRect(new Rect(p.x - radius, p.y - radius, radius * 2f, radius * 2f),
                        i == activeVertex ? Color.white : color);
                }
            }
        }

        private void DrawTerrainFeatureOverlay(Func<double, double, Vector2> project)
        {
            if (_featureDocument == null || !_showTerrainFeatures) return;
            for (var i = 0; i < _featureDocument.Count; i++)
            {
                var feature = _featureDocument.GetFeature(i);
                var selected = feature.ID == _selectedFeatureID;
                if (selected && _featureEditing) continue;
                DrawFeatureGeometry(feature.Geometry, feature.VertexCount, feature.GetVertex,
                    project, FeatureColor(feature.Geometry), selected, -1);
            }
            if (_featureDraft.Count > 0)
                DrawFeatureGeometry(_draftGeometry, _featureDraft.Count, i => _featureDraft[i],
                    project, Color.white, true, _featureEditing ? _featureVertex : -1);
        }

        private void DrawFeatureDraftControls()
        {
            DrawInspectorHeading(_featureEditing ? "Edit feature" : "New feature");
            _featureName = EditorGUILayout.TextField("Name", _featureName);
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
            using (new EditorGUI.DisabledScope(_featureDraft.Count < required))
                if (GUILayout.Button("Save feature")) SaveFeatureDraft();
            if (GUILayout.Button("Cancel draft")) CancelFeatureDraft();
        }

        private void DrawTerrainFeatureControls()
        {
            if (!ResamplingCurrent)
                EditorGUILayout.HelpBox("Apply the current Reconstruction operations before editing features.", MessageType.Info);
            if (_featureDocument == null)
            {
                if (_provider != null && !IsBusy && !EditorApplication.isPlayingOrWillChangePlaymode)
                    if (GUILayout.Button("Retry opening feature document")) OpenTerrainFeatures();
                return;
            }

            _showTerrainFeatures = EditorGUILayout.ToggleLeft("Show features", _showTerrainFeatures);
            DrawInspectorMetric("Saved features", _featureDocument.Count.ToString());
            DrawInspectorMetric("Document revision", _featureDocument.Revision.ToString());
            EditorGUILayout.LabelField("Generic geometry only. Saved features do not modify elevation, water or drainage.",
                EditorStyles.wordWrappedLabel);

            using (new EditorGUI.DisabledScope(!CanEditTerrainFeatures))
            {
                if (_featureEditing || _featureTool != FeatureTool.Select)
                {
                    DrawFeatureDraftControls();
                    return;
                }
                DrawInspectorHeading("Create feature");
                if (GUILayout.Button("Add point")) BeginFeature(TerrainFeatureGeometry.Point);
                if (GUILayout.Button("Add path")) BeginFeature(TerrainFeatureGeometry.Path);
                if (GUILayout.Button("Add polygon")) BeginFeature(TerrainFeatureGeometry.Polygon);
                DrawInspectorHeading("Saved features");
                for (var i = 0; i < _featureDocument.Count; i++)
                {
                    var feature = _featureDocument.GetFeature(i);
                    if (GUILayout.Toggle(feature.ID == _selectedFeatureID,
                        $"{feature.Name} ({feature.Geometry})", GUI.skin.button))
                        _selectedFeatureID = feature.ID;
                }
                var selected = SelectedTerrainFeature();
                if (selected == null) return;
                DrawInspectorHeading("Selected feature");
                DrawInspectorMetric("Name", selected.Name);
                DrawInspectorMetric("Geometry", selected.Geometry.ToString());
                DrawInspectorMetric("Vertices", selected.VertexCount.ToString());
                if (GUILayout.Button("Edit feature")) EditSelectedFeature(selected);
                if (GUILayout.Button("Delete feature")) DeleteSelectedFeature(selected);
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
            for (var i = 0; i < _featureDocument.Count; i++)
                switch (_featureDocument.GetFeature(i).Geometry)
                {
                    case TerrainFeatureGeometry.Point: points++; break;
                    case TerrainFeatureGeometry.Path: paths++; break;
                    case TerrainFeatureGeometry.Polygon: polygons++; break;
                }
            DrawInspectorMetric("Revision", _featureDocument.Revision.ToString());
            DrawInspectorMetric("Points", points.ToString());
            DrawInspectorMetric("Paths", paths.ToString());
            DrawInspectorMetric("Polygons", polygons.ToString());
            EditorGUILayout.LabelField(_featureDocument.PathOnDisk, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("Saved geometry only; no feature-specific generation or hydrology is implemented.",
                EditorStyles.wordWrappedLabel);
        }
    }
}
