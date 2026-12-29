using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Tools > Local Terrain > Export Road Graph: writes <see cref="RoadGraph"/> of every saved road next to the terrain tiles.</summary>
    internal static class RoadGraphMenu
    {
        internal const string PATH = TerrainChunkExport.SCENE_FOLDER + "/RoadGraph.json";

        [MenuItem("Tools/Local Terrain/Export Road Graph")]
        private static void Export()
        {
            RoadDocument document;
            try { document = RoadStore.Open(); }
            catch (Exception e) when (e is InvalidDataException || e is IOException)
            {
                EditorUtility.DisplayDialog("Road graph", $"The saved roads cannot be read: {e.Message}", "OK");
                return;
            }
            var data = RoadGraph.Build(RoadLayout.Lines(RoadLayout.Lay(document.Roads, document.Junctions, null)));
            var folder = Path.GetDirectoryName(PATH);
            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(PATH, RoadGraph.ToJson(data));
            AssetDatabase.ImportAsset(PATH);
            var length = 0f;
            foreach (var edge in data.Edges) length += edge.Length;
            var deadEnds = data.Nodes.FindAll(node => node.Degree == 1).Count;
            var junctions = data.Nodes.FindAll(node => node.Degree > 2).Count;
            var text = $"{data.Edges.Count} edges and {data.Nodes.Count} nodes ({junctions} junctions, {deadEnds} dead ends), {length / 1000f:0.0} km of road, written to {PATH}.";
            foreach (var note in data.Notes) text += "\n" + note;
            Debug.Log("Road graph: " + text);
            EditorUtility.DisplayDialog("Road graph", text, "OK");
        }
    }
}
