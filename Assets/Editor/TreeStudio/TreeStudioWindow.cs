using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.UI;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Shapes the game's trees. The trees stand on the ground of the open scene while they are edited, and Save writes them as
    /// prefabs.
    /// </summary>
    internal sealed class TreeStudioWindow : EditorWindow
    {
        private const string TITLE = "Tree Studio";
        private const string SPECIES_FOLDER = "Assets/Editor/TreeStudio/Species";
        private const float MAX_HEIGHT = 60f;        // metres
        private const long REBUILD_DELAY_MS = 120;   // a dragged slider rebuilds the trees at most this often

        [SerializeField] private TreeSpecies _selected;
        [SerializeField] private bool _shown;
        [SerializeField] private TreePreviewLayout _layout;
        [SerializeField] private Vector3 _spot;

        private readonly TreePreview _preview = new();
        private readonly List<TreeSpecies> _all = new();
        private readonly List<Action> _syncs = new();
        private IVisualElementScheduledItem _rebuild;
        private Label _message;

        [MenuItem("Tools/Tree Studio")]
        private static void OpenWindow() => GetWindow<TreeStudioWindow>(TITLE);

        #region Lifecycle

        private void OnEnable()
        {
            minSize = new Vector2(340f, 400f);
            Undo.undoRedoPerformed += OnUndo;
        }

        // Also runs before scripts reload. CreateGUI then shows the preview again.
        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndo;
            _preview.Clear();
        }

        private void CreateGUI()
        {
            FindSpecies();
            Build();
            if (_shown && _selected != null) Rebuild();
        }

        private void OnUndo()
        {
            foreach (var sync in _syncs) sync();
            QueueRebuild();
        }

        #endregion

        #region Species

        private void FindSpecies()
        {
            _all.Clear();
            foreach (var guid in AssetDatabase.FindAssets($"t:{nameof(TreeSpecies)}"))
            {
                var species = AssetDatabase.LoadAssetAtPath<TreeSpecies>(AssetDatabase.GUIDToAssetPath(guid));
                if (species.Upgrade())
                {
                    EditorUtility.SetDirty(species);
                    AssetDatabase.SaveAssetIfDirty(species);
                }
                _all.Add(species);
            }
            _all.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            if (!_all.Contains(_selected)) _selected = _all.Count > 0 ? _all[0] : null;
        }

        private void AddStarters()
        {
            AddSpecies("Broadleaf", TreeArchetype.RoundBroadleaf);
            AddSpecies("Fir", TreeArchetype.TieredFir);
            AddSpecies("Pine", TreeArchetype.TallPine);
            AssetDatabase.SaveAssets();
            FindSpecies();
            Build();
        }

        private static TreeSpecies AddSpecies(string name, TreeArchetype type)
        {
            System.IO.Directory.CreateDirectory(SPECIES_FOLDER);
            AssetDatabase.Refresh();
            var species = CreateInstance<TreeSpecies>();
            species.SetType(type);
            AssetDatabase.CreateAsset(species, AssetDatabase.GenerateUniqueAssetPath($"{SPECIES_FOLDER}/{name}.asset"));
            return species;
        }

        // A copy of the selected species under a new name, to make a second kind from.
        private void Duplicate()
        {
            var copy = AddSpecies(_selected.name, _selected.Recipe.Archetype);
            var name = copy.name;
            EditorUtility.CopySerialized(_selected, copy);
            copy.name = name;
            copy.Recipe.Seed += 500;
            EditorUtility.SetDirty(copy);
            AssetDatabase.SaveAssets();
            FindSpecies();
            Select(copy);
        }

        private void Select(TreeSpecies species)
        {
            _selected = species;
            Build();
            if (_shown) Rebuild();
        }

        private void Edit(Action change)
        {
            Undo.RecordObject(_selected, "Edit Tree");
            change();
            EditorUtility.SetDirty(_selected);
        }

        #endregion

        #region Panel

        private void Build()
        {
            _syncs.Clear();
            rootVisualElement.Clear();
            if (_selected == null)
            {
                var card = LocalTerrainUI.Card();
                card.Add(LocalTerrainUI.Muted("There are no trees yet. This adds a round broadleaf, a tiered fir and a tall pine to start from."));
                card.Add(LocalTerrainUI.MainButton("Add the starter trees", $"Creates three species in {SPECIES_FOLDER}.", AddStarters));
                rootVisualElement.Add(card);
                return;
            }

            var bar = new Toolbar();
            bar.style.height = 26f;
            bar.style.flexShrink = 0f;
            foreach (var species in _all)
            {
                var tab = LocalTerrainUI.Tab(species.name, () => Select(species));
                LocalTerrainUI.MarkTab(tab, species == _selected);
                bar.Add(tab);
            }
            bar.Add(LocalTerrainUI.Spring());
            bar.Add(LocalTerrainUI.BarButton("Duplicate", "Makes a new species from the one that is open.", Duplicate));
            rootVisualElement.Add(bar);

            var panel = new ScrollView();
            panel.style.flexGrow = 1f;
            LocalTerrainUI.Pad(panel.contentContainer.style, 8f, 8f);
            rootVisualElement.Add(panel);
            BuildPreview(panel);
            BuildShape(panel);
            BuildVariety(panel);
            BuildColours(panel);
            BuildSave(panel);
        }

        private void BuildPreview(VisualElement panel)
        {
            var card = LocalTerrainUI.Card();
            card.Add(LocalTerrainUI.Heading("In the open scene"));
            card.Add(LocalTerrainUI.Muted("Trees stand round the middle of the Scene view, on your ground and in your light. They are not part of the scene and are not saved with it."));
            var row = LocalTerrainUI.Row(true);
            row.Add(LocalTerrainUI.MainButton("Show side by side", "Every tree of this species in a row.", () => ShowHere(TreePreviewLayout.Row)));
            row.Add(LocalTerrainUI.MainButton("Show groups", "Loose groups of all your species, with open ground between them.", () => ShowHere(TreePreviewLayout.Groups)));
            row.Add(LocalTerrainUI.Button("Clear", "Takes the trees away.", ClearPreview));
            card.Add(row);
            _message = LocalTerrainUI.Muted("");
            _message.style.color = LocalTerrainUI.WarningColour;
            LocalTerrainUI.Show(_message, false);
            card.Add(_message);
            panel.Add(card);
        }

        private void BuildShape(VisualElement panel)
        {
            var section = LocalTerrainUI.Section("Shape");
            var type = _selected.Recipe.Archetype;
            var normal = TreeRecipe.Preset(type, 0);
            _syncs.Add(LocalTerrainUI.Slider(section, "Whole tree", "Makes the whole tree bigger or smaller in the same proportions. The number is its height in metres; the player is 2 m tall.", 4f, MAX_HEIGHT, normal.Height, () => _selected.Recipe.Height, value =>
            {
                Edit(() => _selected.Recipe.Resize(Mathf.Max(1f, value) / _selected.Recipe.Height));
                foreach (var sync in _syncs) sync();
                QueueRebuild();
            }));
            Shape(section, "Height", "Metres from the ground to the top. Stretches the tree without widening it.", 4f, MAX_HEIGHT, normal.Height, r => r.Height, (r, v) => r.Height = v);
            Shape(section, "Crown radius", "Metres from the trunk to the widest part of the crown.", 1f, 20f, normal.CrownRadius, r => r.CrownRadius, (r, v) => r.CrownRadius = v);
            Shape(section, "Trunk radius", "Metres, above the roots.", 0.1f, 4f, normal.TrunkRadius, r => r.TrunkRadius, (r, v) => r.TrunkRadius = v);
            Shape(section, "Roots", "How many main roots leave the trunk. Each one forks once or twice.", 0f, 12f, normal.RootCount, r => r.RootCount, (r, v) => r.RootCount = Mathf.RoundToInt(v));
            Shape(section, "Root reach", "How far the longest roots run, in trunk radii.", 2f, 10f, normal.RootReach, r => r.RootReach, (r, v) => r.RootReach = v);
            Shape(section, "Bare trunk", "Share of the height below the crown. Raise it to see under the tree, lower it to block sight.", 0.02f, 0.7f, normal.TrunkFraction, r => r.TrunkFraction, (r, v) => r.TrunkFraction = v);
            if (type != TreeArchetype.TieredFir)
                Shape(section, "Clump size", "Metres, the radius of one mass of leaves.", 0.6f, 5f, normal.ClumpSize, r => r.ClumpSize, (r, v) => r.ClumpSize = v);
            Shape(section, "Density", "How many masses of leaves or boughs there are.", 0.5f, 1.5f, normal.Density, r => r.Density, (r, v) => r.Density = v);
            panel.Add(section);
        }

        private void Shape(VisualElement parent, string label, string tooltip, float from, float to, float normal, Func<TreeRecipe, float> get, Action<TreeRecipe, float> set) =>
            _syncs.Add(LocalTerrainUI.Slider(parent, label, tooltip, from, to, normal, () => get(_selected.Recipe), value =>
            {
                Edit(() => set(_selected.Recipe, value));
                foreach (var sync in _syncs) sync();
                QueueRebuild();
            }));

        private void BuildVariety(VisualElement panel)
        {
            var section = LocalTerrainUI.Section("Variety");
            var count = new SliderInt("Trees", 1, 8) { showInputField = true, tooltip = "How many different trees this species has. Each one costs memory; turn and size add more variety for free." };
            count.style.marginLeft = 0f;
            count.RegisterValueChangedCallback(changed =>
            {
                Edit(() => _selected.Variants = Mathf.Clamp(changed.newValue, 1, 8));
                QueueRebuild();
            });
            section.Add(count);
            void SyncCount() => count.SetValueWithoutNotify(_selected.Variants);
            SyncCount();
            _syncs.Add(SyncCount);
            _syncs.Add(LocalTerrainUI.Slider(section, "Difference", "How far the trees differ in height, spread and bare trunk.", 0f, 1.5f, 1f, () => _selected.Variety, value =>
            {
                Edit(() => _selected.Variety = value);
                QueueRebuild();
            }));
            section.Add(LocalTerrainUI.Button("Grow others", "Same shape settings, different trees.", () =>
            {
                Edit(() => _selected.Recipe.Seed += 1);
                QueueRebuild();
            }));
            panel.Add(section);
        }

        private void BuildColours(VisualElement panel)
        {
            var section = LocalTerrainUI.Section("Colours and wind");
            Colour(section, "Deep shade", () => _selected.LeafDark, c => _selected.LeafDark = c);
            Colour(section, "Middle", () => _selected.LeafMid, c => _selected.LeafMid = c);
            Colour(section, "Light", () => _selected.LeafLight, c => _selected.LeafLight = c);
            Colour(section, "Sunlit tips", () => _selected.LeafTip, c => _selected.LeafTip = c);
            Colour(section, "Bark cracks", () => _selected.BarkDark, c => _selected.BarkDark = c);
            Colour(section, "Bark", () => _selected.BarkLight, c => _selected.BarkLight = c);
            section.Add(LocalTerrainUI.Button("Reset colours", "Back to the starting colours of this type.", () =>
            {
                Edit(() => _selected.SetColours(_selected.Recipe.Archetype));
                foreach (var sync in _syncs) sync();
                _preview.Recolour(_selected);
            }));
            _syncs.Add(LocalTerrainUI.Slider(section, "Wind", "How strongly the trees sway. Turn on Always Refresh in the Scene view to see it move.", 0f, 1f, 0.35f, () => _selected.Wind, value =>
            {
                Edit(() => _selected.Wind = value);
                _preview.Recolour(_selected);
            }));
            panel.Add(section);
        }

        private void Colour(VisualElement parent, string label, Func<Color> get, Action<Color> set)
        {
            var field = new ColorField(label) { showAlpha = false };
            field.style.marginLeft = 0f;
            field.RegisterValueChangedCallback(changed =>
            {
                Edit(() => set(changed.newValue));
                _preview.Recolour(_selected);
            });
            parent.Add(field);
            void Sync() => field.SetValueWithoutNotify(get());
            Sync();
            _syncs.Add(Sync);
        }

        private void BuildSave(VisualElement panel)
        {
            var section = LocalTerrainUI.Section("Prefabs");
            section.Add(LocalTerrainUI.Muted($"Written to {TreeBaker.FOLDER}/{_selected.name}. Saving again updates the same prefabs, and every tree already placed from them."));
            section.Add(LocalTerrainUI.MainButton("Save prefabs", "Saves every tree of this species with its distance levels, shadow mesh and trunk collider.", () =>
            {
                var folder = TreeBaker.Save(_selected);
                if (folder == null)
                {
                    Say(TreePreview.SHADERS_MISSING);
                    return;
                }
                if (_shown) Rebuild();
                EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(folder));
            }));
            panel.Add(section);
        }

        #endregion

        #region Preview

        private void ShowHere(TreePreviewLayout layout)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null)
            {
                Say("Open a Scene view first.");
                return;
            }
            _spot = view.pivot;
            _layout = layout;
            _shown = true;
            Rebuild();
        }

        private void ClearPreview()
        {
            _shown = false;
            _preview.Clear();
        }

        private void QueueRebuild()
        {
            if (!_shown || _selected == null) return;
            _rebuild?.Pause();
            _rebuild = rootVisualElement.schedule.Execute(Rebuild).StartingIn(REBUILD_DELAY_MS);
        }

        private void Rebuild() => Say(_preview.Show(_selected, _all, _layout, _spot));

        private void Say(string text)
        {
            _message.text = text ?? "";
            LocalTerrainUI.Show(_message, !string.IsNullOrEmpty(text));
        }

        #endregion
    }
}
