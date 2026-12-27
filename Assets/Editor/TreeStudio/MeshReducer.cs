using System.Collections.Generic;
using UnityEngine;

namespace Game.Editor.TreeStudio
{
    /// <summary>
    /// Takes triangles out of a mesh, always where the shape loses least (Garland and Heckbert's quadric error). It can be asked again
    /// and again for fewer.
    /// </summary>
    internal sealed class MeshReducer
    {
        // The sum of squared distances to a set of planes, as the ten different numbers of a symmetric 4 x 4 matrix.
        private struct Quadric
        {
            public double A, B, C, D, E, F, G, H, I, J;

            public void Add(Quadric q)
            {
                A += q.A; B += q.B; C += q.C; D += q.D; E += q.E; F += q.F; G += q.G; H += q.H; I += q.I; J += q.J;
            }

            public static Quadric Plane(Vector3 n, Vector3 on, double weight)
            {
                double a = n.x, b = n.y, c = n.z, d = -(a * on.x + b * on.y + c * on.z);
                return new Quadric
                {
                    A = a * a * weight, B = a * b * weight, C = a * c * weight, D = a * d * weight, E = b * b * weight,
                    F = b * c * weight, G = b * d * weight, H = c * c * weight, I = c * d * weight, J = d * d * weight
                };
            }

            public double Error(Vector3 p)
            {
                double x = p.x, y = p.y, z = p.z;
                return A * x * x + E * y * y + H * z * z + 2.0 * (B * x * y + C * x * z + F * y * z + D * x + G * y + I * z) + J;
            }

            // The place with the least error, where the planes settle one.
            public bool Best(out Vector3 p)
            {
                double c0 = E * H - F * F, c1 = C * F - B * H, c2 = B * F - C * E, det = A * c0 + B * c1 + C * c2;
                p = Vector3.zero;
                double size = A + E + H;
                if (det < 1e-5 * size * size * size) return false;
                double x = -D, y = -G, z = -I;
                p = new Vector3((float)((c0 * x + c1 * y + c2 * z) / det),
                    (float)((c1 * x + (A * H - C * C) * y + (B * C - A * F) * z) / det),
                    (float)((c2 * x + (B * C - A * F) * y + (A * E - B * B) * z) / det));
                return true;
            }
        }

        private struct Move
        {
            public double Cost;
            public int From, To, Stamp;
            public Vector3 At;
        }

        private const int ROUNDS = 5;

        private readonly List<Vector3> _points;
        private readonly Quadric[] _errors;
        private readonly int[] _faces;
        private readonly bool[] _gone;               // faces
        private readonly List<int>[] _round;         // the faces round each point
        private readonly int[] _stamps;              // raised whenever a point moves, so that older plans for it are void
        private readonly List<Move> _heap = new List<Move>();
        private readonly float _bottom;
        private int _left;
        private float _strict = 1f;

        internal MeshReducer(List<Vector3> points, List<int> faces, float bottom)
        {
            _points = new List<Vector3>(points);
            _faces = faces.ToArray();
            _bottom = bottom;
            _left = _faces.Length / 3;
            _gone = new bool[_left];
            _errors = new Quadric[points.Count];
            _round = new List<int>[points.Count];
            _stamps = new int[points.Count];
            for (int i = 0; i < points.Count; i++) _round[i] = new List<int>(8);
            Dictionary<(int, int), int> edges = new Dictionary<(int, int), int>(_faces.Length);
            for (int f = 0; f < _left; f++)
            {
                Vector3 normal = Vector3.Cross(P(f, 1) - P(f, 0), P(f, 2) - P(f, 0));
                float area = normal.magnitude;
                Quadric plane = area > 1e-12f ? Quadric.Plane(normal / area, P(f, 0), area) : default;
                for (int k = 0; k < 3; k++)
                {
                    int a = _faces[f * 3 + k], b = _faces[f * 3 + (k + 1) % 3];
                    _round[a].Add(f);
                    _errors[a].Add(plane);
                    edges.TryGetValue((Mathf.Min(a, b), Mathf.Max(a, b)), out int seen);
                    edges[(Mathf.Min(a, b), Mathf.Max(a, b))] = seen + 1;
                }
            }
            // The rim under the ground may shorten, but not rise.
            foreach (KeyValuePair<(int, int), int> edge in edges)
            {
                if (edge.Value != 1) continue;
                (int a, int b) = edge.Key;
                float length = (_points[a] - _points[b]).sqrMagnitude;
                Quadric level = Quadric.Plane(Vector3.up, _points[a], length * 2.0);
                _errors[a].Add(level);
                _errors[b].Add(level);
            }
        }

        private Vector3 P(int face, int corner) => _points[_faces[face * 3 + corner]];

        internal void Reduce(int triangles)
        {
            // A merge that was refused may be fine once its neighbours have moved, so all of them are planned again, less and less
            // strictly. In the last round even holes may close: far off nobody sees how.
            for (int round = 0; round < ROUNDS && _left > triangles; round++)
            {
                _strict = 1f - round / (ROUNDS - 1f);
                PlanAll();
                while (_left > triangles && _heap.Count > 0)
                {
                    Move move = Pop();
                    if (move.Stamp != _stamps[move.From] + _stamps[move.To] || _round[move.From].Count == 0 || _round[move.To].Count == 0) continue;
                    if (!Joined(move.From, move.To) || _strict > 0f && Tears(move.From, move.To) || Turns(move.From, move.To, move.At) || Turns(move.To, move.From, move.At)) continue;
                    Merge(move.From, move.To, move.At);
                }
            }
        }

