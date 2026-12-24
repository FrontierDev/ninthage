using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using Game.Shared.Components;
using UnityEditor;
using UnityEngine;

using Game.Shared.Terrain;
namespace Game.Editor.Components
{
    internal static class TerrainTileGizmoDrawer
    {
        private static GUIStyle _labelStyle;

        [DrawGizmo(GizmoType.NonSelected | GizmoType.Selected | GizmoType.InSelectionHierarchy)]
        static void DrawGizmo(TerrainTileComponent tile, GizmoType gizmoType)
        {
            if (!tile.ShowPOIMarker)
                return;

            bool selected = (gizmoType & (GizmoType.Selected | GizmoType.InSelectionHierarchy)) != 0;

            if (string.IsNullOrWhiteSpace(tile.POILabel))
                return;

            if (_labelStyle == null)
            {
                _labelStyle = new GUIStyle(EditorStyles.boldLabel)
                {
                    alignment = TextAnchor.MiddleCenter
                };
            }

            _labelStyle.normal.textColor = selected
                ? tile.POIColor
                : new Color(tile.POIColor.r, tile.POIColor.g, tile.POIColor.b, 0.7f);
            _labelStyle.fontSize = Mathf.Max(1, tile.POITextSize);

            // Use terrain bounds center so the label is above the actual terrain surface,
            // regardless of where the GameObject pivot sits.
            Terrain terrain = tile.GetComponentInChildren<Terrain>();
            Vector3 origin;
            if (terrain != null)
            {
                Bounds b = terrain.terrainData.bounds;
                // bounds are in terrain-local space; transform to world space
                origin = terrain.transform.TransformPoint(b.center);
                origin.y = terrain.transform.position.y + b.max.y;
            }
            else
            {
                origin = tile.transform.position;
            }

            Vector3 markerPos = origin + Vector3.up * 100f;

            // Line from terrain surface to label
            Color lineColor = tile.POIColor;
            lineColor.a = selected ? 0.8f : 0.3f;
            using (new Handles.DrawingScope(lineColor))
                Handles.DrawLine(origin, markerPos, selected ? 2f : 1f);

            Handles.Label(markerPos, tile.POILabel, _labelStyle);
        }
    }

    [CustomEditor(typeof(TerrainTileComponent))]
    [CanEditMultipleObjects]
    public class TerrainTileComponentEditor : UnityEditor.Editor
    {
        private const string SHADER_KEY = "NinthAge.TerrainTile.PainterShaderGUID";

        private ComputeShader _painterShader;
        private AutoPaintSettings _settings;

        private void OnEnable()
        {
            // The shader reference is restored from the saved GUID, else found by name.
            var path = AssetDatabase.GUIDToAssetPath(EditorPrefs.GetString(SHADER_KEY, string.Empty));
            _painterShader = path.Length > 0 ? AssetDatabase.LoadAssetAtPath<ComputeShader>(path) : null;
            if (_painterShader == null) _painterShader = TerrainTileAutoPainter.DefaultShader();
            _settings = AutoPaintSettings.Load();
        }

        public override void OnInspectorGUI()
        {
            TerrainTileComponent terrainTile = (TerrainTileComponent)target;

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Terrain Tile Coordinates", EditorStyles.boldLabel);
            EditorGUILayout.Space();

            // Display coordinates in a nice formatted box
            EditorGUILayout.BeginHorizontal(GUI.skin.box);
            EditorGUILayout.LabelField("Tile Position", GUILayout.Width(80));
            EditorGUILayout.LabelField($"({terrainTile.TileX}, {terrainTile.TileZ})", EditorStyles.boldLabel);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space();
            EditorGUILayout.HelpBox("This component is only present in edit mode for debugging and organization purposes.", MessageType.Info);

            // ── Zone ──────────────────────────────────────────────
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Zone", EditorStyles.boldLabel);
            EditorGUILayout.Space();

            // Zone ID
            EditorGUI.BeginChangeCheck();
            int newZoneID = EditorGUILayout.IntField("Zone ID", terrainTile.ZoneID);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(terrainTile, "Set Zone ID");
                terrainTile.ZoneID = newZoneID;
                EditorUtility.SetDirty(terrainTile);
            }

