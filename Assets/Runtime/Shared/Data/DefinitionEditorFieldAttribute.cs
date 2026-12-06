using System;

namespace Game.Shared.Data
{
    /// <summary>
    /// Describes the layout and presentation of a definition field in a definition editor.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field, AllowMultiple = false, Inherited = false)]
    public sealed class DefinitionEditorFieldAttribute : Attribute
    {
        /// <summary>
        /// Initializes metadata describing where and how a definition field is presented.
        /// </summary>
        /// <param name="tab">The tab containing the field.</param>
        /// <param name="tabOrder">The ordering of the tab.</param>
        /// <param name="order">The ordering of the field within its tab and section.</param>
        public DefinitionEditorFieldAttribute(string tab, int tabOrder, int order)
        {
            Tab = tab;
            TabOrder = tabOrder;
            Order = order;
        }

        /// <summary>Gets the tab containing the field.</summary>
        public string Tab { get; }

        /// <summary>Gets the ordering of the tab.</summary>
        public int TabOrder { get; }

        /// <summary>Gets the ordering of the field within its tab and section.</summary>
        public int Order { get; }

        /// <summary>Gets or sets the section containing the field.</summary>
        public string Section { get; set; } = "";

        /// <summary>Gets or sets the ordering of the section.</summary>
        public int SectionOrder { get; set; }

        /// <summary>Gets or sets the label displayed for the field.</summary>
        public string Label { get; set; } = "";

        /// <summary>Gets or sets the tooltip displayed for the field.</summary>
        public string Tooltip { get; set; } = "";

        /// <summary>Gets or sets whether the field is read-only in the definition editor.</summary>
        public bool ReadOnly { get; set; }

        /// <summary>Gets or sets whether the field is hidden in the definition editor.</summary>
        public bool Hidden { get; set; }

        /// <summary>Gets or sets the stable field-renderer key.</summary>
        public string Renderer { get; set; } = "";

        /// <summary>Gets or sets the exact sibling field name controlling visibility.</summary>
        public string ShowWhenField { get; set; } = "";

        /// <summary>Gets or sets the exact values that make the field visible.</summary>
        public string[] ShowWhenValues { get; set; } = Array.Empty<string>();
    }
}
