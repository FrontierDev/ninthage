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
    public class TerrainTileComponentEditor : UnityEditor.Editor
    {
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


    }
}
