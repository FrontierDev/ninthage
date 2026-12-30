using System;
using UnityEditor;
using UnityEngine.UIElements;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>
    /// One tab of a local terrain editor window: something laid onto the exported tiles, with its own saved document, panel and
    /// Scene view handles. To add one, derive from this and list it in the CreateTools of the Environment, Infrastructure or
    /// Gameplay editor window.
    /// </summary>
    internal abstract class LocalTerrainTool
    {
        /// <summary>Name on the tab.</summary>
        internal abstract string Title { get; }
        /// <summary>Whether the document has changes that are not saved.</summary>
        internal abstract bool Dirty { get; }

        /// <summary>Raised when Dirty may have changed.</summary>
        internal event Action StateChanged;

        /// <summary>Called when the window opens or scripts reload; loads the document.</summary>
        internal abstract void Enable();
        internal abstract void Disable();
        /// <summary>Builds the panel. Called once after Enable.</summary>
        internal abstract VisualElement Build();
        /// <summary>Called when the window gains focus: other editors may have changed what the tool shows.</summary>
        internal abstract void Focus();
        internal abstract void Update();
        /// <summary>Draws and handles the tool's Scene view handles. Only the open tab gets this.</summary>
        internal abstract void OnSceneGui(SceneView view);
        /// <summary>Called when another tab is opened.</summary>
        internal abstract void Leave();
        /// <summary>Saves the document; false when that failed.</summary>
        internal abstract bool Save();
        /// <summary>Loads the saved document again, dropping any changes.</summary>
        internal abstract void Reload();

        protected void RaiseStateChanged() => StateChanged?.Invoke();
    }
}
