using System;
using System.Collections.Generic;

namespace Game.Editor.WorldEditorV2.Data
{
    internal static class GeologyRegionGrowth
    {
        private static readonly int[] DX = { -1, 1, 0, 0, -1, 1, -1, 1 };
        private static readonly int[] DZ = { 0, 0, -1, 1, -1, -1, 1, 1 };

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

        internal static GeologyRegionGrid Build(GeologyStructuralField field,
            GeologyDocument.Settings settings, Action<string,float> progress, out Seed[] seeds)
        {
            var w = field.Width; var d = field.Depth; var n = checked(w * d);
            var dx = field.SpacingX; var dz = field.SpacingZ;
            var heights = new double[n];
            var samples = new GeologyStructuralField.Sample[n];
            var weak = new bool[n]; var core = new bool[n]; var mountain = new bool[n];
            var seen = new bool[n];
            var hops = new int[n]; var queue = new int[n]; var owners = new int[n];
            var list = new List<Seed>();
            var head = 0; var tail = 0;
            for (var p = 0; p < n; p++)
            {
                if ((p & 1023) == 0) progress?.Invoke("Identify existing mountain terrain", p / (float)n);
                var h = heights[p] = field.ElevationAt(p % w, p / w);
                var s = samples[p] = field.SampleAt(p % w, p / w);
                weak[p] = h >= 80d && (s.Relief >= 20d || h >= 220d)
                    && s.Position >= -100d;
                core[p] = weak[p] && (h >= 200d && s.Relief >= 40d || h >= 350d);
                hops[p] = -1; owners[p] = -1;
                if (!core[p]) continue;
                mountain[p] = true; hops[p] = 0; queue[tail++] = p;
            }

            // Expand strong cores only through supported highland/foothill
            // cells. Maximum fringe path <= 2500m using largest edge.
            var maxHops = (int)Math.Clamp(Math.Floor(2500d / Math.Sqrt(dx * dx + dz * dz)), 0d, n);
            while (head < tail)
            {
                if ((head & 1023) == 0) progress?.Invoke("Connect supported mountain flanks", head / (float)n);
                var p = queue[head++];
                if (hops[p] >= maxHops) continue;
                for (var k = 0; k < 8; k++)
                {
                    var q = Neighbour(p,k,w,d);
                    if (q < 0 || !weak[q] || hops[q] >= 0 || !CornerAllowed(p,k,w,weak)) continue;
                    hops[q] = hops[p] + 1;
                    mountain[q] = true; queue[tail++] = q;
                }
            }

            // One region seed and fixed ownership for each meaningful
            // connected mountain system. Small fragments remain growable.
            for (var start = 0; start < n; start++)
            {
                if ((start & 1023) == 0) progress?.Invoke("Assign coherent mountain systems", start / (float)n);
                if (!mountain[start] || seen[start]) continue;
                head = 0; tail = 0; queue[tail++] = start; seen[start] = true;
                var strong = 0; var anchor = -1; var best = double.NegativeInfinity;
                while (head < tail)
                {
                    var p = queue[head++];
                    if ((head & 1023) == 0) progress?.Invoke("Trace mountain system", start / (float)n);
                    if (core[p])
                    {
                        strong++;
                        var score = heights[p] + samples[p].Relief;
                        if (score > best || score == best && p < anchor) { anchor = p; best = score; }
                    }
                    for (var k = 0; k < 8; k++)
                    {
                        var q = Neighbour(p,k,w,d);
                        if (q < 0 || !mountain[q] || seen[q] || !CornerAllowed(p,k,w,mountain)) continue;
                        seen[q] = true; queue[tail++] = q;
                    }
                }
                if (strong < 4) continue;
                if (list.Count == GeologyDocument.MAX_PROVINCES)
                    throw new InvalidOperationException("Too many connected mountain systems.");
                var id = list.Count;
                list.Add(new Seed(anchor,true));
                for (var i = 0; i < tail; i++) owners[queue[i]] = id;
            }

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
                    var stepX = DX[k]*dx; var stepZ = DZ[k]*dz;
                    var length = Math.Sqrt(stepX*stepX+stepZ*stepZ);
                    // Doubled-angle edge direction: azimuth from +Z.
                    var cos2 = (stepZ*stepZ-stepX*stepX)/(length*length);
                    var sin2 = 2d*stepX*stepZ/(length*length);
                    var ax = .5d*(samples[p].AxisX+samples[q].AxisX);
                    var ay = .5d*(samples[p].AxisY+samples[q].AxisY);
                    var coherence = Math.Sqrt(ax*ax+ay*ay);
                    var transverse = Math.Max(0d,.5d*(coherence-ax*cos2-ay*sin2));
                    var factor = 1d + .012d*Math.Abs(heights[p]-heights[q])
                        + .02d*Math.Abs(samples[p].Relief-samples[q].Relief)
                        + 2d*Math.Abs(samples[p].Basin-samples[q].Basin)
                        + (settings.Elongation-1d)*transverse;
                    var cost = current.Cost + length*factor;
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
