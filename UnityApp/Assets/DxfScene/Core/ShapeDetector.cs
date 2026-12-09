using System;
using System.Collections.Generic;
using System.Linq;

namespace DxfScene.Core
{
    /// <summary>
    /// 형상으로 요소 판별 (레이어 / 블록 이름에 기대지 않음). 좌표는 도면 좌표 (mm).
    ///  - 문: 약 90도 호 + 경첩(호 중심)에서 호 끝까지의 문짝 선
    ///  - 반복 평행선 (계단 디딤판, 그레이팅 등): 같은 길이·같은 간격의 평행선 4개 이상
    ///  - 기둥: 같은 크기의 작은 정사각형 / 원이 격자 위에 반복
    ///  - 설비: 닫힌 도형, 서로 이어진 선 덩어리
    /// </summary>
    public static class ShapeDetector
    {
        // ------------------------------------------------------------
        // 선분 격자 색인
        // ------------------------------------------------------------
        public class SegGrid
        {
            readonly double _cell;
            readonly Dictionary<long, List<int>> _g = new Dictionary<long, List<int>>();
            readonly List<int> _long = new List<int>();
            public readonly List<(Vec2 a, Vec2 b)> Segs;

            public SegGrid(List<(Vec2 a, Vec2 b)> segs, double cell)
            {
                Segs = segs; _cell = cell;
                var keys = new HashSet<long>();
                for (int i = 0; i < segs.Count; i++)
                {
                    // 선을 따라가며 지나는 칸에 등록 (긴 대각선도 칸 수가 길이에 비례)
                    keys.Clear();
                    var a = segs[i].a; var b = segs[i].b;
                    double len = (b - a).Length;
                    if (double.IsNaN(len) || len > cell * 2000) { _long.Add(i); continue; } // 아주 긴 선은 따로 (조회마다 검사)
                    int n = Math.Max(1, (int)Math.Ceiling(len / (cell * 0.5)));
                    for (int k = 0; k <= n; k++) keys.Add(Key(a + (b - a) * ((double)k / n)));
                    foreach (var key in keys)
                    {
                        if (!_g.TryGetValue(key, out var l)) _g[key] = l = new List<int>();
                        l.Add(i);
                    }
                }
            }

            long Key(Vec2 p) => (long)Math.Floor(p.X / _cell) * 1000003L + (long)Math.Floor(p.Y / _cell);

            /// <summary>범위와 겹치는 칸의 선분 번호 (중복 없음)</summary>
            public IEnumerable<int> Query(Bounds2 b)
            {
                var seen = new HashSet<int>();
                foreach (int i in _long) if (seen.Add(i)) yield return i;
                long x0 = (long)Math.Floor(b.MinX / _cell), x1 = (long)Math.Floor(b.MaxX / _cell);
                long y0 = (long)Math.Floor(b.MinY / _cell), y1 = (long)Math.Floor(b.MaxY / _cell);
                if ((x1 - x0 + 1) * (y1 - y0 + 1) > 4000) yield break; // 너무 넓은 조회는 하지 않음
                for (long x = x0; x <= x1; x++)
                    for (long y = y0; y <= y1; y++)
                        if (_g.TryGetValue(x * 1000003L + y, out var l))
                            foreach (int i in l) if (seen.Add(i)) yield return i;
            }
        }

        // ------------------------------------------------------------
        // 문 (여닫이 문 열림 표시)
        // ------------------------------------------------------------
        public struct DoorHit
        {
            public OrientedRect Rect;  // 닫힌 문 위치 (경첩 → 닫힌 쪽 끝). Depth 는 0
            public Vec2 Hinge;
            public double Radius;
        }

        /// <summary>약 90도 호 + 경첩에서 한쪽 끝까지 문짝 선이 있으면 문. 닫힌 쪽 끝 = 벽 위의 문 위치</summary>
        public static List<DoorHit> Doors(List<ArcItem> arcs, SegGrid segs)
        {
            var r = new List<DoorHit>();
            foreach (var a in arcs)
            {
                double sw = a.SweepDeg;
                if (sw < 70 || sw > 110) continue;
                double tol = Math.Max(30, a.Radius * 0.06);
                bool l0 = HasLeaf(segs, a.Center, a.P0, tol), l1 = HasLeaf(segs, a.Center, a.P1, tol);
                if (l0 == l1) continue; // 문짝 선이 없거나 양쪽 다 있으면 판단하지 않음
                var closedEnd = l0 ? a.P1 : a.P0;
                var u = closedEnd - a.Center;
                double w = u.Length;
                if (w < 1) continue;
                r.Add(new DoorHit
                {
                    Hinge = a.Center, Radius = a.Radius,
                    Rect = new OrientedRect { Center = (a.Center + closedEnd) * 0.5, Width = w, Depth = 0, Rotation = Math.Atan2(u.Y, u.X) },
                });
            }
            return r;
        }

