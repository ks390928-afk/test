using System;
using System.Collections.Generic;
using System.Linq;

namespace DxfScene.Core
{
    /// <summary>
    /// 형상으로 도로 판별: 레이어 규칙에 안 걸린 선을 이어 붙여 만든 "닫힌 고리" 두 개가
    /// 일정한 간격으로 나란히 한 바퀴 돌면 (트랙·순환 도로) 그 사이를 도로 띠로 본다.
    /// 좌표는 도면 좌표 (mm).
    /// </summary>
    public static class RoadDetector
    {
        public sealed class Ring
        {
            public List<Vec2> Outer, Inner;     // 바깥 / 안쪽 고리 (닫힘, 첫 점 반복 없음)
            public double Gap;                  // 도로 폭 (mm)
            public HashSet<int> Segs = new HashSet<int>(); // 사용한 선 번호
            public List<List<Vec2>> Pieces = new List<List<Vec2>>(); // 띠를 나눈 다각형 (mm)
            public List<List<Vec2>> Centers = new List<List<Vec2>>(); // 조각마다 중심선 (mm). 이웃 조각과 끝점이 정확히 같음
        }

        /// <summary>
        /// segs: 선분 목록. minLength: 고리 최소 길이, minGap/maxGap: 도로 폭 범위 (모두 mm)
        /// </summary>
        public static List<Ring> Find(IList<Seg> segs, double minLength = 100000, double minGap = 2000, double maxGap = 40000)
        {
            var loops = Loops(segs, minLength);
            var rings = new List<Ring>();
            if (loops.Count < 2) return rings;
            var used = new HashSet<int>();
            // 큰 고리부터: 그 안에 일정 간격으로 들어간 고리를 찾음
            var order = Enumerable.Range(0, loops.Count).OrderByDescending(i => loops[i].b.Area).ToList();
            foreach (int oi in order)
            {
                if (used.Contains(oi)) continue;
                var o = loops[oi];
                Ring best = null; int bestI = -1;
                foreach (int ii in order)
                {
                    if (ii == oi || used.Contains(ii)) continue;
                    var n = loops[ii];
                    if (!o.b.Expand(1).Contains(n.b) || n.b.Area >= o.b.Area) continue;
                    if (!PolygonUtil.PointInPolygon(o.p, n.p[0])) continue;
                    double gap = ConstantGap(o.p, n.p, minGap, maxGap);
                    if (gap <= 0 || (best != null && gap >= best.Gap)) continue; // 가장 가까운 (안쪽 바로 옆) 고리
                    best = new Ring { Outer = o.p, Inner = n.p, Gap = gap };
                    bestI = ii;
                }
                if (best == null) continue;
                used.Add(oi); used.Add(bestI);
                best.Segs.UnionWith(o.segs); best.Segs.UnionWith(loops[bestI].segs);
                best.Pieces = Band(best.Outer, best.Inner, best.Gap, best.Centers);
                rings.Add(best);
            }
            return rings;
        }

        // ------------------------------------------------------------
        // 선 이어 붙이기 → 닫힌 고리
        // ------------------------------------------------------------
        static List<(List<Vec2> p, Bounds2 b, List<int> segs)> Loops(IList<Seg> segs, double minLength)
        {
            const double Snap = 2; // mm: 이 거리 안의 끝점은 같은 점
            long Key(Vec2 p) => ((long)Math.Round(p.X / Snap) << 32) ^ (uint)(long)Math.Round(p.Y / Snap);
            var at = new Dictionary<long, List<int>>();
            void Put(long k, int i) { if (!at.TryGetValue(k, out var l)) at[k] = l = new List<int>(2); l.Add(i); }
            for (int i = 0; i < segs.Count; i++)
            {
                if ((segs[i].B - segs[i].A).Length < 1e-6) continue;
                Put(Key(segs[i].A), i); Put(Key(segs[i].B), i);
            }
            // 반올림 경계에 걸린 끝점: 이웃 칸까지 찾음
            List<int> Near(Vec2 p)
            {
                if (at.TryGetValue(Key(p), out var l)) return l;
                foreach (var dx in new[] { -1, 0, 1 })
                    foreach (var dy in new[] { -1, 0, 1 })
                        if (at.TryGetValue(Key(p + new Vec2(dx * Snap, dy * Snap)), out l)) return l;
                return null;
            }

            var done = new bool[segs.Count];
            var res = new List<(List<Vec2>, Bounds2, List<int>)>();
            for (int s0 = 0; s0 < segs.Count; s0++)
            {
                if (done[s0] || (segs[s0].B - segs[s0].A).Length < 1e-6) continue;
                done[s0] = true;
                var pts = new List<Vec2> { segs[s0].A, segs[s0].B };
                var ids = new List<int> { s0 };
                double len = (segs[s0].B - segs[s0].A).Length;
                // 끝에서 갈림 없이 (그 점에 선이 2개뿐) 이어지는 동안 따라감
                bool closed = false;
                for (int guard = 0; guard < 200000; guard++)
                {
                    var end = pts[pts.Count - 1];
                    var l = Near(end);
                    if (l == null || l.Count != 2) break;
                    int nx = l[0] == ids[ids.Count - 1] ? l[1] : l[0];
                    if (nx == s0) { closed = true; break; }
                    if (done[nx]) break;
                    done[nx] = true; ids.Add(nx);
                    var sg = segs[nx];
                    var q = (sg.A - end).Length <= (sg.B - end).Length ? sg.B : sg.A;
                    len += (q - end).Length;
                    pts.Add(q);
                }
                if (!closed || len < minLength || pts.Count < 4) continue;
                pts.RemoveAt(pts.Count - 1); // 마지막 점 = 첫 점
                var b = Bounds2.Of(pts);
                res.Add((pts, b, ids));
            }
            return res;
        }

