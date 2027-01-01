using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Tools/Structures/Make test buildings: builds every preset of <see cref="StructurePresets"/> and two buildings derived from each
    /// into the open scene, one row per preset, then the tavern, castle tower and gatehouse standard, weathered, damaged and ruined.
    /// Each building is its bare shell with its kit parts (windows, doors, gates, dormers, chimneys, finials, merlons) as child objects, wearing one "Ninth Age/Structure" material, and logs their triangle counts. The meshes are
    /// not saved. Delete the "Structure test buildings" object when done.
    /// </summary>
    internal static class StructureTestBuildings
    {
        private const string SHADER = "Ninth Age/Structure";
        private const float GAP = 6f;
        private static readonly int[] DERIVED = { 108, 209 };
        private static readonly string[] DECAY_ROWS = { "Tavern", "Castle tower", "Gatehouse" };

        [MenuItem("Tools/Structures/Make test buildings")]
        private static void Make()
        {
            var shader = Shader.Find(SHADER);
            if (shader == null)
            {
                Debug.LogError($"{SHADER} is not there. Add Structure.shader first.");
                return;
            }

            var root = new GameObject("Structure test buildings");
            Undo.RegisterCreatedObjectUndo(root, "Make test buildings");
            var material = new Material(shader) { name = "structure_test_buildings" };
            var rows = new List<List<(string Label, StructurePlan Plan)>>();
            foreach (var name in StructurePresets.Names)
            {
                var preset = StructurePresets.Make(name);
                var row = new List<(string, StructurePlan)> { (name, preset) };
                foreach (var seed in DERIVED) row.Add(($"{name} (derived {seed})", preset.Derive(seed, 0.8f)));
                rows.Add(row);
            }

            // a few presets in every condition
            foreach (var name in DECAY_ROWS)
            {
                var row = new List<(string, StructurePlan)>();
                foreach (StructureCondition c in System.Enum.GetValues(typeof(StructureCondition)))
                {
                    var plan = StructurePresets.Make(name);
                    plan.Condition = c;
                    row.Add(($"{name} ({c})", plan));
                }

                rows.Add(row);
            }

            var dataCache = new Dictionary<string, StructureMeshData>();
            var meshCache = new Dictionary<string, Mesh>();
            var z = 0f;
            foreach (var row in rows)
            {
                var x = 0f;
                var rowDepth = 0f;
                foreach (var (label, plan) in row)
                {
                    var asm = StructureAssembly.Of(plan);
                    var go = new GameObject(label, typeof(MeshFilter), typeof(MeshRenderer));
                    go.transform.SetParent(root.transform, false);
                    var mesh = ToMesh(asm.Shell, "structure_test_" + label);
                    var size = mesh.bounds.size;
                    go.transform.localPosition = new Vector3(x + size.x * 0.5f - mesh.bounds.center.x, 0f, z - mesh.bounds.center.z);
                    x += size.x + GAP;
                    rowDepth = Mathf.Max(rowDepth, size.z);
                    go.GetComponent<MeshFilter>().sharedMesh = mesh;
                    Dress(go.GetComponent<MeshRenderer>(), material, plan.Condition);

                    // the kit parts, each its own object; parts with the same key share one mesh
                    var parts = new GameObject("Parts");
                    parts.transform.SetParent(go.transform, false);
                    var partTris = 0;
                    for (var i = 0; i < asm.Sockets.Count; i++)
                    {
                        var s = asm.Sockets[i];
                        var key = asm.Parts[i].Key(s);
                        if (!meshCache.TryGetValue(key, out var partMesh))
                            meshCache[key] = partMesh = ToMesh(StructureAssembly.PartMesh(asm.Parts[i], s, dataCache), "structure_part_" + key);
                        var part = new GameObject(s.Kind.ToString(), typeof(MeshFilter), typeof(MeshRenderer));
                        part.transform.SetParent(parts.transform, false);
                        part.transform.localPosition = s.Position;
                        part.transform.localRotation = Quaternion.LookRotation(new Vector3(s.Forward.x, 0f, s.Forward.z), Vector3.up);
                        part.GetComponent<MeshFilter>().sharedMesh = partMesh;
                        Dress(part.GetComponent<MeshRenderer>(), material, plan.Condition);
                        partTris += partMesh.triangles.Length / 3;
                    }

                    Debug.Log($"{label}: shell {asm.Shell.TriangleCount} triangles, {asm.Sockets.Count} parts ({partTris} triangles), {asm.Shell.PackedBytes() / 1024f:F0} KB shell");
                }

                z -= rowDepth + GAP;
            }

            Debug.Log($"Structure test buildings: {meshCache.Count} distinct part meshes.");
            Selection.activeGameObject = root;
        }

        // The shared material, aged and mossed for the building's condition.
        private static void Dress(MeshRenderer r, Material material, StructureCondition condition)
        {
            r.sharedMaterial = material;
            var look = StructureMesher.ConditionLook(condition);
            var block = new MaterialPropertyBlock();
            block.SetFloat("_Age", look.x);
            block.SetFloat("_Moss", look.y);
            r.SetPropertyBlock(block);
        }

        /// <summary>The mesh of a building or part, in the layout StructureSurface.hlsl reads.</summary>
        internal static Mesh ToMesh(StructureMeshData data, string name)
        {
            var mesh = new Mesh { name = name };
            mesh.indexFormat = data.VertexCount > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.SetVertices(data.Positions);
            mesh.SetNormals(data.Normals);
            mesh.SetTangents(data.Tangents);
            mesh.SetUVs(0, data.Uv0);
            mesh.SetUVs(1, data.Uv1);
            var colours = new List<Color>(data.Colors.Count);
            foreach (var c in data.Colors) colours.Add(new Color(c.x, c.y, c.z, c.w));
            mesh.SetColors(colours);
            mesh.SetTriangles(data.Indices, 0);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
