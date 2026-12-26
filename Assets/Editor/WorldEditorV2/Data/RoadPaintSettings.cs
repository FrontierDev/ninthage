using Game.Client.Rendering;
using UnityEditor;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Which terrain materials roads are drawn with. Normally none is chosen: a road then shows the Dirt and Gravel of the biome it
    /// runs through. One chosen here is used for every road instead. They are kept per user in the editor's preferences, as the
    /// GUIDs of the TerrainMaterial assets; the paint tables' palette turns a GUID into the material's id.
    /// </summary>
    internal static class RoadPaintSettings
    {
        private const string DIRT_KEY = "NinthAge.Roads.DirtMaterial", GRAVEL_KEY = "NinthAge.Roads.GravelMaterial";

        /// <summary>The GUID of the TerrainMaterial asset that is the earth of every road, or empty for each biome's own dirt.</summary>
        internal static string DirtGuid
        {
            get => EditorPrefs.GetString(DIRT_KEY, "");
            set => EditorPrefs.SetString(DIRT_KEY, value ?? "");
        }

        /// <summary>The GUID of the TerrainMaterial asset that is the gravel of every gravel road, or empty for each biome's own gravel.</summary>
        internal static string GravelGuid
        {
            get => EditorPrefs.GetString(GRAVEL_KEY, "");
            set => EditorPrefs.SetString(GRAVEL_KEY, value ?? "");
        }

        /// <summary>
        /// The ids of the chosen materials, each -1 for the biome's own. A material that is not in the palette counts as not
        /// chosen, with a sentence about it in <paramref name="problem"/>, which is otherwise null.
        /// </summary>
        internal static void Resolve(TerrainPaintTables tables, out int dirt, out int gravel, out string problem)
        {
            problem = null;
            dirt = Find(tables, DirtGuid, "dirt", ref problem);
            gravel = Find(tables, GravelGuid, "gravel", ref problem);
        }

        private static int Find(TerrainPaintTables tables, string guid, string what, ref string problem)
        {
            if (string.IsNullOrEmpty(guid)) return -1;
            var id = tables != null && tables.Palette != null ? tables.Palette.FindID(guid) : -1;
            if (id < 0) problem ??= $"The {what} chosen for roads is not in the paint tables' palette, so each biome's own {what} is used. Update the paint tables, or choose another.";
            return id < 0 ? -1 : id;
        }
    }
}
