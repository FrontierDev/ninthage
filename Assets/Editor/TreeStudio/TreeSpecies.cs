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
    public sealed class TreeSpecies : ScriptableObject
    {
        internal const float SAPLING_SHARE = 1f / 3f;
        private const int FORMAT = 1;            // 0: the first trees, which were half as tall as they should be beside the player
        private const float OLD_ROOT_REACH = 6f, ROOT_REACH = 4.5f;

        private static readonly Color DEAD_DARK = new Color32(66, 60, 53, 255), DEAD_LIGHT = new Color32(136, 126, 112, 255);

        [SerializeField, HideInInspector] private int _format;
        public TreeRecipe Recipe = new();
        [Range(1, 8)] public int Variants = 4;
        [Range(0f, 1.5f)] public float Variety = 1f;
        [Range(0, 6)] public int Saplings = 3, Dead = 2, Fallen = 2;      // how many of each; Variants is the number of grown trees
        [Range(0.05f, 0.6f)] public float SaplingShare = SAPLING_SHARE;   // height of a sapling, as a share of a grown tree's
        public Color LeafDark, LeafMid, LeafLight, LeafTip;
        public Color BarkDark, BarkLight;
        public Color DeadBarkDark = DEAD_DARK, DeadBarkLight = DEAD_LIGHT;
        [Range(0f, 1f)] public float Wind = 0.35f;
        [SerializeField, HideInInspector] private string _savedAs = "";   // the settings its prefabs were written with
        [HideInInspector] public TreeRootLayout[] RootLayouts = Array.Empty<TreeRootLayout>();   // one for each saved tree that has roots in the ground, grown trees first

        /// <summary>Whether the prefabs are missing, or older than the settings or the generator.</summary>
        public bool NeedsSaving => _savedAs != Settings();

        /// <summary>Notes that the prefabs were written with the settings as they are now.</summary>
        public void MarkSaved() => _savedAs = Settings();

        /// <summary>For a copy, which has no prefabs of its own yet.</summary>
        public void ForgetPrefabs()
        {
            _savedAs = "";
            RootLayouts = Array.Empty<TreeRootLayout>();
        }

        // Everything the prefabs depend on.
        private string Settings() => Hash128.Compute(string.Join("|", TreeBaker.BUILD, JsonUtility.ToJson(Recipe), Variants, Saplings, Dead, Fallen, new Vector3(Variety, SaplingShare, Wind).ToString("F4"),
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
        public TreeRecipe Tree(TreeForm form, int index) => Recipe.As(form, index, Variety, SaplingShare);

        /// <summary>Sets everything to the starting values of a type.</summary>
        public void SetType(TreeArchetype type)
        {
            Recipe = TreeRecipe.Preset(type, 100 + (int)type * 1000);
            _format = FORMAT;
            SetColours(type);
        }

        /// <summary>Doubles the size of a species made before trees were sized to the player. Returns whether it changed anything.</summary>
        public bool Upgrade()
        {
            if (_format >= FORMAT) return false;
            _format = FORMAT;
            Recipe.Resize(2f);
            if (Mathf.Approximately(Recipe.RootReach, OLD_ROOT_REACH)) Recipe.RootReach = ROOT_REACH;
            return true;
        }

        /// <summary>Sets only the colours to the starting values of a type. They are muted to sit with the terrain's grass and rock.</summary>
        public void SetColours(TreeArchetype type)
        {
            DeadBarkDark = DEAD_DARK;
            DeadBarkLight = DEAD_LIGHT;
            switch (type)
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