        /// <summary>c → e 직선 위 (법선 거리 tol 이내) 에 c-e 길이의 70% 이상을 덮는 선분이 있는지</summary>
        static bool HasLeaf(SegGrid g, Vec2 c, Vec2 e, double tol)
        {
            double len = (e - c).Length;
            if (len < 1) return false;
            var u = (e - c) * (1 / len);
            foreach (int i in g.Query(Bounds2.Of(new[] { c, e }).Expand(tol)))
            {
                var (p, q) = g.Segs[i];
                if (Math.Abs(Vec2.Cross(u, p - c)) > tol || Math.Abs(Vec2.Cross(u, q - c)) > tol) continue;
                double tp = Vec2.Dot(p - c, u), tq = Vec2.Dot(q - c, u);
                double t0 = Math.Max(0, Math.Min(tp, tq)), t1 = Math.Min(len, Math.Max(tp, tq));
                if (t1 - t0 >= len * 0.7) return true;
            }
            return false;
        }

        // ------------------------------------------------------------
        // 반복 평행선 (계단 디딤판, 그레이팅, 선반 등)
        // ------------------------------------------------------------
        public class Ladder
        {
            public OrientedRect Rect;   // 로컬 X = 반복 방향 (선에 직교), Width = 반복 폭, Depth = 선 길이
            public List<int> Segs = new List<int>();
            public double Spacing;      // 평균 간격 (mm)
        }

        /// <summary>같은 길이(±25%)·같은 간격(±15%)으로 minCount 개 이상 나란한 선</summary>
        public static List<Ladder> Ladders(List<Seg> segs, double minGap = 150, double maxGap = 650, int minCount = 4)
        {
            var result = new List<Ladder>();
            var byAng = new Dictionary<int, List<int>>();
            for (int i = 0; i < segs.Count; i++)
            {
                var v = segs[i].B - segs[i].A;
                double len = v.Length;
                if (len < 400 || len > 8000) continue;
                double ang = Math.Atan2(v.Y, v.X) * 180 / Math.PI;
                if (ang < 0) ang += 180;
                int k = (int)Math.Round(ang) % 180;
                if (!byAng.TryGetValue(k, out var l)) byAng[k] = l = new List<int>();
                l.Add(i);
            }
            foreach (var kv in byAng)
            {
                double ang = kv.Key * Math.PI / 180;
                var dir = new Vec2(Math.Cos(ang), Math.Sin(ang));
                var nrm = new Vec2(-dir.Y, dir.X);
                var it = kv.Value.Select(i =>
                {
                    double ta = Vec2.Dot(segs[i].A, dir), tb = Vec2.Dot(segs[i].B, dir);
                    return (i, d: (Vec2.Dot(segs[i].A, nrm) + Vec2.Dot(segs[i].B, nrm)) * 0.5, t0: Math.Min(ta, tb), t1: Math.Max(ta, tb));
                }).OrderBy(x => x.d).ToList();
                var used = new bool[it.Count];
                for (int s = 0; s < it.Count; s++)
                {
                    if (used[s]) continue;
                    var chain = new List<int> { s };
                    double gap0 = -1;
                    int last = s;
                    double len0 = it[s].t1 - it[s].t0;
                    while (true)
                    {
                        int best = -1; double bestGap = double.MaxValue;
                        double lim = gap0 > 0 ? gap0 * 1.15 + 30 : maxGap;
                        for (int j = last + 1; j < it.Count && it[j].d - it[last].d <= lim; j++)
                        {
                            if (used[j]) continue;
                            double gap = it[j].d - it[last].d;
                            if (gap < minGap) continue;
                            if (gap0 > 0 && Math.Abs(gap - gap0) > Math.Max(30, gap0 * 0.15)) continue;
                            double lj = it[j].t1 - it[j].t0;
                            if (lj < len0 * 0.75 || lj > len0 * 1.33) continue;
                            double ov = Math.Min(it[j].t1, it[last].t1) - Math.Max(it[j].t0, it[last].t0);
                            if (ov < Math.Min(lj, it[last].t1 - it[last].t0) * 0.7) continue;
                            if (gap < bestGap) { bestGap = gap; best = j; }
                        }
                        if (best < 0) break;
                        if (gap0 < 0) gap0 = bestGap;
                        chain.Add(best); last = best;
                    }
                    if (chain.Count < minCount) continue;
                    foreach (int c in chain) used[c] = true;
                    double d0 = it[chain[0]].d, d1 = it[chain[chain.Count - 1]].d;
                    double t0 = chain.Average(c => it[c].t0), t1 = chain.Average(c => it[c].t1);
                    double dm = (d0 + d1) * 0.5, tm = (t0 + t1) * 0.5;
                    result.Add(new Ladder
                    {
                        Segs = chain.Select(c => it[c].i).ToList(),
                        Spacing = (d1 - d0) / (chain.Count - 1),
                        Rect = new OrientedRect { Center = dir * tm + nrm * dm, Width = d1 - d0, Depth = t1 - t0, Rotation = ang + Math.PI / 2 },
                    });
                }
            }
            return result;
        }

