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

        // ------------------------------------------------------------
        // 겹침 정리
        // ------------------------------------------------------------

        /// <summary>
        /// 벽 선분의 겹침 정리.
        ///  1) 같은 방향이고 법선 거리 mergeDist 이내에서 구간이 겹치는 선 (벽 양쪽 선, 외곽선의 마주보는 변, 같은 선 중복) → 중심선 1개
        ///     (위치는 양쪽 선의 중간. 구간 길이의 25% 에 못 미치는 짧은 옆 조각은 위치 계산에서 뺌)
        ///  2) 벽 끝의 마감선 (벽 두께만큼의 짧은 직교선) 제거
        ///  3) L/T 접합부의 끝점을 상대 벽 중심선에 맞춤 (연장 / 잘라냄)
        /// group 은 색 등 묶음 번호. 합쳐진 선은 가장 긴 쪽의 group 을 갖는다.
        /// </summary>
        public static List<(Vec2 a, Vec2 b, int group)> Optimize(IList<(Vec2 a, Vec2 b, int group)> segs, double mergeDist = 0.6)
        {
            const double AngleTol = 1.5;   // 같은 방향으로 볼 각도 차 (도)
            const double TouchTol = 0.05;  // 구간이 이 거리 이내로 떨어져 있으면 이어진 것으로
            const double MinLen = 0.05;
            var src = segs.Where(x => Dist(x.a, x.b) >= 1e-6).ToList();
            var merged = new List<(Vec2 a, Vec2 b, int group)>();
            if (src.Count == 0) return merged;

            // 1) 방향(0~180도)으로 정렬 후, 이웃 각도 차가 AngleTol 이하인 묶음
            var ang = src.Select(x => { double a = Math.Atan2(x.b.Y - x.a.Y, x.b.X - x.a.X) * 180 / Math.PI; a %= 180; if (a < 0) a += 180; return a; }).ToArray();
            var order = Enumerable.Range(0, src.Count).OrderBy(i => ang[i]).ToList();
            var dirGroups = new List<List<int>> { new List<int> { order[0] } };
            for (int k = 1; k < order.Count; k++)
            {
                if (ang[order[k]] - ang[order[k - 1]] > AngleTol) dirGroups.Add(new List<int>());
                dirGroups[dirGroups.Count - 1].Add(order[k]);
            }
            // 0도 근처와 180도 근처는 같은 방향
            if (dirGroups.Count > 1 && ang[order[0]] + 180 - ang[order[order.Count - 1]] <= AngleTol)
            {
                dirGroups[0].AddRange(dirGroups[dirGroups.Count - 1]);
                dirGroups.RemoveAt(dirGroups.Count - 1);
            }

            foreach (var g in dirGroups)
            {
                // 길이 가중 평균 방향 (각도 2배 벡터 평균 → 0/180 도 경계에 강함)
                double sx = 0, sy = 0;
                foreach (int i in g)
                {
                    double l = Dist(src[i].a, src[i].b), t = ang[i] * Math.PI / 90;
                    sx += Math.Cos(t) * l; sy += Math.Sin(t) * l;
                }
                double th = Math.Atan2(sy, sx) / 2;
                var dir = new Vec2(Math.Cos(th), Math.Sin(th));
                var nrm = new Vec2(-dir.Y, dir.X);
                var L = g.Select(i =>
                {
                    double ta = Vec2.Dot(src[i].a, dir), tb = Vec2.Dot(src[i].b, dir);
                    return (i, d: (Vec2.Dot(src[i].a, nrm) + Vec2.Dot(src[i].b, nrm)) * 0.5, t0: Math.Min(ta, tb), t1: Math.Max(ta, tb));
                }).OrderBy(x => x.d).ToList();

                // 2) 묶기: 법선 거리 mergeDist 이내 + 구간 겹침. 묶음 폭이 mergeDist 를 넘지 않게
                var parent = Enumerable.Range(0, L.Count).ToArray();
                var dmin = L.Select(x => x.d).ToArray();
                var dmax = L.Select(x => x.d).ToArray();
                int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
                for (int i = 0; i < L.Count; i++)
                    for (int j = i + 1; j < L.Count && L[j].d - L[i].d <= mergeDist; j++)
                    {
                        if (Math.Min(L[i].t1, L[j].t1) - Math.Max(L[i].t0, L[j].t0) < -TouchTol) continue;
                        int ri = Find(i), rj = Find(j);
                        if (ri == rj) continue;
                        double lo = Math.Min(dmin[ri], dmin[rj]), hi = Math.Max(dmax[ri], dmax[rj]);
                        if (hi - lo > mergeDist) continue;
                        parent[rj] = ri; dmin[ri] = lo; dmax[ri] = hi;
                    }

                // 3) 묶음마다 구간 합집합 → 중심선 (법선 위치 = 겹치는 선들의 최소/최대 중간)
                foreach (var cl in Enumerable.Range(0, L.Count).GroupBy(Find))
                {
                    var mem = cl.Select(k => L[k]).OrderBy(x => x.t0).ToList();
                    int s0 = 0;
                    while (s0 < mem.Count)
                    {
                        double a0 = mem[s0].t0, a1 = mem[s0].t1;
                        int e = s0 + 1;
                        while (e < mem.Count && mem[e].t0 <= a1 + TouchTol) { a1 = Math.Max(a1, mem[e].t1); e++; }
                        // 이 구간의 선들로 방향 / 위치를 다시 맞춤 (조금씩 기울어진 선이 섞여도 어긋나지 않게)
                        double cx = 0, cy = 0, wsum = 0;
                        var byGroup = new Dictionary<int, double>();
                        for (int k = s0; k < e; k++)
                        {
                            var sg = src[mem[k].i];
                            double l = Dist(sg.a, sg.b), t2 = ang[mem[k].i] * Math.PI / 90;
                            cx += Math.Cos(t2) * l; cy += Math.Sin(t2) * l; wsum += l;
                            byGroup[sg.group] = (byGroup.TryGetValue(sg.group, out var v) ? v : 0) + l;
                        }
                        double lth = Math.Atan2(cy, cx) / 2;
                        var ld = new Vec2(Math.Cos(lth), Math.Sin(lth));
                        if (Vec2.Dot(ld, dir) < 0) ld = ld * -1;
                        var ln = new Vec2(-ld.Y, ld.X);
                        double b0 = double.MaxValue, b1 = double.MinValue;
                        var pos = new List<(double d, double l)>();
                        for (int k = s0; k < e; k++)
                        {
                            var sg = src[mem[k].i];
                            pos.Add(((Vec2.Dot(sg.a, ln) + Vec2.Dot(sg.b, ln)) * 0.5, Dist(sg.a, sg.b)));
                            double ta = Vec2.Dot(sg.a, ld), tb = Vec2.Dot(sg.b, ld);
                            b0 = Math.Min(b0, Math.Min(ta, tb)); b1 = Math.Max(b1, Math.Max(ta, tb));
                        }
                        // 중심선 위치 = 선들의 최소/최대 중간. 단, 같은 위치 (±0.02 m) 의 선 길이 합이 구간의 25% 미만인 선은 빼고
                        // (긴 벽 옆의 짧은 조각 때문에 긴 벽 전체가 옆으로 밀리지 않도록 → 문 중심선이 벽 중심선과 맞음)
                        double lo = double.MaxValue, hi = double.MinValue, minCover = (b1 - b0) * 0.25;
                        foreach (var (d, _) in pos)
                        {
                            if (pos.Where(q => Math.Abs(q.d - d) <= 0.02).Sum(q => q.l) < minCover) continue;
                            lo = Math.Min(lo, d); hi = Math.Max(hi, d);
                        }
                        if (lo > hi) { lo = pos.Min(q => q.d); hi = pos.Max(q => q.d); }
                        double dm = (lo + hi) * 0.5;
                        int grp = byGroup.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First().Key;
                        merged.Add((ld * b0 + ln * dm, ld * b1 + ln * dm, grp));
                        s0 = e;
                    }
                }
            }

            // 격자 색인 (끝점 / 선분 근처 찾기)
            const double G = 2.0;
            Dictionary<long, List<int>> Index(List<(Vec2 a, Vec2 b, int group)> l)
            {
                var grid = new Dictionary<long, List<int>>();
                for (int i = 0; i < l.Count; i++)
                {
                    var b = Bounds2.Of(new[] { l[i].a, l[i].b }).Expand(mergeDist);
                    for (long gx = (long)Math.Floor(b.MinX / G); gx <= (long)Math.Floor(b.MaxX / G); gx++)
                        for (long gy = (long)Math.Floor(b.MinY / G); gy <= (long)Math.Floor(b.MaxY / G); gy++)
                        {
                            long key = gx * 1000003L + gy;
                            if (!grid.TryGetValue(key, out var c)) grid[key] = c = new List<int>();
                            c.Add(i);
                        }
                }
                return grid;
            }
            IEnumerable<int> Near(Dictionary<long, List<int>> grid, Vec2 p)
            {
                long key = (long)Math.Floor(p.X / G) * 1000003L + (long)Math.Floor(p.Y / G);
                return grid.TryGetValue(key, out var c) ? c : Enumerable.Empty<int>();
            }
            Vec2 U(Vec2 a, Vec2 b) { var v = b - a; double l = v.Length; return l > 1e-12 ? v * (1 / l) : new Vec2(1, 0); }

            // 4) 벽 끝 마감선 제거: 짧은(≤ mergeDist) 선의 중점이 다른 긴 선의 끝점과 겹치고 서로 직교에 가까움
            var grid1 = Index(merged);
            var keep = new List<(Vec2 a, Vec2 b, int group)>();
            for (int i = 0; i < merged.Count; i++)
            {
                var m = merged[i];
                double len = Dist(m.a, m.b);
                if (len < MinLen) continue;
                bool cap = false;
                if (len <= mergeDist)
                {
                    var mid = (m.a + m.b) * 0.5; var u = U(m.a, m.b);
                    foreach (int j in Near(grid1, mid))
                    {
                        if (j == i) continue;
                        var o = merged[j];
                        if (Dist(o.a, o.b) <= len) continue;
                        if (Math.Abs(Vec2.Dot(u, U(o.a, o.b))) > 0.5) continue;
                        if (Dist(o.a, mid) <= 0.08 || Dist(o.b, mid) <= 0.08) { cap = true; break; }
                    }
                }
                if (!cap) keep.Add(m);
            }

            // 5) 끝점 맞춤: 끝점이 다른 방향 벽의 중심선 근처면 두 직선의 교점으로 이동 (L/T 접합)
            double snap = mergeDist * 0.6;
            var grid2 = Index(keep);
            var outp = new List<(Vec2 a, Vec2 b, int group)>();
            for (int i = 0; i < keep.Count; i++)
            {
                var m = keep[i];
                var ends = new[] { m.a, m.b };
                var u = U(m.a, m.b);
                for (int e = 0; e < 2; e++)
                {
                    var p = ends[e];
                    double best = double.MaxValue; Vec2 bestP = p;
                    foreach (int j in Near(grid2, p))
                    {
                        if (j == i) continue;
                        var o = keep[j];
                        var v = U(o.a, o.b);
                        double cr = Vec2.Cross(u, v);
                        if (Math.Abs(cr) < 0.34) continue; // 20도 미만은 평행으로 봄
                        // 이 선의 직선과 상대 직선의 교점
                        double t = Vec2.Cross(o.a - m.a, v) / cr;
                        var x = m.a + u * t;
                        double move = Dist(x, p);
                        if (move > snap || move >= best) continue;
                        // 교점이 상대 선분 범위 (+snap) 안
                        double s = Vec2.Dot(x - o.a, v), ol = Dist(o.a, o.b);
                        if (s < -snap || s > ol + snap) continue;
                        // 이 선이 뒤집힐 만큼 움직이지 않게
                        if (Vec2.Dot(x - ends[1 - e], p - ends[1 - e]) <= 0) continue;
                        best = move; bestP = x;
                    }
                    ends[e] = bestP;
                }
                if (Dist(ends[0], ends[1]) >= MinLen) outp.Add((ends[0], ends[1], m.group));
            }

            // 6) 끝점이 둘 다 같은 (JoinTolerance 이내) 선분은 하나만 남김
            var grid3 = Index(outp);
            var dropped = new bool[outp.Count];
            for (int i = 0; i < outp.Count; i++)
            {
                if (dropped[i]) continue;
                foreach (int j in Near(grid3, outp[i].a))
                {
                    if (j <= i || dropped[j]) continue;
                    var x = outp[i]; var y = outp[j];
                    bool same = (Dist(x.a, y.a) <= JoinTolerance && Dist(x.b, y.b) <= JoinTolerance) ||
                                (Dist(x.a, y.b) <= JoinTolerance && Dist(x.b, y.a) <= JoinTolerance);
                    if (same) dropped[j] = true;
                }
            }
            return outp.Where((x, i) => !dropped[i]).ToList();
        }
    }
}
