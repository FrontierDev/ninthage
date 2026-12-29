using Game.Editor.WorldEditorV2.Data;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.UI
{
    /// <summary>What the Cave Studio is editing, kept in an object of its own so the Editor's Undo can record and restore it.</summary>
    internal sealed class CaveStudioState : ScriptableObject
    {
        public CaveDocument Document = new();
        /// <summary>Index of the open cave in Document.Caves, or -1.</summary>
        public int Cave = -1;
        /// <summary>The open cave's selected chamber, or -1.</summary>
        public int Chamber = -1;
        /// <summary>The selected passage, or -1.</summary>
        public int Passage = -1;
        /// <summary>The selected section of that passage, or -1.</summary>
        public int Section = -1;
    }
}