        // ------------------------------------------------------------
        // 기둥 (같은 크기의 작은 정사각형 / 원 반복)
        // ------------------------------------------------------------

        /// <summary>
        /// 같은 크기 (25mm 단위) 의 작은 도형이 minCount 개 이상 있고, 3개 이상이 한 줄 (X 또는 Y 가 같음) 위에 있으며
        /// 서로 1.5m 이상 떨어져 있으면 기둥. 반환 = (도형 번호, 외접 사각형)
        /// </summary>
        public static List<(int index, OrientedRect rect)> Columns(List<Shape> shapes, double minSize = 200, double maxSize = 1500, int minCount = 6)
        {
            var cand = new List<(int i, OrientedRect r, string key)>();
            for (int i = 0; i < shapes.Count; i++)
            {
                var s = shapes[i];
                if (s.Bounds.Width > maxSize * 1.5 || s.Bounds.Height > maxSize * 1.5) continue;
                var r = PolygonUtil.MinAreaRect(s.Pts);
                if (r.Width > maxSize || r.Depth < minSize || r.Width > r.Depth * 1.5) continue;
                // 원 / 정다각형은 축 정렬 (최소 사각형 방향이 정해지지 않음)
                if (s.Bounds.Area <= r.Width * r.Depth * 1.05)
                    r = new OrientedRect { Center = s.Bounds.Center, Width = s.Bounds.Width, Depth = s.Bounds.Height };
                cand.Add((i, r, $"{Math.Round(r.Width / 25)}x{Math.Round(r.Depth / 25)}"));
            }
            var result = new List<(int, OrientedRect)>();
            foreach (var g in cand.GroupBy(c => c.key))
            {
                // 같은 자리의 중복 (해치 + 외곽선) 은 하나로
                var uniq = new List<(int i, OrientedRect r, string key)>();
                foreach (var c in g)
                    if (!uniq.Any(u => (u.r.Center - c.r.Center).Length < 100)) uniq.Add(c);
                if (uniq.Count < minCount) continue;
                var ok = new List<(int, OrientedRect)>();
                foreach (var c in uniq)
                {
                    int ax = 0, ay = 0; bool packed = false;
                    foreach (var o in uniq)
                    {
                        if (o.i == c.i) continue;
                        var d = o.r.Center - c.r.Center;
                        if (d.Length < 1500) { packed = true; break; }
                        if (Math.Abs(d.X) <= 60) ax++;
                        if (Math.Abs(d.Y) <= 60) ay++;
                    }
                    // 같은 X 또는 같은 Y 줄에 자기 포함 3개 이상 (격자 위의 기둥)
                    if (!packed && (ax >= 2 || ay >= 2)) ok.Add((c.i, c.r));
                }
                if (ok.Count >= minCount) result.AddRange(ok);
            }
            return result;
        }

        // ------------------------------------------------------------
        // 설비 후보: 닫힌 도형 (바깥 것만)
        // ------------------------------------------------------------

