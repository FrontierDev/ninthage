using Game.Shared.Data;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>
    /// Bakes each Starting point POI that a race is bound to into a <see cref="WorldLocationDefinition"/>, lists it in the
    /// <see cref="WorldLocationDefinitionLibrary"/> and points the race's starting location at it. The server then reads the
    /// position through the path it already uses to create a character.
    /// </summary>
    internal static class StartingPointSync
    {
        private const string MAP_ID = "main-world";
        private const string FOLDER = "Assets/Data/WorldLocation";
        private const string LIBRARY_PATH = "Assets/Data/DefinitionLibraries/WorldLocationDefinitionLibrary.asset";
        private const string ID_PREFIX = "wloc_start_";
        private const int PURPOSES = (int)(WorldLocationPurpose.Starting | WorldLocationPurpose.SafeReturn);

        [MenuItem("Ninth Age/World/Sync Race Starting Points")]
        internal static void Run()
        {
            var ground = WaterGround.Open();
            if (ground == null)
            {
                Debug.LogError("[StartingPointSync] No terrain is exported, so the ground height under a starting point is unknown.");
                return;
            }

            PoiDocument document;
            try { document = PoiStore.Open(); }
            catch (InvalidDataException exception)
            {
                Debug.LogError($"[StartingPointSync] The POI files cannot be read: {exception.Message}");
                return;
            }

            var library = AssetDatabase.LoadAssetAtPath<WorldLocationDefinitionLibrary>(LIBRARY_PATH);
            if (library == null)
            {
                Debug.LogError($"[StartingPointSync] {LIBRARY_PATH} is missing.");
                return;
            }

            var changed = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:RaceDefinition"))
            {
                var race = AssetDatabase.LoadAssetAtPath<RaceDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                if (race == null || race.StartingPointID == 0) continue;

                var point = document.Find(race.StartingPointID);
                if (point == null || point.Kind != PoiKind.StartingPoint)
                {
                    Debug.LogError($"[StartingPointSync] Race '{race.DefinitionID}' names POI {race.StartingPointID}, which is not a Starting point.", race);
                    continue;
                }
                if (!ground.Height(point.Position.x, point.Position.y, out var height))
                {
                    Debug.LogError($"[StartingPointSync] POI {point.ID} lies where no terrain is exported.", race);
                    continue;
                }

                var id = ID_PREFIX + point.ID;
                var position = new Vector3(point.Position.x, height + point.Lift, point.Position.y);
                var facing = Quaternion.Euler(0f, point.Yaw, 0f);
                if (WriteLocation(id, point.Name, position, facing)) changed++;
                if (AddToLibrary(library, id)) changed++;
                if (SetStartingLocation(race, id)) changed++;
            }

            if (changed > 0) AssetDatabase.SaveAssets();
            Debug.Log($"[StartingPointSync] {changed} change(s).");
        }

        // Creates or updates the location asset; true when it was created or any value differed.
        private static bool WriteLocation(string id, string name, Vector3 position, Quaternion facing)
        {
            var path = $"{FOLDER}/WorldLocation_{id}.asset";
            var asset = AssetDatabase.LoadAssetAtPath<WorldLocationDefinition>(path);
            var created = asset == null;
            if (created)
            {
                asset = ScriptableObject.CreateInstance<WorldLocationDefinition>();
                AssetDatabase.CreateAsset(asset, path);
            }

            var serialized = new SerializedObject(asset);
            var different = created;
            different |= Set(serialized, "_definitionID", id);
            different |= Set(serialized, "_displayName", string.IsNullOrWhiteSpace(name) ? id : name);
            different |= Set(serialized, "_mapID", MAP_ID);
            different |= Set(serialized, "_positionX", (double)position.x);
            different |= Set(serialized, "_positionY", (double)position.y);
            different |= Set(serialized, "_positionZ", (double)position.z);
            different |= Set(serialized, "_facingX", facing.x);
            different |= Set(serialized, "_facingY", facing.y);
            different |= Set(serialized, "_facingZ", facing.z);
            different |= Set(serialized, "_facingW", facing.w);
            different |= Set(serialized, "_purposes", PURPOSES);
            if (!different) return false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(asset);
            return true;
        }

        private static bool AddToLibrary(WorldLocationDefinitionLibrary library, string id)
        {
            var asset = AssetDatabase.LoadAssetAtPath<WorldLocationDefinition>($"{FOLDER}/WorldLocation_{id}.asset");
            foreach (var definition in library.GetAllDefinitions())
                if (definition == asset) return false;

            var serialized = new SerializedObject(library);
            var list = serialized.FindProperty("_definitions");
            list.arraySize++;
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = asset;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(library);
            return true;
        }

        private static bool SetStartingLocation(RaceDefinition race, string id)
        {
            if (race.StartingLocationID == id) return false;
            var serialized = new SerializedObject(race);
            serialized.FindProperty("_startingLocationID").stringValue = id;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(race);
            return true;
        }

        private static bool Set(SerializedObject serialized, string field, string value)
        {
            var property = serialized.FindProperty(field);
            if (property.stringValue == value) return false;
            property.stringValue = value;
            return true;
        }

        private static bool Set(SerializedObject serialized, string field, double value)
        {
            var property = serialized.FindProperty(field);
            if (property.doubleValue == value) return false;
            property.doubleValue = value;
            return true;
        }

        private static bool Set(SerializedObject serialized, string field, float value)
        {
            var property = serialized.FindProperty(field);
            if (property.floatValue == value) return false;
            property.floatValue = value;
            return true;
        }

        private static bool Set(SerializedObject serialized, string field, int value)
        {
            var property = serialized.FindProperty(field);
            if (property.intValue == value) return false;
            property.intValue = value;
            return true;
        }
    }
}
