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
        private bool pendingTooltip;
        private string pendingTooltipText;
        private Color pendingTooltipAccentColor;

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
            if (tab != "Stats & Conditions")
                return;

            DrawStatTemplatePanel(serializedObject);
            EditorGUILayout.Space(10);
        }

        protected override void DrawAfterDefinitionTab(string tab, SerializedObject serializedObject)
        {
            if (tab == "Equipment")
            {
                var itemType = (ItemType)serializedObject.FindProperty("_itemType").intValue;
                if (itemType == ItemType.Weapon || itemType == ItemType.Armor)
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
            else if (tab == "General")
            {
                EditorGUILayout.Space();
                DrawItemPreview();
                EditorGUILayout.Space();
            }
            else if (tab == "Stats & Conditions")
            {
                EditorGUILayout.Space(10);
                DrawStatPreview(serializedObject);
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
            pendingTooltip = false;
            pendingTooltipText = null;
            pendingTooltipAccentColor = default;
        }

        private void DrawItemPreview()
        {
            if (Selected == null) return;

            Color qualityColor = GetQualityColor(Selected.Quality);
            float iconSize = 64;

            EditorGUILayout.LabelField("Item Preview", EditorStyles.boldLabel);

            // Outer container with dark background
            var outerRect = EditorGUILayout.BeginVertical();
            EditorGUI.DrawRect(outerRect, new Color(0.15f, 0.15f, 0.15f, 1f));
            EditorGUILayout.Space(6);

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(8);

            // Icon with colored border
            var iconRect = GUILayoutUtility.GetRect(iconSize + 4, iconSize + 4, GUILayout.Width(iconSize + 4));
            EditorGUI.DrawRect(iconRect, qualityColor);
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

            // Name and quality text
            EditorGUILayout.BeginVertical();
            GUILayout.Space(8);

            var nameStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 16,
                normal = { textColor = qualityColor },
                wordWrap = false
            };
            EditorGUILayout.LabelField(Selected.DisplayName ?? "(No Name)", nameStyle);

            var qualityStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                normal = { textColor = qualityColor }
            };
            EditorGUILayout.LabelField(Selected.Quality.ToString(), qualityStyle);

            if (Selected.ValidSlots != null && Selected.ValidSlots.Count > 0)
            {
                var slotNames = new List<string>();
                foreach (var slot in Selected.ValidSlots)
                    slotNames.Add(slot.ToString());
                EditorGUILayout.LabelField(string.Join(", ", slotNames), EditorStyles.miniLabel);
            }

            EditorGUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(6);
            EditorGUILayout.EndVertical();

            // Schedule tooltip for deferred drawing (on top of everything)
            if (outerRect.width > 1 && outerRect.Contains(Event.current.mousePosition))
            {
                pendingTooltip = true;
                pendingTooltipText = BuildItemTooltip();
                pendingTooltipAccentColor = qualityColor;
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

        private string BuildItemTooltip()
        {
            if (Selected == null) return string.Empty;

            var sb = new StringBuilder();
            Color qualityColor = GetQualityColor(Selected.Quality);
            string hexColor = ColorUtility.ToHtmlStringRGB(qualityColor);

            // Simulate ItemInstance access pattern
            // var instance = new ItemInstance(guid, itemId, modifications);
            // var baseItem = instance.BaseItem;

            sb.AppendLine($"<color=#{hexColor}><b>{Selected.DisplayName ?? "(No Name)"}</b></color>");
            sb.AppendLine($"<color=#{hexColor}>{Selected.Quality}</color>");
            sb.AppendLine();

            // Slot info
            if (Selected.ValidSlots != null && Selected.ValidSlots.Count > 0)
            {
                var slotNames = new List<string>();
                foreach (var slot in Selected.ValidSlots)
                    slotNames.Add(slot.ToString());
                sb.AppendLine(string.Join(", ", slotNames));
            }

            // Item type info
            if (Selected.ItemType != ItemType.None)
            {
                sb.AppendLine();
                if (Selected.ItemType == ItemType.Weapon && Selected.WeaponType != ItemWeaponType.None)
                {
                    sb.AppendLine($"<color=#FF8800>{Selected.WeaponType} Weapon</color>");
                    if (Selected.DamagePerSecond > 0 && Selected.SwingTimer > 0)
                    {
                        float minDamage = Selected.DamagePerSecond * 0.9f * Selected.SwingTimer;
                        float maxDamage = Selected.DamagePerSecond * 1.1f * Selected.SwingTimer;
                        sb.AppendLine($"Damage: {minDamage:F0} - {maxDamage:F0}");
                    }
                    if (Selected.SwingTimer > 0)
                        sb.AppendLine($"Speed (s): {Selected.SwingTimer:F2}");
                    if (Selected.IsTwoHanded)
                        sb.AppendLine("<color=#FF4444>Two-Handed</color>");
                }
                else if (Selected.ItemType == ItemType.Armor && Selected.ArmorWeight != ItemArmorWeightClass.Cosmetic)
                {
                    sb.AppendLine($"<color=#0099FF>{Selected.ArmorWeight} Armor</color>");
                }
            }

            // Stats
            if (Selected.Stats != null && Selected.Stats.Count > 0)
            {
                sb.AppendLine();
                foreach (var stat in Selected.Stats)
                {
                    if (stat.Stat != null)
                        sb.AppendLine($"<color=#00FF00>+{stat.Value:F0} {stat.Stat.DisplayName}</color>");
                }
            }

            // Description
            if (!string.IsNullOrEmpty(Selected.Description))
            {
                sb.AppendLine();
                sb.AppendLine($"<color=#FFD100>\"{Selected.Description}\"</color>");
            }

            // Binding info
            var def = Selected;
            if (def.UniqueFlag != ItemUniqueFlag.None)
                sb.AppendLine($"\n<color=#FF4444>{def.UniqueFlag}</color>");

            // Sell price
            if (def.CanSell)
                sb.AppendLine($"\nSell Price: {def.SellPrice}");

            // Item set
            if (!string.IsNullOrEmpty(def.ItemSetKey))
                sb.AppendLine($"\n<color=#00FFAA>Set: {def.ItemSetKey}</color>");

            return sb.ToString().TrimEnd();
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
            string[] options = family == -2 ? new[] { "None", "Melee", "Ranged", "Spell", "Mixed — select a family" }
                : new[] { "None", "Melee", "Ranged", "Spell" };
            int selected = family == -2 ? 4 : family + 1;
            EditorGUI.BeginChangeCheck();
            int next = EditorGUILayout.Popup("Attack Family", selected, options);
            if (EditorGUI.EndChangeCheck() && next != 4 && TrySetOffenceFamily(stats, library, family, next - 1))
                family = GetAuthoredFamily(stats);
            if (family < 0) return;

            var attack = GetUniqueStatDefinition(library, OFFENCE_FAMILIES[family].AttackID);
            var power = GetUniqueStatDefinition(library, OFFENCE_FAMILIES[family].PowerID);
            if (attack == null || power == null)
            {
                EditorGUILayout.HelpBox("Attack family definitions are missing or ambiguous.", MessageType.Error);
                return;
            }
            DrawStatValue(stats, attack, true);
            DrawStatValue(stats, power, true);
            float swing = serializedObject.FindProperty("_swingTimer").floatValue;
            float powerValue = GetStatTotal(stats, OFFENCE_FAMILIES[family].PowerID);
            if (swing > 0f && !float.IsNaN(swing) && !float.IsInfinity(swing))
            {
                EditorGUILayout.LabelField("Raw Swing Damage", (powerValue * swing / 3f).ToString("0.##", CultureInfo.InvariantCulture));
                EditorGUILayout.LabelField("Derived DPS", (powerValue / 3f).ToString("0.##", CultureInfo.InvariantCulture));
            }
            else
                EditorGUILayout.HelpBox("Swing interval must be positive and finite.", MessageType.Error);
        }

        private void DrawArmourStats(SerializedObject serializedObject, ActorStatDefinitionLibrary library)
        {
            var stats = serializedObject.FindProperty("_stats");
            var defence = GetUniqueStatDefinition(library, "defence");
            if (defence == null)
                EditorGUILayout.HelpBox("Defence stat definition is missing or ambiguous.", MessageType.Error);
            else
                DrawStatValue(stats, defence, false);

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
            DrawResistance(stats, library, selected.Count > 0 ? selected[0] : null, selected.Count > 1 ? selected[1] : null, "Resistance 1");
            selected = RESISTANCE_IDS.Where(id => HasStat(stats, id)).ToList();
            DrawResistance(stats, library, selected.Count > 1 ? selected[1] : null, selected.Count > 0 ? selected[0] : null, "Resistance 2");
        }

        private static void DrawResistance(SerializedProperty stats, ActorStatDefinitionLibrary library, string currentID, string otherID, string label)
        {
            var ids = new List<string> { null };
            var labels = new List<string> { "None" };
            foreach (string id in RESISTANCE_IDS)
            {
                if (id == otherID) continue;
                var definition = GetUniqueStatDefinition(library, id);
                if (definition == null && id != currentID)
                {
                    EditorGUILayout.HelpBox($"Resistance definition '{id}' is missing or ambiguous and cannot be selected.", MessageType.Error);
                    continue;
                }
                ids.Add(id);
                labels.Add(definition != null ? definition.DisplayName : $"{id} (unavailable)");
            }
            int selected = ids.IndexOf(currentID);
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
                }
            }
            if (currentID == null) return;
            var current = GetUniqueStatDefinition(library, currentID);
            if (current == null)
                EditorGUILayout.HelpBox($"Resistance definition '{currentID}' is missing or ambiguous; select None to remove it.", MessageType.Error);
            else
                DrawStatValue(stats, current, true);
        }

        private void DrawStatTemplatePanel(SerializedObject serializedObject)
        {
            var library = ItemStatTemplateLibrary.Instance;
            if (library == null)
            {
                EditorGUILayout.HelpBox("No ItemStatTemplateLibrary found. Create one via NinthAge/Editor/Item Stat Template Library.", MessageType.Info);
                return;
            }

            var templates = library.Templates;
            if (templates.Count == 0)
            {
                EditorGUILayout.HelpBox("No stat templates in the library. Add templates to the ItemStatTemplateLibrary asset.", MessageType.Info);
                return;
            }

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

        private void DrawStatPreview(SerializedObject serializedObject)
        {
            var statsProp = serializedObject.FindProperty("_stats");
            if (statsProp == null || statsProp.arraySize == 0)
                return;

            EditorGUILayout.LabelField("Stat Preview", EditorStyles.boldLabel);

            var bgRect = EditorGUILayout.BeginVertical();
            EditorGUI.DrawRect(bgRect, new Color(0f, 0f, 0f, 0.08f));

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < statsProp.arraySize; i++)
            {
                var element = statsProp.GetArrayElementAtIndex(i);
                var statDef = GetStatDefinition(element);
                if (statDef == null)
                {
                    EditorGUILayout.HelpBox($"Stat entry {i + 1} has a missing definition.", MessageType.Error);
                    continue;
                }
                if (!seen.Add(statDef.DefinitionID)) continue;
                float rawValue = GetStatTotal(statsProp, statDef.DefinitionID);

                EditorGUILayout.BeginHorizontal();

                // Column 1: Stat name
                EditorGUILayout.LabelField(statDef.DisplayName, GUILayout.Width(150));

                // Column 2: Raw value
                string value = rawValue.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);
                if (statDef.DefinitionID == "critical_damage") value += "%";
                EditorGUILayout.LabelField(value, GUILayout.Width(60));

                EditorGUILayout.EndHorizontal();

                if (i < statsProp.arraySize - 1)
                {
                    var sepRect = EditorGUILayout.GetControlRect(false, 1);
                    EditorGUI.DrawRect(sepRect, new Color(0.5f, 0.5f, 0.5f, 0.2f));
                }
            }

            EditorGUILayout.EndVertical();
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
