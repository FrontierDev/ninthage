using System;
using System.Collections.Generic;
using Game.Shared.Data;
using Game.Shared.Utility;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.Windows
{
    /// <summary>
    /// Editor window for viewing and managing race definitions.
    /// </summary>
    public class RaceEditorWindow : DataDefinitionEditorWindow<RaceDefinition, RaceDefinitionLibrary>
    {
        // Pending explorer window opens deferred to next frame
        private System.Action pendingExplorerOpen;
        private ClassDefinition _curveClass;
        private ResourceDefinition _curveResource;
        private float _curveLevelOne;
        private float _curveLevelSeventy;
        private float _curveExponent = 1f;
        private int _editingCurve = -1;
        private ClassDefinition _originalCurveClass;
        private ResourceDefinition _originalCurveResource;
        private bool _showCurvePreview;
        private string _curveError;

        protected override string DefinitionTypeName => "Race";
        protected override string AssetDirectoryPath => "Assets/Data/RaceDefinitions";
        protected override string AssetPrefix => "Race";

        [MenuItem("Data/Race Definitions")]
        public static void OpenWindow()
        {
            var window = GetWindow<RaceEditorWindow>("Race Definitions");
            window.minSize = new Vector2(600, 400);
            window.Show();
        }

        protected override RaceDefinitionLibrary GetLibraryInstance()
        {
            return GetAuthoringLibraryAsset<RaceDefinitionLibrary>();
        }

        protected override bool DrawCustomDefinitionField(string renderer, SerializedProperty property, GUIContent label)
        {
            if (renderer == "RaceResourceCurves")
            {
                DrawResourceCurves(property);
                return true;
            }

            if (renderer == "RaceBaseStats")
            {
                DrawBaseStats(property);
                return true;
            }

            if (renderer == "CharacterSelectionBackgroundScene")
            {
                DrawCharacterSelectionBackgroundScene(property, label);
                return true;
            }

            return base.DrawCustomDefinitionField(renderer, property, label);
        }

        private static void DrawCharacterSelectionBackgroundScene(SerializedProperty property, GUIContent label)
        {
            string scenePath = property.stringValue;
            SceneAsset currentScene = string.IsNullOrEmpty(scenePath)
                ? null
                : AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath);

            EditorGUI.BeginChangeCheck();
            SceneAsset selectedScene = EditorGUILayout.ObjectField(
                label,
                currentScene,
                typeof(SceneAsset),
                allowSceneObjects: false) as SceneAsset;
            if (EditorGUI.EndChangeCheck())
            {
                if (selectedScene == null)
                {
                    property.stringValue = string.Empty;
                }
                else
                {
                    string selectedPath = AssetDatabase.GetAssetPath(selectedScene);
                    if (IsEnabledCharacterSelectionBackgroundScenePath(selectedPath))
                    {
                        property.stringValue = selectedPath;
                    }
                    else
                    {
                        EditorUtility.DisplayDialog(
                            "Invalid Character Selection Background",
                            $"Choose a scene under '{RaceDefinition.CHARACTER_SELECTION_BACKGROUND_SCENE_DIRECTORY}' that is enabled in Build Settings.",
                            "OK");
                    }
                }
            }

            string storedPath = property.stringValue;
            if (string.IsNullOrEmpty(storedPath))
            {
                SerializedProperty isPlayableProperty = property.serializedObject.FindProperty("_isPlayable");
                if (isPlayableProperty == null || isPlayableProperty.propertyType != SerializedPropertyType.Boolean)
                {
                    EditorGUILayout.HelpBox(
                        "The race's _isPlayable serialized bool is unavailable, so the background requirement cannot be checked.",
                        MessageType.Error);
                }
                else if (isPlayableProperty.boolValue)
                {
                    EditorGUILayout.HelpBox(
                        "Playable races require a character-selection background scene.",
                        MessageType.Error);
                }

                return;
            }

            SceneAsset storedScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(storedPath);
            if (storedScene == null || !IsEnabledCharacterSelectionBackgroundScenePath(storedPath))
            {
                EditorGUILayout.HelpBox(
                    $"Stored character-selection background path '{storedPath}' must resolve to a scene under '{RaceDefinition.CHARACTER_SELECTION_BACKGROUND_SCENE_DIRECTORY}' and match an enabled Build Settings entry exactly.",
                    MessageType.Error);
            }
        }

        private static bool IsEnabledCharacterSelectionBackgroundScenePath(string path)
        {
            if (string.IsNullOrEmpty(path) ||
                !path.StartsWith(RaceDefinition.CHARACTER_SELECTION_BACKGROUND_SCENE_DIRECTORY, StringComparison.Ordinal) ||
                !path.EndsWith(".unity", StringComparison.Ordinal))
            {
                return false;
            }

            foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
            {
                if (scene.enabled && string.Equals(scene.path, path, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        protected override void DrawAfterDefinitionPanel()
        {
            if (pendingExplorerOpen == null)
                return;

            System.Action action = pendingExplorerOpen;
            pendingExplorerOpen = null;
            action.Invoke();
        }

        protected override void OnDefinitionDetailSelectionChanged()
        {
            pendingExplorerOpen = null;
            ResetCurveEditor();
        }

        private void ResetCurveEditor()
        {
            _curveClass = null;
            _curveResource = null;
            _curveLevelOne = 0f;
            _curveLevelSeventy = 0f;
            _curveExponent = 1f;
            _editingCurve = -1;
            _originalCurveClass = null;
            _originalCurveResource = null;
            _showCurvePreview = false;
            _curveError = null;
        }

        private void DrawResourceCurves(SerializedProperty curves)
        {
            EditorGUILayout.LabelField("Authored Resource Curves", EditorStyles.boldLabel);
            for (int i = 0; i < curves.arraySize; i++)
            {
                SerializedProperty entry = curves.GetArrayElementAtIndex(i);
                var classDefinition = entry.FindPropertyRelative("_class").objectReferenceValue as ClassDefinition;
                var resource = entry.FindPropertyRelative("_resource").objectReferenceValue as ResourceDefinition;
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField($"{(classDefinition != null ? classDefinition.DisplayName : "Missing class")} / {(resource != null ? resource.DisplayName : "Missing resource")}");
                if (GUILayout.Button("Edit", GUILayout.Width(55)))
                {
                    _editingCurve = i;
                    _originalCurveClass = classDefinition;
                    _originalCurveResource = resource;
                    _curveClass = classDefinition;
                    _curveResource = resource;
                    _curveLevelOne = entry.FindPropertyRelative("_levelOneCapacity").floatValue;
                    _curveLevelSeventy = entry.FindPropertyRelative("_levelSeventyCapacity").floatValue;
                    _curveExponent = entry.FindPropertyRelative("_exponent").floatValue;
                    _curveError = null;
                }
                if (GUILayout.Button("Remove", GUILayout.Width(65)))
                {
                    curves.DeleteArrayElementAtIndex(i);
                    ResetCurveEditor();
                    EditorGUILayout.EndHorizontal();
                    return;
                }
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(_editingCurve < 0 ? "Add Curve" : "Edit Curve", EditorStyles.boldLabel);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.PrefixLabel("Class");
            EditorGUILayout.LabelField(_curveClass != null ? _curveClass.DisplayName : "None", EditorStyles.textField);
            if (GUILayout.Button("Select", GUILayout.Width(60)))
            {
                pendingExplorerOpen = () =>
                {
                    var library = GetAuthoringLibraryAsset<ClassDefinitionLibrary>();
                    if (library == null)
                    {
                        _curveError = "ClassDefinitionLibrary is unavailable.";
                        return;
                    }
                    DefinitionExplorerWindow.Open(library, selected => { _curveClass = selected; Repaint(); });
                };
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.PrefixLabel("Resource");
            EditorGUILayout.LabelField(_curveResource != null ? _curveResource.DisplayName : "None", EditorStyles.textField);
            if (GUILayout.Button("Select", GUILayout.Width(60)))
            {
                pendingExplorerOpen = () =>
                {
                    var library = GetAuthoringLibraryAsset<ResourceDefinitionLibrary>();
                    if (library == null)
                    {
                        _curveError = "ResourceDefinitionLibrary is unavailable.";
                        return;
                    }
                    DefinitionExplorerWindow.Open(library, selected => { _curveResource = selected; Repaint(); });
                };
            }
            EditorGUILayout.EndHorizontal();
            _curveLevelOne = EditorGUILayout.FloatField("Level 1 Capacity", _curveLevelOne);
            _curveLevelSeventy = EditorGUILayout.FloatField("Level 70 Capacity", _curveLevelSeventy);
            _curveExponent = EditorGUILayout.FloatField("Exponent", _curveExponent);

            if (GUILayout.Button("Save Curve"))
                SaveResourceCurve(curves);
            if (_editingCurve >= 0 && GUILayout.Button("Cancel Edit"))
                ResetCurveEditor();
            if (!string.IsNullOrEmpty(_curveError))
                EditorGUILayout.HelpBox(_curveError, MessageType.Error);

            if (_editingCurve >= 0 && _editingCurve < curves.arraySize)
            {
                _showCurvePreview = EditorGUILayout.Foldout(_showCurvePreview, "Saved capacities", true);
                if (_showCurvePreview)
                {
                    SerializedProperty values = curves.GetArrayElementAtIndex(_editingCurve).FindPropertyRelative("_capacities");
                    using (new EditorGUI.DisabledScope(true))
                    {
                        for (int i = 0; i < values.arraySize; i++)
                            EditorGUILayout.FloatField($"Level {ExperienceCalculator.MIN_LEVEL + i}", values.GetArrayElementAtIndex(i).floatValue);
                    }
                }
            }
        }

        private void SaveResourceCurve(SerializedProperty curves)
        {
            if (_curveClass == null || !Selected.AllowsClass(_curveClass))
                _curveError = "Select a class allowed for this race.";
            else if (_curveResource == null)
                _curveError = "Select a resource definition.";
            else if (!IsFiniteNonnegative(_curveLevelOne))
                _curveError = "Level 1 capacity must be finite and nonnegative.";
            else if (!IsFiniteNonnegative(_curveLevelSeventy) || _curveLevelSeventy < _curveLevelOne)
                _curveError = "Level 70 capacity must be finite and at least the level 1 capacity.";
            else if (float.IsNaN(_curveExponent) || float.IsInfinity(_curveExponent) || _curveExponent <= 0f)
                _curveError = "Exponent must be finite and greater than zero.";
            else if (_editingCurve >= curves.arraySize)
                _curveError = "The curve being edited no longer exists; select it again.";
            else if (_editingCurve >= 0
                && (curves.GetArrayElementAtIndex(_editingCurve).FindPropertyRelative("_class").objectReferenceValue != _originalCurveClass
                    || curves.GetArrayElementAtIndex(_editingCurve).FindPropertyRelative("_resource").objectReferenceValue != _originalCurveResource))
                _curveError = "The curve being edited has changed; select it again.";
            else
                _curveError = null;
            if (_curveError != null)
                return;

            for (int i = 0; i < curves.arraySize; i++)
            {
                if (i == _editingCurve)
                    continue;
                SerializedProperty entry = curves.GetArrayElementAtIndex(i);
                if (entry.FindPropertyRelative("_class").objectReferenceValue == _curveClass
                    && entry.FindPropertyRelative("_resource").objectReferenceValue == _curveResource)
                {
                    _curveError = $"A curve for '{_curveClass.DefinitionID}' and '{_curveResource.DefinitionID}' already exists.";
                    return;
                }
            }

            int count = ExperienceCalculator.MAX_LEVEL - ExperienceCalculator.MIN_LEVEL + 1;
            var candidate = new List<float>(count);
            for (int level = ExperienceCalculator.MIN_LEVEL; level <= ExperienceCalculator.MAX_LEVEL; level++)
            {
                double fraction = (level - ExperienceCalculator.MIN_LEVEL) / (double)(ExperienceCalculator.MAX_LEVEL - ExperienceCalculator.MIN_LEVEL);
                float value = (float)(_curveLevelOne + ((double)_curveLevelSeventy - _curveLevelOne) * Math.Pow(fraction, _curveExponent));
                if (level == ExperienceCalculator.MIN_LEVEL) value = _curveLevelOne;
                if (level == ExperienceCalculator.MAX_LEVEL) value = _curveLevelSeventy;
                if (!IsFiniteNonnegative(value) || (candidate.Count > 0 && value < candidate[candidate.Count - 1]))
                {
                    _curveError = $"Generated capacity at level {level} is invalid or decreases.";
                    return;
                }
                candidate.Add(value);
            }
            if (candidate.Count != count)
            {
                _curveError = "The generated capacity table has an invalid length.";
                return;
            }

            int index = _editingCurve;
            if (index < 0)
            {
                index = curves.arraySize;
                curves.arraySize++;
            }
            SerializedProperty target = curves.GetArrayElementAtIndex(index);
            target.FindPropertyRelative("_class").objectReferenceValue = _curveClass;
            target.FindPropertyRelative("_resource").objectReferenceValue = _curveResource;
            target.FindPropertyRelative("_levelOneCapacity").floatValue = _curveLevelOne;
            target.FindPropertyRelative("_levelSeventyCapacity").floatValue = _curveLevelSeventy;
            target.FindPropertyRelative("_exponent").floatValue = _curveExponent;
            SerializedProperty capacities = target.FindPropertyRelative("_capacities");
            capacities.arraySize = candidate.Count;
            for (int i = 0; i < candidate.Count; i++)
                capacities.GetArrayElementAtIndex(i).floatValue = candidate[i];
            ResetCurveEditor();
        }

        private static bool IsFiniteNonnegative(float value) =>
            !float.IsNaN(value) && !float.IsInfinity(value) && value >= 0f;

        private void DrawBaseStats(SerializedProperty arrayProp)
        {
            RaceDefinition target = Selected;
            string propertyPath = arrayProp.propertyPath;
            DrawStatArrayHeader("Base Stats", arrayProp, () => OpenStatExplorer(target, propertyPath));

            if (arrayProp.arraySize == 0)
            {
                DrawInlineArrayEmpty();
                return;
            }

            EditorGUI.indentLevel++;
            var bgRect = EditorGUILayout.BeginVertical();
            EditorGUI.DrawRect(bgRect, new Color(0f, 0f, 0f, 0.08f));

            for (int i = 0; i < arrayProp.arraySize; i++)
            {
                var element = arrayProp.GetArrayElementAtIndex(i);
                var defProp = element.FindPropertyRelative("definition");
                var valueProp = element.FindPropertyRelative("baseValue");
                var currentDef = defProp.objectReferenceValue as ActorStatDefinition;

                EditorGUILayout.BeginHorizontal();

                string displayText = currentDef != null ? currentDef.DefinitionID : "None";
                EditorGUILayout.LabelField(displayText, EditorStyles.textField, GUILayout.ExpandWidth(true));
                EditorGUILayout.PropertyField(valueProp, GUIContent.none, GUILayout.Width(80));

                bool shouldDelete = DrawInlineRemoveButton();

                EditorGUILayout.EndHorizontal();

                if (shouldDelete)
                {
                    arrayProp.DeleteArrayElementAtIndex(i);
                    break;
                }

                if (i < arrayProp.arraySize - 1)
                    DrawInlineSeparator();
            }

            EditorGUILayout.EndVertical();
            EditorGUI.indentLevel--;
        }

        private void OpenStatExplorer(RaceDefinition target, string propertyPath)
        {
            var library = GetAuthoringLibraryAsset<ActorStatDefinitionLibrary>();
            if (library == null)
            {
                EditorUtility.DisplayDialog("Error", "Could not load ActorStatDefinitionLibrary", "OK");
                return;
            }

            DefinitionExplorerWindow.Open(library, selectedStat => AddBaseStat(target, propertyPath, selectedStat));
        }

        private void AddBaseStat(RaceDefinition target, string propertyPath, ActorStatDefinition selectedStat)
        {
            if (target == null)
            {
                EditorUtility.DisplayDialog("Race No Longer Available", "The race selected when the stat picker opened no longer exists.", "OK");
                return;
            }

            if (selectedStat == null)
            {
                EditorUtility.DisplayDialog("Stat No Longer Available", "The selected actor stat no longer exists.", "OK");
                return;
            }

            var serializedTarget = new SerializedObject(target);
            serializedTarget.Update();
            SerializedProperty arrayProp = serializedTarget.FindProperty(propertyPath);
            if (arrayProp == null || !arrayProp.isArray)
            {
                EditorUtility.DisplayDialog("Unable to Add Stat", $"The base stat list '{propertyPath}' is no longer available on race '{target.DefinitionID}'.", "OK");
                return;
            }

            for (int i = 0; i < arrayProp.arraySize; i++)
            {
                SerializedProperty definitionProperty = arrayProp.GetArrayElementAtIndex(i).FindPropertyRelative("definition");
                if (definitionProperty != null && definitionProperty.objectReferenceValue == selectedStat)
                {
                    EditorUtility.DisplayDialog("Already Added", $"Stat '{selectedStat.DefinitionID}' is already in this list.", "OK");
                    return;
                }
            }

            int newIndex = arrayProp.arraySize;
            arrayProp.arraySize++;
            SerializedProperty newEntry = arrayProp.GetArrayElementAtIndex(newIndex);
            SerializedProperty definition = newEntry.FindPropertyRelative("definition");
            SerializedProperty baseValue = newEntry.FindPropertyRelative("baseValue");
            if (definition == null || baseValue == null)
            {
                EditorUtility.DisplayDialog("Unable to Add Stat", "The base stat entry does not expose the expected definition and base value fields.", "OK");
                return;
            }

            definition.objectReferenceValue = selectedStat;
            baseValue.floatValue = 0f;
            if (serializedTarget.ApplyModifiedProperties())
                EditorUtility.SetDirty(target);
        }

        // --- Inline array helpers ---



        private void DrawStatArrayHeader(string label, SerializedProperty arrayProp, System.Action onAddClicked = null)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField($"{label} ({arrayProp.arraySize})", EditorStyles.boldLabel);

            if (GUILayout.Button(EditorGUIUtility.IconContent("d_Toolbar Plus"), GUIStyle.none, GUILayout.Width(18), GUILayout.Height(18)))
            {
                pendingExplorerOpen = onAddClicked;
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawInlineArrayEmpty()
        {
            EditorGUI.indentLevel++;
            EditorGUILayout.LabelField("Empty", EditorStyles.centeredGreyMiniLabel);
            EditorGUI.indentLevel--;
        }

        private bool DrawInlineRemoveButton()
        {
            return GUILayout.Button(EditorGUIUtility.IconContent("d_Toolbar Minus"), GUIStyle.none, GUILayout.Width(18), GUILayout.Height(18));
        }

        private void DrawInlineSeparator()
        {
            var rect = EditorGUILayout.GetControlRect(false, 1);
            EditorGUI.DrawRect(rect, new Color(0.5f, 0.5f, 0.5f, 0.3f));
        }

        protected override bool MatchesSearchFilter(RaceDefinition definition, string lowerFilter)
        {
            return (!string.IsNullOrEmpty(definition.Description) && definition.Description.ToLower().Contains(lowerFilter)) ||
                   (definition.Icon != null && definition.Icon.name.ToLower().Contains(lowerFilter));
        }
    }
}
