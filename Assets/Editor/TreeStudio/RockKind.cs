using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>Boulders and rock formations, from stones at a player's feet to crags that tower over the trees.</summary>
    internal sealed class RockKind : LibraryKind<RockSpecies>
    {
        private const string SHADER_MISSING = "A shader is missing. Rock.shader and RockSurface.hlsl have to be in the project.";
        private const float LEAST_WIDTH = 0.3f, MOST_WIDTH = 20f;   // metres, of the medium size
        private static readonly string[] FORMS = { "Small", "Medium", "Large" };              // by RockSize
        private static readonly string[] SURFACES = { "Weathered", "Layered", "Cracked" };    // by RockSurface
        private static readonly List<StudioStarter> STARTERS = new();

        private delegate void Setter(ref RockRecipe recipe, float value);

        private readonly RockPreview _scene = new();
        private Material _shown;             // on the models built last
        private int _face, _ground = -1;     // what the view shows them in: palette ids, -1 = not chosen yet

        static RockKind()
        {
            foreach (RockType type in Enum.GetValues(typeof(RockType)))
                STARTERS.Add(new StudioStarter(type.ToString(), RockPresets.IsInvented(type), item => ((RockSpecies)item).SetType(type)));
        }

        internal override string Title => "Boulders";
        internal override string One => "boulder";
        internal override string Noun => "boulders";
        internal override string Where => "Where it lies";
        internal override bool Sways => false;
        internal override IReadOnlyList<string> Forms => FORMS;
        internal override IReadOnlyList<StudioStarter> Starters => STARTERS;
        protected override string PrefabFolder => TreeBaker.ROCK_FOLDER;
        protected override string Missing => SHADER_MISSING;

        protected override string Save(RockSpecies species) => TreeBaker.Save(species);

        #region Models

        internal override StudioModels BuildModels(ScriptableObject item, int form, out string problem)
        {
            var species = (RockSpecies)item;
            problem = TerrainFaces.Hold() ? null : TerrainFaces.MISSING;
            if (problem != null) return null;
            var models = new StudioModels { Released = TerrainFaces.Release };
            _shown = TreeBaker.NewRockMaterial(species);
            if (_shown == null)
            {
                models.Destroy();
                problem = Missing;
                return null;
            }
            TreeBaker.Wear(_shown, _face, _ground);
            models.Assets.Add(_shown);
            var rocks = new List<(RockRecipe, RockSize)>();
            for (var i = 0; i < species.Variants; i++) rocks.Add((species.Rock((RockSize)form, i), (RockSize)form));
            foreach (var meshes in TreeBaker.RockMeshes(rocks))
            {
                var rock = TreeBaker.Build(meshes, $"{species.name} {models.Things.Count + 1}", _shown);
                foreach (var filter in rock.GetComponentsInChildren<MeshFilter>()) models.Assets.Add(filter.sharedMesh);
                models.Things.Add(rock);
            }
            return models;
        }

        internal override void Recolour(ScriptableObject item)
        {
            var species = (RockSpecies)item;
            if (_shown != null)
            {
                TreeBaker.Colour(_shown, species);
                TreeBaker.Wear(_shown, _face, _ground);
            }
            _scene.Recolour(species);
        }

        internal override string ShowInScene(ScriptableObject item, SceneLayout layout, Vector3 spot) =>
            _scene.Show((RockSpecies)item, Neighbours((RockSpecies)item), layout, spot) ? null : Missing;

        internal override void ClearScene() => _scene.Clear();

        #endregion

        #region Settings

        internal override void BuildSettings(VisualElement panel, ScriptableObject item, int form, StudioFields fields)
        {
            var species = (RockSpecies)item;
            BuildSurface(panel, species, fields);
            if (species.Invented) BuildInvent(panel, species, fields);
            BuildSize(panel, species, fields);
            BuildMasses(panel, species, fields);
            BuildJoints(panel, species, fields);
            BuildVariety(panel, species, fields, "Boulders", "How many different ones there are of each size. Each one costs memory; turn and size add more variety for free.", "How far they differ in size and shape.");
        }

        private void BuildSurface(VisualElement panel, RockSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Surface");
            fields.Choice(section, "Broken stone", "How its chips, beds and cracks look close up.", SURFACES, () => (int)species.Recipe.Surface, value => species.Recipe.Surface = (RockSurface)value);
            fields.Look(section, "Overgrown", "How much of the ground's own grass, sand or snow lies on its flat tops. It always climbs a little way up the foot.", 0f, 1f, RockSpecies.USUAL_OVERGROWN, () => species.Overgrown, value => species.Overgrown = value);
            var faces = TerrainFaces.Rocks(out var faceIDs);
            var grounds = TerrainFaces.Grounds(out var groundIDs);
            if (faces.Length > 0 && grounds.Length > 0)
            {
                if (Array.IndexOf(faceIDs, _face) < 0) _face = faceIDs[0];
                if (Array.IndexOf(groundIDs, _ground) < 0) _ground = groundIDs[Mathf.Max(0, Array.FindIndex(grounds, name => name.IndexOf("grass", StringComparison.OrdinalIgnoreCase) >= 0))];
                fields.ViewChoice(section, "View: rock", "Only for the view above. In the world it wears the rock of the place where it stands.", faces, () => Array.IndexOf(faceIDs, _face), value => _face = faceIDs[value]);
                fields.ViewChoice(section, "View: ground", "Only for the view above. In the world it wears the ground it stands on.", grounds, () => Array.IndexOf(groundIDs, _ground), value => _ground = groundIDs[value]);
            }
            section.Add(Note("In the world it takes its rock and ground from the terrain under it."));
            panel.Add(section);
        }

        private static void BuildInvent(VisualElement panel, RockSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Invent");
            section.Add(LocalTerrainUI.Button("New shape", "Makes a formation nobody planned. Press again for the next one, undo to go back.", () => fields.ChangeShape(species.InventShape)));
            section.Add(Note("Replaces this one. Press Duplicate first to keep it."));
            panel.Add(section);
        }

        private static void BuildSize(VisualElement panel, RockSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Size");
            Slider(section, species, fields, "Width", "Metres across, of the medium size. Everything else keeps its proportions. The player is 2 m tall.", LEAST_WIDTH, MOST_WIDTH, r => r.Width, (ref RockRecipe r, float v) => r.Width = v);
            Slider(section, species, fields, "Height", "Above the ground, in widths.", 0.1f, 3f, r => r.Height, (ref RockRecipe r, float v) => r.Height = v);
            Slider(section, species, fields, "Depth", "From front to back, in widths.", 0.2f, 1.5f, r => r.Length, (ref RockRecipe r, float v) => r.Length = v);
            fields.Shape(section, "Size step", "The large ones are so many times the medium ones, and those so many times the small ones.", 1.3f, 3.5f, RockSpecies.USUAL_STEP, () => species.Step, value => species.Step = value);
            section.Add(Note("Players bump into every size, and can stand on them."));
            panel.Add(section);
        }

        private static void BuildMasses(VisualElement panel, RockSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Shape");
            void Add(string label, string tooltip, float from, float to, Func<RockRecipe, float> get, Setter set) => Slider(section, species, fields, label, tooltip, from, to, get, set);
            Add("Masses", "How many lumps have grown together.", 1f, RockRecipe.MOST_MASSES, r => r.Masses, (ref RockRecipe r, float v) => r.Masses = Mathf.RoundToInt(v));
            Add("Apart", "How far they stand from each other.", 0f, 1.2f, r => r.Spread, (ref RockRecipe r, float v) => r.Spread = v);
            Add("Uneven", "0 has them all alike, 1 has one large one and small ones round it.", 0f, 1f, r => r.Uneven, (ref RockRecipe r, float v) => r.Uneven = v);
            Add("Square", "0 has sides all round, 1 makes blocks.", 0f, 1f, r => r.Square, (ref RockRecipe r, float v) => r.Square = v);
            Add("Worn", "0 has sharp edges, 1 is worn round.", 0f, 1f, r => r.Round, (ref RockRecipe r, float v) => r.Round = v);
            Add("Lumpy", "Bends all of it into lumps and dents.", 0f, 0.6f, r => r.Rough, (ref RockRecipe r, float v) => r.Rough = v);
            Add("Pointed", "0 is as wide at the top as at the foot, 1 runs to a point.", 0f, 1f, r => r.Taper, (ref RockRecipe r, float v) => r.Taper = v);
            Add("Lean", "How far it leans to one side.", 0f, 0.6f, r => r.Lean, (ref RockRecipe r, float v) => r.Lean = v);
            Add("Fan", "Above 0 the masses lean apart like a crown, below 0 they lean together.", -0.6f, 0.8f, r => r.Fan, (ref RockRecipe r, float v) => r.Fan = v);
            Add("Opening", "A hole right through, wide enough to walk through on large ones. 0 has none.", 0f, 1f, r => r.Hole, (ref RockRecipe r, float v) => r.Hole = v);
            Add("Opening height", "0 stands it on the ground, as in an arch, 1 lifts it into a ring.", 0f, 1f, r => r.Window, (ref RockRecipe r, float v) => r.Window = v);
            panel.Add(section);
        }

        private static void BuildJoints(VisualElement panel, RockSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Beds and joints");
            void Add(string label, string tooltip, float from, float to, Func<RockRecipe, float> get, Setter set) => Slider(section, species, fields, label, tooltip, from, to, get, set);
            Add("Beds", "Thickness of the layers it lies in, in widths. 0 has none.", 0f, 3f, r => r.Bed, (ref RockRecipe r, float v) => r.Bed = v);
            Add("Joints", "From one upright crack to the next, in widths.", 0.1f, 1.5f, r => r.Joint, (ref RockRecipe r, float v) => r.Joint = v);
            Add("Tilt", "Degrees the beds are tilted.", 0f, 60f, r => r.Dip, (ref RockRecipe r, float v) => r.Dip = v);
            Add("Blocks", "How much of the shape is made of the blocks between beds and joints.", 0f, 1f, r => r.Blocky, (ref RockRecipe r, float v) => r.Blocky = v);
            Add("Broken", "How far blocks stand in or out.", 0f, 1f, r => r.Broken, (ref RockRecipe r, float v) => r.Broken = v);
            Add("Washed out", "How deep the cracks between blocks are.", 0f, 1f, r => r.Cleft, (ref RockRecipe r, float v) => r.Cleft = v);
            panel.Add(section);
        }

        private static void Slider(VisualElement section, RockSpecies species, StudioFields fields, string label, string tooltip, float from, float to, Func<RockRecipe, float> get, Setter set) =>
            fields.Shape(section, label, tooltip, from, to, get(species.Start), () => get(species.Recipe), value => set(ref species.Recipe, value));

        #endregion
    }
}
