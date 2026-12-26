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
        public TreeRootPath[] Roots;
    }

    /// <summary>One kind of tree as the Tree Studio saves it: its shape, how many different trees it gives, and its colours.</summary>
    public sealed class TreeSpecies : ScriptableObject
    {
        private const int FORMAT = 1;            // 0: the first trees, which were half as tall as they should be beside the player
        private const float OLD_ROOT_REACH = 6f, ROOT_REACH = 4.5f;

        [SerializeField, HideInInspector] private int _format;
        public TreeRecipe Recipe = new();
        [Range(1, 8)] public int Variants = 4;
        [Range(0f, 1.5f)] public float Variety = 1f;
        public Color LeafDark, LeafMid, LeafLight, LeafTip;
        public Color BarkDark, BarkLight;
        [Range(0f, 1f)] public float Wind = 0.35f;
        [HideInInspector] public TreeRootLayout[] RootLayouts = Array.Empty<TreeRootLayout>();   // one for each saved tree, written with the prefabs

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
