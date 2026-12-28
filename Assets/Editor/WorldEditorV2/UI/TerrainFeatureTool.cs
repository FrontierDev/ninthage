using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using Game.Shared;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>Shows World Editor V2 authored feature geometry over terrain without changing it.</summary>
    internal sealed class TerrainFeatureTool : LocalTerrainTool
    {
        private const string CONFIG_PATH = "Assets/Data/GameConfiguration.asset";
        private const string WORLD_PATH = WorldAuthoringDefinition.DATA_PATH + "/world.json";
        private const string HEIGHTMAP_PATH = WorldAuthoringDefinition.DATA_PATH + "/heightmap.f32";
        private const float NEAR = 1500f;
        private const float FAR = 8000f;
        private const float LOOK_STEP = 150f;
        private const float DRAPE_STEP = 6f;
        private const float DRAPE_LIFT = 0.4f;
        private const float HANDLE_SIZE = 0.07f;
        private const int MAX_EDGE_SAMPLES = 64;
        private static readonly Color POINT_COLOUR = new(1f, 0.78f, 0.28f);
        private static readonly Color PATH_COLOUR = new(0.35f, 0.8f, 1f);
        private static readonly Color POLYGON_COLOUR = new(0.75f, 0.55f, 1f);
        private static readonly Color CASING_COLOUR = new(0.06f, 0.08f, 0.1f, 0.95f);
        private static readonly List<string> GEOMETRY_FILTERS = new() { "All", "Points", "Paths", "Polygons" };

        private TerrainFeatureDocument _document;
        private HeightmapTileProvider _provider;
        private WaterGround _ground;
        private string _selectedFeatureID, _error;
        private DateTime _worldStamp, _heightmapStamp, _featureStamp, _groundStamp;
        private bool _showFeatures = true, _showNames = true, _look = true;
        private Vector2 _pivot, _eye;
        private readonly List<TerrainFeatureDefinition> _near = new();
        private readonly List<(Color Colour, Vector3[] Points)> _far = new();
        private ScrollView _list;
        private ToolbarSearchField _search;
        private DropdownField _filter;
        private Label _count, _problem;
        private Button _frame;

        internal override string Title => "Features";
        internal override bool Dirty => false;

        internal override void Enable()
        {
            TerrainCallbacks.heightmapChanged += OnHeightsChanged;
            Undo.undoRedoPerformed += OnUndo;
            Reload();
        }

        internal override void Disable()
        {
            TerrainCallbacks.heightmapChanged -= OnHeightsChanged;
            Undo.undoRedoPerformed -= OnUndo;
            _provider?.Dispose();
            _provider = null;
            _document = null;
            _ground = null;
            _near.Clear();
            _far.Clear();
        }

        internal override void Leave() { }
        internal override bool Save() => true;
        internal override void Update() { }

        internal override void Reload()
        {
            var selectedID = _selectedFeatureID;
            _provider?.Dispose();
            _provider = null;
            _document = null;
            _ground = null;
            _error = null;
            _near.Clear();
            _far.Clear();
            _look = true;
            HeightmapTileProvider provider = null;

            try
            {
                var configuration = AssetDatabase.LoadAssetAtPath<GameConfiguration>(CONFIG_PATH);
                if (configuration == null)
                    throw new InvalidOperationException("GameConfiguration asset is missing.");

                provider = HeightmapTileProvider.Open(configuration);
                var document = TerrainFeatureDocument.Open(provider.Definition, provider.SourcePath);
                _provider = provider;
                provider = null;
                _document = document;
                _ground = WaterGround.Open();
                _worldStamp = File.GetLastWriteTimeUtc(WORLD_PATH);
                _heightmapStamp = File.GetLastWriteTimeUtc(HEIGHTMAP_PATH);
                _featureStamp = File.GetLastWriteTimeUtc(_document.PathOnDisk);
                _groundStamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
                _selectedFeatureID = Find(selectedID)?.ID;
            }
            catch (Exception exception)
            {
                _error = exception.Message;
                _selectedFeatureID = null;
                _worldStamp = _heightmapStamp = _featureStamp = _groundStamp = default;
                _provider?.Dispose();
                _provider = null;
                _document = null;
                _ground = null;
            }
            finally
            {
                provider?.Dispose();
            }

            RefreshList();
            SceneView.RepaintAll();
        }

        internal override void Focus()
        {
            if (_document == null)
            {
                Reload();
                return;
            }

            if (File.GetLastWriteTimeUtc(WORLD_PATH) != _worldStamp
                || File.GetLastWriteTimeUtc(HEIGHTMAP_PATH) != _heightmapStamp
                || File.GetLastWriteTimeUtc(_document.PathOnDisk) != _featureStamp)
            {
                Reload();
                return;
            }

            var stamp = File.GetLastWriteTimeUtc(TerrainChunkExport.MANIFEST_PATH);
            if (stamp == _groundStamp) return;
            _groundStamp = stamp;
            _ground = WaterGround.Open();
            _look = true;
            SceneView.RepaintAll();
        }

        internal override VisualElement Build()
        {
            var root = new VisualElement();
            root.style.flexGrow = 1f;
            LocalTerrainUI.Pad(root.style, 8f, 8f);

            var header = LocalTerrainUI.Row(true);
            header.Add(LocalTerrainUI.Heading("Authored terrain features"));
            header.Add(LocalTerrainUI.Spring());
            header.Add(LocalTerrainUI.Button("Refresh", "Reloads the World Editor V2 feature document.", Reload));
            root.Add(header);
            root.Add(LocalTerrainUI.Muted("Read-only preview. Author points, paths and polygons in Tools > World Editor V2 > Terrain features."));

            _problem = new Label();
            _problem.style.whiteSpace = WhiteSpace.Normal;
            _problem.style.color = LocalTerrainUI.WarningColour;
            root.Add(_problem);

            var options = LocalTerrainUI.Row(true);
            var show = new Toggle("Show features") { value = _showFeatures };
            show.RegisterValueChangedCallback(changed =>
            {
                _showFeatures = changed.newValue;
                SceneView.RepaintAll();
            });
            options.Add(show);
            var names = new Toggle("Show names") { value = _showNames };
            names.RegisterValueChangedCallback(changed =>
            {
                _showNames = changed.newValue;
                SceneView.RepaintAll();
            });
            options.Add(names);
            root.Add(options);

            var filters = LocalTerrainUI.Row();
            _search = new ToolbarSearchField { tooltip = "Search all saved feature names." };
            _search.style.flexGrow = 1f;
            _search.style.flexBasis = 0f;
            _search.RegisterValueChangedCallback(_ => RefreshList());
            filters.Add(_search);
            _filter = new DropdownField(GEOMETRY_FILTERS, 0) { tooltip = "Filter the list by geometry." };
            _filter.style.width = 112f;
            _filter.RegisterValueChangedCallback(_ => RefreshList());
            filters.Add(_filter);
            root.Add(filters);

            var actions = LocalTerrainUI.Row();
            _count = LocalTerrainUI.Muted("");
            actions.Add(_count);
            actions.Add(LocalTerrainUI.Spring());
            _frame = LocalTerrainUI.Button("Frame", "Frame the selected feature in Scene view.", () =>
            {
                if (Find(_selectedFeatureID) is { } feature) Frame(feature);
            });
            actions.Add(_frame);
            root.Add(actions);

            _list = LocalTerrainUI.Well();
            _list.style.flexGrow = 1f;
            root.Add(_list);
            RefreshList();
            return root;
        }

        private TerrainFeatureDefinition Find(string id)
        {
            if (_document == null || string.IsNullOrEmpty(id)) return null;
            for (var i = 0; i < _document.Count; i++)
            {
                var feature = _document.GetFeature(i);
                if (feature.ID == id) return feature;
            }
            return null;
        }

        private static Color Colour(TerrainFeatureGeometry geometry) => geometry switch
        {
            TerrainFeatureGeometry.Point => POINT_COLOUR,
            TerrainFeatureGeometry.Path => PATH_COLOUR,
            _ => POLYGON_COLOUR
        };

        private void RefreshList()
        {
            if (_list == null) return;
            _list.Clear();
            LocalTerrainUI.Show(_problem, !string.IsNullOrEmpty(_error));
            _problem.text = _error == null ? "" : $"Cannot read terrain features: {_error}";
            _frame.SetEnabled(Find(_selectedFeatureID) != null);
            if (_document == null)
            {
                _count.text = "No feature document";
                return;
            }

            var shown = 0;
            var filter = _filter?.index ?? 0;
            var search = _search?.value ?? "";
            for (var i = 0; i < _document.Count; i++)
            {
                var feature = _document.GetFeature(i);
                if (filter != 0 && (int)feature.Geometry != filter - 1
                    || feature.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0) continue;

                shown++;
                var selected = feature.ID == _selectedFeatureID;
                var row = LocalTerrainUI.Row();
                row.style.paddingLeft = row.style.paddingRight = 6f;
                row.style.paddingTop = row.style.paddingBottom = 5f;
                row.style.backgroundColor = LocalTerrainUI.RowColour(selected);
                row.Add(LocalTerrainUI.Dot(Colour(feature.Geometry)));

                var description = feature.HydrologyKind == HydrologicalFeatureKind.None
                    ? feature.Geometry.ToString()
                    : $"{feature.Geometry} · {HydrologicalFeatureRules.Name(feature.HydrologyKind)}";
                var content = new VisualElement();
                content.style.flexGrow = 1f;
                content.style.flexBasis = 0f;
                content.Add(LocalTerrainUI.Heading(feature.Name));
                content.Add(LocalTerrainUI.Muted(description));
                row.Add(content);
                row.RegisterCallback<MouseDownEvent>(click =>
                {
                    if (click.button != 0) return;
                    Select(feature.ID);
                    if (click.clickCount >= 2) Frame(feature);
                });
                _list.Add(row);
            }
            _count.text = $"{shown:N0} of {_document.Count:N0} features";
        }

        private void Select(string id)
        {
            if (_selectedFeatureID == id) return;
            _selectedFeatureID = id;
            _look = true;
            RefreshList();
            SceneView.RepaintAll();
        }

        private static void Bounds(TerrainFeatureDefinition feature, out double minX, out double minZ,
            out double maxX, out double maxZ)
        {
            var first = feature.GetVertex(0);
            minX = maxX = first.X;
            minZ = maxZ = first.Z;
            for (var i = 1; i < feature.VertexCount; i++)
            {
                var vertex = feature.GetVertex(i);
                minX = Math.Min(minX, vertex.X);
                minZ = Math.Min(minZ, vertex.Z);
                maxX = Math.Max(maxX, vertex.X);
                maxZ = Math.Max(maxZ, vertex.Z);
            }
        }

        private static double Distance(double minX, double minZ, double maxX, double maxZ, Vector2 point)
        {
            var dx = Math.Max(0d, Math.Max(minX - point.x, point.x - maxX));
            var dz = Math.Max(0d, Math.Max(minZ - point.y, point.y - maxZ));
            return Math.Sqrt(dx * dx + dz * dz);
        }

        private Vector3 Place(double x, double z)
        {
            float height;
            if (_ground == null || !_ground.Height((float)x, (float)z, out height))
                height = _provider.Sample(x, z);
            return new Vector3((float)x, height + DRAPE_LIFT, (float)z);
        }

        private Vector3[] Edge(TerrainFeaturePosition a, TerrainFeaturePosition b, bool detailed)
        {
            var dx = b.X - a.X;
            var dz = b.Z - a.Z;
            var distance = Math.Sqrt(dx * dx + dz * dz);
            var steps = detailed ? Math.Clamp((int)Math.Ceiling(distance / DRAPE_STEP), 1, MAX_EDGE_SAMPLES) : 1;
            var line = new Vector3[steps + 1];
            for (var i = 0; i <= steps; i++)
            {
                var fraction = (double)i / steps;
                line[i] = Place(a.X + dx * fraction, a.Z + dz * fraction);
            }
            return line;
        }

        private void LookAround(SceneView view)
        {
            _pivot = new Vector2(view.pivot.x, view.pivot.z);
            var camera = view.camera.transform.position;
            _eye = new Vector2(camera.x, camera.z);
            _look = false;
            _near.Clear();
            _far.Clear();

            if (_document == null) return;
            for (var i = 0; i < _document.Count; i++)
            {
                var feature = _document.GetFeature(i);
                Bounds(feature, out var minX, out var minZ, out var maxX, out var maxZ);
                var distance = Math.Min(Distance(minX, minZ, maxX, maxZ, _pivot),
                    Distance(minX, minZ, maxX, maxZ, _eye));
                if (distance < NEAR || feature.ID == _selectedFeatureID)
                {
                    _near.Add(feature);
                    continue;
                }
                if (distance >= FAR) continue;

                var count = feature.VertexCount + (feature.Geometry == TerrainFeatureGeometry.Polygon ? 1 : 0);
                var points = new Vector3[count];
                for (var j = 0; j < count; j++)
                {
                    var p = feature.GetVertex(j % feature.VertexCount);
                    points[j] = Place(p.X, p.Z);
                }
                _far.Add((Colour(feature.Geometry), points));
            }
        }

        private void Frame(TerrainFeatureDefinition feature)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return;
            Select(feature.ID);
            Bounds(feature, out var minX, out var minZ, out var maxX, out var maxZ);
            var x = (minX + maxX) * 0.5d;
            var z = (minZ + maxZ) * 0.5d;
            var centre = Place(x, z);
            var size = new Vector3(Mathf.Max((float)(maxX - minX), 8f), 8f,
                Mathf.Max((float)(maxZ - minZ), 8f));
            view.Frame(new Bounds(centre, size), false);
            SceneView.RepaintAll();
        }

        private void DrawFeature(TerrainFeatureDefinition feature, bool selected)
        {
            var colour = selected ? Color.Lerp(Colour(feature.Geometry), Color.white, 0.4f)
                : Colour(feature.Geometry);
            if (Event.current.type == EventType.Repaint)
            {
                if (feature.Geometry != TerrainFeatureGeometry.Point)
                {
                    var edges = feature.Geometry == TerrainFeatureGeometry.Polygon
                        ? feature.VertexCount : feature.VertexCount - 1;
                    for (var i = 0; i < edges; i++)
                    {
                        var a = feature.GetVertex(i);
                        var b = feature.GetVertex((i + 1) % feature.VertexCount);
                        var line = Edge(a, b, true);
                        Handles.color = CASING_COLOUR;
                        Handles.DrawAAPolyLine(selected ? 6f : 4f, line);
                        Handles.color = colour;
                        Handles.DrawAAPolyLine(selected ? 4f : 2f, line);
                    }
                }

                if (selected)
                    for (var i = 0; i < feature.VertexCount; i++)
                    {
                        var p = feature.GetVertex(i);
                        var place = Place(p.X, p.Z);
                        var size = HandleUtility.GetHandleSize(place) * HANDLE_SIZE;
                        Handles.color = Color.white;
                        Handles.CubeHandleCap(0, place, Quaternion.identity, size * 1.2f, EventType.Repaint);
                    }

                if (_showNames)
                {
                    var anchor = feature.GetVertex(0);
                    var place = Place(anchor.X, anchor.Z);
                    Handles.color = colour;
                    Handles.Label(place + Vector3.up * HandleUtility.GetHandleSize(place) * 0.22f, feature.Name);
                }
            }

            // One passive picking marker per feature; the authored vertices cannot be moved here.
            var first = feature.GetVertex(0);
            var point = Place(first.X, first.Z);
            var radius = HandleUtility.GetHandleSize(point) * HANDLE_SIZE;
            Handles.color = colour;
            if (selected)
            {
                if (Event.current.type == EventType.Repaint)
                {
                    Handles.color = CASING_COLOUR;
                    Handles.SphereHandleCap(0, point, Quaternion.identity, radius * 2.2f, EventType.Repaint);
                    Handles.color = colour;
                    Handles.SphereHandleCap(0, point, Quaternion.identity, radius * 1.5f, EventType.Repaint);
                }
            }
            else if (Handles.Button(point, Quaternion.identity, radius, radius * 1.6f, Handles.SphereHandleCap))
                Select(feature.ID);
        }

        internal override void OnSceneGui(SceneView view)
        {
            if (_document == null || _provider == null || !_showFeatures) return;
            var pivot = new Vector2(view.pivot.x, view.pivot.z);
            var camera = view.camera.transform.position;
            var eye = new Vector2(camera.x, camera.z);
            if (_look || Vector2.Distance(pivot, _pivot) > LOOK_STEP || Vector2.Distance(eye, _eye) > LOOK_STEP)
                LookAround(view);

            var oldColour = Handles.color;
            var oldZTest = Handles.zTest;
            try
            {
                Handles.zTest = CompareFunction.Always;
                if (Event.current.type == EventType.Repaint)
                    foreach (var (colour, points) in _far)
                    {
                        Handles.color = new Color(colour.r, colour.g, colour.b, 0.55f);
                        if (points.Length > 1) Handles.DrawAAPolyLine(2f, points);
                        else if (points.Length == 1)
                        {
                            var size = HandleUtility.GetHandleSize(points[0]) * HANDLE_SIZE;
                            Handles.SphereHandleCap(0, points[0], Quaternion.identity, size, EventType.Repaint);
                        }
                    }

                foreach (var feature in _near)
                    if (feature.ID != _selectedFeatureID) DrawFeature(feature, false);
                if (Find(_selectedFeatureID) is { } selected)
                    DrawFeature(selected, true);
            }
            finally
            {
                Handles.color = oldColour;
                Handles.zTest = oldZTest;
            }
        }

        private void OnHeightsChanged(Terrain terrain, RectInt region, bool synced)
        {
            if (!synced) return;
            _ground?.Forget(terrain);
            SceneView.RepaintAll();
        }

        private void OnUndo()
        {
            _ground?.Forget();
            SceneView.RepaintAll();
        }
    }
}
