using System;
using System.Collections.Generic;
using System.Linq;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Runtime.Spellcasting;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Game.Editor.Windows
{
    /// <summary>
    /// Editor window for viewing and managing talent definitions.
    /// </summary>
    public class TalentEditorWindow : DataDefinitionEditorWindow<TalentDefinition, TalentDefinitionLibrary>
    {
        private ReorderableList modifierList;
        private static Type[] cachedModifierTypes;
        private static string[] cachedModifierNames;


        private bool pendingTooltip;
        private string pendingTooltipText;
        private Color pendingTooltipAccentColor;

        protected override string DefinitionTypeName => "Talent";
        protected override string AssetDirectoryPath => "Assets/Data/TalentDefinitions";
        protected override string AssetPrefix => "Talent";

        [MenuItem("Data/Talent Definitions")]
        public static void OpenWindow()
        {
            var window = GetWindow<TalentEditorWindow>("Talent Definitions");
            window.minSize = new Vector2(600, 400);
            window.Show();
        }

        protected override TalentDefinitionLibrary GetLibraryInstance()
        {
            return GetAuthoringLibraryAsset<TalentDefinitionLibrary>();
        }

        protected override bool DrawCustomDefinitionField(string renderer, SerializedProperty property, GUIContent label)
        {
            if (renderer == "TalentModifiers")
            {
                GetModifierList(property.serializedObject).DoLayoutList();
                return true;
            }

            return base.DrawCustomDefinitionField(renderer, property, label);
        }

        protected override void DrawAfterDefinitionTab(string tab, SerializedObject serializedObject)
        {
            if (tab == "General")
                DrawTalentPreview();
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
            modifierList = null;
            pendingTooltip = false;
            pendingTooltipText = null;
            pendingTooltipAccentColor = default;
        }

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

        // --- Existing helpers ---

        private void DrawTalentPreview()
        {
            if (Selected == null) return;

            Color accentColor = new Color(0.2f, 0.6f, 1f, 1f); // Blue accent for talents
            float iconSize = 64;

            EditorGUILayout.LabelField("Talent Preview", EditorStyles.boldLabel);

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

            // Name and spell info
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
            EditorGUILayout.LabelField("Talent", infoStyle);

            EditorGUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(6);
            EditorGUILayout.EndVertical();

            // Schedule tooltip for deferred drawing (on top of everything)
            if (outerRect.width > 1 && outerRect.Contains(Event.current.mousePosition))
            {
                pendingTooltip = true;
                pendingTooltipText = BuildTalentTooltip();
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
            tooltipSize.x = Mathf.Min(tooltipSize.x, 280);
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

        private string BuildTalentTooltip()
        {
            if (Selected == null) return string.Empty;

            var sb = new System.Text.StringBuilder();
            Color accentColor = new Color(0.2f, 0.6f, 1f, 1f);
            string hexColor = ColorUtility.ToHtmlStringRGB(accentColor);

            sb.AppendLine($"<color=#{hexColor}><b>{Selected.DisplayName ?? "(No Name)"}</b></color>");
            sb.AppendLine($"<color=#{hexColor}>Talent</color>");
            sb.AppendLine();

            // Casting info
            sb.AppendLine($"Max Rank: {Selected.MaxRank}");

            // Description
            if (!string.IsNullOrEmpty(Selected.Description))
            {
                sb.AppendLine();
                sb.AppendLine($"<color=#FFD100>\"{Selected.Description}\"</color>");
            }

            return sb.ToString().TrimEnd();
        }

        private ReorderableList GetModifierList(SerializedObject serializedObject)
        {
            if (modifierList != null) return modifierList;

            var prop = serializedObject.FindProperty("_modifiers");
            modifierList = new ReorderableList(serializedObject, prop, true, true, true, true)
            {
                drawHeaderCallback = rect => EditorGUI.LabelField(rect, "Modifiers"),
                drawElementCallback = (rect, index, isActive, isFocused) =>
                {
                    var element = prop.GetArrayElementAtIndex(index);
                    EditorGUI.PropertyField(rect, element, true);
                },
                elementHeightCallback = index =>
                {
                    var element = prop.GetArrayElementAtIndex(index);
                    return EditorGUI.GetPropertyHeight(element, true) + 4;
                },
                onAddCallback = list =>
                {
                    prop.arraySize++;
                    serializedObject.ApplyModifiedProperties();
                    var newElem = prop.GetArrayElementAtIndex(prop.arraySize - 1);
                    var modProp = newElem.FindPropertyRelative("Modifier");
                    if (modProp != null)
                        modProp.managedReferenceValue = null; // user will pick type
                },
                onRemoveCallback = list =>
                {
                    prop.DeleteArrayElementAtIndex(list.index);
                }
            };

            return modifierList;
        }

        private void EnsureCachedModifierTypes()
        {
            if (cachedModifierTypes != null) return;
            cachedModifierTypes = AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(a => { try { return a.GetTypes(); } catch { return Array.Empty<Type>(); } })
                .Where(t => !t.IsAbstract && typeof(ISpellModifier).IsAssignableFrom(t))
                .OrderBy(t => t.Name)
                .ToArray();
            cachedModifierNames = cachedModifierTypes.Select(t => ObjectNames.NicifyVariableName(t.Name)).ToArray();
        }

        protected override bool SupportsTags => true;

        protected override IReadOnlyList<string> GetTags(TalentDefinition definition)
        {
            return definition.Tags;
        }

        protected override bool MatchesSearchFilter(TalentDefinition definition, string lowerFilter)
        {
            if (definition.Tags != null)
            {
                for (int i = 0; i < definition.Tags.Count; i++)
                {
                    if (definition.Tags[i] != null && definition.Tags[i].ToLower().Contains(lowerFilter))
                        return true;
                }
            }
            return false;
        }
    }
}
