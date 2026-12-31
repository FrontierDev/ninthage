using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Game.Editor.TreeStudio
{
    internal enum SceneLayout { Row, Groups }

    /// <summary>What a kind made to be looked at: things standing at the origin, and the meshes and materials they use.</summary>
    internal sealed class StudioModels
    {
        internal readonly List<GameObject> Things = new();
        internal readonly List<Object> Assets = new();   // not saved anywhere, so they go with the things
        internal Action Released;                        // runs when they are gone

        internal void Destroy()
        {
            foreach (var thing in Things)
                if (thing != null) Object.DestroyImmediate(thing);
            foreach (var asset in Assets)
                if (asset != null) Object.DestroyImmediate(asset);
            Things.Clear();
            Assets.Clear();
            Released?.Invoke();
            Released = null;
        }
    }

    /// <summary>Something the library can start from.</summary>
    internal sealed class StudioStarter
    {
        internal readonly string Name;
        internal readonly bool Invented;                  // exists only in this world
        internal readonly Action<ScriptableObject> Set;   // gives a new entry its values

        internal StudioStarter(string name, bool invented, Action<ScriptableObject> set)
        {
            Name = name;
            Invented = invented;
            Set = set;
        }
    }

    /// <summary>
    /// One kind of thing the studio makes, such as trees. The window has the library, the view and the buttons; a kind says what is
    /// in the library, builds the models and lays out the settings. To add a kind, write one of these and name it in the window's
    /// list.
    /// </summary>
    internal abstract class StudioKind
    {
        /// <summary>The heading in the library.</summary>
        internal abstract string Title { get; }

        /// <summary>What one of them is called, in small letters.</summary>
        internal abstract string One { get; }

        /// <summary>What one entry of the library is called, in small letters.</summary>
        internal abstract string Noun { get; }

        /// <summary>The heading over the biomes and zones.</summary>
        internal virtual string Where => "Where it grows";

        /// <summary>Whether the wind moves them.</summary>
        internal virtual bool Sways => true;

        /// <summary>Whether entries are saved as prefabs, which can stand in a scene. Those of other kinds are drawn by the game itself.</summary>
        internal virtual bool HasPrefabs => true;

        /// <summary>Whether entries can belong to zones as well as to biomes.</summary>
        internal virtual bool KnowsZones => true;

        /// <summary>What the line under the view says about their cost, or null for that of the models shown.</summary>
        internal virtual string Facts => null;

        /// <summary>What there is to say about the last time something was saved or deleted, although it worked, or null.</summary>
        internal string Remark { get; private protected set; }

        /// <summary>The tabs over the view: the forms every entry of this kind has.</summary>
        internal abstract IReadOnlyList<string> Forms { get; }

        /// <summary>The library's entries, by name.</summary>
        internal abstract IReadOnlyList<ScriptableObject> Items { get; }

        /// <summary>Reads the entries from the project again.</summary>
        internal abstract void Find();

        /// <summary>What entries can start from: first the known ones, then the invented ones.</summary>
        internal abstract IReadOnlyList<StudioStarter> Starters { get; }

        /// <summary>Makes an entry from a starter, and returns it.</summary>
        internal abstract ScriptableObject Add(StudioStarter starter);

        /// <summary>The names of the starters that the library has no entry of.</summary>
        internal abstract IReadOnlyList<string> NotAdded { get; }

        /// <summary>Makes an entry from every one of those.</summary>
        internal abstract void AddMissing();

        /// <summary>Makes an entry nobody planned, and returns it.</summary>
        internal abstract ScriptableObject Invent();

        /// <summary>Makes a new entry from one that exists, and returns it.</summary>
        internal abstract ScriptableObject Duplicate(ScriptableObject item);

        /// <summary>Gives an entry another name, with the prefabs it has saved. Says why it can't, or returns null.</summary>
        internal abstract string Rename(ScriptableObject item, string name);

        /// <summary>Moves an entry and the prefabs it has saved to the recycle bin. Says what is left, or returns null.</summary>
        internal abstract string Delete(ScriptableObject item);

        /// <summary>The colour that stands for an entry in the library.</summary>
        internal abstract Color Swatch(ScriptableObject item);

        /// <summary>The biomes and zones an entry belongs in.</summary>
        internal abstract StudioHomes Homes(ScriptableObject item);

        /// <summary>How many different models an entry has in a form.</summary>
        internal abstract int Count(ScriptableObject item, int form);

        /// <summary>Lays out the settings of one form of an entry.</summary>
        internal abstract void BuildSettings(VisualElement panel, ScriptableObject item, int form, StudioFields fields);

        /// <summary>Builds every model of one form of an entry, or says in <paramref name="problem"/> why it can't.</summary>
        internal abstract StudioModels BuildModels(ScriptableObject item, int form, out string problem);

        /// <summary>Gives models that are shown the entry's colours as they are now.</summary>
        internal abstract void Recolour(ScriptableObject item);

        /// <summary>Stands models on the ground of the open scene. Returns what went wrong, or null.</summary>
        internal abstract string ShowInScene(ScriptableObject item, SceneLayout layout, Vector3 spot);

        internal abstract void ClearScene();

        /// <summary>Whether an entry's prefabs are missing or older than its settings.</summary>
        internal abstract bool NeedsSaving(ScriptableObject item);

        /// <summary>Writes an entry's prefabs. Returns their folder, or null with what went wrong.</summary>
        internal abstract string Save(ScriptableObject item, out string problem);
    }
}
