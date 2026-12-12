using Game.Client.UI.Tooltip;
using Game.Editor.Data;
using Game.Shared;
using Game.Shared.Data;
using Game.Shared.Runtime.Items;
using Game.Shared.Utility;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Game.Editor.Windows
{
    /// <summary>
    /// Editor window for viewing and managing item definitions.
    /// </summary>
    public class ItemEditorWindow : DataDefinitionEditorWindow<ItemDefinition, ItemDefinitionLibrary>
    {
        private static readonly (string Label, string AttackID, string PowerID)[] OFFENCE_FAMILIES =
        {
            ("Melee", "melee_attack", "melee_ap"),
            ("Ranged", "ranged_attack", "ranged_ap"),
            ("Spell", "spell_attack", "spell_ap")
        };

        private static readonly string[] RESISTANCE_IDS =
        {
            "physical_resistance", "air_resistance", "earth_resistance",
            "fire_resistance", "water_resistance", "spirit_resistance"
        };

        private int selectedTemplateIndex;

        private GameConfiguration cachedGameConfig;

        private GameConfiguration GetGameConfig()
        {
            if (cachedGameConfig == null)
            {
                var guids = AssetDatabase.FindAssets("t:GameConfiguration");
                if (guids.Length > 0)
                    cachedGameConfig = AssetDatabase.LoadAssetAtPath<GameConfiguration>(AssetDatabase.GUIDToAssetPath(guids[0]));
            }
            return cachedGameConfig;
        }

        private Color GetQualityColor(ItemQuality quality)
        {
            var config = GetGameConfig();
            if (config == null)
                return Color.white;

            return quality switch
            {
                ItemQuality.Poor => config.PoorColor,
                ItemQuality.Common => config.CommonColor,
                ItemQuality.Uncommon => config.UncommonColor,
                ItemQuality.Rare => config.RareColor,
                ItemQuality.Epic => config.EpicColor,
                ItemQuality.Legendary => config.LegendaryColor,
                _ => Color.white
            };
        }

        protected override string DefinitionTypeName => "Item";
        protected override string AssetDirectoryPath => "Assets/Data/ItemDefinitions";
        protected override string AssetPrefix => "Item";

        [MenuItem("Data/Item Definitions")]
        public static void OpenWindow()
        {
            var window = GetWindow<ItemEditorWindow>("Item Definitions");
            window.minSize = new Vector2(700, 500);
            window.Show();
        }

        protected override ItemDefinitionLibrary GetLibraryInstance()
        {
            return GetAuthoringLibraryAsset<ItemDefinitionLibrary>();
        }

        protected override bool DrawCustomDefinitionField(string renderer, SerializedProperty property, GUIContent label)
        {
            switch (renderer)
            {
                case "DefinitionID":
                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.PropertyField(property, label);
                    if (GUILayout.Button("Generate", GUILayout.Width(70)))
                        GenerateItemId(property.serializedObject);
                    EditorGUILayout.EndHorizontal();
                    return true;
                case "ItemType":
                    int previousType = property.intValue;
                    EditorGUI.BeginChangeCheck();
                    EditorGUILayout.PropertyField(property, label);
                    if (EditorGUI.EndChangeCheck() && previousType != property.intValue
                        && (ItemType)property.intValue == ItemType.Armor)
                        InitialiseArmourStats(property.serializedObject);
                    return true;
                case "ItemResourceCapacity":
                    DrawAdditionalResourceCapacity(property,
                        (ItemType)property.serializedObject.FindProperty("_itemType").intValue);
                    return true;
                case "ItemSlots":
                    DrawInlineList("Valid Equipment Slots", property);
                    return true;
                case "ItemStats":
                    var itemType = (ItemType)property.serializedObject.FindProperty("_itemType").intValue;
                    DrawStatsList(itemType == ItemType.Weapon || itemType == ItemType.Armor ? "Additional Stats" : "Stats", property);
                    return true;
                case "ItemConditions":
                    EditorGUILayout.Space();
                    EditorGUILayout.LabelField("Equip Conditions", EditorStyles.boldLabel);
                    DrawConditionsList(property);
                    return true;
                default:
                    return base.DrawCustomDefinitionField(renderer, property, label);
            }
        }

        protected override void DrawBeforeDefinitionTab(string tab, SerializedObject serializedObject)
        {
            if (tab != "Stats")
                return;

            DrawStatTemplatePanel(serializedObject);
            EditorGUILayout.Space(10);
        }

        protected override void DrawAfterDefinitionTab(string tab, SerializedObject serializedObject)
        {
            if (tab == "Equipment")
            {
                var itemType = (ItemType)serializedObject.FindProperty("_itemType").intValue;
                if (itemType is ItemType.Weapon or ItemType.Armor)
                {
                    var library = GetAuthoringLibraryAsset<ActorStatDefinitionLibrary>();
                    if (library == null)
                        EditorGUILayout.HelpBox("Actor stat definition library is missing.", MessageType.Error);
                    else if (itemType == ItemType.Weapon)
                        DrawWeaponStats(serializedObject, library);
                    else
                        DrawArmourStats(serializedObject, library);
                }
            }
            if (tab == "General")
            {
                EditorGUILayout.Space(10);
                DrawItemPreview(serializedObject);
            }
        }

        private static void DrawPreviewIcon(Sprite sprite, float size)
        {
            var rect = GUILayoutUtility.GetRect(size, size,
                GUILayout.Width(size), GUILayout.Height(size));
            if (sprite == null || Event.current.type != EventType.Repaint)
                return;

            var texture = AssetPreview.GetAssetPreview(sprite);
            GUI.DrawTexture(rect, texture != null ? texture : sprite.texture, ScaleMode.ScaleToFit);
        }

        private static void DrawPreviewStat(ActorStatDefinition stat, string value)
        {
            EditorGUILayout.BeginVertical(GUILayout.ExpandWidth(true));
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            DrawPreviewIcon(stat.Icon, 36f);
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(4f);
            var valueStyle = GetPreviewTextStyle(14);
            valueStyle.alignment = TextAnchor.MiddleCenter;
            valueStyle.normal.textColor = Color.white;
            EditorGUILayout.LabelField(value, valueStyle, GUILayout.ExpandWidth(true));
            EditorGUILayout.EndVertical();
        }

        private static GUIStyle GetPreviewTextStyle(int fontSize)
        {
            var style = new GUIStyle(EditorStyles.label)
            {
                fontSize = fontSize,
                wordWrap = true,
                richText = false
            };
            style.normal.textColor = new Color32(238, 238, 238, 255);
            return style;
        }

        private static void DrawPreviewValue(string label, string value)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(label, GetPreviewTextStyle(12), GUILayout.ExpandWidth(true));
            var valueStyle = GetPreviewTextStyle(14);
            valueStyle.alignment = TextAnchor.MiddleRight;
            EditorGUILayout.LabelField(value, valueStyle, GUILayout.Width(64f));
            EditorGUILayout.EndHorizontal();
        }

        private static bool CanPreviewStats(ItemDefinition definition)
        {
            if (definition.Stats == null) return false;
            var resistances = new HashSet<string>(StringComparer.Ordinal);
            var families = new HashSet<int>();
            foreach (var entry in definition.Stats)
            {
                if (entry == null || entry.Stat == null || float.IsNaN(entry.Value) || float.IsInfinity(entry.Value))
                    return false;
                string id = entry.Stat.DefinitionID;
                if (IsResistance(id)) resistances.Add(id);
                int family = GetOffenceFamily(id);
                if (family >= 0) families.Add(family);
            }
            return resistances.Count <= 2 && (definition.ItemType != ItemType.Weapon || families.Count <= 1);
        }

        private void DrawItemPreview(SerializedObject serializedObject)
        {
            if (Selected == null) return;
            if (serializedObject.hasModifiedProperties) Repaint();
            var definition = Selected;
            EditorGUILayout.LabelField("Item Preview", EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();

            var panelStyle = new GUIStyle
            {
                padding = new RectOffset(12, 12, 12, 12)
            };
            var panel = EditorGUILayout.BeginVertical(panelStyle,
                GUILayout.MaxWidth(340f), GUILayout.ExpandWidth(true));

            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(panel, new Color32(69, 69, 69, 255));
                EditorGUI.DrawRect(new Rect(panel.x + 1f, panel.y + 1f,
                    panel.width - 2f, panel.height - 2f),
                    new Color32(39, 39, 39, 255));
            }

            EditorGUILayout.BeginHorizontal();
            if (definition.Icon != null)
            {
                var border = GUILayoutUtility.GetRect(54f, 54f,
                    GUILayout.Width(54f), GUILayout.Height(54f));
                if (Event.current.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(border, GetQualityColor(definition.Quality));
                    var icon = new Rect(border.x + 1f, border.y + 1f, 52f, 52f);
                    EditorGUI.DrawRect(icon, new Color32(26, 26, 26, 255));
                    var texture = AssetPreview.GetAssetPreview(definition.Icon);
                    GUI.DrawTexture(icon, texture != null ? texture : definition.Icon.texture,
                        ScaleMode.ScaleToFit);
                }
                GUILayout.Space(8f);
            }

            EditorGUILayout.BeginVertical(GUILayout.ExpandWidth(true));
            var nameStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 16,
                wordWrap = true,
                richText = false
            };
            nameStyle.normal.textColor = GetQualityColor(definition.Quality);
            EditorGUILayout.LabelField(string.IsNullOrWhiteSpace(definition.DisplayName)
                ? "(No Name)" : definition.DisplayName, nameStyle, GUILayout.ExpandWidth(true));

            string category = ItemTooltipPresentation.GetCategory(definition);
            if (!string.IsNullOrWhiteSpace(category))
                EditorGUILayout.LabelField(category, GetPreviewTextStyle(11), GUILayout.ExpandWidth(true));
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();

            string statsText = string.Empty;
            if (!CanPreviewStats(definition))
                EditorGUILayout.HelpBox("Complete or correct the stat entries to preview the item.", MessageType.Error);
            else if (definition.ItemType is ItemType.Weapon or ItemType.Armor)
            {
                var library = GetAuthoringLibraryAsset<ActorStatDefinitionLibrary>();
                if (library == null)
                {
                    EditorGUILayout.HelpBox("Actor stat definition library is missing.", MessageType.Error);
                    if (definition.ItemType == ItemType.Weapon)
                    {
                        var (attackID, _, _) = ItemTooltipPresentation.GetWeaponContribution(definition);
                        statsText = ItemTooltipPresentation.GetStatsText(definition, attackID);
                    }
                    else
                    {
                        var (firstID, _, secondID, _) = ItemTooltipPresentation.GetResistanceContributions(definition);
                        statsText = ItemTooltipPresentation.GetStatsText(definition, "defence", firstID, secondID);
                    }
                }
                else if (definition.ItemType == ItemType.Weapon)
                {
                    var (attackID, attack, power) = ItemTooltipPresentation.GetWeaponContribution(definition);
                    float swing = definition.SwingTimer;
                    bool validSwing = swing > 0f && !float.IsNaN(swing) && !float.IsInfinity(swing);
                    if (attackID != null || validSwing)
                    {
                        GUILayout.Space(8f);
                        EditorGUILayout.BeginHorizontal();
                        if (attackID != null)
                        {
                            EditorGUILayout.BeginVertical(GUILayout.Width(64f));
                            DrawPreviewStatByID(library, attackID, ItemTooltipPresentation.FormatSigned(attack));
                            EditorGUILayout.EndVertical();
                        }
                        if (validSwing)
                        {
                            EditorGUILayout.BeginVertical(GUILayout.ExpandWidth(true));
                            if (attackID != null)
                                DrawPreviewValue("Attack damage", ItemTooltipPresentation.GetSwingDamage(power, swing).ToString("0.##", CultureInfo.InvariantCulture));
                            DrawPreviewValue("Attack speed", swing.ToString("0.0#", CultureInfo.InvariantCulture));
                            EditorGUILayout.EndVertical();
                        }
                        EditorGUILayout.EndHorizontal();
                    }
                    statsText = ItemTooltipPresentation.GetStatsText(definition, attackID);
                }
                else
                {
                    float defence = ItemTooltipPresentation.GetStatTotal(definition, "defence");
                    var (firstID, firstValue, secondID, secondValue) = ItemTooltipPresentation.GetResistanceContributions(definition);
                    if (defence != 0f || firstID != null || secondID != null)
                    {
                        GUILayout.Space(8f);
                        EditorGUILayout.BeginHorizontal();
                        if (defence != 0f) DrawPreviewStatByID(library, "defence", ItemTooltipPresentation.FormatSigned(defence));
                        if (firstID != null) DrawPreviewStatByID(library, firstID, firstValue.ToString("0.##", CultureInfo.InvariantCulture));
                        if (secondID != null) DrawPreviewStatByID(library, secondID, secondValue.ToString("0.##", CultureInfo.InvariantCulture));
                        EditorGUILayout.EndHorizontal();
                    }
                    statsText = ItemTooltipPresentation.GetStatsText(definition, "defence", firstID, secondID);
                }
            }
            string resourceText = GetPreviewResourcesText(definition);
            string body = string.IsNullOrWhiteSpace(resourceText) ? statsText
                : string.IsNullOrWhiteSpace(statsText) ? resourceText
                : resourceText + "\n" + statsText;
            var requirements = new StringBuilder();
            if (definition.Conditions != null)
                foreach (var condition in definition.Conditions)
                {
                    if (condition == null)
                    {
                        EditorGUILayout.HelpBox("Incomplete condition cannot be previewed.", MessageType.Error);
                        continue;
                    }
                    try
                    {
                        string line = condition.GetTooltipLine();
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        if (requirements.Length > 0) requirements.AppendLine();
                        requirements.Append(line);
                    }
                    catch (NullReferenceException) { EditorGUILayout.HelpBox("Incomplete condition cannot be previewed.", MessageType.Error); }
                    catch (InvalidOperationException) { EditorGUILayout.HelpBox("Incomplete condition cannot be previewed.", MessageType.Error); }
                }
            bool hasBody = !string.IsNullOrWhiteSpace(body);
            bool hasRequirements = requirements.Length > 0;
            bool hasDescription = !string.IsNullOrWhiteSpace(definition.Description);
            if (hasBody || hasRequirements)
            {
                DrawPreviewDivider();
                DrawPreviewText(body, 14);
                if (hasBody && hasRequirements)
                    GUILayout.Space(8f);
                DrawPreviewText(requirements.ToString(), 12);
            }
            if (hasDescription)
            {
                DrawPreviewDivider();
                DrawPreviewText(definition.Description, 11);
            }
            EditorGUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private static void DrawPreviewDivider()
        {
            GUILayout.Space(8f);
            var rect = EditorGUILayout.GetControlRect(false, 1f);
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(rect, new Color32(113, 99, 68, 255));
            GUILayout.Space(8f);
        }

        private static void DrawPreviewText(string text, int fontSize)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            EditorGUILayout.LabelField(text, GetPreviewTextStyle(fontSize),
                GUILayout.ExpandWidth(true));
        }

        private static void DrawPreviewStatByID(ActorStatDefinitionLibrary library, string id, string value)
        {
            var stat = GetUniqueStatDefinition(library, id);
            if (stat == null)
                EditorGUILayout.HelpBox($"Stat definition '{id}' is missing or ambiguous.", MessageType.Error);
            else
                DrawPreviewStat(stat, value);
        }

        private string GetPreviewResourcesText(ItemDefinition definition)
        {
            if (definition.ResourceCapacityBonuses == null) return string.Empty;
            var library = GetAuthoringLibraryAsset<ResourceDefinitionLibrary>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var rows = new StringBuilder();
            foreach (var entry in definition.ResourceCapacityBonuses)
            {
                if (entry == null || entry.Resource == null || float.IsNaN(entry.Value) || float.IsInfinity(entry.Value)
                    || library == null || !IsResourceCapacityAllowed(definition.ItemType, entry.Resource.DefinitionID)
                    || GetUniqueResourceDefinition(library, entry.Resource.DefinitionID) != entry.Resource)
                {
                    EditorGUILayout.HelpBox("Resource capacity entry is missing, invalid or unavailable.", MessageType.Error);
                    continue;
                }
                string id = entry.Resource.DefinitionID;
                if (!seen.Add(id)) continue;
                float total = 0f;
                bool valid = true;
                foreach (var other in definition.ResourceCapacityBonuses)
                    if (other != null && other.Resource != null && other.Resource.DefinitionID == id)
                    {
                        if (float.IsNaN(other.Value) || float.IsInfinity(other.Value)
                            || other.Resource != entry.Resource) valid = false;
                        else total += other.Value;
                    }
                if (!valid || float.IsNaN(total) || float.IsInfinity(total))
                {
                    EditorGUILayout.HelpBox($"Resource capacity '{id}' has invalid entries.", MessageType.Error);
                    continue;
                }
                if (total == 0f) continue;
                if (rows.Length > 0) rows.AppendLine();
                rows.Append(ItemTooltipPresentation.FormatSigned(total)).Append(' ').Append(entry.Resource.DisplayName);
            }
            return rows.ToString();
        }

        private static ResourceDefinition GetResourceDefinition(SerializedProperty entry)
            => entry.FindPropertyRelative("_resource").objectReferenceValue as ResourceDefinition;

        private static string GetResourceID(SerializedProperty entry)
            => GetResourceDefinition(entry)?.DefinitionID;

        private static bool IsResourceCapacityAllowed(ItemType itemType, string id)
            => id != "injury" && (itemType != ItemType.Weapon || id != "health");

        private static bool IsEquipmentResource(ItemType itemType, string id)
            => itemType == ItemType.Armor && id == "health";

        private static ResourceDefinition GetUniqueResourceDefinition(
            ResourceDefinitionLibrary library, string id)
        {
            if (library == null)
                return null;
            int count = library.GetAllDefinitions().Count(resource =>
                resource != null && resource.DefinitionID == id);
            return count == 1 ? library.GetDefinition(id) : null;
        }

        private static bool HasResource(SerializedProperty resources, string id)
        {
            for (int i = 0; i < resources.arraySize; i++)
                if (GetResourceID(resources.GetArrayElementAtIndex(i)) == id)
                    return true;
            return false;
        }

        private static float GetResourceTotal(SerializedProperty resources, string id)
        {
            float total = 0f;
            for (int i = 0; i < resources.arraySize; i++)
            {
                var entry = resources.GetArrayElementAtIndex(i);
                if (GetResourceID(entry) == id)
                    total += entry.FindPropertyRelative("_value").floatValue;
            }
            return total;
        }

        private static void AddResource(SerializedProperty resources,
            ResourceDefinition definition, float value)
        {
            int index = resources.arraySize;
            resources.arraySize++;
            var entry = resources.GetArrayElementAtIndex(index);
            entry.FindPropertyRelative("_resource").objectReferenceValue = definition;
            entry.FindPropertyRelative("_value").floatValue = value;
        }

        private static void RemoveResource(SerializedProperty resources, string id)
        {
            for (int i = resources.arraySize - 1; i >= 0; i--)
                if (GetResourceID(resources.GetArrayElementAtIndex(i)) == id)
                    resources.DeleteArrayElementAtIndex(i);
        }

        private static void SetResourceTotal(SerializedProperty resources,
            ResourceDefinition definition, float value)
        {
            int first = -1;
            for (int i = 0; i < resources.arraySize; i++)
                if (GetResourceID(resources.GetArrayElementAtIndex(i)) == definition.DefinitionID
                    && first < 0)
                    first = i;

            if (first < 0)
            {
                AddResource(resources, definition, value);
                return;
            }

            var entry = resources.GetArrayElementAtIndex(first);
            entry.FindPropertyRelative("_resource").objectReferenceValue = definition;
            entry.FindPropertyRelative("_value").floatValue = value;
            for (int i = resources.arraySize - 1; i > first; i--)
                if (GetResourceID(resources.GetArrayElementAtIndex(i)) == definition.DefinitionID)
                    resources.DeleteArrayElementAtIndex(i);
        }

        private void DrawAdditionalResourceCapacity(SerializedProperty resources, ItemType itemType)
        {
            EditorGUILayout.LabelField("Additional Resource Capacity", EditorStyles.boldLabel);
            var library = GetAuthoringLibraryAsset<ResourceDefinitionLibrary>();
            if (library == null)
                EditorGUILayout.HelpBox("Resource definition library is missing; new selections are unavailable.", MessageType.Error);
            else
            {
                var candidates = library.GetAllDefinitions()
                    .Where(resource => resource != null
                        && GetUniqueResourceDefinition(library, resource.DefinitionID) == resource
                        && IsResourceCapacityAllowed(itemType, resource.DefinitionID)
                        && !IsEquipmentResource(itemType, resource.DefinitionID)
                        && !HasResource(resources, resource.DefinitionID))
                    .OrderBy(resource => resource.DisplayName, StringComparer.Ordinal)
                    .ThenBy(resource => resource.DefinitionID, StringComparer.Ordinal)
                    .ToList();

                var options = new List<string> { "Add resource…" };
                options.AddRange(candidates.Select(resource => resource.DisplayName));
                int choice = EditorGUILayout.Popup(0, options.ToArray());
                if (choice > 0)
                {
                    AddResource(resources, candidates[choice - 1], 0f);
                    return;
                }
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < resources.arraySize; i++)
            {
                var entry = resources.GetArrayElementAtIndex(i);
                var resource = GetResourceDefinition(entry);
                string id = resource?.DefinitionID;
                if (resource != null && IsEquipmentResource(itemType, id))
                    continue;
                if (resource != null && !seen.Add(id))
                    continue;

                bool unavailable = resource == null
                    || !IsResourceCapacityAllowed(itemType, id)
                    || (library != null && GetUniqueResourceDefinition(library, id) != resource);
                float previous = resource == null
                    ? entry.FindPropertyRelative("_value").floatValue
                    : GetResourceTotal(resources, id);

                EditorGUILayout.BeginHorizontal();
                if (resource != null && resource.Icon != null)
                {
                    var preview = AssetPreview.GetAssetPreview(resource.Icon);
                    GUILayout.Label(preview != null ? preview : resource.Icon.texture,
                        GUILayout.Width(24), GUILayout.Height(24));
                }
                EditorGUILayout.LabelField(resource == null ? "Missing resource definition"
                    : resource.DisplayName + (unavailable ? " (unavailable)" : ""), GUILayout.MinWidth(150));

                EditorGUI.BeginDisabledGroup(unavailable || library == null);
                EditorGUI.BeginChangeCheck();
                float value = EditorGUILayout.FloatField(previous, GUILayout.Width(80));
                bool changed = EditorGUI.EndChangeCheck();
                EditorGUI.EndDisabledGroup();
                bool remove = DrawInlineRemoveButton();
                EditorGUILayout.EndHorizontal();

                if (unavailable)
                    EditorGUILayout.HelpBox("Resolve or explicitly remove this unavailable resource.", MessageType.Error);

                if (remove)
                {
                    if (resource == null)
                        resources.DeleteArrayElementAtIndex(i);
                    else
                        RemoveResource(resources, id);
                    return;
                }
                if (changed)
                {
                    if (float.IsNaN(value) || float.IsInfinity(value))
                        EditorUtility.DisplayDialog("Invalid Resource Value",
                            "Capacity must be finite; the previous value was retained.", "OK");
                    else
                        SetResourceTotal(resources, resource, value);
                    return;
                }
            }
        }

        private static void DrawArmourHealth(SerializedProperty resources,
            ResourceDefinitionLibrary library)
        {
            var health = GetUniqueResourceDefinition(library, "health");
            if (health == null)
            {
                EditorGUILayout.HelpBox("Health resource definition is missing or ambiguous.", MessageType.Error);
                return;
            }

            float previous = GetResourceTotal(resources, "health");
            EditorGUI.BeginChangeCheck();
            float value = EditorGUILayout.FloatField("Health", previous);
            if (!EditorGUI.EndChangeCheck())
                return;

            if (float.IsNaN(value) || float.IsInfinity(value))
                EditorUtility.DisplayDialog("Invalid Resource Value",
                    "Capacity must be finite; the previous value was retained.", "OK");
            else
                SetResourceTotal(resources, health, value);
        }

        private void InitialiseArmourStats(SerializedObject serializedObject)
        {
            var stats = serializedObject.FindProperty("_stats");
            var resources = serializedObject.FindProperty("_resourceCapacityBonuses");
            var statLibrary = GetAuthoringLibraryAsset<ActorStatDefinitionLibrary>();
            var resourceLibrary = GetAuthoringLibraryAsset<ResourceDefinitionLibrary>();
            bool addDefence = !HasStat(stats, "defence");
            bool addPhysical = !RESISTANCE_IDS.Any(id => HasStat(stats, id));
            bool addHealth = !HasResource(resources, "health");

            var defence = addDefence && statLibrary != null
                ? GetUniqueStatDefinition(statLibrary, "defence") : null;
            var physical = addPhysical && statLibrary != null
                ? GetUniqueStatDefinition(statLibrary, "physical_resistance") : null;
            var health = addHealth ? GetUniqueResourceDefinition(resourceLibrary, "health") : null;

            if ((addDefence && defence == null) || (addPhysical && physical == null)
                || (addHealth && health == null))
            {
                EditorUtility.DisplayDialog("Initialise Armour Stats",
                    "Required Defence, Physical Resistance or Health definition is missing or ambiguous. No defaults were added.", "OK");
                return;
            }

            if (addDefence) AddStat(stats, defence, 0f);
            if (addPhysical) AddStat(stats, physical, 0f);
            if (addHealth) AddResource(resources, health, 0f);
        }

        private static ActorStatDefinition GetStatDefinition(SerializedProperty entry)
            => entry.FindPropertyRelative("_stat").objectReferenceValue as ActorStatDefinition;

        private static string GetStatID(SerializedProperty entry) => GetStatDefinition(entry)?.DefinitionID;

        private static float GetStatTotal(SerializedProperty stats, string statID)
        {
            float total = 0f;
            for (int i = 0; i < stats.arraySize; i++)
            {
                var entry = stats.GetArrayElementAtIndex(i);
                if (GetStatID(entry) == statID)
                    total += entry.FindPropertyRelative("_value").floatValue;
            }
            return total;
        }

        private static int GetOffenceFamily(string statID)
        {
            for (int i = 0; i < OFFENCE_FAMILIES.Length; i++)
                if (statID == OFFENCE_FAMILIES[i].AttackID || statID == OFFENCE_FAMILIES[i].PowerID)
                    return i;
            return -1;
        }

        private static bool IsResistance(string statID) => Array.IndexOf(RESISTANCE_IDS, statID) >= 0;

        private static bool IsEquipmentStat(ItemType itemType, string statID) =>
            itemType == ItemType.Weapon && GetOffenceFamily(statID) >= 0
            || itemType == ItemType.Armor && (statID == "defence" || IsResistance(statID));

        private static bool HasStat(SerializedProperty stats, string statID)
        {
            for (int i = 0; i < stats.arraySize; i++)
                if (GetStatID(stats.GetArrayElementAtIndex(i)) == statID)
                    return true;
            return false;
        }

        private static void AddStat(SerializedProperty stats, ActorStatDefinition definition, float value)
        {
            int index = stats.arraySize;
            stats.arraySize++;
            var entry = stats.GetArrayElementAtIndex(index);
            entry.FindPropertyRelative("_stat").objectReferenceValue = definition;
            entry.FindPropertyRelative("_value").floatValue = value;
        }

        private static void RemoveStat(SerializedProperty stats, string statID)
        {
            for (int i = stats.arraySize - 1; i >= 0; i--)
                if (GetStatID(stats.GetArrayElementAtIndex(i)) == statID)
                    stats.DeleteArrayElementAtIndex(i);
        }

        private static void SetStatTotal(SerializedProperty stats, ActorStatDefinition definition, float value, bool keepZero)
        {
            int first = -1;
            for (int i = 0; i < stats.arraySize; i++)
                if (GetStatID(stats.GetArrayElementAtIndex(i)) == definition.DefinitionID && first < 0)
                    first = i;

            if (value == 0f && !keepZero)
            {
                RemoveStat(stats, definition.DefinitionID);
                return;
            }
            if (first < 0)
            {
                AddStat(stats, definition, value);
                return;
            }
            var entry = stats.GetArrayElementAtIndex(first);
            entry.FindPropertyRelative("_stat").objectReferenceValue = definition;
            entry.FindPropertyRelative("_value").floatValue = value;
            for (int i = stats.arraySize - 1; i > first; i--)
                if (GetStatID(stats.GetArrayElementAtIndex(i)) == definition.DefinitionID)
                    stats.DeleteArrayElementAtIndex(i);
        }

        private static string GetStatClassification(ActorStatDefinition stat)
        {
            if (stat.CreatureBonusKind != ActorStatCreatureBonusKind.None)
                return "Rare";
            return stat.DefinitionID switch
            {
                "melee_attack" or "ranged_attack" or "spell_attack" or "defence"
                    or "melee_ap" or "ranged_ap" or "spell_ap" or "healing_power"
                    or "injury_healing" or "physical_resistance" => "Common",
                "bonus_melee_defence" or "bonus_ranged_defence" or "bonus_spell_defence"
                    or "air_resistance" or "earth_resistance" or "fire_resistance"
                    or "water_resistance" or "spirit_resistance" or "hp_regen"
                    or "mana_regen" or "dodge" or "parry" or "block" => "Uncommon",
                "critical_damage" or "injury_recovery" => "Rare",
                _ => null
            };
        }

        private static void DrawStatValue(SerializedProperty stats, ActorStatDefinition definition, bool keepZero)
        {
            float previous = GetStatTotal(stats, definition.DefinitionID);
            EditorGUI.BeginChangeCheck();
            float value = EditorGUILayout.FloatField(definition.DisplayName, previous);
            if (EditorGUI.EndChangeCheck())
            {
                if (float.IsNaN(value) || float.IsInfinity(value))
                    EditorUtility.DisplayDialog("Invalid Stat Value", "Stat value must be finite; the previous value was retained.", "OK");
                else
                    SetStatTotal(stats, definition, value, keepZero);
            }
        }

        private static ActorStatDefinition GetUniqueStatDefinition(ActorStatDefinitionLibrary library, string id)
        {
            int count = library.GetAllDefinitions().Count(stat => stat != null && stat.DefinitionID == id);
            return count == 1 ? library.GetDefinition(id) : null;
        }

        private static int GetAuthoredFamily(SerializedProperty stats)
        {
            int family = -1;
            for (int i = 0; i < OFFENCE_FAMILIES.Length; i++)
            {
                if (!HasStat(stats, OFFENCE_FAMILIES[i].AttackID) && !HasStat(stats, OFFENCE_FAMILIES[i].PowerID))
                    continue;
                if (family != -1) return -2;
                family = i;
            }
            return family;
        }

        private static bool TrySetOffenceFamily(SerializedProperty stats, ActorStatDefinitionLibrary library, int currentFamily, int nextFamily)
        {
            if (currentFamily == nextFamily) return true;
            ActorStatDefinition attack = null;
            ActorStatDefinition power = null;
            if (nextFamily >= 0)
            {
                attack = GetUniqueStatDefinition(library, OFFENCE_FAMILIES[nextFamily].AttackID);
                power = GetUniqueStatDefinition(library, OFFENCE_FAMILIES[nextFamily].PowerID);
                if (attack == null || power == null)
                {
                    EditorUtility.DisplayDialog("Change Attack Family", "The selected family requires unique Attack and Power definitions.", "OK");
                    return false;
                }
            }
            if (currentFamily != -1 && !EditorUtility.DisplayDialog("Change Attack Family",
                "All previous Attack and Power entries will be replaced. Unrelated stats are preserved.", "Change", "Cancel"))
                return false;

            int sourceFamily = currentFamily == -2 ? nextFamily : currentFamily;
            float attackValue = sourceFamily >= 0 ? GetStatTotal(stats, OFFENCE_FAMILIES[sourceFamily].AttackID) : 0f;
            float powerValue = sourceFamily >= 0 ? GetStatTotal(stats, OFFENCE_FAMILIES[sourceFamily].PowerID) : 0f;
            foreach (var family in OFFENCE_FAMILIES)
            {
                RemoveStat(stats, family.AttackID);
                RemoveStat(stats, family.PowerID);
            }
            if (nextFamily >= 0)
            {
                AddStat(stats, attack, attackValue);
                AddStat(stats, power, powerValue);
            }
            return true;
        }

        private void DrawWeaponStats(SerializedObject serializedObject, ActorStatDefinitionLibrary library)
        {
            var stats = serializedObject.FindProperty("_stats");
            int family = GetAuthoredFamily(stats);
            if (family == -2)
                EditorGUILayout.HelpBox("Multiple attack families are present; select one to resolve them.", MessageType.Error);
            string[] options = family == -1 ? new[] { "Select Attack Family", "Melee", "Ranged", "Spell" }
                : family == -2 ? new[] { "Mixed \u2014 select a family", "Melee", "Ranged", "Spell" }
                : new[] { "Melee", "Ranged", "Spell" };
            int[] familyIndices = family < 0 ? new[] { -1, 0, 1, 2 } : new[] { 0, 1, 2 };
            int selected = family < 0 ? 0 : family;
            EditorGUI.BeginChangeCheck();
            int next = EditorGUILayout.Popup("Attack Family", selected, options);
            if (EditorGUI.EndChangeCheck())
            {
                int nextFamily = familyIndices[next];
                if (nextFamily >= 0 && TrySetOffenceFamily(stats, library, family, nextFamily))
                    family = GetAuthoredFamily(stats);
            }
            if (family < 0)
            {
                EditorGUI.BeginDisabledGroup(true);
                EditorGUILayout.FloatField("Attack", 0f);
                EditorGUILayout.FloatField("Power", 0f);
                EditorGUI.EndDisabledGroup();
                return;
            }
            var attack = GetUniqueStatDefinition(library, OFFENCE_FAMILIES[family].AttackID);
            var power = GetUniqueStatDefinition(library, OFFENCE_FAMILIES[family].PowerID);
            if (attack == null || power == null)
            {
                EditorGUILayout.HelpBox("Attack family definitions are missing or ambiguous.", MessageType.Error);
                return;
            }
            DrawWeaponStatValue(stats, attack, power);
            DrawWeaponStatValue(stats, power, attack);
            float swing = serializedObject.FindProperty("_swingTimer").floatValue;
            float powerValue = GetStatTotal(stats, power.DefinitionID);
            if (swing > 0f && !float.IsNaN(swing) && !float.IsInfinity(swing))
            {
                EditorGUILayout.LabelField("Raw Swing Damage", ItemTooltipPresentation.GetSwingDamage(powerValue, swing).ToString("0.##", CultureInfo.InvariantCulture));
                EditorGUILayout.LabelField("Derived DPS", ItemTooltipPresentation.GetDerivedDPS(powerValue).ToString("0.##", CultureInfo.InvariantCulture));
            }
            else
                EditorGUILayout.HelpBox("Swing interval must be positive and finite.", MessageType.Error);
        }

        private static void DrawWeaponStatValue(SerializedProperty stats, ActorStatDefinition definition, ActorStatDefinition other)
        {
            float previous = GetStatTotal(stats, definition.DefinitionID);
            EditorGUI.BeginChangeCheck();
            float value = EditorGUILayout.FloatField(definition.DisplayName, previous);
            if (!EditorGUI.EndChangeCheck()) return;
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                EditorUtility.DisplayDialog("Invalid Stat Value", "Stat value must be finite; the previous value was retained.", "OK");
                return;
            }
            if (!HasStat(stats, other.DefinitionID)) AddStat(stats, other, 0f);
            SetStatTotal(stats, definition, value, true);
        }

        private void DrawArmourStats(SerializedObject serializedObject, ActorStatDefinitionLibrary library)
        {
            var stats = serializedObject.FindProperty("_stats");
            var defence = GetUniqueStatDefinition(library, "defence");
            if (defence == null)
                EditorGUILayout.HelpBox("Defence stat definition is missing or ambiguous.", MessageType.Error);
            else
                DrawStatValue(stats, defence, true);

            DrawArmourHealth(serializedObject.FindProperty("_resourceCapacityBonuses"),
                GetAuthoringLibraryAsset<ResourceDefinitionLibrary>());

            var selected = RESISTANCE_IDS.Where(id => HasStat(stats, id)).ToList();
            EditorGUILayout.LabelField($"Resistances: {selected.Count}/2", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Choose up to two distinct damage resistances.", MessageType.Info);
            if (selected.Count > 2)
            {
                EditorGUILayout.HelpBox("More than two resistance types are authored; remove excess entries.", MessageType.Error);
                foreach (string id in selected)
                {
                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.LabelField($"{id}: {GetStatTotal(stats, id).ToString("0.##", CultureInfo.InvariantCulture)}");
                    bool remove = GUILayout.Button("Remove", GUILayout.Width(70));
                    EditorGUILayout.EndHorizontal();
                    if (remove) { RemoveStat(stats, id); return; }
                }
                return;
            }
            DrawResistance(stats, library, selected.Count > 0 ? selected[0] : null, selected.Count > 1 ? selected[1] : null, "Resistance 1",
                selected.Count == 0 ? "physical_resistance" : null);
            selected = RESISTANCE_IDS.Where(id => HasStat(stats, id)).ToList();
            DrawResistance(stats, library, selected.Count > 1 ? selected[1] : null, selected.Count > 0 ? selected[0] : null, "Resistance 2");
        }

        private static void DrawResistance(SerializedProperty stats, ActorStatDefinitionLibrary library, string currentID, string otherID, string label, string defaultID = null)
        {
            var ids = new List<string> { null };
            var labels = new List<string> { "None" };
            foreach (string id in RESISTANCE_IDS)
            {
                if (id == otherID) continue;
                var definition = GetUniqueStatDefinition(library, id);
                if (definition == null && id != currentID && id != defaultID)
                {
                    EditorGUILayout.HelpBox($"Resistance definition '{id}' is missing or ambiguous and cannot be selected.", MessageType.Error);
                    continue;
                }
                ids.Add(id);
                labels.Add(definition != null ? definition.DisplayName : $"{id} (unavailable)");
            }
            string displayID = currentID ?? defaultID;
            int selected = ids.IndexOf(displayID);
            EditorGUI.BeginChangeCheck();
            int next = EditorGUILayout.Popup(label, selected, labels.ToArray());
            if (EditorGUI.EndChangeCheck())
            {
                string nextID = ids[next];
                var nextDefinition = nextID == null ? null : GetUniqueStatDefinition(library, nextID);
                if (nextID == null || nextDefinition != null)
                {
                    float previous = currentID != null ? GetStatTotal(stats, currentID) : 0f;
                    if (currentID != null) RemoveStat(stats, currentID);
                    if (nextDefinition != null) AddStat(stats, nextDefinition, previous);
                    currentID = nextID;
                    displayID = nextID;
                }
            }
            if (displayID == null) return;
            var current = GetUniqueStatDefinition(library, displayID);
            if (current == null)
                EditorGUILayout.HelpBox($"Resistance definition '{displayID}' is missing or ambiguous; select None to remove it.", MessageType.Error);
            else
                DrawStatValue(stats, current, true);
        }

        private void DrawStatTemplatePanel(SerializedObject serializedObject)
        {
            var library = ItemStatTemplateLibrary.Instance;
            if (library == null)
                return;

            var templates = library.Templates;
            if (!templates.Any(template => template != null))
                return;

            string[] templateNames = new string[templates.Count];
            for (int i = 0; i < templates.Count; i++)
            {
                templateNames[i] = templates[i] != null
                    ? (!string.IsNullOrEmpty(templates[i].TemplateName) ? templates[i].TemplateName : templates[i].name)
                    : "(Missing)";
            }

            EditorGUILayout.LabelField("Stat Template", EditorStyles.boldLabel);
            EditorGUILayout.BeginHorizontal();
            selectedTemplateIndex = EditorGUILayout.Popup(selectedTemplateIndex, templateNames);

            if (GUILayout.Button("Add Missing Stats", GUILayout.Width(130)))
            {
                if (selectedTemplateIndex >= 0 && selectedTemplateIndex < templates.Count && templates[selectedTemplateIndex] != null)
                {
                    ApplyStatTemplate(serializedObject, templates[selectedTemplateIndex]);
                }
            }
            EditorGUILayout.EndHorizontal();
        }

        private void ApplyStatTemplate(SerializedObject serializedObject, ItemStatTemplate template)
        {
            var statsProp = serializedObject.FindProperty("_stats");
            var itemType = (ItemType)serializedObject.FindProperty("_itemType").intValue;
            var existing = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < statsProp.arraySize; i++)
            {
                var definition = GetStatDefinition(statsProp.GetArrayElementAtIndex(i));
                if (definition == null)
                {
                    EditorUtility.DisplayDialog("Add Missing Stats", "An existing stat reference is missing; resolve it first.", "OK");
                    return;
                }
                existing.Add(definition.DefinitionID);
            }
            var combined = new HashSet<string>(existing, StringComparer.Ordinal);
            var templateIDs = new HashSet<string>(StringComparer.Ordinal);
            var missing = new List<ItemStatTemplate.StatEntry>();
            int skipped = 0;
            foreach (var entry in template.Stats)
            {
                if (entry == null || entry.stat == null || float.IsNaN(entry.value) || float.IsInfinity(entry.value)
                    || !templateIDs.Add(entry.stat.DefinitionID))
                {
                    EditorUtility.DisplayDialog("Add Missing Stats", "The template has a missing, duplicate or nonfinite stat entry.", "OK");
                    return;
                }
                if (existing.Contains(entry.stat.DefinitionID)) { skipped++; continue; }
                if ((itemType == ItemType.Weapon || itemType == ItemType.Armor) && GetStatClassification(entry.stat) == null)
                {
                    EditorUtility.DisplayDialog("Add Missing Stats", $"Stat '{entry.stat.DefinitionID}' is not classified for equipment.", "OK");
                    return;
                }
                combined.Add(entry.stat.DefinitionID);
                missing.Add(entry);
            }
            if (combined.Count(IsResistance) > 2
                || (itemType == ItemType.Weapon && combined.Select(GetOffenceFamily).Where(i => i >= 0).Distinct().Count() > 1))
            {
                EditorUtility.DisplayDialog("Add Missing Stats", "The combined stats exceed the resistance or weapon-family limit.", "OK");
                return;
            }
            if (missing.Count == 0)
            {
                EditorUtility.DisplayDialog("Add Missing Stats", "No missing stats to add.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Add Missing Stats", $"Add {missing.Count} stat(s); skip {skipped} existing stat(s)?", "Add", "Cancel"))
                return;
            foreach (var entry in missing)
                AddStat(statsProp, entry.stat, entry.value);
        }

        private void DrawConditionsList(SerializedProperty arrayProp)
        {
            if (arrayProp == null)
            {
                EditorGUILayout.HelpBox("Conditions field not found", MessageType.Warning);
                return;
            }

            DrawInlineArrayHeader("Conditions", arrayProp);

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
                EditorGUILayout.PropertyField(element, new GUIContent($"Condition {i + 1}"));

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

        private void DrawStatsList(string label, SerializedProperty arrayProp)
        {
            if (arrayProp == null)
            {
                EditorGUILayout.HelpBox($"Property '{label}' not found", MessageType.Warning);
                return;
            }

            var itemType = (ItemType)arrayProp.serializedObject.FindProperty("_itemType").intValue;
            if (itemType == ItemType.Weapon || itemType == ItemType.Armor)
            {
                DrawAdditionalStats(arrayProp, itemType);
                return;
            }

            DrawInlineArrayHeader(label, arrayProp);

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
                var statProp = element.FindPropertyRelative("_stat");
                var valueProp = element.FindPropertyRelative("_value");

                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.PropertyField(statProp, GUIContent.none, GUILayout.MinWidth(150));
                EditorGUILayout.PropertyField(valueProp, GUIContent.none, GUILayout.Width(60));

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

        private void DrawAdditionalStats(SerializedProperty stats, ItemType itemType)
        {
            EditorGUILayout.LabelField("Additional Stats", EditorStyles.boldLabel);
            var library = GetAuthoringLibraryAsset<ActorStatDefinitionLibrary>();
            var definitions = library != null ? library.GetAllDefinitions() : null;
            if (library == null)
                EditorGUILayout.HelpBox("Actor stat definition library is missing; new selections are unavailable.", MessageType.Error);
            else
            {
                int resistanceCount = RESISTANCE_IDS.Count(id => HasStat(stats, id));
                var candidates = definitions.Where(stat => stat != null
                        && !IsEquipmentStat(itemType, stat.DefinitionID)
                        && GetUniqueStatDefinition(library, stat.DefinitionID) == stat
                        && GetStatClassification(stat) != null && !HasStat(stats, stat.DefinitionID)
                        && (!IsResistance(stat.DefinitionID) || resistanceCount < 2))
                    .OrderBy(stat => GetStatClassification(stat) == "Common" ? 0 : GetStatClassification(stat) == "Uncommon" ? 1 : 2)
                    .ThenBy(stat => stat.DisplayName, StringComparer.Ordinal)
                    .ThenBy(stat => stat.DefinitionID, StringComparer.Ordinal).ToList();
                var options = new List<string> { "Add stat…" };
                options.AddRange(candidates.Select(stat => $"{GetStatClassification(stat)} / {stat.DisplayName}"));
                int choice = EditorGUILayout.Popup(0, options.ToArray());
                if (choice > 0)
                {
                    AddStat(stats, candidates[choice - 1], 0f);
                    return;
                }
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < stats.arraySize; i++)
            {
                var entry = stats.GetArrayElementAtIndex(i);
                var stat = GetStatDefinition(entry);
                string id = stat != null ? stat.DefinitionID : null;
                if (stat != null && IsEquipmentStat(itemType, id)) continue;
                if (stat != null && !seen.Add(id)) continue;
                if (stat == null || (library != null && GetUniqueStatDefinition(library, id) == null)
                    || (stat != null && GetStatClassification(stat) == null))
                {
                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.LabelField(stat == null ? "Missing stat definition" : $"{stat.DisplayName} (unavailable)");
                    float unavailableValue = stat == null ? entry.FindPropertyRelative("_value").floatValue : GetStatTotal(stats, id);
                    EditorGUILayout.LabelField(unavailableValue.ToString("0.##", CultureInfo.InvariantCulture), GUILayout.Width(70));
                    bool removeInvalid = DrawInlineRemoveButton();
                    EditorGUILayout.EndHorizontal();
                    EditorGUILayout.HelpBox("Resolve or explicitly remove this unavailable stat.", MessageType.Error);
                    if (removeInvalid)
                    {
                        if (stat == null) stats.DeleteArrayElementAtIndex(i);
                        else RemoveStat(stats, id);
                        return;
                    }
                    continue;
                }
                EditorGUILayout.BeginHorizontal();
                if (stat.Icon != null)
                {
                    var preview = AssetPreview.GetAssetPreview(stat.Icon);
                    GUILayout.Label(preview != null ? preview : stat.Icon.texture, GUILayout.Width(24), GUILayout.Height(24));
                }
                string suffix = id == "critical_damage" ? " %" : id == "hp_regen" || id == "mana_regen" || id == "injury_recovery" ? " /5s" : "";
                EditorGUILayout.LabelField($"{stat.DisplayName}{suffix} ({GetStatClassification(stat)})", GUILayout.MinWidth(150));
                float previous = GetStatTotal(stats, id);
                EditorGUI.BeginDisabledGroup(library == null);
                EditorGUI.BeginChangeCheck();
                float value = EditorGUILayout.FloatField(previous, GUILayout.Width(80));
                bool changed = EditorGUI.EndChangeCheck();
                EditorGUI.EndDisabledGroup();
                bool remove = DrawInlineRemoveButton();
                EditorGUILayout.EndHorizontal();
                if (remove) { RemoveStat(stats, id); return; }
                if (changed)
                {
                    if (float.IsNaN(value) || float.IsInfinity(value))
                        EditorUtility.DisplayDialog("Invalid Stat Value", "Stat value must be finite; the previous value was retained.", "OK");
                    else
                    {
                        SetStatTotal(stats, stat, value, true);
                        return;
                    }
                }
            }
        }

        private void DrawInlineList(string label, SerializedProperty arrayProp)
        {
            if (arrayProp == null)
            {
                EditorGUILayout.HelpBox($"Property '{label}' not found", MessageType.Warning);
                return;
            }

            DrawInlineArrayHeader(label, arrayProp);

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
                EditorGUILayout.PropertyField(element, GUIContent.none, false);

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

        private void GenerateItemId(SerializedObject serializedObject)
        {
            var displayNameProp = serializedObject.FindProperty("_displayName");
            if (displayNameProp == null || string.IsNullOrEmpty(displayNameProp.stringValue))
            {
                EditorUtility.DisplayDialog("Generate Item ID", "Please enter a Display Name first", "OK");
                return;
            }

            // Convert display name to snake_case ID
            string displayName = displayNameProp.stringValue;
            string itemId = ConvertToItemId(displayName);

            var idProp = serializedObject.FindProperty("_definitionID");
            if (idProp != null)
            {
                idProp.stringValue = itemId;
                serializedObject.ApplyModifiedProperties();
                EditorUtility.DisplayDialog("Item ID Generated", $"Generated ID: {itemId}", "OK");
            }
        }

        private string ConvertToItemId(string displayName)
        {
            const string alphanumeric = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
            const int idLength = 10;

            // Use display name hash as seed for deterministic randomness
            int seed = displayName.GetHashCode();
            System.Random random = new System.Random(seed);

            string id = "";
            for (int i = 0; i < idLength; i++)
            {
                id += alphanumeric[random.Next(alphanumeric.Length)];
            }

            return id;
        }

        protected override bool MatchesSearchFilter(ItemDefinition definition, string lowerFilter)
        {
            if (definition.ItemSetKey != null && definition.ItemSetKey.ToLower().Contains(lowerFilter))
                return true;

            if (definition.Quality.ToString().ToLower().Contains(lowerFilter))
                return true;

            return false;
        }

        protected override void DrawListItem(ItemDefinition def, bool isSelected)
        {
            bool isValid = !string.IsNullOrEmpty(def.DefinitionID)
                && def.Validate() && def.IsValid();

            var buttonStyle = new GUIStyle(GUI.skin.button);
            if (isSelected)
            {
                buttonStyle.normal.background = Texture2D.grayTexture;
            }
            buttonStyle.alignment = TextAnchor.MiddleLeft;

            // Apply yellow text if invalid
            if (!isValid)
            {
                buttonStyle.normal.textColor = new Color(1f, 0.9f, 0.2f); // Yellow
            }

            if (GUILayout.Button(def.DisplayName, buttonStyle, GUILayout.Height(25)))
            {
                Selected = def;
            }

            // Warning icon if invalid
            if (!isValid)
            {
                EditorGUILayout.LabelField(EditorGUIUtility.IconContent("console.warnicon.sml"), GUILayout.Width(20), GUILayout.Height(20));
            }
        }
    }
}
