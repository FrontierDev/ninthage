using Game.Client.Rendering;
using UnityEditor;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Which terrain materials the roads paint: the earth under every road and the whole of a dirt path, and the gravel of a
    /// gravel road. They are chosen once (issue 7 gives the Roads tab pickers) and kept per user in the editor's preferences, as the
    /// GUIDs of the TerrainMaterial assets; the paint tables' palette turns a GUID into the id the control map holds.
    /// </summary>
    internal static class RoadPaintSettings
    {
        private const string DIRT_KEY = "NinthAge.Roads.DirtMaterial", GRAVEL_KEY = "NinthAge.Roads.GravelMaterial";

        /// <summary>The GUID of the TerrainMaterial asset painted under roads and on dirt paths, or empty.</summary>
        internal static string DirtGuid
        {
            get => EditorPrefs.GetString(DIRT_KEY, "");
            set => EditorPrefs.SetString(DIRT_KEY, value ?? "");
        }

        /// <summary>The GUID of the TerrainMaterial asset painted on gravel roads, or empty (gravel roads are then painted with the dirt).</summary>
        internal static string GravelGuid
        {
            get => EditorPrefs.GetString(GRAVEL_KEY, "");
            set => EditorPrefs.SetString(GRAVEL_KEY, value ?? "");
        }

        /// <summary>
        /// The control-map ids of the dirt and gravel materials. Returns false with a sentence in <paramref name="problem"/> when
        /// the dirt material is not chosen or is not in the palette (then roads are graded and built but not painted).
        /// </summary>
        internal static bool TryResolve(TerrainPaintTables tables, out int dirt, out int gravel, out string problem)
        {
            dirt = gravel = -1;
            problem = null;
            if (tables == null || tables.Palette == null)
            {
                problem = "The paint tables are missing, so roads are not painted. Update the paint tables first.";
                return false;
            }
            if (string.IsNullOrEmpty(DirtGuid))
            {
                problem = "No dirt material is chosen for roads, so they are not painted.";
                return false;
            }
            dirt = tables.Palette.FindID(DirtGuid);
            if (dirt < 0)
            {
                problem = "The dirt material chosen for roads is not in the paint tables' palette. Update the paint tables, or choose another.";
                return false;
            }
            gravel = string.IsNullOrEmpty(GravelGuid) ? dirt : tables.Palette.FindID(GravelGuid);
            if (gravel < 0) gravel = dirt;
            return true;
        }
    }
}
