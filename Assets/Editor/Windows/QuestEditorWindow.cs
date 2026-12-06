using Game.Editor.Data;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Data.QuestObjectives;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Game.Editor.Windows
{
    /// <summary>
    /// Editor window for viewing and managing quest definitions.
    /// </summary>
    public class QuestEditorWindow : DataDefinitionEditorWindow<QuestDefinition, QuestDefinitionLibrary>
    {
        private ReorderableList objectiveList;
        private ReorderableList requirementList;

        private bool pendingTooltip;
        private string pendingTooltipText;
        private Color pendingTooltipAccentColor;

        private Vector2 descriptionScrollPosition;

        protected override string DefinitionTypeName => "Quest";
        protected override string AssetDirectoryPath => "Assets/Data/QuestDefinitions";
        protected override string AssetPrefix => "Quest";

        [MenuItem("Data/Quest Definitions")]
        public static void OpenWindow()
        {
            var window = GetWindow<QuestEditorWindow>("Quest Definitions");
            window.minSize = new Vector2(700, 500);
            window.Show();
        }

        protected override QuestDefinitionLibrary GetLibraryInstance()
        {
            return GetAuthoringLibraryAsset<QuestDefinitionLibrary>();
        }

        protected override bool DrawCustomDefinitionField(string renderer, SerializedProperty property, GUIContent label)
        {
            switch (renderer)
            {
                case "QuestDescription":
                    DrawQuestDescription(property);
                    return true;
                case "QuestItemRewards":
                    DrawItemRewardList(property);
                    return true;
                case "QuestObjectives":
                    GetObjectiveList(property.serializedObject).DoLayoutList();
                    return true;
                case "QuestRequirements":
                    GetRequirementList(property.serializedObject).DoLayoutList();
                    return true;
                default:
                    return base.DrawCustomDefinitionField(renderer, property, label);
            }
        }

        protected override void DrawAfterDefinitionPanel()
        {
            if (!pendingTooltip || Event.current.type != EventType.Repaint)
                return;

            DrawDeferredTooltip();
            pendingTooltip = false;
        }

        protected override void OnDefinitionDetailSelectionChanged()
        {
            objectiveList = null;
            requirementList = null;
            pendingTooltip = false;
            pendingTooltipText = null;
            pendingTooltipAccentColor = default;
        }

        private void DrawQuestDescription(SerializedProperty descriptionProp)
        {
            EditorGUILayout.LabelField("Description:", EditorStyles.boldLabel);

            var descRect = EditorGUILayout.GetControlRect(GUILayout.Height(200));
            descriptionScrollPosition = GUI.BeginScrollView(descRect, descriptionScrollPosition, new Rect(0, 0, descRect.width - 16, 500), false, true);

            var descStyle = new GUIStyle(EditorStyles.textArea)
            {
                wordWrap = true
            };

            string descValue = EditorGUI.TextArea(new Rect(0, 0, descRect.width - 16, 500), descriptionProp.stringValue, descStyle);
            if (descValue != descriptionProp.stringValue)
                descriptionProp.stringValue = descValue;

            GUI.EndScrollView();
        }

        // --- Inline array drawing for item rewards ---

        private void DrawItemRewardList(SerializedProperty arrayProp)
        {
            if (arrayProp == null)
                return;

            DrawInlineArrayHeader("Item Rewards", arrayProp);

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

                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.BeginVertical();

                var itemProp = element.FindPropertyRelative("_item");
                var quantityProp = element.FindPropertyRelative("_quantity");

                if (itemProp != null)
                    EditorGUILayout.PropertyField(itemProp, new GUIContent("Item"));
                if (quantityProp != null)
                    EditorGUILayout.PropertyField(quantityProp, new GUIContent("Quantity"));

                EditorGUILayout.EndVertical();

                if (DrawInlineRemoveButton())
                {
                    arrayProp.DeleteArrayElementAtIndex(i);
                    break;
                }

                EditorGUILayout.EndHorizontal();

                if (i < arrayProp.arraySize - 1)
                    DrawInlineSeparator();
            }

            EditorGUILayout.EndVertical();
            EditorGUI.indentLevel--;
        }

        // --- Shared inline array helpers ---

        private void DrawInlineArrayHeader(string label, SerializedProperty arrayProp)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField($"{label} ({arrayProp.arraySize})", EditorStyles.boldLabel);
            if (GUILayout.Button(EditorGUIUtility.IconContent("d_Toolbar Plus"), GUIStyle.none, GUILayout.Width(18), GUILayout.Height(18)))
            {
                arrayProp.arraySize++;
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

        // --- Preview & Tooltip ---

        private void DrawQuestPreview()
        {
            if (Selected == null) return;

            Color accentColor = new Color(1f, 0.84f, 0f, 1f); // Gold accent for quests
            float iconSize = 64;

            EditorGUILayout.LabelField("Quest Preview", EditorStyles.boldLabel);

            // Outer container with dark background
            var outerRect = EditorGUILayout.BeginVertical();
            EditorGUI.DrawRect(outerRect, new Color(0.15f, 0.15f, 0.15f, 1f));
            EditorGUILayout.Space(6);

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(8);

            // Icon with colored border
            var iconRect = GUILayoutUtility.GetRect(iconSize + 4, iconSize + 4, GUILayout.Width(iconSize + 4));
            EditorGUI.DrawRect(iconRect, accentColor);
            var innerIconRect = new Rect(iconRect.x + 2, iconRect.y + 2, iconSize, iconSize);
            EditorGUI.DrawRect(innerIconRect, new Color(0.1f, 0.1f, 0.1f, 1f));

            if (Selected.Icon != null)
            {
                Texture2D iconTex = AssetPreview.GetAssetPreview(Selected.Icon);
                if (iconTex != null)
                    GUI.DrawTexture(innerIconRect, iconTex, ScaleMode.ScaleToFit);
                else
                    GUI.DrawTexture(innerIconRect, Selected.Icon.texture, ScaleMode.ScaleToFit);
            }

            GUILayout.Space(10);

            // Name and quest info
            EditorGUILayout.BeginVertical();
            GUILayout.Space(8);

            var nameStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 16,
                normal = { textColor = accentColor },
                wordWrap = false
            };
            EditorGUILayout.LabelField(Selected.DisplayName ?? "(No Name)", nameStyle);

            var infoStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                normal = { textColor = accentColor }
            };
            EditorGUILayout.LabelField($"Level {Selected.Level} - {Selected.Type}", infoStyle);

            EditorGUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(6);
            EditorGUILayout.EndVertical();

            // Schedule tooltip for deferred drawing (on top of everything)
            if (outerRect.width > 1 && outerRect.Contains(Event.current.mousePosition))
            {
                pendingTooltip = true;
                pendingTooltipText = BuildQuestTooltip();
                pendingTooltipAccentColor = accentColor;
                Repaint();
            }
        }

        private void DrawDeferredTooltip()
        {
            var tooltipStyle = new GUIStyle(GUI.skin.box)
            {
                fontSize = 11,
                alignment = TextAnchor.UpperLeft,
                wordWrap = true,
                richText = true,
                padding = new RectOffset(8, 8, 6, 6),
                normal = { textColor = new Color(0.85f, 0.85f, 0.85f) }
            };

            Vector2 tooltipSize = tooltipStyle.CalcSize(new GUIContent(pendingTooltipText));
            tooltipSize.x = Mathf.Min(tooltipSize.x, 300);
            tooltipSize.y = tooltipStyle.CalcHeight(new GUIContent(pendingTooltipText), tooltipSize.x);

            Vector2 mousePos = Event.current.mousePosition;
            Rect tooltipRect = new Rect(mousePos.x + 16, mousePos.y + 16, tooltipSize.x, tooltipSize.y);

            if (tooltipRect.xMax > position.width)
                tooltipRect.x = mousePos.x - tooltipSize.x - 8;
            if (tooltipRect.yMax > position.height)
                tooltipRect.y = mousePos.y - tooltipSize.y - 8;

            EditorGUI.DrawRect(tooltipRect, new Color(0.12f, 0.12f, 0.12f, 0.95f));
            EditorGUI.DrawRect(new Rect(tooltipRect.x, tooltipRect.y, tooltipRect.width, 2), pendingTooltipAccentColor);
            GUI.Label(tooltipRect, pendingTooltipText, tooltipStyle);
        }

        private string BuildQuestTooltip()
        {
            if (Selected == null) return string.Empty;

            var sb = new StringBuilder();
            Color accentColor = new Color(1f, 0.84f, 0f, 1f);
            string hexColor = ColorUtility.ToHtmlStringRGB(accentColor);

            sb.AppendLine($"<color=#{hexColor}><b>{Selected.DisplayName ?? "(No Name)"}</b></color>");
            sb.AppendLine($"<color=#{hexColor}>{Selected.Type} Quest • Level {Selected.Level}</color>");
            sb.AppendLine();

            // Recommended party size
            if (Selected.RecommendedPlayers > 0)
                sb.AppendLine($"Recommended Players: {Selected.RecommendedPlayers}");

            // Rewards
            if (Selected.GoldReward > 0 || Selected.ExperienceReward > 0)
            {
                sb.AppendLine();
                sb.AppendLine("<color=#FFD700>Rewards:</color>");
                if (Selected.GoldReward > 0)
                    sb.AppendLine($"  Gold: {Selected.GoldReward}");
                if (Selected.ExperienceReward > 0)
                    sb.AppendLine($"  Experience: {Selected.ExperienceReward}");
            }

            // Reputation
            if (Selected.ReputationReward != null)
                sb.AppendLine($"  Reputation: {Selected.ReputationReward.ReputationPoints}");

            // Items
            if (Selected.ItemRewards.Count > 0)
            {
                sb.AppendLine($"  Items: {Selected.ItemRewards.Count}");
            }

            // Repeatability
            if (Selected.IsRepeatable)
                sb.AppendLine($"\n<color=#00FF00>Repeatable ({Selected.Cooldown})</color>");

            // Description
            if (!string.IsNullOrEmpty(Selected.Description))
            {
                sb.AppendLine();
                sb.AppendLine($"<color=#FFD100>\"{Selected.Description}\"</color>");
            }

            return sb.ToString().TrimEnd();
        }

        // --- Reorderable Lists ---

        private ReorderableList GetObjectiveList(SerializedObject serializedObject)
        {
            if (objectiveList == null)
            {
                var prop = serializedObject.FindProperty("_objectives");
                objectiveList = new ReorderableList(serializedObject, prop, true, true, true, true)
                {
                    drawHeaderCallback = rect =>
                        EditorGUI.LabelField(rect, "Objectives"),
                    drawElementCallback = (rect, index, isActive, isFocused) =>
                    {
                        var element = prop.GetArrayElementAtIndex(index);
                        rect.y += 2;
                        rect.height -= 4;
                        EditorGUI.PropertyField(rect, element, GUIContent.none, true);
                    },
                    elementHeightCallback = index =>
                    {
                        var element = prop.GetArrayElementAtIndex(index);
                        return EditorGUI.GetPropertyHeight(element, true) + 4;
                    },
                    onAddDropdownCallback = (rect, list) =>
                    {
                        var menu = new GenericMenu();
                        menu.AddItem(new GUIContent("Kill Objective"), false, () =>
                        {
                            prop.arraySize++;
                            prop.GetArrayElementAtIndex(prop.arraySize - 1).managedReferenceValue =
                                new Game.Shared.Data.QuestObjectives.Quest_KillObjective();
                            serializedObject.ApplyModifiedProperties();
                            objectiveList = null;
                        });
                        menu.AddItem(new GUIContent("Item Objective"), false, () =>
                        {
                            prop.arraySize++;
                            prop.GetArrayElementAtIndex(prop.arraySize - 1).managedReferenceValue =
                                new Game.Shared.Data.QuestObjectives.Quest_ItemObjective();
                            serializedObject.ApplyModifiedProperties();
                            objectiveList = null;
                        });
                        menu.ShowAsContext();
                    }
                };
            }
            return objectiveList;
        }

        private ReorderableList GetRequirementList(SerializedObject serializedObject)
        {
            if (requirementList == null)
            {
                var prop = serializedObject.FindProperty("_requirements");
                requirementList = new ReorderableList(serializedObject, prop, true, false, true, true)
                {
                    drawElementCallback = (rect, index, isActive, isFocused) =>
                    {
                        var element = prop.GetArrayElementAtIndex(index);
                        EditorGUI.PropertyField(rect, element, new GUIContent($"Requirement {index + 1}"), true);
                    },
                    elementHeightCallback = (index) =>
                    {
                        var element = prop.GetArrayElementAtIndex(index);
                        return EditorGUI.GetPropertyHeight(element, true) + 4;
                    }
                };
            }
            return requirementList;
        }

        protected override bool MatchesSearchFilter(QuestDefinition definition, string lowerFilter)
        {
            if (definition.Type.ToString().ToLower().Contains(lowerFilter))
                return true;

            if (definition.Level.ToString().Contains(lowerFilter))
                return true;

            return false;
        }

        protected override void DrawListItem(QuestDefinition def, bool isSelected)
        {
            var buttonStyle = new GUIStyle(GUI.skin.button);
            if (isSelected)
            {
                buttonStyle.normal.background = Texture2D.grayTexture;
            }
            buttonStyle.alignment = TextAnchor.MiddleLeft;

            if (GUILayout.Button($"{def.DisplayName} (Lvl {def.Level} - {def.Type})", buttonStyle, GUILayout.Height(25)))
            {
                Selected = def;
            }
        }
    }
}
