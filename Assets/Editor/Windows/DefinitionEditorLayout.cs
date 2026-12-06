using Game.Shared.Data;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.Windows
{
    /// <summary>
    /// Describes the validated top-level serialized fields for a definition editor.
    /// </summary>
    internal sealed class DefinitionEditorLayout
    {
        internal const string UNCATEGORISED_TAB = "Uncategorised";

        private readonly IReadOnlyList<Field> _fields;
        private readonly IReadOnlyList<string> _errors;

        private DefinitionEditorLayout(List<Field> fields, List<string> errors)
        {
            _fields = fields.AsReadOnly();
            _errors = errors.AsReadOnly();
        }

        /// <summary>Gets the drawable fields in deterministic tab, section, and field order.</summary>
        internal IReadOnlyList<Field> Fields => _fields;

        /// <summary>Gets metadata errors that cannot be associated with a drawable field.</summary>
        internal IReadOnlyList<string> Errors => _errors;

        /// <summary>
        /// Builds the field schema from Unity's visible serialized properties and their declarations.
        /// </summary>
        /// <param name="serializedObject">The selected definition's serialized object.</param>
        /// <returns>The immutable layout schema.</returns>
        internal static DefinitionEditorLayout Build(SerializedObject serializedObject)
        {
            if (serializedObject == null)
                throw new ArgumentNullException(nameof(serializedObject));

            UnityEngine.Object target = serializedObject.targetObject;
            if (target == null)
                throw new ArgumentException("The serialized object has no target definition.", nameof(serializedObject));

            Type targetType = target.GetType();
            if (!typeof(DataDefinition).IsAssignableFrom(targetType))
                throw new ArgumentException($"The serialized target type '{targetType.FullName}' is not a data definition.", nameof(serializedObject));

            var errors = new List<string>();
            var drafts = new List<FieldDraft>();
            var visibleFields = new HashSet<FieldInfo>();
            SerializedProperty iterator = serializedObject.GetIterator();
            bool enterChildren = true;

            while (iterator.NextVisible(enterChildren))
            {
                enterChildren = false;
                if (iterator.depth != 0 || iterator.name == "m_Script")
                    continue;

                string propertyPath = iterator.propertyPath;
                List<FieldInfo> matches = GetInstanceFieldMatches(targetType, iterator.name);
                if (matches.Count == 0)
                    continue;

                if (matches.Count > 1)
                {
                    errors.Add(FormatError(targetType, propertyPath, "multiple instance fields resolve to this serialized path"));
                    continue;
                }

                FieldInfo fieldInfo = matches[0];
                visibleFields.Add(fieldInfo);
                DefinitionEditorFieldAttribute[] attributes = GetMetadata(fieldInfo);
                if (attributes.Length == 0)
                    drafts.Add(new FieldDraft(propertyPath, null));
                else if (attributes.Length > 1)
                    errors.Add(FormatError(targetType, propertyPath, "more than one DefinitionEditorFieldAttribute is declared"));
                else if (!IsHidden(fieldInfo, attributes[0]))
                    drafts.Add(new FieldDraft(propertyPath, attributes[0]));
            }

            foreach (FieldInfo fieldInfo in GetDeclaredFields(targetType, includeStatic: true))
            {
                if (visibleFields.Contains(fieldInfo))
                    continue;

                DefinitionEditorFieldAttribute[] attributes = GetMetadata(fieldInfo);
                if (attributes.Length == 0)
                    continue;

                if (attributes.Length > 1)
                {
                    errors.Add(FormatError(targetType, fieldInfo.Name, "more than one DefinitionEditorFieldAttribute is declared"));
                    continue;
                }

                if (!IsHidden(fieldInfo, attributes[0]))
                    errors.Add(FormatError(targetType, fieldInfo.Name, "annotated field is not a visible top-level Unity serialized property"));
            }

            ValidateMetadata(targetType, serializedObject, drafts);
            ValidateOrdering(drafts);
            foreach (FieldDraft draft in drafts.Where(draft => !draft.CanAssign))
                errors.Add(FormatFieldError(targetType, draft));

            var fields = drafts
                .Where(draft => draft.CanAssign)
                .Select(draft => new Field(draft.PropertyPath, draft.Metadata, FormatFieldError(targetType, draft)))
                .OrderBy(field => GetTabOrder(field))
                .ThenBy(field => GetTabName(field), StringComparer.Ordinal)
                .ThenBy(field => GetSectionOrder(field))
                .ThenBy(field => GetSectionName(field), StringComparer.Ordinal)
                .ThenBy(field => field.Metadata == null ? int.MaxValue : field.Metadata.Order)
                .ThenBy(field => field.PropertyPath, StringComparer.Ordinal)
                .ToList();

            return new DefinitionEditorLayout(fields, errors);
        }

        /// <summary>
        /// Evaluates a field's visibility condition using the current serialized sibling value.
        /// </summary>
        /// <param name="field">The field whose condition is evaluated.</param>
        /// <param name="serializedObject">The current selected target's serialized object.</param>
        /// <param name="visible">Whether the field's condition currently matches.</param>
        /// <param name="error">A diagnostic when the serialized condition cannot be evaluated.</param>
        /// <returns>Whether the condition was evaluated successfully.</returns>
        internal static bool TryEvaluateCondition(Field field, SerializedObject serializedObject, out bool visible, out string error)
        {
            visible = true;
            error = "";
            DefinitionEditorFieldAttribute metadata = field.Metadata;
            if (metadata == null || string.IsNullOrEmpty(metadata.ShowWhenField))
                return true;

            SerializedProperty controller = serializedObject.FindProperty(metadata.ShowWhenField);
            if (controller == null)
            {
                error = FormatError(serializedObject.targetObject.GetType(), field.PropertyPath,
                    $"visibility controller '{metadata.ShowWhenField}' is missing from the serialized object");
                return false;
            }

            if (controller.propertyType == SerializedPropertyType.Boolean)
            {
                string value = controller.boolValue ? "true" : "false";
                visible = metadata.ShowWhenValues.Contains(value, StringComparer.Ordinal);
                return true;
            }

            if (controller.propertyType == SerializedPropertyType.Enum)
            {
                string[] enumNames = controller.enumNames;
                int enumIndex = controller.enumValueIndex;
                if (enumIndex < 0 || enumIndex >= enumNames.Length)
                {
                    error = FormatError(serializedObject.targetObject.GetType(), field.PropertyPath,
                        $"visibility controller '{metadata.ShowWhenField}' has invalid enum index {enumIndex}");
                    return false;
                }

                visible = metadata.ShowWhenValues.Contains(enumNames[enumIndex], StringComparer.Ordinal);
                return true;
            }

            error = FormatError(serializedObject.targetObject.GetType(), field.PropertyPath,
                $"visibility controller '{metadata.ShowWhenField}' is no longer a bool or enum serialized property");
            return false;
        }

        /// <summary>Describes a serialized property without retaining Unity's repaint-bound property object.</summary>
        internal sealed class Field
        {
            internal Field(string propertyPath, DefinitionEditorFieldAttribute metadata, string error)
            {
                PropertyPath = propertyPath;
                Metadata = metadata;
                Error = error;
            }

            /// <summary>Gets the serialized property path resolved for each draw.</summary>
            internal string PropertyPath { get; }

            /// <summary>Gets the field metadata, or null when the field is uncategorised.</summary>
            internal DefinitionEditorFieldAttribute Metadata { get; }

            /// <summary>Gets the field-specific metadata error, or an empty string when valid.</summary>
            internal string Error { get; }
        }

        private sealed class FieldDraft
        {
            internal FieldDraft(string propertyPath, DefinitionEditorFieldAttribute metadata)
            {
                PropertyPath = propertyPath;
                Metadata = metadata;
            }

            internal string PropertyPath { get; }
            internal DefinitionEditorFieldAttribute Metadata { get; }
            internal List<string> Errors { get; } = new();
            internal bool CanAssign { get; set; } = true;
        }

        private static void ValidateMetadata(Type targetType, SerializedObject serializedObject, List<FieldDraft> drafts)
        {
            foreach (FieldDraft draft in drafts)
            {
                DefinitionEditorFieldAttribute metadata = draft.Metadata;
                if (metadata == null)
                    continue;

                if (string.IsNullOrWhiteSpace(metadata.Tab))
                    AddError(draft, "Tab must be nonblank", canAssign: false);
                else if (metadata.Tab == UNCATEGORISED_TAB)
                    AddError(draft, $"Tab name '{UNCATEGORISED_TAB}' is reserved", canAssign: false);

                if (metadata.TabOrder < 0 || metadata.TabOrder == int.MaxValue)
                    AddError(draft, "TabOrder must be at least zero and less than int.MaxValue", canAssign: false);
                if (metadata.SectionOrder < 0)
                    AddError(draft, "SectionOrder must be nonnegative", canAssign: false);
                if (metadata.Order < 0)
                    AddError(draft, "Order must be nonnegative", canAssign: false);

                ValidateOptionalString(draft, metadata.Section, nameof(metadata.Section), canAssign: false);
                ValidateOptionalString(draft, metadata.Label, nameof(metadata.Label));
                ValidateOptionalString(draft, metadata.Tooltip, nameof(metadata.Tooltip));
                ValidateOptionalString(draft, metadata.Renderer, nameof(metadata.Renderer));
                ValidateOptionalString(draft, metadata.ShowWhenField, nameof(metadata.ShowWhenField));

                string[] values = metadata.ShowWhenValues;
                if (values == null)
                {
                    AddError(draft, "ShowWhenValues cannot be null");
                    continue;
                }

                if (values.Any(string.IsNullOrWhiteSpace))
                    AddError(draft, "ShowWhenValues cannot contain empty or whitespace-only entries");

                bool hasController = !string.IsNullOrEmpty(metadata.ShowWhenField);
                bool hasValues = values.Length > 0;
                if (hasController != hasValues)
                {
                    AddError(draft, "ShowWhenField and ShowWhenValues must both be supplied or both be absent");
                    continue;
                }

                if (!hasController)
                    continue;

                ValidateVisibilityController(targetType, serializedObject, draft, values);
            }

        }

        private static void ValidateVisibilityController(Type targetType, SerializedObject serializedObject, FieldDraft draft, string[] values)
        {
            DefinitionEditorFieldAttribute metadata = draft.Metadata;
            if (string.Equals(metadata.ShowWhenField, draft.PropertyPath, StringComparison.Ordinal))
            {
                AddError(draft, "ShowWhenField cannot refer to the field itself");
                return;
            }

            List<FieldInfo> controllers = GetInstanceFieldMatches(targetType, metadata.ShowWhenField);
            if (controllers.Count != 1)
            {
                AddError(draft, $"visibility controller '{metadata.ShowWhenField}' must resolve to one sibling field");
                return;
            }

            SerializedProperty controller = serializedObject.FindProperty(metadata.ShowWhenField);
            if (controller == null)
            {
                AddError(draft, $"visibility controller '{metadata.ShowWhenField}' is not a visible or hidden serialized sibling");
                return;
            }

            Type controllerType = controllers[0].FieldType;
            if (controller.propertyType == SerializedPropertyType.Boolean && controllerType == typeof(bool))
            {
                if (values.Any(value => value != "true" && value != "false"))
                    AddError(draft, $"visibility controller '{metadata.ShowWhenField}' accepts only lowercase 'true' or 'false'");
                return;
            }

            if (controller.propertyType == SerializedPropertyType.Enum && controllerType.IsEnum)
            {
                string[] enumNames = controller.enumNames;
                foreach (string value in values)
                {
                    if (!enumNames.Contains(value, StringComparer.Ordinal))
                        AddError(draft, $"'{value}' is not an exact enum member name for visibility controller '{metadata.ShowWhenField}'");
                }
                return;
            }

            AddError(draft, $"visibility controller '{metadata.ShowWhenField}' must be a serialized bool or enum field");
        }

        private static void ValidateOrdering(List<FieldDraft> drafts)
        {
            foreach (IGrouping<string, FieldDraft> tab in drafts
                .Where(draft => draft.Metadata != null && draft.CanAssign)
                .GroupBy(draft => draft.Metadata.Tab, StringComparer.Ordinal))
            {
                if (tab.Select(draft => draft.Metadata.TabOrder).Distinct().Count() > 1)
                {
                    foreach (FieldDraft draft in tab)
                        AddError(draft, $"tab '{tab.Key}' uses inconsistent TabOrder values");
                }

                foreach (IGrouping<string, FieldDraft> section in tab.GroupBy(draft => draft.Metadata.Section, StringComparer.Ordinal))
                {
                    if (section.Select(draft => draft.Metadata.SectionOrder).Distinct().Count() > 1)
                    {
                        foreach (FieldDraft draft in section)
                            AddError(draft, $"section '{section.Key}' in tab '{tab.Key}' uses inconsistent SectionOrder values");
                    }
                }
            }
        }

        private static void ValidateOptionalString(FieldDraft draft, string value, string name, bool canAssign = true)
        {
            if (value == null)
            {
                AddError(draft, $"{name} cannot be null", canAssign);
                return;
            }

            if (value.Length > 0 && string.IsNullOrWhiteSpace(value))
                AddError(draft, $"{name} cannot contain only whitespace", canAssign);
        }

        private static string FormatFieldError(Type targetType, FieldDraft draft)
        {
            if (draft.Errors.Count == 0)
                return "";

            return FormatError(targetType, draft.PropertyPath, string.Join("; ", draft.Errors));
        }

        private static void AddError(FieldDraft draft, string reason, bool canAssign = true)
        {
            draft.Errors.Add(reason);
            if (!canAssign)
                draft.CanAssign = false;
        }

        private static FieldInfo[] GetDeclaredFields(Type targetType, bool includeStatic)
        {
            BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            flags |= includeStatic ? BindingFlags.Instance | BindingFlags.Static : BindingFlags.Instance;

            var fields = new List<FieldInfo>();
            for (Type currentType = targetType; currentType != null; currentType = currentType.BaseType)
            {
                fields.AddRange(currentType.GetFields(flags));
                if (currentType == typeof(DataDefinition))
                    break;
            }

            return fields.ToArray();
        }

        private static List<FieldInfo> GetInstanceFieldMatches(Type targetType, string fieldName)
        {
            const BindingFlags FLAGS = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var matches = new List<FieldInfo>();
            for (Type currentType = targetType; currentType != null; currentType = currentType.BaseType)
            {
                FieldInfo fieldInfo = currentType.GetField(fieldName, FLAGS);
                if (fieldInfo != null)
                    matches.Add(fieldInfo);
                if (currentType == typeof(DataDefinition))
                    break;
            }

            return matches;
        }

        private static DefinitionEditorFieldAttribute[] GetMetadata(FieldInfo fieldInfo) =>
            fieldInfo.GetCustomAttributes(typeof(DefinitionEditorFieldAttribute), inherit: false)
                .Cast<DefinitionEditorFieldAttribute>()
                .ToArray();

        private static bool IsHidden(FieldInfo fieldInfo, DefinitionEditorFieldAttribute metadata) =>
            metadata.Hidden || fieldInfo.IsDefined(typeof(HideInInspector), inherit: false);

        private static string FormatError(Type targetType, string propertyPath, string reason) =>
            $"{targetType.Name}.{propertyPath}: {reason}";

        private static int GetTabOrder(Field field) => field.Metadata == null ? int.MaxValue : field.Metadata.TabOrder;
        private static string GetTabName(Field field) => field.Metadata == null ? UNCATEGORISED_TAB : field.Metadata.Tab;
        private static int GetSectionOrder(Field field) => field.Metadata == null ? int.MaxValue : field.Metadata.SectionOrder;
        private static string GetSectionName(Field field) => field.Metadata == null ? "" : field.Metadata.Section ?? "";
    }
}
