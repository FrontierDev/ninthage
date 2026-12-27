using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>Logs in the open scene: every form of one wood in a row, or loose groups of several woods. They lie along the ground and wear it.</summary>
    internal sealed class LogPreview : PlantScene
    {
        private const int FEWEST = 2, MOST = 5;      // in a group
        private const float BESIDE = 0.8f;           // metres to either side of a log at which the ground is measured

        // A log that rows and groups are made of.
        private readonly struct Template
        {
            public readonly GameObject Log;
            public readonly LogForm Form;
            public readonly float Half;              // of its longest side

            public Template(GameObject log, LogForm form)
            {
                Log = log;
                Form = form;
                var size = log.GetComponentInChildren<MeshFilter>().sharedMesh.bounds.size;
                Half = 0.5f * Mathf.Max(size.x, size.z);
            }
        }

        private readonly Dictionary<LogSpecies, Material> _worn = new();
        private bool _holding;

        /// <summary>Builds the preview again round a spot. False when the shader is missing.</summary>
        internal bool Show(LogSpecies selected, IReadOnlyList<LogSpecies> all, SceneLayout layout, Vector3 spot)
        {
            Begin();
            _holding = TerrainFaces.Hold();
            var templates = new List<Template>();
            foreach (var species in layout == SceneLayout.Row ? new[] { selected } : all)
                if (!TryBuild(species, layout == SceneLayout.Row ? species.Variants : Mathf.Min(2, species.Variants), templates))
                {
                    Clear();
                    return false;
                }
            if (layout == SceneLayout.Row) PlaceRow(templates, spot);
            else PlaceGroups(templates, spot);
            Finish();
            return true;
        }

        /// <summary>Shows new colours on the logs that lie there.</summary>
        internal void Recolour(LogSpecies species)
        {
            if (_worn.TryGetValue(species, out var material)) TreeBaker.Colour(material, species);
        }

        internal override void Clear()
        {
            base.Clear();
            _worn.Clear();
            if (_holding) TerrainFaces.Release();
            _holding = false;
        }

        // Logs look for their tile once they lie.
        protected override void Finish()
        {
            foreach (var log in Things()) TreeBaker.FollowGround(log);
            base.Finish();
        }

        private bool TryBuild(LogSpecies species, int variants, List<Template> templates)
        {
            var material = TreeBaker.NewLogMaterial(species);
            if (material == null) return false;
            Own(material);
            _worn[species] = material;
            foreach (LogForm form in System.Enum.GetValues(typeof(LogForm)))
                for (var i = 0; i < variants; i++) templates.Add(new Template(Adopt(TreeBaker.Build(species.Log(form, i), form, $"{species.name} {i + 1}", material)), form));
            return true;
        }

        private static void PlaceRow(List<Template> templates, Vector3 spot)
        {
            var length = 0f;
            foreach (var template in templates) length += Room(template);
            var x = -length * 0.5f;
            foreach (var template in templates)
            {
                Lay(template.Log, template, spot + Vector3.right * (x + Room(template) * 0.5f), 0f, 1f);
                x += Room(template);
            }
        }

        private static float Room(Template template) => template.Half * 2f + 1.5f;

        // One long log, and stumps and shorter pieces beside it.
        private static void PlaceGroups(List<Template> templates, Vector3 spot)
        {
            var random = new TreeRng(9);
            var main = templates.FindAll(template => template.Form == LogForm.Broken || template.Form == LogForm.Hollow);
            var others = templates.FindAll(template => template.Form != LogForm.Broken && template.Form != LogForm.Hollow);
            foreach (var middle in Groups(spot, 3f, random))
            {
                var first = main[(int)(random.Value() * main.Count)];
                var turn = random.Range(0f, 360f);
                Copy(first, middle, turn, random);
                var beside = Quaternion.Euler(0f, turn, 0f) * Vector3.forward;
                var count = FEWEST + (int)(random.Value() * (MOST - FEWEST + 1));
                for (var i = 1; i < count; i++)
                {
                    var other = others[(int)(random.Value() * others.Count)];
                    var away = 2f + other.Half + random.Range(0f, 3f);
                    var along = Vector3.Cross(Vector3.up, beside) * random.Range(-first.Half, first.Half);
                    Copy(other, middle + along + beside * (i % 2 == 0 ? away : -away), random.Range(0f, 360f), random);
                }
            }
            foreach (var template in templates) template.Log.SetActive(false);
        }

        private static void Copy(Template template, Vector3 at, float turn, TreeRng random) =>
            Lay(Object.Instantiate(template.Log, template.Log.transform.parent), template, at, turn, random.Range(0.85f, 1.15f));

        // Stumps stand upright; everything else lies along the ground.
        private static void Lay(GameObject log, Template template, Vector3 at, float turn, float scale)
        {
            Stand(log, at, turn, scale);
            if (template.Form == LogForm.Stump) return;
            var half = template.Half * scale * 0.8f;
            log.transform.rotation = Quaternion.FromToRotation(Vector3.up, GroundNormal(log.transform, half, half, BESIDE)) * log.transform.rotation;
        }
    }
}