        private void PlanAll()
        {
            _heap.Clear();
            HashSet<(int, int)> seen = new HashSet<(int, int)>();
            for (int f = 0; f < _gone.Length; f++)
            {
                if (_gone[f]) continue;
                for (int k = 0; k < 3; k++)
                {
                    int a = _faces[f * 3 + k], b = _faces[f * 3 + (k + 1) % 3];
                    if (seen.Add((Mathf.Min(a, b), Mathf.Max(a, b)))) Plan(a, b);
                }
            }
        }

        internal void Read(out List<Vector3> points, out List<int> faces)
        {
            points = new List<Vector3>();
            faces = new List<int>();
            int[] at = new int[_points.Count];
            for (int f = 0; f < _gone.Length; f++)
            {
                // Nothing can be seen of what lies wholly along the bottom.
                if (_gone[f] || Mathf.Max(P(f, 0).y, Mathf.Max(P(f, 1).y, P(f, 2).y)) < _bottom * 0.97f) continue;
                for (int k = 0; k < 3; k++)
                {
                    int p = _faces[f * 3 + k];
                    if (at[p] == 0)
                    {
                        points.Add(_points[p]);
                        at[p] = points.Count;
                    }
                    faces.Add(at[p] - 1);
                }
            }
        }

        private void Plan(int a, int b)
        {
            Quadric sum = _errors[a];
            sum.Add(_errors[b]);
            Vector3 middle = (_points[a] + _points[b]) * 0.5f, at = middle;
            double cost = sum.Error(middle);
            void Try(Vector3 p)
            {
                double other = sum.Error(p);
                if (other < cost) { cost = other; at = p; }
            }
            Try(_points[a]);
            Try(_points[b]);
            float length = (_points[a] - _points[b]).magnitude;
            if (sum.Best(out Vector3 best) && (best - middle).magnitude < length * 1.5f) Try(best);
            // Long thin triangles cost a little too, so that flat sides are cut up evenly.
            Push(new Move { Cost = Mathf.Max(0f, (float)cost) + 1e-5 * length * length * length * length, From = a, To = b, Stamp = _stamps[a] + _stamps[b], At = at });
        }

        private bool Joined(int a, int b)
        {
            foreach (int f in _round[a])
                if (Has(f, b)) return true;
            return false;
        }

        private bool Has(int f, int p) => _faces[f * 3] == p || _faces[f * 3 + 1] == p || _faces[f * 3 + 2] == p;

        // Two points may only merge when they have no more neighbours in common than the faces between them.
        private bool Tears(int a, int b)
        {
            int between = 0, common = 0;
            HashSet<int> near = new HashSet<int>();
            foreach (int f in _round[a])
            {
                if (Has(f, b)) between++;
                for (int k = 0; k < 3; k++) near.Add(_faces[f * 3 + k]);
            }
            HashSet<int> counted = new HashSet<int> { a, b };
            foreach (int f in _round[b])
                for (int k = 0; k < 3; k++)
                    if (near.Contains(_faces[f * 3 + k]) && counted.Add(_faces[f * 3 + k])) common++;
            return common != between;
        }

        // Whether a face would turn over, or become a sliver, if this point moved there.
        private bool Turns(int point, int other, Vector3 to)
        {
            foreach (int f in _round[point])
            {
                if (Has(f, other)) continue;
                int k = _faces[f * 3] == point ? 0 : _faces[f * 3 + 1] == point ? 1 : 2;
                Vector3 b = P(f, (k + 1) % 3), c = P(f, (k + 2) % 3);
                Vector3 before = Vector3.Cross(b - _points[point], c - _points[point]), after = Vector3.Cross(b - to, c - to);
                float longest = Mathf.Max((b - to).sqrMagnitude, Mathf.Max((c - to).sqrMagnitude, (b - c).sqrMagnitude));
                if (after.magnitude < longest * 0.06f * _strict || Vector3.Dot(before, after) < 0.25f * _strict * before.magnitude * after.magnitude) return true;
            }
            return false;
        }

        private void Merge(int from, int to, Vector3 at)
        {
            _points[to] = at;
            _errors[to].Add(_errors[from]);
            foreach (int f in _round[from])
            {
                if (Has(f, to))
                {
                    _gone[f] = true;
                    _left--;
                    for (int k = 0; k < 3; k++)
                        if (_faces[f * 3 + k] != from) _round[_faces[f * 3 + k]].Remove(f);
                    continue;
                }
                for (int k = 0; k < 3; k++)
                    if (_faces[f * 3 + k] == from) _faces[f * 3 + k] = to;
                _round[to].Add(f);
            }
            _round[from].Clear();
            _stamps[from]++;
            _stamps[to]++;
            HashSet<int> near = new HashSet<int>();
            foreach (int f in _round[to])
                for (int k = 0; k < 3; k++)
                    if (_faces[f * 3 + k] != to && near.Add(_faces[f * 3 + k])) Plan(_faces[f * 3 + k], to);
        }

        #region Heap

        private void Push(Move move)
        {
            _heap.Add(move);
            int i = _heap.Count - 1;
            while (i > 0 && _heap[(i - 1) / 2].Cost > move.Cost)
            {
                _heap[i] = _heap[(i - 1) / 2];
                i = (i - 1) / 2;
            }
            _heap[i] = move;
        }

        private Move Pop()
        {
            Move top = _heap[0], last = _heap[_heap.Count - 1];
            _heap.RemoveAt(_heap.Count - 1);
            if (_heap.Count == 0) return top;
            int i = 0;
            while (true)
            {
                int child = i * 2 + 1;
                if (child >= _heap.Count) break;
                if (child + 1 < _heap.Count && _heap[child + 1].Cost < _heap[child].Cost) child++;
                if (_heap[child].Cost >= last.Cost) break;
                _heap[i] = _heap[child];
                i = child;
            }
            _heap[i] = last;
            return top;
        }

        #endregion
    }
}
