using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Opens, lists and closes the exported World_X_Y chunk scenes in the editor.</summary>
    internal static class TerrainTileScenes
    {
        /// <summary>The most tile scenes this tool will hold open at once.</summary>
        internal const int MAX_OPEN = 64;

        private static readonly Regex NamePattern = new(@"^World_(-?\d+)_(-?\d+)$", RegexOptions.Compiled);

        internal readonly struct Tile
        {
            internal readonly int X, Y;
            internal readonly Scene Scene;

            internal Tile(int x, int y, Scene scene)
            {
                X = x;
                Y = y;
                Scene = scene;
            }
        }

        /// <summary>Gets the loaded chunk scenes under the export folder, ordered by Y then X.</summary>
        internal static List<Tile> Loaded()
        {
            var tiles = new List<Tile>();
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || !scene.path.StartsWith(TerrainChunkExport.SCENE_FOLDER + "/", StringComparison.Ordinal)) continue;
                var match = NamePattern.Match(scene.name);
                if (!match.Success) continue;
                tiles.Add(new Tile(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                    int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), scene));
            }
            tiles.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
            return tiles;
        }

        /// <summary>
        /// Opens, additively, every exported scene in a chunk rectangle that is not already open. Returns how many it opened;
        /// <paramref name="missing"/> counts the chunks in the rectangle that have no scene file (open sea, or not exported).
        /// Throws <see cref="InvalidOperationException"/>, before opening anything, when the result would exceed <see cref="MAX_OPEN"/>.
        /// </summary>
        internal static int Load(int x0, int z0, int width, int depth, out int missing)
        {
            missing = 0;
            var paths = new List<string>();
            for (var y = z0; y < z0 + depth; y++)
                for (var x = x0; x < x0 + width; x++)
                {
                    var path = TerrainChunkExport.ScenePath(x, y);
                    if (!File.Exists(path))
                    {
                        missing++;
                        continue;
                    }
                    var open = SceneManager.GetSceneByPath(path);
                    if (!open.IsValid() || !open.isLoaded) paths.Add(path);
                }
            if (Loaded().Count + paths.Count > MAX_OPEN)
                throw new InvalidOperationException($"Opening {paths.Count:N0} more scenes would hold more than {MAX_OPEN} tile scenes open. Choose a smaller area.");
            try
            {
                for (var i = 0; i < paths.Count; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Opening tile scenes", paths[i], (float)i / paths.Count)) return i;
                    EditorSceneManager.OpenScene(paths[i], OpenSceneMode.Additive);
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            return paths.Count;
        }

        /// <summary>
        /// Closes one chunk scene. Unity's save prompt runs first for an unsaved scene; false means the scene was not open,
        /// the prompt was cancelled, or Unity refused to close it.
        /// </summary>
        internal static bool Unload(int x, int y)
        {
            var scene = SceneManager.GetSceneByPath(TerrainChunkExport.ScenePath(x, y));
            if (!scene.IsValid() || !scene.isLoaded) return false;
            if (!EditorSceneManager.SaveModifiedScenesIfUserWantsTo(new[] { scene })) return false;
            return EditorSceneManager.CloseScene(scene, true);
        }

        /// <summary>
        /// Closes every open chunk scene after one save prompt for the unsaved ones. Returns how many closed, or -1 when the prompt was cancelled.
        /// Unity keeps at least one scene open, so the count can be lower than the number that were open.
        /// </summary>
        internal static int UnloadAll()
        {
            var tiles = Loaded();
            if (tiles.Count == 0) return 0;
            var scenes = new Scene[tiles.Count];
            for (var i = 0; i < scenes.Length; i++) scenes[i] = tiles[i].Scene;
            if (!EditorSceneManager.SaveModifiedScenesIfUserWantsTo(scenes)) return -1;
            var closed = 0;
            foreach (var scene in scenes)
                if (EditorSceneManager.CloseScene(scene, true)) closed++;
            return closed;
        }
    }
}
