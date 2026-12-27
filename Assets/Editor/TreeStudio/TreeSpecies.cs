using System;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>One root of a saved tree, from the trunk to its tip.</summary>
    [Serializable]
    public sealed class TreeRootPath
    {
        public bool Main;          // grows from the trunk; the others fork off one
        public Vector4[] Points;   // xyz: metres from the foot of the tree, before turn and scale. w: radius
    }

    /// <summary>Where the roots of one saved tree lie, for shaping and painting the ground around them.</summary>
    [Serializable]
    public sealed class TreeRootLayout
    {
        public string Tree;            // the name of its prefab
        public TreeRootPath[] Roots;
    }

    /// <summary>One kind of tree as the Tree Studio saves it: its shape, how many different trees it gives, and its colours.</summary>
    public sealed class TreeSpecies : PlantSpecies
    {
        internal const float SAPLING_SHARE = 1f / 3f;
        private const int FORMAT = 1;            // 0: the first trees, which were half as tall as they should be beside the player
        private const float OLD_ROOT_REACH = 6f, ROOT_REACH = 4.5f;

        private static readonly Color DEAD_DARK = new Color32(66, 60, 53, 255), DEAD_LIGHT = new Color32(136, 126, 112, 255);

        [SerializeField, HideInInspector] private int _format;
        public TreeRecipe Recipe = new();
        [Range(0, 6)] public int Saplings = 3, Dead = 2, Fallen = 2;      // how many of each; Variants is the number of grown trees
        [Range(0.05f, 0.6f)] public float SaplingShare = SAPLING_SHARE;   // height of a sapling, as a share of a grown tree's
        public Color DeadBarkDark = DEAD_DARK, DeadBarkLight = DEAD_LIGHT;
        public WildGrowth Wild = new();          // of invented trees only
        [HideInInspector] public TreeRootLayout[] RootLayouts = Array.Empty<TreeRootLayout>();   // one for each saved tree that has roots in the ground, grown trees first

        public override WildGrowth Invented => Recipe.Archetype == TreeArchetype.Invented ? Wild : null;

        protected override Enum Origin => Invented != null ? Wild.Type : Recipe.Archetype;

        /// <summary>The recipe its type starts from.</summary>
        internal TreeRecipe Normal
        {
            get
            {
                if (Invented == null) return TreeRecipe.Preset(Recipe.Archetype, 0);
                WildPresets.Tree(Wild.Type, 0, out var recipe);
                return recipe;
            }
        }

        /// <summary>The same for the shape of an invented tree.</summary>
        internal WildShape NormalShape => WildPresets.Tree(Wild.Type, 0, out _);

        public override void Reseed(int by) => Recipe.Seed += by;

        public override void ForgetPrefabs()
        {
            base.ForgetPrefabs();
            RootLayouts = Array.Empty<TreeRootLayout>();
        }

        protected override string Settings() => Hash128.Compute(string.Join("|", TreeBaker.BUILD, JsonUtility.ToJson(Recipe), Variants, Saplings, Dead, Fallen, new Vector3(Variety, SaplingShare, Wind).ToString("F4"),
            LeafDark, LeafMid, LeafLight, LeafTip, BarkDark, BarkLight, DeadBarkDark, DeadBarkLight)).ToString();

        /// <summary>How many different trees the species has in a form.</summary>
        public int Count(TreeForm form) => form switch
        {
            TreeForm.Sapling => Saplings,
            TreeForm.Dead => Dead,
            TreeForm.Fallen => Fallen,
            _ => Variants
        };

        /// <summary>The recipe of one tree of the species.</summary>
        public TreeRecipe Tree(TreeForm form, int index)
        {
            Recipe.Wild = Invented?.Shape;
            return Recipe.As(form, index, Variety, SaplingShare);
        }

        /// <summary>Sets everything to the starting values of a type.</summary>
        public void SetType(TreeArchetype type)
        {
            Recipe = TreeRecipe.Preset(type, 100 + (int)type * 1000);
            _format = FORMAT;
            ResetColours();
        }

        /// <summary>The same for an invented tree.</summary>
        public void SetType(WildType type)
        {
            Wild = new WildGrowth { Type = type, Shape = WildPresets.Tree(type, 10000 + (int)type * 1000, out Recipe) };
            _format = FORMAT;
            ResetColours();
        }

        public override void InventShape() => Wild.Shape = WildPresets.InventTree(NextSeed(Recipe.Seed), out Recipe);

        public override void InventColours() => Paint(WildPresets.InventColours(NextSeed(LeafMid.GetHashCode() ^ BarkLight.GetHashCode() ^ Recipe.Seed)));

        /// <summary>Doubles the size of a species made before trees were sized to the player. Returns whether it changed anything.</summary>
        public bool Upgrade()
        {
            if (_format >= FORMAT) return false;
            _format = FORMAT;
            Recipe.Resize(2f);
            if (Mathf.Approximately(Recipe.RootReach, OLD_ROOT_REACH)) Recipe.RootReach = ROOT_REACH;
            return true;
        }

        // Muted, to sit with the terrain's grass and rock.
        public override void ResetColours()
        {
            DeadBarkDark = DEAD_DARK;
            DeadBarkLight = DEAD_LIGHT;
            if (Invented != null)
            {
                Paint(WildPresets.Colours(Wild.Type));
                return;
            }
            switch (Recipe.Archetype)
            {
                case TreeArchetype.TieredFir:
                    LeafDark = new Color32(34, 46, 33, 255);
                    LeafMid = new Color32(48, 62, 39, 255);
                    LeafLight = new Color32(66, 79, 43, 255);
                    LeafTip = new Color32(94, 101, 52, 255);
                    BarkDark = new Color32(48, 40, 35, 255);
                    BarkLight = new Color32(112, 94, 80, 255);
                    break;
                case TreeArchetype.TallPine:
                    LeafDark = new Color32(40, 50, 34, 255);
                    LeafMid = new Color32(58, 70, 40, 255);
                    LeafLight = new Color32(80, 90, 44, 255);
                    LeafTip = new Color32(112, 114, 54, 255);
                    BarkDark = new Color32(56, 43, 36, 255);
                    BarkLight = new Color32(128, 97, 76, 255);
                    break;
                default:
                    LeafDark = new Color32(44, 52, 30, 255);
                    LeafMid = new Color32(58, 66, 32, 255);
                    LeafLight = new Color32(92, 98, 42, 255);
                    LeafTip = new Color32(126, 124, 52, 255);
                    BarkDark = new Color32(50, 42, 36, 255);
                    BarkLight = new Color32(122, 106, 90, 255);
                    break;
            }
        }
    }
}
