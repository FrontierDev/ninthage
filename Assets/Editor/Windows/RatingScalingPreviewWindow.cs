using Game.Shared.Utility;
using UnityEngine;
using UnityEditor;

namespace Game.Editor.Windows
{
    public class RatingScalingPreviewWindow : EditorWindow
    {
        private float baseRatingPerPercent;
        private Vector2 scrollPos;
        private int _simLevel = ExperienceCalculator.MAX_LEVEL;
        private float simDesiredPercent = 10f;

        public static void Show(float baseRatingPerPercent)
        {
            var window = GetWindow<RatingScalingPreviewWindow>("Rating Scaling Preview");
            window.baseRatingPerPercent = baseRatingPerPercent;
            window.minSize = new Vector2(300, 400);
            window.Show();
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField($"Base Rating Per Percent: {baseRatingPerPercent:F1}", EditorStyles.boldLabel);
            EditorGUILayout.Space();

            // Header
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            EditorGUILayout.LabelField("Level", EditorStyles.boldLabel, GUILayout.Width(60));
            EditorGUILayout.LabelField("Rating / 1%", EditorStyles.boldLabel);
            EditorGUILayout.EndHorizontal();

            scrollPos = EditorGUILayout.BeginScrollView(scrollPos);

            for (int level = 1; level <= 100; level += (level < 10 ? 9 : 10))
            {
                float ratingPerPercent = 1f / CombatRatingHelper.RatingToPercent(1f, level, baseRatingPerPercent);

                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(level.ToString(), GUILayout.Width(60));
                EditorGUILayout.LabelField(ratingPerPercent.ToString("F2"));
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.EndScrollView();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Simulator", EditorStyles.boldLabel);
            _simLevel = EditorGUILayout.IntField("Level", _simLevel);
            simDesiredPercent = EditorGUILayout.FloatField("Desired %", simDesiredPercent);

            float simRatingPerPercent = 1f / CombatRatingHelper.RatingToPercent(1f, _simLevel, baseRatingPerPercent);
            float requiredRating = simDesiredPercent * simRatingPerPercent;

            EditorGUILayout.LabelField($"Rating needed: {requiredRating:F1}");
        }
    }
}
