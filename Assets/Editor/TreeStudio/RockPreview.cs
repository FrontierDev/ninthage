using System.Collections.Generic;
using Game.Client.Rendering;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>Rocks in the open scene: every size of one species in a row, or loose groups of several species. They wear the terrain they stand on.</summary>
    internal sealed class RockPreview : PlantScene
    {
        private const int MOST_SPECIES = 4;          // that groups are made of: working out the shapes takes a moment
        private const int FEWEST = 3, MOST = 7;      // in a group

        // A rock that groups are made of.
        private readonly struct Template
        {
            public readonly GameObject Rock;
            public readonly RockSize Size;
            public readonly float Radius;

            public Template(GameObject rock, RockSize size, float radius)
            {
                Rock = rock;
                Size = size;
                Radius = radius;
            }
        }

        private readonly Dictionary<RockSpecies, Material> _worn = new();
        private bool _holding;

        /// <summary>Builds the preview again round a spot. False when the shader is missing.</summary>
        internal bool Show(RockSpecies selected, IReadOnlyList<RockSpecies> all, SceneLayout layout, Vector3 spot)
        {
            Begin();
            _holding = TerrainFaces.Hold();
            var species = new List<RockSpecies> { selected };
            if (layout == SceneLayout.Groups)
                for (var i = 0; i < all.Count && species.Count < MOST_SPECIES; i++)
                    if (all[i] != selected) species.Add(all[i]);
            var templates = new List<Template>();
            foreach (var one in species)
                if (!TryBuild(one, layout == SceneLayout.Row ? one.Variants : Mathf.Min(2, one.Variants), templates))
                {
                    Clear();
                    return false;
                }
            if (layout == SceneLayout.Row) PlaceRow(templates, spot);
            else PlaceGroups(templates, spot);
            Finish();
            return true;
        }

        /// <summary>Shows a new surface on the rocks that stand there.</summary>
        internal void Recolour(RockSpecies species)
        {
            if (_worn.TryGetValue(species, out var material)) TreeBaker.Colour(material, species);
        }

        internal override void Clear()
        {
            base.Clear();
            _worn.Clear();
            if (_holding) TerrainFaces.Release();
            _holding = false;
        }

        // Rocks look for their tile once they stand.
        protected override void Finish()
        {
            foreach (var rock in Things()) TreeBaker.FollowGround(rock);
            base.Finish();
        }

        private bool TryBuild(RockSpecies species, int variants, List<Template> templates)
        {
            var material = TreeBaker.NewRockMaterial(species);
            if (material == null) return false;
            Own(material);
            _worn[species] = material;
            var rocks = new List<(RockRecipe Recipe, RockSize Size)>();
            foreach (RockSize size in System.Enum.GetValues(typeof(RockSize)))
                for (var i = 0; i < variants; i++) rocks.Add((species.Rock(size, i), size));
            var meshes = TreeBaker.RockMeshes(rocks);
            for (var i = 0; i < meshes.Length; i++)
            {
                var rock = Adopt(TreeBaker.Build(meshes[i], $"{species.name} {i + 1}", material));
                templates.Add(new Template(rock, rocks[i].Size, rocks[i].Recipe.Width * 0.5f * Mathf.Max(1f, rocks[i].Recipe.Length)));
            }
            return true;
        }

        private static void PlaceRow(List<Template> templates, Vector3 spot)
        {
            var length = 0f;
            foreach (var template in templates) length += Room(template);
            var x = -length * 0.5f;
            foreach (var template in templates)
            {
                Stand(template.Rock, spot + Vector3.right * (x + Room(template) * 0.5f), 0f, 1f);
                x += Room(template);
            }
        }

        private static float Room(Template template) => template.Radius * 2.4f + 1f;

        // A large or medium one, and smaller ones that lie as if they had come off it.
        private static void PlaceGroups(List<Template> templates, Vector3 spot)
        {
            var random = new TreeRng(8);
            var small = templates.FindAll(template => template.Size == RockSize.Small);
            var others = templates.FindAll(template => template.Size != RockSize.Small);
            var radius = 0f;
            foreach (var template in templates) radius += template.Radius / templates.Count;
            foreach (var middle in Groups(spot, radius * 1.5f, random))
            {
                var main = others[(int)(random.Value() * others.Count)];
                Copy(main, middle, random);
                var count = FEWEST + (int)(random.Value() * (MOST - FEWEST + 1));
                for (var i = 1; i < count; i++)
                {
                    var template = small[(int)(random.Value() * small.Count)];
                    var angle = i * TreeSkeleton.GOLDEN_ANGLE + random.Value();
                    var distance = main.Radius * random.Range(0.8f, 1.7f) + template.Radius * 0.6f;
                    Copy(template, middle + new Vector3(Mathf.Cos(angle) * distance, 0f, Mathf.Sin(angle) * distance), random);
                }
            }
            foreach (var template in templates) template.Rock.SetActive(false);
        }

        private static void Copy(Template template, Vector3 at, TreeRng random) =>
            Stand(Object.Instantiate(template.Rock, template.Rock.transform.parent), at, random.Range(0f, 360f), random.Range(0.8f, 1.2f));
    }
}
