using System.Collections.Generic;
using Game.Editor.WorldEditorV2.Data;
using Game.Shared.Components;
using UnityEditor;
using UnityEngine;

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

        private void OnEnable()
        {
            // The shader reference is restored from the saved GUID, else found by name.
            var path = AssetDatabase.GUIDToAssetPath(EditorPrefs.GetString(SHADER_KEY, string.Empty));
            _painterShader = path.Length > 0 ? AssetDatabase.LoadAssetAtPath<ComputeShader>(path) : null;
            if (_painterShader == null) _painterShader = TerrainTileAutoPainter.DefaultShader();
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

            DrawAutoPaint(terrainTile);

            DrawReapply();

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
            EditorGUILayout.LabelField("Bakes the World Editor's Texturing rules into this tile at 1 m. After changing the rules, press Update paint tables on the Final page, then Auto-Paint again.", EditorStyles.wordWrappedMiniLabel);

            EditorGUI.BeginChangeCheck();
            ComputeShader newShader = (ComputeShader)EditorGUILayout.ObjectField(
                new GUIContent("Auto-Paint Shader", "The TerrainTileAutoPaint compute shader asset."),
                _painterShader, typeof(ComputeShader), allowSceneObjects: false);
            if (EditorGUI.EndChangeCheck())
            {
                _painterShader = newShader;
                EditorPrefs.SetString(SHADER_KEY, newShader != null ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(newShader)) : string.Empty);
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
                        var painted = TerrainTileAutoPainter.PaintTiles(terrains, _painterShader);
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

        // ── Terrain edits ─────────────────────────────────────────────────────
        private void DrawReapply()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Terrain Edits", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("After sculpting in Unity, applies the export's cliff detail, form map, cliff and talus meshes and Auto-Paint to the edited parts only, across tile edges. Also in Window > Terrain Edits.", EditorStyles.wordWrappedMiniLabel);
            foreach (var selected in targets)
            {
                var terrain = ((TerrainTileComponent)selected).GetComponentInChildren<Terrain>();
                if (terrain == null || terrain.transform.Find(TerrainTileWaterApply.OBJECT_NAME) == null) continue;
                EditorGUILayout.HelpBox("Water is on this ground. Sculpt first and add water last: take it off with Tools > Local Terrain Editor > Remove water, sculpt, then apply it again.", MessageType.Info);
                break;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Roll Back To Last Apply")) ResetTiles(false);
                if (GUILayout.Button("Roll Back To World Editor Export")) ResetTiles(true);
            }
            if (!GUILayout.Button("Apply Export Detail To Edits", GUILayout.Height(30))) return;
            var terrains = new List<Terrain>();
            foreach (var selected in targets)
            {
                var terrain = ((TerrainTileComponent)selected).GetComponentInChildren<Terrain>();
                if (terrain != null) terrains.Add(terrain);
            }
            TerrainTileReapply.ShowReport(TerrainTileReapply.Apply(terrains));
            var plants = TerrainTilePlantApply.Refresh();   // the ground changed: rebuild the wilderness that no longer matches
            if (plants != null) Debug.Log(plants);
            GUIUtility.ExitGUI();   // the run opens, saves and closes scenes, so this inspector's targets may be gone
        }

        private void ResetTiles(bool toExport)
        {
            var terrains = new List<Terrain>();
            foreach (var selected in targets)
            {
                var terrain = ((TerrainTileComponent)selected).GetComponentInChildren<Terrain>();
                if (terrain != null) terrains.Add(terrain);
            }
            if (!TerrainTileReapply.ConfirmReset(terrains.Count, toExport)) return;
            TerrainTileReapply.ShowResetReport(TerrainTileReapply.Reset(terrains, toExport));
            var plants = TerrainTilePlantApply.Refresh();
            if (plants != null) Debug.Log(plants);
            GUIUtility.ExitGUI();
        }
    }
}