        /// <summary>짧은 변 ≥ minSide, 긴 변 ≤ maxSide 인 닫힌 도형 중 다른 도형 안에 들어가지 않은 것. tilesOut = 무늬로 본 도형</summary>
        public static List<int> OuterClosed(List<Shape> shapes, IEnumerable<int> candidates, double minSide, double maxSide, List<int> tilesOut = null)
        {
            var list = new List<(int i, double area, Bounds2 b)>();
            foreach (int i in candidates)
            {
                var s = shapes[i];
                if (s.Bounds.Width > maxSide * 1.5 || s.Bounds.Height > maxSide * 1.5) continue;
                var r = PolygonUtil.MinAreaRect(s.Pts);
                if (r.Depth < minSide || r.Width > maxSide) continue;
                double area = Math.Abs(PolygonUtil.SignedArea(s.Pts));
                if (area < r.Width * r.Depth * 0.3) continue; // 가늘고 구불구불한 도형 제외
                list.Add((i, area, s.Bounds));
            }
            // 같은 크기의 도형이 맞닿아 줄지어 있으면 (바닥 블록, 덮개 등의 무늬) 제외
            var tiles = new HashSet<int>();
            foreach (var g in list.GroupBy(x => $"{Math.Round(x.b.Width / 50)}x{Math.Round(x.b.Height / 50)}"))
            {
                var m = g.ToList();
                if (m.Count < 4) continue;
                foreach (var x in m)
                {
                    double side = Math.Min(x.b.Width, x.b.Height), side2 = Math.Max(x.b.Width, x.b.Height);
                    int touch = m.Count(y => y.i != x.i && (y.b.Center - x.b.Center).Length <= side2 * 1.15 + 100 &&
                                             x.b.Expand(100).Intersects(y.b));
                    if (touch >= 1 && side < 3000) tiles.Add(x.i);
                }
                // 맞닿은 것끼리 4개 이상 이어진 경우만 무늬로 (2~3개는 나란히 놓인 설비일 수 있음)
                var tl = m.Where(x => tiles.Contains(x.i)).ToList();
                if (tl.Count < 4) foreach (var x in tl) tiles.Remove(x.i);
            }
            list.RemoveAll(x => tiles.Contains(x.i));
            tilesOut?.AddRange(tiles);
            list.Sort((x, y) => y.area.CompareTo(x.area));
            var kept = new List<(int i, double area, Bounds2 b)>();
            foreach (var x in list)
            {
                var c = x.b.Center;
                bool inside = kept.Count <= 5000 && kept.Any(k => k.b.Contains(x.b) && PolygonUtil.PointInPolygon(shapes[k.i].Pts, c));
                if (!inside) kept.Add(x);
            }
            return kept.Select(k => k.i).ToList();
        }

        // ------------------------------------------------------------
        // 설비 후보: 서로 이어진 선 덩어리
        // ------------------------------------------------------------
        public class Cluster
        {
            public OrientedRect Rect;
            public List<int> Segs = new List<int>();
            public double Length;   // 선 길이 합 (mm)
        }

        /// <summary>끝점 / 교차로 이어진 (간격 joinTol 이내) 선분 묶음</summary>
        public static List<Cluster> LineClusters(List<(Vec2 a, Vec2 b)> segs, double joinTol = 30)
        {
            const double Cell = 250;
            const int Dense = 64; // 한 칸에 이보다 많으면 상세 그림 덩어리 → 칸 안의 선을 모두 하나로
            // 선을 따라가며 (joinTol 만큼 넓혀) 지나는 칸에 등록
            var cells = new Dictionary<long, List<int>>();
            var keys = new HashSet<long>();
            for (int i = 0; i < segs.Count; i++)
            {
                var a = segs[i].a; var b = segs[i].b;
                double len = (b - a).Length;
                if (double.IsNaN(len) || len > Cell * 4000) continue;
                keys.Clear();
                int n = Math.Max(1, (int)Math.Ceiling(len / (Cell * 0.5)));
                for (int k = 0; k <= n; k++)
                {
                    var p = a + (b - a) * ((double)k / n);
                    for (int dx = -1; dx <= 1; dx += 2)
                        for (int dy = -1; dy <= 1; dy += 2)
                            keys.Add((long)Math.Floor((p.X + dx * joinTol) / Cell) * 1000003L + (long)Math.Floor((p.Y + dy * joinTol) / Cell));
                }
                foreach (var key in keys)
                {
                    if (!cells.TryGetValue(key, out var l)) cells[key] = l = new List<int>();
                    l.Add(i);
                }
            }
            var parent = Enumerable.Range(0, segs.Count).ToArray();
            int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
            foreach (var l in cells.Values)
            {
                if (l.Count > Dense)
                {
                    int r0 = Find(l[0]);
                    foreach (int i in l) { int ri = Find(i); if (ri != r0) parent[ri] = r0; }
                    continue;
                }
                for (int x = 0; x < l.Count; x++)
                    for (int y = x + 1; y < l.Count; y++)
                    {
                        int i = l[x], j = l[y];
                        int ri = Find(i), rj = Find(j);
                        if (ri == rj) continue;
                        if (SegDist(segs[i].a, segs[i].b, segs[j].a, segs[j].b) <= joinTol) parent[rj] = ri;
                    }
            }
            var result = new List<Cluster>();
            foreach (var g in Enumerable.Range(0, segs.Count).GroupBy(Find))
            {
                var c = new Cluster { Segs = g.ToList() };
                var pts = new List<Vec2>();
                foreach (int i in c.Segs) { pts.Add(segs[i].a); pts.Add(segs[i].b); c.Length += (segs[i].b - segs[i].a).Length; }
                c.Rect = PolygonUtil.MinAreaRect(pts);
                result.Add(c);
            }
            return result;
        }

