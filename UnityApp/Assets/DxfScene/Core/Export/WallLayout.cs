using System;
using System.Collections.Generic;
using System.Linq;

namespace DxfScene.Core.Export
{
    /// <summary>
    /// 벽 선분을 끝점 기준으로 연결해 다중점 경로로 만든다.
    /// Dxf2Json (frontend/src/layoutExport.ts mergeConnectedWallGroupsForLayout) 과 같은 규칙:
    /// 끝점 간 0.25m 이내면 연결, 한붓그리기가 가능할 때만 하나의 경로로 통합.
    /// </summary>
    public static class WallLayout
    {
        public const double JoinTolerance = 0.25; // m

        static double Dist(Vec2 a, Vec2 b) => (a - b).Length;

        /// <summary>선분 목록 (순서 = 등록 순서) → 경로 목록</summary>
        public static List<List<Vec2>> MergeConnected(IList<(Vec2 a, Vec2 b)> lines)
        {
            // ---- 끝점 묶기 (Union-Find + 격자) ----
            var endpoints = new List<Vec2>();
            foreach (var l in lines) { endpoints.Add(l.a); endpoints.Add(l.b); }
            var parent = Enumerable.Range(0, endpoints.Count).ToArray();
            int Root(int i) { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; }
            void Union(int a, int b) { int ra = Root(a), rb = Root(b); if (ra != rb) parent[rb] = ra; }

            const double tol = JoinTolerance;
            var buckets = new Dictionary<(long, long), List<int>>();
            for (int i = 0; i < endpoints.Count; i++)
            {
                var p = endpoints[i];
                long cx = (long)Math.Floor(p.X / tol), cy = (long)Math.Floor(p.Y / tol);
                for (long x = cx - 1; x <= cx + 1; x++)
                    for (long y = cy - 1; y <= cy + 1; y++)
                        if (buckets.TryGetValue((x, y), out var bl))
                            foreach (var c in bl) if (Dist(p, endpoints[c]) <= tol) Union(i, c);
                if (!buckets.TryGetValue((cx, cy), out var own)) buckets[(cx, cy)] = own = new List<int>();
                own.Add(i);
            }

            // ---- 노드 = 묶인 끝점들의 평균 ----
            var nodeByRoot = new Dictionary<int, int>();
            var sums = new List<(double x, double y, int n)>();
            var endpointNode = new int[endpoints.Count];
            for (int i = 0; i < endpoints.Count; i++)
            {
                int r = Root(i);
                if (!nodeByRoot.TryGetValue(r, out int id)) { id = sums.Count; nodeByRoot[r] = id; sums.Add((0, 0, 0)); }
                var s = sums[id];
                sums[id] = (s.x + endpoints[i].X, s.y + endpoints[i].Y, s.n + 1);
                endpointNode[i] = id;
            }
            var nodes = sums.Select(s => new Vec2(s.x / s.n, s.y / s.n)).ToList();

            var edges = new List<(int group, int s, int e)>();
            var ordered = new List<(int order, List<Vec2> path)>();
            List<Vec2> Single(int g) => new List<Vec2> { lines[g].a, lines[g].b };

            for (int g = 0; g < lines.Count; g++)
            {
                int s = endpointNode[g * 2], e = endpointNode[g * 2 + 1];
                if (s == e) { ordered.Add((g, Single(g))); continue; }
                edges.Add((g, s, e));
            }

            var adjacency = new Dictionary<int, List<int>>();
            void AddAdj(Dictionary<int, List<int>> d, int node, int edge)
            {
                if (!d.TryGetValue(node, out var l)) d[node] = l = new List<int>();
                l.Add(edge);
            }
            for (int k = 0; k < edges.Count; k++) { AddAdj(adjacency, edges[k].s, k); AddAdj(adjacency, edges[k].e, k); }

            int CompareNodes(int a, int b)
            {
                int c = nodes[a].X.CompareTo(nodes[b].X);
                return c != 0 ? c : nodes[a].Y.CompareTo(nodes[b].Y);
            }

            var visited = new HashSet<int>();
            for (int seed = 0; seed < edges.Count; seed++)
            {
                if (visited.Contains(seed)) continue;
                // ---- 연결 성분 ----
                var comp = new List<int>();
                var pending = new Stack<int>();
                pending.Push(seed); visited.Add(seed);
                while (pending.Count > 0)
                {
                    int ei = pending.Pop();
                    comp.Add(ei);
                    foreach (int node in new[] { edges[ei].s, edges[ei].e })
                        foreach (int c in adjacency[node])
                            if (visited.Add(c)) pending.Push(c);
                }

                void AllSingles() { foreach (int ei in comp) ordered.Add((edges[ei].group, Single(edges[ei].group))); }

                if (comp.Count == 1) { AllSingles(); continue; }

                var cadj = new Dictionary<int, List<int>>();
                foreach (int ei in comp) { AddAdj(cadj, edges[ei].s, ei); AddAdj(cadj, edges[ei].e, ei); }
                var odd = cadj.Where(kv => kv.Value.Count % 2 == 1).Select(kv => kv.Key).ToList();
                odd.Sort(CompareNodes);

                // 홀수 차수 정점이 0 또는 2개일 때만 한붓그리기 가능
                if (odd.Count != 0 && odd.Count != 2) { AllSingles(); continue; }

                foreach (var kv in cadj)
                {
                    int nodeId = kv.Key;
                    kv.Value.Sort((x, y) =>
                    {
                        var ex = edges[x]; var ey = edges[y];
                        int nx = ex.s == nodeId ? ex.e : ex.s;
                        int ny = ey.s == nodeId ? ey.e : ey.s;
                        int c = CompareNodes(nx, ny);
                        return c != 0 ? c : ex.group.CompareTo(ey.group);
                    });
                }

                // ---- Hierholzer ----
                int start = odd.Count > 0 ? odd[0] : cadj.Keys.OrderBy(k => k, Comparer<int>.Create(CompareNodes)).First();
                var stack = new List<int> { start };
                var route = new List<int>();
                var used = new HashSet<int>();
                var cursor = new Dictionary<int, int>();
                while (stack.Count > 0)
                {
                    int node = stack[stack.Count - 1];
                    var inc = cadj.TryGetValue(node, out var l) ? l : new List<int>();
                    int cur = cursor.TryGetValue(node, out var cv) ? cv : 0;
                    while (cur < inc.Count && used.Contains(inc[cur])) cur++;
                    cursor[node] = cur;
                    if (cur >= inc.Count) { route.Add(node); stack.RemoveAt(stack.Count - 1); continue; }
                    int ei = inc[cur];
                    cursor[node] = cur + 1;
                    used.Add(ei);
                    stack.Add(edges[ei].s == node ? edges[ei].e : edges[ei].s);
                }

                if (used.Count != comp.Count || route.Count != comp.Count + 1) { AllSingles(); continue; }

                route.Reverse();
                var pts = route.Select(n => nodes[n]).ToList();
                bool closed = odd.Count == 0 && route[0] == route[route.Count - 1] &&
                              new HashSet<int>(route.Take(route.Count - 1)).Count >= 3;
                if (closed)
                {
                    // 닫힌 다각형: 첫 변의 중점에서 시작해 같은 중점으로 끝냄
                    var mid = (pts[0] + pts[1]) * 0.5;
                    pts[0] = mid;
                    pts.Add(mid);
                }
                ordered.Add((comp.Min(ei => edges[ei].group), pts));
            }

            return ordered.OrderBy(o => o.order).Select(o => o.path).ToList();
        }

        /// <summary>
        /// 닫힌 다각형 하나를 벽 경로로 (한 바퀴 + 첫 변 중점 시작/끝).
        /// 꼭짓점이 3개 미만이 되면 null.
        /// </summary>
        public static List<Vec2> ClosedPath(IList<Vec2> poly)
        {
            var lines = new List<(Vec2, Vec2)>();
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                if (Dist(a, b) > 1e-9) lines.Add((a, b));
            }
            if (lines.Count < 3) return null;
            var paths = MergeConnected(lines);
            if (paths.Count != 1) return null;
            var p = paths[0];
            return p.Count >= 5 && Dist(p[0], p[p.Count - 1]) <= JoinTolerance ? p : null;
        }
    }
}
