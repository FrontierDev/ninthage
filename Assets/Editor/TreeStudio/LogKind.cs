using System;
using System.Collections.Generic;
using Game.Editor.WorldEditorV2.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Editor.TreeStudio
{
    /// <summary>Logs, stumps and piles, by the wood they are of.</summary>
    internal sealed class LogKind : LibraryKind<LogSpecies>
    {
        private const string SHADER_MISSING = "A shader is missing. Log.shader, LogSurface.hlsl and RockSurface.hlsl have to be in the project.";
        private static readonly string[] FORMS = { "Broken", "Hollow", "Sawn", "Stumps", "Piles" };   // by LogForm
        private static readonly string[] BARKS = { "Furrowed", "Plated", "None" };                    // by LogBark
        private static readonly List<StudioStarter> STARTERS = new();

        private delegate void Setter(ref LogRecipe recipe, float value);

        private readonly LogPreview _scene = new();
        private Material _shown;             // on the models built last
        private int _ground = -1;            // what the view shows them on: a palette id, -1 = not chosen yet

        static LogKind()
        {
            foreach (LogType type in Enum.GetValues(typeof(LogType)))
                STARTERS.Add(Starter(LogPresets.Name(type), LogPresets.IsInvented(type), species => species.SetType(type)));
        }

        internal override string Title => "Logs";
        internal override string One => "log";
        internal override string Noun => "woods";
        internal override string Where => "Where it lies";
        internal override bool Sways => false;
        internal override IReadOnlyList<string> Forms => FORMS;
        internal override IReadOnlyList<StudioStarter> Starters => STARTERS;
        protected override string PrefabFolder => TreeBaker.LOG_FOLDER;
        protected override string Missing => SHADER_MISSING;

        protected override string NewName(int seed) => $"{base.NewName(seed)} log";

        protected override string Save(LogSpecies species) => TreeBaker.Save(species);

        #region Models

        internal override StudioModels BuildModels(ScriptableObject item, int form, out string problem)
        {
            var species = (LogSpecies)item;
            problem = TerrainFaces.Hold() ? null : TerrainFaces.MISSING;
            if (problem != null) return null;
            var models = new StudioModels { Released = TerrainFaces.Release };
            _shown = TreeBaker.NewLogMaterial(species);
            if (_shown == null)
            {
                models.Destroy();
                problem = Missing;
                return null;
            }
            TreeBaker.LayOn(_shown, _ground);
            models.Assets.Add(_shown);
            for (var i = 0; i < species.Variants; i++)
            {
                var log = TreeBaker.Build(species.Log((LogForm)form, i), (LogForm)form, $"{species.name} {i + 1}", _shown);
                foreach (var filter in log.GetComponentsInChildren<MeshFilter>()) models.Assets.Add(filter.sharedMesh);
                models.Things.Add(log);
            }
            return models;
        }

        internal override void Recolour(ScriptableObject item)
        {
            var species = (LogSpecies)item;
            if (_shown != null)
            {
                TreeBaker.Colour(_shown, species);
                TreeBaker.LayOn(_shown, _ground);
            }
            _scene.Recolour(species);
        }

        internal override string ShowInScene(ScriptableObject item, SceneLayout layout, Vector3 spot) =>
            _scene.Show((LogSpecies)item, Neighbours((LogSpecies)item), layout, spot) ? null : Missing;

        internal override void ClearScene() => _scene.Clear();

        #endregion

        #region Settings

        internal override void BuildSettings(VisualElement panel, ScriptableObject item, int form, StudioFields fields)
        {
            var species = (LogSpecies)item;
            if (species.Invented) BuildInvent(panel, species, fields);
            BuildForm(panel, species, (LogForm)form, fields);
            BuildShape(panel, species, fields);
            BuildFungi(panel, species, fields);
            BuildVariety(panel, species, fields, "Logs", "How many different ones there are on each tab. Each one costs memory; turn and size add more variety for free.", "How far they differ in length, thickness and shape.");
            BuildSurface(panel, species, fields);
            BuildColours(panel, species, fields);
        }

        private static void BuildInvent(VisualElement panel, LogSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Invent");
            var row = LocalTerrainUI.Row(true);
            row.Add(LocalTerrainUI.Button("New shape", "Makes logs nobody planned. Press again for the next ones, undo to go back.", () => fields.ChangeShape(species.InventShape)));
            row.Add(LocalTerrainUI.Button("New colours", "Paints them in colours nobody planned. Press again for the next ones, undo to go back.", () => fields.ChangeLook(species.InventColours)));
            section.Add(row);
            section.Add(Note("Replaces this wood. Press Duplicate first to keep it."));
            panel.Add(section);
        }

        // What only the logs of one tab have.
        private static void BuildForm(VisualElement panel, LogSpecies species, LogForm form, StudioFields fields)
        {
            if (form == LogForm.Broken) return;
            var section = LocalTerrainUI.Section(FORMS[(int)form]);
            void Add(string label, string tooltip, float from, float to, Func<LogRecipe, float> get, Setter set) => Slider(section, species, fields, label, tooltip, from, to, get, set);
            switch (form)
            {
                case LogForm.Hollow:
                    Add("Thicker", "So many times as thick as the broken logs. The player is 2 m tall.", 1f, 3.5f, r => r.HollowSize, (ref LogRecipe r, float v) => r.HollowSize = v);
                    Add("Hollow", "The hole, as a share of the thickness.", 0.4f, 0.92f, r => r.Bore, (ref LogRecipe r, float v) => r.Bore = v);
                    section.Add(Note("The floor inside is level with the ground, so players can walk in where the hole is high enough."));
                    break;
                case LogForm.Sawn:
                    section.Add(Note("Pieces of the broken logs, cut flat at both ends."));
                    break;
                case LogForm.Stump:
                    Add("Stump height", "In thicknesses.", 0.1f, 2.5f, r => r.StumpHeight, (ref LogRecipe r, float v) => r.StumpHeight = v);
                    Add("Spread", "How far it runs out into its roots.", 0f, 1.5f, r => r.Flare, (ref LogRecipe r, float v) => r.Flare = v);
                    Add("Roots", "How many.", 3f, 9f, r => r.Roots, (ref LogRecipe r, float v) => r.Roots = Mathf.RoundToInt(v));
                    section.Add(Note("Every other one was felled. The rest broke off."));
                    break;
                case LogForm.Pile:
                    Add("Logs in a pile", "How many lie on each other.", 2f, LogRecipe.MOST_STACKED, r => r.Stacked, (ref LogRecipe r, float v) => r.Stacked = Mathf.RoundToInt(v));
                    break;
            }
            panel.Add(section);
        }

        private static void BuildShape(VisualElement panel, LogSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Shape");
            void Add(string label, string tooltip, float from, float to, Func<LogRecipe, float> get, Setter set) => Slider(section, species, fields, label, tooltip, from, to, get, set);
            Add("Thickness", "Metres across the thick end of a broken log. The other tabs follow it. The player is 2 m tall.", 0.2f, 3f, r => r.Thickness, (ref LogRecipe r, float v) => r.Thickness = v);
            Add("Length", "Metres, of a broken log. The other tabs follow it.", 1f, 15f, r => r.Length, (ref LogRecipe r, float v) => r.Length = v);
            Add("Thinner end", "0 is as thick at both ends, more runs thinner.", 0f, 0.8f, r => r.Taper, (ref LogRecipe r, float v) => r.Taper = v);
            Add("Bend", "0 is straight, 1 a wide bow.", 0f, 1f, r => r.Bend, (ref LogRecipe r, float v) => r.Bend = v);
            Add("Coil", "Winds it like a spring.", 0f, 1f, r => r.Coil, (ref LogRecipe r, float v) => r.Coil = v);
            Add("Lumpy", "Swellings and dents.", 0f, 1f, r => r.Lumpy, (ref LogRecipe r, float v) => r.Lumpy = v);
            Add("Ridges", "Four thick ridges along it.", 0f, 1f, r => r.Ridged, (ref LogRecipe r, float v) => r.Ridged = v);
            Add("Twist", "Winds the ridges round it.", 0f, 1f, r => r.Twist, (ref LogRecipe r, float v) => r.Twist = v);
            Add("Branch stubs", "What is left of its branches, on broken and hollow logs.", 0f, 10f, r => r.Stubs, (ref LogRecipe r, float v) => r.Stubs = Mathf.RoundToInt(v));
            Add("Stub length", "In thicknesses.", 0.1f, 2f, r => r.StubLength, (ref LogRecipe r, float v) => r.StubLength = v);
            Add("Splinters", "How far they stick out where it broke. 0 is cut flat.", 0f, 1.5f, r => r.Ragged, (ref LogRecipe r, float v) => r.Ragged = v);
            fields.Choice(section, "Cross section", "Six flat sides look like crystal.", new[] { "Round", "Six flat sides" }, () => species.Recipe.Faceted ? 1 : 0, value => species.Recipe.Faceted = value == 1);
            panel.Add(section);
        }

        private static void BuildFungi(VisualElement panel, LogSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Fungus");
            Slider(section, species, fields, "Shelves", "How many grow on each log and stump. 0 has none.", 0f, 12f, r => r.Fungi, (ref LogRecipe r, float v) => r.Fungi = Mathf.RoundToInt(v));
            Slider(section, species, fields, "Shelf size", "Metres.", 0.05f, 0.8f, r => r.FungusSize, (ref LogRecipe r, float v) => r.FungusSize = v);
            fields.Colour(section, "Colour", () => species.Fungus, c => species.Fungus = c);
            fields.Look(section, "Glow below", "How strongly they glow from below, in the glow colour.", 0f, 4f, LogPresets.Colours(species.Type).FungusGlow, () => species.FungusGlow, value => species.FungusGlow = value);
            panel.Add(section);
        }

        private void BuildSurface(VisualElement panel, LogSpecies species, StudioFields fields)
        {
            var usual = LogPresets.Colours(species.Type);
            var section = LocalTerrainUI.Section("Surface");
            fields.Choice(section, "Bark", "How its bark looks close up.", BARKS, () => (int)species.Recipe.Bark, value => species.Recipe.Bark = (LogBark)value);
            fields.Look(section, "Bark lost", "How much of it has come off and shows bare wood.", 0f, 1f, usual.BarkLost, () => species.BarkLost, value => species.BarkLost = value);
            fields.Look(section, "Mossy", "How much moss lies on top.", 0f, 1f, usual.Mossy, () => species.Mossy, value => species.Mossy = value);
            var grounds = TerrainFaces.Grounds(out var groundIDs);
            if (grounds.Length > 0)
            {
                if (Array.IndexOf(groundIDs, _ground) < 0) _ground = groundIDs[Mathf.Max(0, Array.FindIndex(grounds, name => name.IndexOf("grass", StringComparison.OrdinalIgnoreCase) >= 0))];
                fields.ViewChoice(section, "View: ground", "Only for the view above. In the world it wears the ground it lies on.", grounds, () => Array.IndexOf(groundIDs, _ground), value => _ground = groundIDs[value]);
            }
            section.Add(Note("Players bump into logs, and can stand on them."));
            panel.Add(section);
        }

        private static void BuildColours(VisualElement panel, LogSpecies species, StudioFields fields)
        {
            var section = LocalTerrainUI.Section("Colours and glow");
            fields.Colour(section, "Bark, furrows", () => species.BarkDark, c => species.BarkDark = c);
            fields.Colour(section, "Bark, ridges", () => species.BarkLight, c => species.BarkLight = c);
            fields.Colour(section, "Wood", () => species.Wood, c => species.Wood = c);
            fields.Colour(section, "Moss", () => species.Moss, c => species.Moss = c);
            fields.Colour(section, "Glow", () => species.Glow, c => species.Glow = c);
            fields.Look(section, "Cracks glow", "Light deep in the furrows and cracks. It lights nothing around it.", 0f, 4f, LogPresets.Colours(species.Type).CrackGlow, () => species.CrackGlow, value => species.CrackGlow = value);
            section.Add(LocalTerrainUI.Button("Reset all colours", "Colours, moss, lost bark and glow go back to the starting values of this type.", () => fields.ChangeLook(species.ResetColours)));
            panel.Add(section);
        }

        private static void Slider(VisualElement section, LogSpecies species, StudioFields fields, string label, string tooltip, float from, float to, Func<LogRecipe, float> get, Setter set) =>
            fields.Shape(section, label, tooltip, from, to, get(species.Start), () => get(species.Recipe), value => set(ref species.Recipe, value));

        #endregion
    }
}