        // ------------------------------------------------------------
        // 밀집 선 덩어리: 복잡하게 얽힌 선 → 덩어리 전체가 설비 1개
        // ------------------------------------------------------------
        public class Dense
        {
            public OrientedRect Rect;
            public List<int> Segs = new List<int>();
            public int Cells;
        }

        /// <summary>칸 (cell mm) 마다 선 길이 합이 minLen 이상인 칸 = 밀집 칸. 이웃 (8방향) 밀집 칸을 이어 덩어리로.
        /// maxSize (mm) 보다 큰 덩어리는 선이 가장 적은 줄 (통로 등) 에서 잘라 나눔 (나란한 두 라인이 하나로 붙지 않도록).
        /// 선은 중점이 덩어리 칸에 있으면 그 덩어리에 넣음 (maxSeg 보다 긴 선은 제외). 상자 방향 = 선의 주 방향</summary>
        public static List<Dense> DenseClusters(List<(Vec2 a, Vec2 b)> segs, double cell, double minLen, int minCells, double maxSeg, double maxSize = 10000,
                                                List<Bounds2> whole = null)
        {
            long Key(long x, long y) => x * 1000003L + y;
            var len = new Dictionary<long, double>();
            for (int i = 0; i < segs.Count; i++)
            {
                var a = segs[i].a; var b = segs[i].b;
                double l = (b - a).Length;
                if (double.IsNaN(l) || l > maxSeg || l <= 0) continue;
                int n = Math.Max(1, (int)Math.Ceiling(l / (cell * 0.5)));
                for (int k = 0; k < n; k++)
                {
                    var p = a + (b - a) * ((k + 0.5) / n); // 조각 중점의 칸에 조각 길이를 더함
                    long key = Key((long)Math.Floor(p.X / cell), (long)Math.Floor(p.Y / cell));
                    len.TryGetValue(key, out var v); len[key] = v + l / n;
                }
            }
            // 밀집 칸 (칸 좌표)
            var dense = new HashSet<(long x, long y)>();
            foreach (var kv in len)
                if (kv.Value >= minLen)
                {
                    long x = (long)Math.Round((double)kv.Key / 1000003L), y = kv.Key - x * 1000003L; // Key 의 역 (y 는 ±50만 칸 안)
                    dense.Add((x, y));
                }
            double Len((long x, long y) c) => len.TryGetValue(Key(c.x, c.y), out var v) ? v : 0;

            // 이웃 (8방향) 으로 이어진 칸 묶음
            List<List<(long x, long y)>> Components(IEnumerable<(long x, long y)> cells)
            {
                var set = new HashSet<(long, long)>(cells);
                var seen = new HashSet<(long, long)>();
                var res = new List<List<(long x, long y)>>();
                foreach (var st in set)
                {
                    if (!seen.Add(st)) continue;
                    var comp = new List<(long x, long y)>();
                    var stack = new Stack<(long x, long y)>(); stack.Push(st);
                    while (stack.Count > 0)
                    {
                        var c = stack.Pop(); comp.Add(c);
                        for (int dx = -1; dx <= 1; dx++)
                            for (int dy = -1; dy <= 1; dy++)
                            {
                                var nc = (c.x + dx, c.y + dy);
                                if (set.Contains(nc) && seen.Add(nc)) stack.Push(nc);
                            }
                    }
                    res.Add(comp);
                }
                return res;
            }

            // 너무 큰 덩어리: 가로·세로 줄 중 칸당 선 길이가 가장 적은 줄을 빼고 다시 나눔 (재귀)
            int maxCells = Math.Max(2, (int)Math.Round(maxSize / cell));
            var parts = new List<List<(long x, long y)>>();
            void Split(List<(long x, long y)> comp, int depth)
            {
                long x0 = comp.Min(c => c.x), x1 = comp.Max(c => c.x), y0 = comp.Min(c => c.y), y1 = comp.Max(c => c.y);
                if ((x1 - x0 + 1 <= maxCells && y1 - y0 + 1 <= maxCells) || depth > 40) { parts.Add(comp); return; }
                // 닫힌 Polyline 등 도형 하나가 이 덩어리를 감싸면 (덩어리가 그 도형 넓이의 절반 이상) 하나의 요소로 보고 나누지 않음
                if (whole != null)
                {
                    var cb = new Bounds2 { MinX = x0 * cell, MinY = y0 * cell, MaxX = (x1 + 1) * cell, MaxY = (y1 + 1) * cell };
                    double ca = cb.Width * cb.Height;
                    foreach (var w in whole)
                        if (w.MinX <= cb.MinX + cell && w.MinY <= cb.MinY + cell && w.MaxX >= cb.MaxX - cell && w.MaxY >= cb.MaxY - cell
                            && ca >= w.Width * w.Height * 0.5) { parts.Add(comp); return; }
                }
                (bool vert, long at, double score) best = (false, 0, double.MaxValue);
                foreach (bool vert in new[] { true, false })
                {
                    long lo = vert ? x0 : y0, hi = vert ? x1 : y1;
                    if (hi - lo < 2) continue;
                    var sum = new Dictionary<long, (double l, int n)>();
                    foreach (var c in comp)
                    {
                        long k = vert ? c.x : c.y;
                        sum.TryGetValue(k, out var v); sum[k] = (v.l + Len(c), v.n + 1);
                    }
                    for (long k = lo + 1; k < hi; k++) // 끝 줄은 자르지 않음
                    {
                        sum.TryGetValue(k, out var v);
                        // 줄의 선 길이 합 (적을수록 통로) — 덩어리 폭 대비로 비교
                        double score = v.l / Math.Max(1, (vert ? y1 - y0 + 1 : x1 - x0 + 1));
                        if (score < best.score) best = (vert, k, score);
                    }
                }
                if (best.score == double.MaxValue) { parts.Add(comp); return; }
                var rest = comp.Where(c => (best.vert ? c.x : c.y) != best.at).ToList();
                foreach (var sub in Components(rest)) Split(sub, depth + 1);
            }
            foreach (var comp in Components(dense)) Split(comp, 0);

            var owner = new Dictionary<(long, long), int>();
            for (int id = 0; id < parts.Count; id++)
                if (parts[id].Count >= minCells) foreach (var c in parts[id]) owner[c] = id;
            var groups = new Dictionary<int, Dense>();
            for (int i = 0; i < segs.Count; i++)
            {
                var a = segs[i].a; var b = segs[i].b;
                double l = (b - a).Length;
                if (double.IsNaN(l) || l > maxSeg) continue;
                var m = (a + b) * 0.5;
                long mx = (long)Math.Floor(m.X / cell), my = (long)Math.Floor(m.Y / cell);
                if (!owner.TryGetValue((mx, my), out int id))
                {
                    // 나눌 때 뺀 줄 (통로) 의 선: 이웃 칸의 덩어리에 넣음 (벽 추정에 남지 않도록)
                    if (!dense.Contains((mx, my))) continue;
                    id = -1;
                    for (int dx = -1; dx <= 1 && id < 0; dx++)
                        for (int dy = -1; dy <= 1 && id < 0; dy++)
                            if (owner.TryGetValue((mx + dx, my + dy), out int nid)) id = nid;
                    if (id < 0) continue;
                }
                if (!groups.TryGetValue(id, out var g)) groups[id] = g = new Dense { Cells = parts[id].Count };
                g.Segs.Add(i);
            }
            foreach (var kv in groups)
            {
                // 상자는 그 덩어리 칸 범위 (+1칸) 로 잘라서 잼 (긴 선이 이웃 덩어리까지 뻗어 상자가 겹치지 않도록)
                var cells = parts[kv.Key];
                var clip = new Bounds2 { MinX = (cells.Min(c => c.x) - 1) * cell, MinY = (cells.Min(c => c.y) - 1) * cell,
                                         MaxX = (cells.Max(c => c.x) + 2) * cell, MaxY = (cells.Max(c => c.y) + 2) * cell };
                kv.Value.Rect = AlignedRect(segs, kv.Value.Segs, clip);
            }
            return groups.Values.ToList();
        }

