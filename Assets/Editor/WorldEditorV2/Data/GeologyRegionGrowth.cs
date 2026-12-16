using System;
using System.Collections.Generic;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class GeologyRegionGrowth
    {
        private static readonly int[] DX = { -1, 1, 0, 0, -1, 1, -1, 1 };
        private static readonly int[] DZ = { 0, 0, -1, 1, -1, -1, 1, 1 };

        private const double MIN_SADDLE_RELIEF = 100d;
        private const double MIN_SECONDARY_CORE_AREA = 3000000d;
        private const int MIN_PRIMARY_CORE_NODES = 4;
        private const double MAX_FOOTHILL_COST = 2500d;

        internal readonly struct Seed
        {
            internal readonly int Node;
            internal readonly bool Mountain;
            internal Seed(int node, bool mountain)
            {
                Node = node; Mountain = mountain;
            }
        }

        private static int Neighbour(int p, int dir, int w, int d)
        {
            var x = p % w + DX[dir];
            var z = p / w + DZ[dir];
            return x < 0 || x >= w || z < 0 || z >= d ? -1 : z * w + x;
        }

        private static bool CornerAllowed(int p, int dir, int w, bool[] mask)
        {
            if (dir < 4) return true;
            var x = p % w; var z = p / w;
            return mask[z * w + x + DX[dir]] || mask[(z + DZ[dir]) * w + x];
        }

        private static double EdgeCost(int p, int q, int direction, double dx, double dz,
            double[] heights, GeologyStructuralField.Sample[] samples, double elongation)
        {
            var stepX = DX[direction] * dx;
            var stepZ = DZ[direction] * dz;
            var length = Math.Sqrt(stepX * stepX + stepZ * stepZ);
            var cos2 = (stepZ * stepZ - stepX * stepX) / (length * length);
            var sin2 = 2d * stepX * stepZ / (length * length);
            var ax = .5d * (samples[p].AxisX + samples[q].AxisX);
            var ay = .5d * (samples[p].AxisY + samples[q].AxisY);
            var coherence = Math.Sqrt(ax * ax + ay * ay);
            var transverse = Math.Max(0d, .5d * (coherence - ax * cos2 - ay * sin2));
            var factor = 1d + .012d * Math.Abs(heights[p] - heights[q])
                + .02d * Math.Abs(samples[p].Relief - samples[q].Relief)
                + 2d * Math.Abs(samples[p].Basin - samples[q].Basin)
                + (elongation - 1d) * transverse;
            return length * factor;
        }

        private static int FindRoot(int[] parent, int node)
        {
            var root = node;
            while (parent[root] != root)
                root = parent[root];
            while (parent[node] != node)
            {
                var next = parent[node];
                parent[node] = root;
                node = next;
            }
            return root;
        }

        private static bool OlderPeak(int a, int b, double[] heights)
            => heights[a] > heights[b] || heights[a] == heights[b] && a < b;

        private static List<Seed> FindMountainSeeds(int w, int d, double dx, double dz,
            double[] heights, bool[] core, Action<string, float> progress)
        {
            var n = heights.Length;
            var order = new List<int>();
            for (var p = 0; p < n; p++)
                if (core[p]) order.Add(p);
            order.Sort((a, b) =>
            {
                var comparison = heights[b].CompareTo(heights[a]);
                return comparison != 0 ? comparison : a.CompareTo(b);
            });

            var parent = new int[n];
            var size = new int[n];
            var peak = new int[n];
            Array.Fill(parent, -1);
            var seeds = new List<Seed>();
            var minSecondary = (int)Math.Clamp(
                Math.Ceiling(MIN_SECONDARY_CORE_AREA / (dx * dz)),
                MIN_PRIMARY_CORE_NODES, (double)n + 1d);

            void AddSeed(int node)
            {
                if (seeds.Count >= GeologyDocument.MAX_PROVINCES)
                    throw new InvalidOperationException("Too many distinct mountain regions.");
                seeds.Add(new Seed(node, true));
            }

            // Descending superlevel-set merge tree. A losing summit's
            // prominence is measured at its first connection to an older peak.
            for (var i = 0; i < order.Count; i++)
            {
                if ((i & 1023) == 0)
                    progress?.Invoke("Separate mountain ranges at saddles", i / (float)order.Count);
                var p = order[i];
                parent[p] = p;
                size[p] = 1;
                peak[p] = p;
                for (var k = 0; k < 4; k++)
                {
                    var q = Neighbour(p, k, w, d);
                    if (q < 0 || parent[q] < 0) continue;
                    var a = FindRoot(parent, p);
                    var b = FindRoot(parent, q);
                    if (a == b) continue;

                    var older = OlderPeak(peak[a], peak[b], heights) ? a : b;
                    var younger = older == a ? b : a;
                    var summit = peak[younger];
                    var saddleRelief = heights[summit] - heights[p];
                    if (saddleRelief >= MIN_SADDLE_RELIEF && size[younger] >= minSecondary)
                        AddSeed(summit);

                    // Union by size, independent of which peak survives.
                    var survivor = peak[older];
                    var root = size[a] >= size[b] ? a : b;
                    var child = root == a ? b : a;
                    parent[child] = root;
                    size[root] += size[child];
                    peak[root] = survivor;
                }
            }

            // Every significant disconnected core component gets its highest
            // summit, even if it never joins another component in the core mask.
            foreach (var p in order)
                if (parent[p] == p && size[p] >= MIN_PRIMARY_CORE_NODES)
                    AddSeed(peak[p]);

            // Stable IDs independent of merge order and queue internals.
            seeds.Sort((a, b) => a.Node.CompareTo(b.Node));
            return seeds;
        }

        private static void AssignMountainCores(int w, int d, double dx, double dz,
            double[] heights, GeologyStructuralField.Sample[] samples, bool[] core,
            List<Seed> seeds, int[] owners, double elongation, Action<string, float> progress)
        {
            var n = heights.Length;
            var level = new double[n];
            var distance = new double[n];
            var settled = new bool[n];
            Array.Fill(level, double.NegativeInfinity);
            Array.Fill(distance, double.PositiveInfinity);
            var pending = new SortedSet<(double NegativeLevel, double Cost, int ID, int Node)>();
            for (var id = 0; id < seeds.Count; id++)
            {
                var p = seeds[id].Node;
                owners[p] = id;
                level[p] = heights[p];
                distance[p] = 0d;
                pending.Add((-level[p], 0d, id, p));
            }

            var completed = 0;
            while (pending.Count > 0)
            {
                if ((completed & 1023) == 0)
                    progress?.Invoke("Assign individual mountain cores", completed / (float)n);
                var current = pending.Min;
                pending.Remove(current);
                var p = current.Node;
                settled[p] = true;
                completed++;

                for (var k = 0; k < 4; k++)
                {
                    var q = Neighbour(p, k, w, d);
                    if (q < 0 || !core[q] || settled[q] || distance[q] == 0d) continue;
                    var candidateLevel = Math.Min(level[p], heights[q]);
                    var cost = current.Cost + EdgeCost(p, q, k, dx, dz, heights, samples, elongation);
                    if (candidateLevel < level[q]
                        || candidateLevel == level[q] && (cost > distance[q]
                            || cost == distance[q] && current.ID >= owners[q])) continue;

                    if (double.IsFinite(distance[q]))
                        pending.Remove((-level[q], distance[q], owners[q], q));
                    owners[q] = current.ID;
                    level[q] = candidateLevel;
                    distance[q] = cost;
                    pending.Add((-candidateLevel, cost, current.ID, q));
                }
            }
        }

        private static void ExpandMountainFoothills(int w, int d, double dx, double dz,
            double[] heights, GeologyStructuralField.Sample[] samples, bool[] weak,
            int[] owners, double elongation, Action<string, float> progress)
        {
            var n = heights.Length;
            var distance = new double[n];
            var pending = new SortedSet<(double Cost, int ID, int Node)>();
            for (var p = 0; p < n; p++)
            {
                distance[p] = owners[p] >= 0 ? 0d : double.PositiveInfinity;
                if (owners[p] >= 0)
                    pending.Add((0d, owners[p], p));
            }

            var completed = 0;
            while (pending.Count > 0)
            {
                if ((completed & 1023) == 0)
                    progress?.Invoke("Grow separate mountain foothills", completed / (float)n);
                var current = pending.Min;
                pending.Remove(current);
                completed++;
                var p = current.Node;
                for (var k = 0; k < 8; k++)
                {
                    var q = Neighbour(p, k, w, d);
                    if (q < 0 || !weak[q] || distance[q] == 0d
                        || !CornerAllowed(p, k, w, weak)) continue;
                    if (k >= 4)
                    {
                        var x = p % w;
                        var z = p / w;
                        var a = z * w + x + DX[k];
                        var b = (z + DZ[k]) * w + x;
                        // At least one orthogonal corner must be traversable:
                        // weak terrain and not a foreign immutable core.
                        var passA = weak[a] && (distance[a] != 0d || owners[a] == current.ID);
                        var passB = weak[b] && (distance[b] != 0d || owners[b] == current.ID);
                        if (!passA && !passB) continue;
                    }

                    var cost = current.Cost + EdgeCost(p, q, k, dx, dz, heights, samples, elongation);
                    if (cost > MAX_FOOTHILL_COST || cost > distance[q]
                        || cost == distance[q] && current.ID >= owners[q]) continue;
                    if (double.IsFinite(distance[q]))
                        pending.Remove((distance[q], owners[q], q));
                    distance[q] = cost;
                    owners[q] = current.ID;
                    pending.Add((cost, current.ID, q));
                }
            }
        }

        internal static GeologyRegionGrid Build(GeologyStructuralField field,
            GeologyDocument.Settings settings, Action<string,float> progress, out Seed[] seeds)
        {
            var w = field.Width;
            var d = field.Depth;
            var n = checked(w * d);
            var dx = field.SpacingX;
            var dz = field.SpacingZ;
            var heights = new double[n];
            var samples = new GeologyStructuralField.Sample[n];
            var weak = new bool[n];
            var core = new bool[n];
            var owners = new int[n];
            for (var p = 0; p < n; p++)
            {
                if ((p & 1023) == 0)
                    progress?.Invoke("Identify existing mountain terrain", p / (float)n);
                var h = heights[p] = field.ElevationAt(p % w, p / w);
                var s = samples[p] = field.SampleAt(p % w, p / w);
                weak[p] = h >= 80d && (s.Relief >= 20d || h >= 220d)
                    && s.Position >= -100d;
                core[p] = weak[p] && (h >= 200d && s.Relief >= 40d || h >= 350d);
                owners[p] = -1;
            }

            var list = FindMountainSeeds(w, d, dx, dz, heights, core, progress);
            AssignMountainCores(w, d, dx, dz, heights, samples, core,
                list, owners, settings.Elongation, progress);
            ExpandMountainFoothills(w, d, dx, dz, heights, samples, weak,
                owners, settings.Elongation, progress);

            // Distribute non-mountain seeds. Select one eligible source
            // vertex in each nonempty macro cell, not a seed in a mountain.
            var nx = (int)Math.Clamp(Math.Ceiling(field.ExtentX / settings.ProvinceSpacing),1d,w);
            var nz = (int)Math.Clamp(Math.Ceiling(field.ExtentZ / settings.ProvinceSpacing),1d,d);
            for (var j = 0; j < nz; j++)
            for (var i = 0; i < nx; i++)
            {
                var cell = j * nx + i;
                if ((cell & 31) == 0) progress?.Invoke("Seed lowlands and basins", cell / (float)(nx*nz));
                var x0 = i * w / nx; var x1 = (i+1) * w / nx;
                var z0 = j * d / nz; var z1 = (j+1) * d / nz;
                var tx = x0 + (x1-x0-1) * (.25d + .5d *
                    GeologyProvinceGenerator.Unit(GeologyProvinceGenerator.Hash(settings.Seed,cell,21)));
                var tz = z0 + (z1-z0-1) * (.25d + .5d *
                    GeologyProvinceGenerator.Unit(GeologyProvinceGenerator.Hash(settings.Seed,cell,22)));
                var best = double.PositiveInfinity; var anchor = -1;
                for (var z = z0; z < z1; z++)
                for (var x = x0; x < x1; x++)
                {
                    var p = z*w+x;
                    if (owners[p] >= 0) continue;
                    var ex = (x-tx)*dx; var ez = (z-tz)*dz;
                    var cost = Math.Sqrt(ex*ex+ez*ez)/settings.ProvinceSpacing
                        + .005d*samples[p].Relief - .25d*samples[p].Basin;
                    if (cost < best) { best = cost; anchor = p; }
                }
                if (anchor < 0) continue;
                if (list.Count == GeologyDocument.MAX_PROVINCES)
                    throw new InvalidOperationException("Too many geological regions. Increase lowland seed spacing.");
                owners[anchor] = list.Count;
                list.Add(new Seed(anchor,false));
            }

            // Every core/flank cell is an initial source of the SAME mountain
            // ID; all fixed sources have cost zero and cannot be overwritten.
            // One queue entry per unsettled vertex. Tuple comparison is
            // lexicographic cost, owner ID, node index (deterministic ties).
            var distance = new double[n];
            var pending = new SortedSet<(double Cost,int ID,int Node)>();
            for (var p = 0; p < n; p++)
            {
                distance[p] = owners[p] >= 0 ? 0d : double.PositiveInfinity;
                if (owners[p] >= 0) pending.Add((0d,owners[p],p));
            }
            var completed = 0;
            while (pending.Count > 0)
            {
                if ((completed & 1023) == 0) progress?.Invoke("Grow terrain-constrained geological regions", completed / (float)n);
                var current = pending.Min;
                pending.Remove(current);
                completed++;
                var p = current.Node;
                for (var k = 0; k < 8; k++)
                {
                    var q = Neighbour(p,k,w,d);
                    if (q < 0 || distance[q] == 0d) continue;
                    // Do not jump diagonally through a fixed mountain corner.
                    if (k >= 4)
                    {
                        var x = p % w; var z = p / w;
                        var a = z*w+x+DX[k]; var b = (z+DZ[k])*w+x;
                        if (distance[a] == 0d && owners[a] != current.ID
                            && distance[b] == 0d && owners[b] != current.ID) continue;
                    }
                    var cost = current.Cost + EdgeCost(p, q, k, dx, dz, heights, samples, settings.Elongation);
                    if (cost > distance[q] || cost == distance[q] && current.ID >= owners[q]) continue;
                    if (double.IsFinite(distance[q]))
                        pending.Remove((distance[q],owners[q],q));
                    distance[q] = cost; owners[q] = current.ID;
                    pending.Add((cost,current.ID,q));
                }
            }

            var labels = new byte[n];
            for (var p = 0; p < n; p++)
            {
                if (owners[p] < 0) throw new InvalidOperationException("Incomplete geological region growth.");
                labels[p] = checked((byte)owners[p]);
            }
            seeds = list.ToArray();
            progress?.Invoke("Geological regions assigned",1f);
            return new GeologyRegionGrid(w,d,labels);
        }
    }
}
