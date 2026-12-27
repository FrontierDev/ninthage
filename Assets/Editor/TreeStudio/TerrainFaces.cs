using System.Collections.Generic;
using Game.Client.Rendering;
using Game.Editor.WorldEditorV2.Data;
using UnityEditor;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// The terrain's own materials, for the studio's view, which has no terrain. Held, they are there for the shaders; every
    /// <see cref="Hold"/> needs a <see cref="Release"/>.
    /// </summary>
    internal static class TerrainFaces
    {
        internal const string MISSING = "The terrain's materials aren't there yet. Export a terrain tile from the World Editor first.";
        private const int ROCK_STRIDE = 16, ROCK_VARIANTS = 8;   // of TerrainPaintTables.RockTable: 8 Rock face words, then 8 Scree words

        /// <summary>Makes the terrain's materials ready to draw with. False when there are none; then nothing is held.</summary>
        internal static bool Hold()
        {
            var tables = Tables();
            if (tables == null) return false;
            TerrainPaintGlobals.Acquire(tables);
            return true;
        }

        internal static void Release() => TerrainPaintGlobals.Release();

        /// <summary>The materials that rock wears somewhere in the world, by name. <paramref name="ids"/> are their places in the palette.</summary>
        internal static string[] Rocks(out int[] ids)
        {
            var found = new SortedDictionary<string, int>();
            var tables = Tables();
            for (var row = ROCK_STRIDE; tables != null && row + ROCK_STRIDE <= tables.RockTable.Length; row += ROCK_STRIDE)
            {
                var word = tables.RockTable[row] != 0 ? tables.RockTable[row] : tables.RockTable[row + ROCK_VARIANTS];
                if (word != 0) Add(found, tables, (int)(word & 0xFFu));
            }
            return List(found, out ids);
        }

        /// <summary>All the terrain's other materials, in the same way.</summary>
        internal static string[] Grounds(out int[] ids)
        {
            var found = new SortedDictionary<string, int>();
            var tables = Tables();
            Rocks(out var rocks);
            for (var id = 0; tables != null && id < tables.Palette.MaterialCount; id++)
                if (System.Array.IndexOf(rocks, id) < 0) Add(found, tables, id);
            return List(found, out ids);
        }

        private static TerrainPaintTables Tables()
        {
            var tables = AssetDatabase.LoadAssetAtPath<TerrainPaintTables>(TerrainChunkExport.TABLES_PATH);
            return tables != null && tables.Palette != null ? tables : null;
        }

        private static void Add(SortedDictionary<string, int> found, TerrainPaintTables tables, int id)
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(tables.Palette.GetMaterialGuid(id)));
            found[string.IsNullOrEmpty(name) ? $"Material {id}" : name] = id;
        }

        private static string[] List(SortedDictionary<string, int> found, out int[] ids)
        {
            var names = new string[found.Count];
            ids = new int[found.Count];
            found.Keys.CopyTo(names, 0);
            found.Values.CopyTo(ids, 0);
            return names;
        }
    }
}