        /// <summary>선의 주 방향 (길이 가중, 90도 접기) 에 맞춘 외접 사각형</summary>
        static OrientedRect AlignedRect(List<(Vec2 a, Vec2 b)> segs, List<int> idx, Bounds2? clip = null)
        {
            Vec2 Clip(Vec2 p) => clip is Bounds2 c ? new Vec2(Math.Max(c.MinX, Math.Min(c.MaxX, p.X)), Math.Max(c.MinY, Math.Min(c.MaxY, p.Y))) : p;
            var hist = new double[90];
            foreach (int i in idx)
            {
                var d = segs[i].b - segs[i].a;
                double l = d.Length;
                if (l <= 0) continue;
                double ang = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
                ang = ((ang % 90) + 90) % 90;
                hist[(int)Math.Floor(ang) % 90] += l;
            }
            int bi = 0; double bv = -1;
            for (int k = 0; k < 90; k++)
            {
                double v = hist[k] + 0.5 * (hist[(k + 89) % 90] + hist[(k + 1) % 90]); // 이웃 1도 포함
                if (v > bv) { bv = v; bi = k; }
            }
            // 봉우리 칸 안의 평균 각도
            double sx = 0, sw = 0;
            foreach (int i in idx)
            {
                var d = segs[i].b - segs[i].a;
                double l = d.Length; if (l <= 0) continue;
                double ang = ((Math.Atan2(d.Y, d.X) * 180 / Math.PI % 90) + 90) % 90;
                double diff = ang - (bi + 0.5); if (diff > 45) diff -= 90; if (diff < -45) diff += 90;
                if (Math.Abs(diff) <= 1.5) { sx += diff * l; sw += l; }
            }
            double deg = bi + 0.5 + (sw > 0 ? sx / sw : 0);
            if (deg > 45) deg -= 90;
            double rad = deg * Math.PI / 180, cs = Math.Cos(rad), sn = Math.Sin(rad);
            double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
            foreach (int i in idx)
                foreach (var p0 in new[] { segs[i].a, segs[i].b })
                {
                    var p = Clip(p0);
                    double u = p.X * cs + p.Y * sn, v = -p.X * sn + p.Y * cs;
                    u0 = Math.Min(u0, u); u1 = Math.Max(u1, u); v0 = Math.Min(v0, v); v1 = Math.Max(v1, v);
                }
            double cu = (u0 + u1) / 2, cv = (v0 + v1) / 2;
            var c = new Vec2(cu * cs - cv * sn, cu * sn + cv * cs);
            double w = u1 - u0, h = v1 - v0;
            // OrientedRect: Width = 긴 변 (MinAreaRect 와 같게)
            return w >= h ? new OrientedRect { Center = c, Width = w, Depth = h, Rotation = rad }
                          : new OrientedRect { Center = c, Width = h, Depth = w, Rotation = rad + Math.PI / 2 };
        }

        /// <summary>두 선분 사이 최단 거리</summary>
        public static double SegDist(Vec2 a, Vec2 b, Vec2 c, Vec2 d)
        {
            if (Intersect(a, b, c, d)) return 0;
            return Math.Min(Math.Min(PointSeg(a, c, d), PointSeg(b, c, d)), Math.Min(PointSeg(c, a, b), PointSeg(d, a, b)));
        }

        public static double PointSeg(Vec2 p, Vec2 a, Vec2 b)
        {
            var ab = b - a;
            double l2 = Vec2.Dot(ab, ab);
            double t = l2 < 1e-12 ? 0 : Math.Max(0, Math.Min(1, Vec2.Dot(p - a, ab) / l2));
            return (p - (a + ab * t)).Length;
        }

        static bool Intersect(Vec2 a, Vec2 b, Vec2 c, Vec2 d)
        {
            double d1 = Vec2.Cross(b - a, c - a), d2 = Vec2.Cross(b - a, d - a);
            double d3 = Vec2.Cross(d - c, a - c), d4 = Vec2.Cross(d - c, b - c);
            return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
        }
    }
}
