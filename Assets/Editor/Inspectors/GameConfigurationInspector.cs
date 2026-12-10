using System;
using System.Collections.Generic;
using Game.Shared;
using Game.Shared.Utility;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.Inspectors
{
    /// <summary>Edits configuration and its authored resistance mitigation table.</summary>
    [CustomEditor(typeof(GameConfiguration))]
    public sealed class GameConfigurationInspector : UnityEditor.Editor
    {
        private float _minLevelK;
        private float _maxLevelK;
        private float _exponent;
        private bool _showSavedTable;
        private string _curveError;

        private void OnEnable()
        {
            serializedObject.Update();
            LoadSavedCoefficients();
        }

        private void LoadSavedCoefficients()
        {
            _minLevelK = serializedObject.FindProperty("_resistanceMitigationMinLevelK").floatValue;
            _maxLevelK = serializedObject.FindProperty("_resistanceMitigationMaxLevelK").floatValue;
            _exponent = serializedObject.FindProperty("_resistanceMitigationExponent").floatValue;
            _curveError = null;
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            DrawPropertiesExcluding(serializedObject, "m_Script", "_resistanceMitigationMinLevelK",
                "_resistanceMitigationMaxLevelK", "_resistanceMitigationExponent", "_resistanceMitigationTable");

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Combat / Resistance Mitigation", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("K is the Resistance required for 50% mitigation against an attacker of this level. Suggested starting inputs: 22.5, 1500 and exponent 1.75; tune as needed.", MessageType.Info);
            _minLevelK = EditorGUILayout.FloatField($"Level {ExperienceCalculator.MIN_LEVEL} K", _minLevelK);
            _maxLevelK = EditorGUILayout.FloatField($"Level {ExperienceCalculator.MAX_LEVEL} K", _maxLevelK);
            _exponent = EditorGUILayout.FloatField("Exponent", _exponent);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Save Curve"))
                SaveResistanceMitigationCurve();
            if (GUILayout.Button("Cancel Edit"))
                LoadSavedCoefficients();
            EditorGUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(_curveError))
                EditorGUILayout.HelpBox(_curveError, MessageType.Error);
            var table = serializedObject.FindProperty("_resistanceMitigationTable");
            if (table.arraySize == 0)
                EditorGUILayout.HelpBox("Not authored. Enter coefficients and save the curve.", MessageType.Warning);

            _showSavedTable = EditorGUILayout.Foldout(_showSavedTable, "Saved mitigation constants", true);
            if (_showSavedTable)
            {
                using (new EditorGUI.DisabledScope(true))
                {
                    for (int i = 0; i < table.arraySize; i++)
                        EditorGUILayout.FloatField($"Level {ExperienceCalculator.MIN_LEVEL + i}", table.GetArrayElementAtIndex(i).floatValue);
                }
            }

            serializedObject.ApplyModifiedProperties();
        }

        private void SaveResistanceMitigationCurve()
        {
            if (float.IsNaN(_minLevelK) || float.IsInfinity(_minLevelK) || _minLevelK <= 0f
                || float.IsNaN(_maxLevelK) || float.IsInfinity(_maxLevelK) || _maxLevelK <= 0f
                || float.IsNaN(_exponent) || float.IsInfinity(_exponent) || _exponent <= 0f
                || _maxLevelK < _minLevelK)
            {
                _curveError = "Coefficients must be finite and positive, with maximum K at least minimum K.";
                return;
            }

            int count = ExperienceCalculator.MAX_LEVEL - ExperienceCalculator.MIN_LEVEL + 1;
            var candidate = new List<float>(count);
            for (int level = ExperienceCalculator.MIN_LEVEL; level <= ExperienceCalculator.MAX_LEVEL; level++)
            {
                double fraction = (level - ExperienceCalculator.MIN_LEVEL)
                    / (double)(ExperienceCalculator.MAX_LEVEL - ExperienceCalculator.MIN_LEVEL);
                float value = (float)(_minLevelK + ((double)_maxLevelK - _minLevelK) * Math.Pow(fraction, _exponent));
                if (level == ExperienceCalculator.MIN_LEVEL) value = _minLevelK;
                if (level == ExperienceCalculator.MAX_LEVEL) value = _maxLevelK;
                if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f
                    || (candidate.Count > 0 && value < candidate[candidate.Count - 1]))
                {
                    _curveError = $"Generated mitigation constant at level {level} is invalid or decreases.";
                    return;
                }
                candidate.Add(value);
            }
            if (candidate.Count != count)
            {
                _curveError = "Generated mitigation table has an invalid length.";
                return;
            }

            serializedObject.FindProperty("_resistanceMitigationMinLevelK").floatValue = _minLevelK;
            serializedObject.FindProperty("_resistanceMitigationMaxLevelK").floatValue = _maxLevelK;
            serializedObject.FindProperty("_resistanceMitigationExponent").floatValue = _exponent;
            var table = serializedObject.FindProperty("_resistanceMitigationTable");
            table.arraySize = count;
            for (int i = 0; i < count; i++)
                table.GetArrayElementAtIndex(i).floatValue = candidate[i];
            serializedObject.ApplyModifiedProperties();
            LoadSavedCoefficients();
        }
    }
}
