using UnityEditor;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Tools/Structures/Make shader test wall: puts twelve square walls in the open scene, one for each layer of "Ninth Age/Structure", to
    /// judge the shader before any building exists. The meshes are not saved. Delete the "Structure test" object when done.
    /// </summary>
    internal static class StructureShaderTest
    {
        private const string SHADER = "Ninth Age/Structure";
        private const float SIDE = 3f, GAP = 0.6f;
        // unit height, unit length for each layer: stone, rubble, plaster, plank, log, shingle, thatch, tile, slate, trim, glass, iron
        private static readonly Vector2[] Units =
        {
            new(0.22f, 0.45f), new(0f, 0.5f), new(0.22f, 0.34f), new(0.6f, 0.16f), new(0.3f, 0f),
            new(0.18f, 0.16f), new(0.35f, 0f), new(0.2f, 0.22f), new(0.18f, 0.3f), new(0.3f, 0.3f), new(0.16f, 0.11f), new(0.3f, 0.3f),
        };

        [MenuItem("Tools/Structures/Make shader test wall")]
        private static void Make()
        {
            var shader = Shader.Find(SHADER);
            if (shader == null)
            {
                Debug.LogError($"{SHADER} is not there. Is StructureSurface.hlsl next to Structure.shader?");
                return;
            }

            var root = new GameObject("Structure test");
            Undo.RegisterCreatedObjectUndo(root, "Make shader test wall");
            var material = new Material(shader) { name = "structure_test" };
            for (var layer = 0; layer < Units.Length; layer++)
            {
                var wall = new GameObject($"Layer {layer}", typeof(MeshFilter), typeof(MeshRenderer));
                wall.transform.SetParent(root.transform, false);
                wall.transform.localPosition = new Vector3(layer * (SIDE + GAP), 0f, 0f);
                wall.GetComponent<MeshFilter>().sharedMesh = Wall(layer);
                wall.GetComponent<MeshRenderer>().sharedMaterial = material;
            }

            Selection.activeGameObject = root;
        }

        private static Mesh Wall(int layer)
        {
            var mesh = new Mesh { name = $"structure_test_{layer}" };
            mesh.SetVertices(new[] { new Vector3(0f, 0f, 0f), new Vector3(SIDE, 0f, 0f), new Vector3(SIDE, SIDE, 0f), new Vector3(0f, SIDE, 0f) });
            mesh.SetNormals(new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back });
            // cross(normal, tangent) * w must point up: cross(back, right) = down, so w is -1
            var tangent = new Vector4(1f, 0f, 0f, -1f);
            mesh.SetTangents(new[] { tangent, tangent, tangent, tangent });
            mesh.SetUVs(0, new[] { new Vector2(0f, 0f), new Vector2(SIDE, 0f), new Vector2(SIDE, SIDE), new Vector2(0f, SIDE) });
            var unit = new Vector4(layer, Units[layer].x, Units[layer].y, 1f + layer);
            mesh.SetUVs(1, new[] { unit, unit, unit, unit });
            var colour = new Color(1f, 0.5f, 0f, 0f);
            mesh.SetColors(new[] { colour, colour, colour, colour });
            mesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
