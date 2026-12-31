using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Editor.WorldEditorV2.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Random = UnityEngine.Random;

namespace Game.Editor.TreeStudio
{
    /// <summary>A kind whose entries are assets of their own: finding, adding, copying, inventing and saving them.</summary>
    internal abstract class LibraryKind<T> : StudioKind where T : StudioEntry
    {
        private const string SPECIES_FOLDER = "Assets/Editor/TreeStudio/Species";
        private const int COPY_SEED_STEP = 500;
        private const int MOST_VARIANTS = 8;

        private readonly List<T> _species = new();

        internal override string Noun => "species";
        internal sealed override IReadOnlyList<ScriptableObject> Items => _species;
        protected IReadOnlyList<T> All => _species;

        /// <summary>The prefab folders of the entries are in here. Null for a kind without prefabs.</summary>
        protected abstract string PrefabFolder { get; }

        /// <summary>What to say when a model can't be made.</summary>
        protected abstract string Missing { get; }

        protected abstract string Save(T species);

        /// <summary>Whether there is anything saved for a species, up to date or not.</summary>
        protected virtual bool IsWritten(T species) => AssetDatabase.IsValidFolder($"{PrefabFolder}/{species.name}");

        /// <summary>Runs after an entry was deleted.</summary>
        protected virtual void Removed()
        {
        }

        /// <summary>A name for an entry nobody planned.</summary>
        protected virtual string NewName(int seed) => WildGrowth.Name(seed);

        /// <summary>Brings an entry saved by an older version up to date. Returns whether it changed anything.</summary>
        protected virtual bool Upgrade(T species) => false;

        #region Library

        internal sealed override void Find()
        {
            _species.Clear();
            foreach (var guid in AssetDatabase.FindAssets($"t:{typeof(T).Name}"))
            {
                var species = AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid));
                if (Upgrade(species) | species.Settle() | species.RepairHomes())
                {
                    EditorUtility.SetDirty(species);
                    AssetDatabase.SaveAssetIfDirty(species);
                }
                _species.Add(species);
            }
            _species.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        }

        internal sealed override ScriptableObject Duplicate(ScriptableObject item)
        {
            var copy = Add(item.name);
            var name = copy.name;
            EditorUtility.CopySerialized(item, copy);
            copy.name = name;
            copy.Reseed(COPY_SEED_STEP);
            copy.ForgetPrefabs();
            EditorUtility.SetDirty(copy);
            AssetDatabase.SaveAssets();
            Find();
            return copy;
        }

        internal sealed override string Rename(ScriptableObject item, string name)
        {
            var old = item.name;
            var problem = AssetDatabase.RenameAsset(AssetDatabase.GetAssetPath(item), name);
            if (problem.Length > 0) return problem;
            var folder = $"{PrefabFolder}/{old}";
            if (HasPrefabs && AssetDatabase.IsValidFolder(folder))
            {
                var pattern = $"_{Regex.Escape(old)}(?=_|$)";
                foreach (var guid in AssetDatabase.FindAssets("", new[] { folder }))
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    var file = Path.GetFileNameWithoutExtension(path);
                    var renamed = Regex.Replace(file, pattern, $"_{name}");
                    if (renamed == file) continue;
                    problem = AssetDatabase.RenameAsset(path, renamed);
                    if (problem.Length > 0) return problem;
                }
                problem = AssetDatabase.RenameAsset(folder, name);
                if (problem.Length > 0) return problem;
            }
            Find();
            return null;
        }

        internal sealed override ScriptableObject Add(StudioStarter starter)
        {
            var species = Start(starter);
            AssetDatabase.SaveAssets();
            Find();
            return species;
        }

        internal sealed override string Delete(ScriptableObject item)
        {
            var paths = new List<string> { AssetDatabase.GetAssetPath(item) };
            var folder = $"{PrefabFolder}/{item.name}";
            if (HasPrefabs && AssetDatabase.IsValidFolder(folder)) paths.Add(folder);
            var left = new List<string>();
            AssetDatabase.MoveAssetsToTrash(paths.ToArray(), left);
            Find();
            Removed();
            return left.Count == 0 ? null : $"Unity could not delete {string.Join(" and ", left)}.";
        }

        internal sealed override IReadOnlyList<string> NotAdded
        {
            get
            {
                var names = new List<string>();
                foreach (var starter in Starters)
                    if (!_species.Exists(species => species.name == starter.Name)) names.Add(starter.Name);
                return names;
            }
        }

        internal sealed override void AddMissing()
        {
            var names = NotAdded;
            foreach (var starter in Starters)
                if (names.Contains(starter.Name)) Start(starter);
            AssetDatabase.SaveAssets();
            Find();
        }

        internal sealed override ScriptableObject Invent()
        {
            var seed = Random.Range(1, 1000000);
            var species = Add(NewName(seed));
            species.Reseed(seed);
            species.Invent();
            species.Settle(false);
            EditorUtility.SetDirty(species);
            AssetDatabase.SaveAssets();
            Find();
            return species;
        }

        private static T Start(StudioStarter starter)
        {
            var species = Add(starter.Name);
            starter.Set(species);
            species.UseUsualHomes();
            EditorUtility.SetDirty(species);
            return species;
        }

        /// <summary>Something a species can start from. <paramref name="set"/> gives a new one its values.</summary>
        protected static StudioStarter Starter(string name, bool invented, Action<T> set) => new(name, invented, item => set((T)item));

        /// <summary>Makes a new species asset, still empty.</summary>
        private static T Add(string name)
        {
            Directory.CreateDirectory(SPECIES_FOLDER);
            AssetDatabase.Refresh();
            var species = ScriptableObject.CreateInstance<T>();
            species.Begin();   // before the asset exists: a library scan it sets off must not settle it while its type is still the default
            AssetDatabase.CreateAsset(species, AssetDatabase.GenerateUniqueAssetPath($"{SPECIES_FOLDER}/{name}.asset"));
            return species;
        }

        internal sealed override Color Swatch(ScriptableObject item) => ((T)item).Swatch;

        internal sealed override StudioHomes Homes(ScriptableObject item) => ((T)item).Homes;

        /// <summary>The species that share a biome or a zone with one, itself included.</summary>
        protected IReadOnlyList<T> Neighbours(T species) => _species.FindAll(other => other == species || other.Homes.Shares(species.Homes));

        internal override int Count(ScriptableObject item, int form) => ((T)item).Variants;

        internal sealed override bool NeedsSaving(ScriptableObject item) => ((T)item).NeedsSaving || !IsWritten((T)item);

        internal sealed override string Save(ScriptableObject item, out string problem)
        {
            Remark = null;
            var folder = Save((T)item);
            problem = folder == null ? Missing : Remark;
            return folder;
        }

        #endregion

        #region Settings

        protected static void BuildVariety(VisualElement panel, T species, StudioFields fields, string label, string countTip, string differenceTip)
        {
            var section = LocalTerrainUI.Section("Variety");
            fields.Count(section, label, countTip, 1, MOST_VARIANTS, () => species.Variants, value => species.Variants = value);
            fields.Shape(section, "Difference", differenceTip, 0f, 1.5f, 1f, () => species.Variety, value => species.Variety = value);
            section.Add(LocalTerrainUI.Button("Grow others", "Same settings, but different ones.", () => fields.ChangeShape(() => species.Reseed(1))));
            panel.Add(section);
        }

        protected static Label Note(string text)
        {
            var note = LocalTerrainUI.Muted(text);
            note.style.marginTop = 4f;
            return note;
        }

        #endregion
    }
}