        // ------------------------------------------------------------
        // 두 고리가 일정한 간격인지: 서로의 점에서 상대 고리까지 거리. 간격 (mm) 또는 0
        // ------------------------------------------------------------
        static double ConstantGap(List<Vec2> outer, List<Vec2> inner, double minGap, double maxGap)
        {
            var d = new List<double>();
            foreach (var p in Sample(inner, 200)) d.Add(Dist(outer, p).d);
            foreach (var p in Sample(outer, 200)) d.Add(Dist(inner, p).d);
            d.Sort();
            double g = d[d.Count / 2];
            if (g < minGap || g > maxGap) return 0;
            double tol = Math.Max(300, g * 0.1);
            int ok = d.Count(x => Math.Abs(x - g) <= tol);
            return ok >= d.Count * 0.95 ? g : 0;
        }

        /// <summary>고리 둘레를 n 등분한 점</summary>
        static IEnumerable<Vec2> Sample(List<Vec2> loop, int n)
        {
            double total = 0;
            for (int i = 0; i < loop.Count; i++) total += (loop[(i + 1) % loop.Count] - loop[i]).Length;
            double step = total / n, t = 0;
            for (int i = 0; i < loop.Count; i++)
            {
                var a = loop[i]; var b = loop[(i + 1) % loop.Count];
                double l = (b - a).Length;
                while (t <= l && l > 0) { yield return a + (b - a) * (t / l); t += step; }
                t -= l;
            }
        }

        /// <summary>점에서 고리 (닫힌 선) 까지 가장 가까운 점과 거리</summary>
        static (Vec2 q, double d) Dist(List<Vec2> loop, Vec2 p)
        {
            var best = (q: loop[0], d: double.MaxValue);
            for (int i = 0; i < loop.Count; i++)
            {
                var a = loop[i]; var b = loop[(i + 1) % loop.Count];
                var ab = b - a;
                double l2 = Vec2.Dot(ab, ab);
                double t = l2 > 0 ? Math.Max(0, Math.Min(1, Vec2.Dot(p - a, ab) / l2)) : 0;
                var q = a + ab * t;
                double dd = (p - q).Length;
                if (dd < best.d) best = (q, dd);
            }
            return best;
        }

        // ------------------------------------------------------------
        // 두 고리 사이 띠 → 작은 다각형 여러 개 (안쪽 고리를 따라 약 100m 씩)
        // ------------------------------------------------------------
        static List<List<Vec2>> Band(List<Vec2> outer, List<Vec2> inner, double gap, List<List<Vec2>> centers)
        {
            const double Step = 5000, PieceLen = 100000; // mm
            // 안쪽 고리를 바깥쪽 (띠 쪽) 으로 미는 단위 법선: 반시계 고리면 진행 방향의 오른쪽
            double sign = PolygonUtil.SignedArea(inner) >= 0 ? 1 : -1;
            Vec2 Normal(Vec2 a, Vec2 b) { var d = b - a; double l = d.Length; return l < 1e-9 ? new Vec2(0, 0) : new Vec2(d.Y, -d.X) * (sign / l); }
            // 안쪽 고리를 촘촘히 (꼭짓점은 유지). 중심선 점 = 안쪽 선을 도로 폭의 절반만큼 바깥으로 민 선 위의 점
            //  (꼭짓점은 양쪽 변의 법선을 합친 방향으로 밀어, 꺾이는 각도가 안쪽 선과 같게 = 도면의 원호 분할 각도 그대로)
            var q = new List<Vec2>();
            var cq = new List<Vec2>();
            int m = inner.Count;
            for (int i = 0; i < m; i++)
            {
                var a = inner[i]; var b = inner[(i + 1) % m];
                var n0 = Normal(inner[(i - 1 + m) % m], a); var n1 = Normal(a, b);
                double dot = n0.X * n1.X + n0.Y * n1.Y;
                var miter = dot > -0.9 ? (n0 + n1) * (1 / (1 + dot)) : n1; // 꼭짓점: 두 법선의 합 방향, 길이 = 1/cos(반각)
                int n = Math.Max(1, (int)Math.Ceiling((b - a).Length / Step));
                for (int k = 0; k < n; k++)
                {
                    var x = a + (b - a) * ((double)k / n);
                    q.Add(x);
                    cq.Add(x + (k == 0 ? miter : n1) * (gap * 0.5));
                }
            }
            var p = q.Select(x => Dist(outer, x).q).ToList(); // 바깥 고리 위 대응점
            var res = new List<List<Vec2>>();
            int start = 0;
            while (start < q.Count)
            {
                double len = 0; int end = start;
                while (end < q.Count && len < PieceLen) { len += (q[(end + 1) % q.Count] - q[end]).Length; end++; }
                // start..end (end 는 다음 조각의 시작, 마지막 조각은 0 으로 닫음)
                var poly = new List<Vec2>();
                for (int k = start; k <= end; k++) poly.Add(q[k % q.Count]);
                for (int k = end; k >= start; k--) poly.Add(p[k % q.Count]);
                res.Add(poly);
                // 중심선 (다음 조각과 같은 점에서 이어짐)
                var center = new List<Vec2>();
                for (int k = start; k <= end; k++) center.Add(cq[k % q.Count]);
                centers.Add(center);
                start = end;
            }
            return res;
        }
    }
}
