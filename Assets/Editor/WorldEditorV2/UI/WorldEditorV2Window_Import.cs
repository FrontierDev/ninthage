using Game.Editor.WorldEditorV2.Data;
using Game.Editor.WorldEditorV2.Heightmaps;
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    public sealed partial class WorldEditorV2Window
    {
        private void DrawImportControls()
        {
            if (_importOperation == 0)
            {
                DrawInspectorHeading("Elevation source");
                if (_provider == null || _showReplacement)
                {
                    DrawImport(_showReplacement || _sourceExists);
                    if (_provider != null && GUILayout.Button("Cancel replacement"))
                        _showReplacement = false;
                    return;
                }
                EditorGUILayout.LabelField("Heightmap imported.", EditorStyles.wordWrappedLabel);
                using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
                    if (GUILayout.Button("Replace heightmap…"))
                        _showReplacement = true;
                EditorGUILayout.Space(8f);
                if (GUILayout.Button("Continue to continent mask"))
                {
                    _importOperation = 1;
                    ResetInspectorScroll();
                }
            }
            else
            {
                DrawInspectorHeading("Continent mask");
                if (_provider == null || _showReplacement)
                {
                    EditorGUILayout.HelpBox("Import the elevation source or cancel its pending replacement first.", MessageType.Info);
                    return;
                }
                DrawMaskImport();
            }
        }

        private void DrawSourceDiagnostics()
        {
            if (_provider == null)
            {
                EditorGUILayout.LabelField("No imported heightmap.", EditorStyles.wordWrappedLabel);
                return;
            }
            var d = _provider.Definition;
            DrawInspectorMetric("Height samples", $"{d.SourceWidth:N0} × {d.SourceHeight:N0}");
            DrawInspectorMetric("World X × Z", $"{d.Width:N0} × {d.Depth:N0} m");
            DrawInspectorMetric("X spacing", $"{d.Width / (d.SourceWidth - 1):F2} m");
            DrawInspectorMetric("Z spacing", $"{d.Depth / (d.SourceHeight - 1):F2} m");
            DrawInspectorMetric("Elevation range", $"{d.MinHeight:G} to {d.MaxHeight:G} m");
            if (_mask == null)
                DrawInspectorMetric("Continent mask", _maskError != null ? "Invalid" : "Not imported");
            else
            {
                DrawInspectorMetric("Mask samples", $"{_mask.Width:N0} × {_mask.Height:N0}");
                DrawInspectorMetric("Mask land samples", $"{_mask.LandFraction:P1}");
                var same = _mask.Width == d.SourceWidth && _mask.Height == d.SourceHeight;
                DrawInspectorMetric("Source grids", same ? "Same dimensions" : "Different dimensions");
                DrawInspectorMetric("Alignment", AlignmentComplete ? "Aligned" : "Not built");
            }
        }

        private void DrawMaskImport()
        {
            EditorGUILayout.LabelField("White = land. Black = water. Use the same geographic extent as the heightmap.", EditorStyles.wordWrappedLabel);
            if (_maskThumbnail != null)
            {
                var rect = GUILayoutUtility.GetRect(1f, 100000f, 120f, 120f, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint)
                    GUI.DrawTexture(rect, _maskThumbnail, ScaleMode.ScaleToFit);
                EditorGUILayout.LabelField("Imported mask (native orientation)", EditorStyles.miniLabel);
            }
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                EditorGUILayout.LabelField("Mask texture");
                _maskTexture = (Texture2D)EditorGUILayout.ObjectField(_maskTexture, typeof(Texture2D), false);
                _maskFlipZ = EditorGUILayout.Toggle("Flip mask Z", _maskFlipZ);
                EditorGUILayout.LabelField("Flip Z independently if needed to match the imported heightmap.", EditorStyles.wordWrappedLabel);
                if (_maskTexture != null)
                {
                    DrawInspectorMetric("Draft samples", $"{_maskTexture.width} × {_maskTexture.height}");
                    if (_maskTexture.width != _provider.Definition.SourceWidth || _maskTexture.height != _provider.Definition.SourceHeight)
                        EditorGUILayout.HelpBox("Different sample dimensions. Both sources will share the same world extent; alignment is a separate stage.", MessageType.Info);
                }
                using (new EditorGUI.DisabledScope(_maskTexture == null))
                    if (GUILayout.Button(_maskExists ? "Replace continent mask…" : "Import continent mask"))
                        QueueMaskImport();
            }
        }

        private void DrawImport(bool replaceExisting)
        {
            _raw = EditorGUILayout.Toggle("16-bit RAW", _raw);
            if (_raw)
            {
                EditorGUILayout.LabelField("RAW file", EditorStyles.boldLabel);
                EditorGUILayout.LabelField(_rawPath, EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Browse"))
                    _rawPath = EditorUtility.OpenFilePanel("Select 16-bit RAW heightmap", "", "raw");
                EditorGUILayout.LabelField("Source samples");
                _sourceSize = EditorGUILayout.Vector2IntField(GUIContent.none, _sourceSize);
            }
            else
            {
                EditorGUILayout.HelpBox("Texture must be readable, linear and uncompressed.", MessageType.Info);
                EditorGUILayout.LabelField("Heightmap");
                _texture = (Texture2D)EditorGUILayout.ObjectField(_texture, typeof(Texture2D), false);
                if (_texture != null) _sourceSize = new Vector2Int(_texture.width, _texture.height);
                DrawInspectorMetric("Source samples", $"{_sourceSize.x} × {_sourceSize.y}");
            }
            EditorGUILayout.LabelField("Minimum chunk");
            _minChunk = EditorGUILayout.Vector2IntField(GUIContent.none, _minChunk);
            EditorGUILayout.LabelField("Chunk count");
            _chunks = EditorGUILayout.Vector2IntField(GUIContent.none, _chunks);
            EditorGUILayout.LabelField("Minimum elevation (m)");
            _minHeight = EditorGUILayout.FloatField(_minHeight);
            EditorGUILayout.LabelField("Maximum elevation (m)");
            _maxHeight = EditorGUILayout.FloatField(_maxHeight);
            _flipZ = EditorGUILayout.Toggle("Flip Z", _flipZ);
            EditorGUILayout.LabelField("Flip Z reverses the source's north/south direction.", EditorStyles.wordWrappedLabel);
            if (_configuration != null) DrawInspectorMetric("Draft extent", $"{(long)_chunks.x * _configuration.ChunkSize:N0} x {(long)_chunks.y * _configuration.ChunkSize:N0} m");
            using (new EditorGUI.DisabledScope(IsBusy || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button(replaceExisting ? "Replace world source" : "Import heightmap"))
                {
                    if (replaceExisting && !EditorUtility.DisplayDialog("Replace world source",
                        "Replace the imported heightmap and its coordinate mapping? This also removes the imported continent mask. The existing sources are retained if import fails.",
                        "Confirm", "Cancel")) return;
                    try
                    {
                        if (_configuration == null) throw new InvalidOperationException("GameConfiguration asset is missing.");
                        var raw = _raw;
                        var rawPath = _rawPath;
                        var texture = _texture;
                        var flipZ = _flipZ;
                        if (raw && string.IsNullOrWhiteSpace(rawPath)) throw new InvalidOperationException("Choose a RAW heightmap file before importing.");
                        if (!raw && texture == null) throw new InvalidOperationException("Select a heightmap texture before importing.");
                        var definition = new WorldAuthoringDefinition(_sourceSize.x, _sourceSize.y, _minChunk, _chunks,
                            _configuration.ChunkSize, _minHeight, _maxHeight);
                        definition.Validate(_configuration);
                        var token = ++_actionToken;
                        _importPending = true;
                        EditorApplication.delayCall += () =>
                        {
                            if (this == null || token != _actionToken || !_importPending) return;
                            var buildPreview = false;
                            try
                            {
                                if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Heightmap import is unavailable in Play Mode.");
                                if (replaceExisting) ReleaseWorld();
                                if (raw) HeightmapImporter.ImportRaw16(rawPath, definition, _configuration, flipZ, replaceExisting);
                                else HeightmapImporter.ImportTexture(texture, definition, _configuration, flipZ, replaceExisting);
                                OpenWorld();
                                _showReplacement = false;
                                _importOperation = 1;
                                ResetInspectorScroll();
                                buildPreview = _preview != null && !_preview.IsBuilt;
                            }
                            catch (Exception exception)
                            {
                                if (Directory.Exists(WorldAuthoringDefinition.DATA_PATH)) OpenWorld();
                                _error = exception.Message;
                                EditorUtility.DisplayDialog("Heightmap import", exception.Message, "OK");
                            }
                            finally
                            {
                                _importPending = false;
                                if (buildPreview) QueueBuild();
                                Repaint();
                            }
                        };
                    }
                    catch (Exception exception)
                    {
                        _error = exception.Message;
                        EditorUtility.DisplayDialog("Heightmap import", exception.Message, "OK");
                    }
                }
            }
        }
    }
}