            // Zone Definition asset reference
            EditorGUI.BeginChangeCheck();
            ZoneDefinition newZone = (ZoneDefinition)EditorGUILayout.ObjectField(
                "Zone Definition",
                terrainTile.ZoneDefinition,
                typeof(ZoneDefinition),
                allowSceneObjects: false);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(terrainTile, "Set Zone Definition");
                terrainTile.ZoneDefinition = newZone;
                EditorUtility.SetDirty(terrainTile);
            }

            DrawAutoPaint(terrainTile);

            // ── Map Marker ────────────────────────────────────────────────────
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Map Marker", EditorStyles.boldLabel);

            SerializedObject so = serializedObject;
            so.Update();
            EditorGUILayout.PropertyField(so.FindProperty("_showPOIMarker"), new GUIContent("Show Marker"));
            using (new EditorGUI.DisabledGroupScope(!terrainTile.ShowPOIMarker))
            {
                EditorGUILayout.PropertyField(so.FindProperty("_poiLabel"), new GUIContent("Label"));
                EditorGUILayout.PropertyField(so.FindProperty("_poiTextSize"), new GUIContent("Text Size"));
                EditorGUILayout.PropertyField(so.FindProperty("_poiColor"), new GUIContent("Color"));

                if (GUILayout.Button("Rename GameObject to Label"))
                {
                    if (!string.IsNullOrWhiteSpace(terrainTile.POILabel))
                    {
                        Undo.RecordObject(terrainTile.gameObject, "Rename to POI Label");
                        terrainTile.gameObject.name = terrainTile.POILabel;
                    }
                }
            }
            so.ApplyModifiedProperties();

            EditorGUILayout.Space();


        }

        // ── Auto-Paint ────────────────────────────────────────────────────────
        private void DrawAutoPaint(TerrainTileComponent terrainTile)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Auto-Paint", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            ComputeShader newShader = (ComputeShader)EditorGUILayout.ObjectField(
                new GUIContent("Auto-Paint Shader", "The TerrainTileAutoPaint compute shader asset."),
                _painterShader, typeof(ComputeShader), allowSceneObjects: false);
            if (EditorGUI.EndChangeCheck())
            {
                _painterShader = newShader;
                EditorPrefs.SetString(SHADER_KEY, newShader != null ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(newShader)) : string.Empty);
            }

            EditorGUI.BeginChangeCheck();
            var s = _settings;
            EditorGUILayout.LabelField("Classification Thresholds", EditorStyles.boldLabel);
            s.SlopeThreshold = EditorGUILayout.Slider(new GUIContent("Slope Threshold", "Slope in degrees above which a texel becomes mid-slope (dirt)."), s.SlopeThreshold, 0f, 90f);
            s.TalusThreshold = EditorGUILayout.Slider(new GUIContent("Talus Threshold", "Slope in degrees above which a concave texel becomes scree."), s.TalusThreshold, 0f, 90f);
            s.CliffThreshold = EditorGUILayout.Slider(new GUIContent("Cliff Threshold", "Slope in degrees above which a texel is rock face."), s.CliffThreshold, 0f, 90f);
            s.BlendWidth = EditorGUILayout.Slider(new GUIContent("Blend Width", "Half-width in degrees of each transition. Larger values give softer edges."), s.BlendWidth, 0f, 20f);
            s.TalusCurvatureMetres = EditorGUILayout.Slider(new GUIContent("Talus Curvature (m)", "How concave the ground must be, in metres, before scree appears."), s.TalusCurvatureMetres, 0f, 5f);
            s.SlopeBreakupDegrees = EditorGUILayout.Slider(new GUIContent("Slope Breakup (°)", "Noise added to the slope, so class edges are ragged and not contour stripes."), s.SlopeBreakupDegrees, 0f, 30f);

            EditorGUILayout.LabelField("Snow", EditorStyles.boldLabel);
            s.SnowElevation = EditorGUILayout.FloatField(new GUIContent("Elevation (m)", "Height at which snow begins to appear."), s.SnowElevation);
            s.SnowHeightBlend = EditorGUILayout.FloatField(new GUIContent("Height Blend (m)", "Half-width of the height fade in metres."), s.SnowHeightBlend);
            s.SnowSlopeLimit = EditorGUILayout.Slider(new GUIContent("Slope Limit", "Snow only appears on slopes below this angle."), s.SnowSlopeLimit, 0f, 90f);
            s.SnowSlopeBlend = EditorGUILayout.Slider(new GUIContent("Slope Blend", "Half-width in degrees of the slope fade."), s.SnowSlopeBlend, 0f, 20f);

            EditorGUILayout.LabelField("Ice", EditorStyles.boldLabel);
            s.IceElevation = EditorGUILayout.FloatField(new GUIContent("Elevation (m)", "Height at which ice begins to appear. It takes priority over snow."), s.IceElevation);
            s.IceHeightBlend = EditorGUILayout.FloatField(new GUIContent("Height Blend (m)", "Half-width of the height fade in metres."), s.IceHeightBlend);
            s.IceSlopeLimit = EditorGUILayout.Slider(new GUIContent("Slope Limit", "Ice only appears on slopes below this angle."), s.IceSlopeLimit, 0f, 90f);
            s.IceSlopeBlend = EditorGUILayout.Slider(new GUIContent("Slope Blend", "Half-width in degrees of the slope fade."), s.IceSlopeBlend, 0f, 20f);
            if (EditorGUI.EndChangeCheck())
            {
                _settings = s;
                _settings.Save();
            }

            EditorGUILayout.Space();

            var terrains = new List<Terrain>();
            foreach (var selected in targets)
            {
                var terrain = ((TerrainTileComponent)selected).GetComponentInChildren<Terrain>();
                if (terrain != null) terrains.Add(terrain);
            }
            var canPaint = _painterShader != null && terrains.Count == targets.Length;
            if (terrains.Count < targets.Length)
                EditorGUILayout.HelpBox("A Terrain component is required on this GameObject or a child.", MessageType.Warning);
            else if (_painterShader == null)
                EditorGUILayout.HelpBox("Assign the TerrainTileAutoPaint compute shader to enable auto-painting.", MessageType.Warning);

            if (targets.Length == 1 && terrains.Count == 1)
                EditorGUILayout.LabelField("Status", TerrainTileAutoPainter.IsPainted(terrains[0]) ? "Painted" : "Not painted (rule fallback)");

            using (new EditorGUI.DisabledGroupScope(!canPaint))
            {
                var label = targets.Length == 1 ? "Auto-Paint Terrain" : $"Auto-Paint {targets.Length} Tiles";
                if (GUILayout.Button(label, GUILayout.Height(30)))
                {
                    try
                    {
                        var painted = TerrainTileAutoPainter.PaintTiles(terrains, _settings, _painterShader);
                        AssetDatabase.SaveAssets();
                        EditorUtility.DisplayDialog("Auto-Paint Complete", $"Painted {painted} of {terrains.Count} tile(s).", "OK");
                    }
                    catch (System.Exception ex)
                    {
                        Debug.LogException(ex, terrainTile);
                        EditorUtility.DisplayDialog("Auto-Paint Failed", ex.Message, "OK");
                    }
                }
                if (GUILayout.Button("Clear Paint"))
                    foreach (var terrain in terrains) TerrainTileAutoPainter.ClearPaint(terrain);
            }
        }
    }
}
