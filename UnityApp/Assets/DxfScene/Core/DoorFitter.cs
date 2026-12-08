using System;
using System.Collections.Generic;
using System.Linq;

namespace DxfScene.Core
{
    /// <summary>
    /// 문을 가까운 벽에 맞춘다 (같은 층, 장면 좌표 m).
    ///  - 0.5 m 안에 벽이 있으면 그 벽 안의 문으로 본다: 방향 = 벽 방향, 위치 = 벽 중심선 위
    ///  - 벽 사이 (벽 끝과 벽 끝 사이의 빈 곳) 에 있으면: 폭 = 벽 사이 거리, 위치 = 그 사이의 가운데
    ///  - 벽 사이가 아니면 (벽 안): 폭·높이 = 도면 그대로
    ///  두께는 어느 쪽이든 그대로.
    /// </summary>
    public static class DoorFitter
    {
        public const double NearWall = 0.5;   // 이 거리 안에 벽이 있으면 그 벽 안의 문 (m)
        const double ShortWall = 0.35;        // 이보다 짧은 벽 조각 = 벽 끝 마감선 (문틀). 벽 사이의 경계로만 씀 (m)
        const double MaxWallThick = 1.0;      // 이보다 두꺼운 벽 도형은 벽 선으로 보지 않음 (m)
        const double MinGap = 0.4;            // 문으로 볼 가장 좁은 벽 사이 (m)
        const double MinCover = 0.7;          // 문 범위가 벽 사이를 이 비율 이상 덮어야 벽 사이의 문
        const double MidPart = 0.1;           // 문 범위의 중심이 벽 사이의 양 끝 10% 를 뺀 가운데에 있거나,
        const double MaxWallShare = 0.4;      //  문 범위 (벽 방향) 중 벽이 차지하는 비율이 이 이하여야 함 (벽 위에 그린 큰 문을 옆의 좁은 틈에 줄이지 않도록)

        sealed class Piece { public List<Vec2> Poly; public OrientedRect R; public Bounds2 B; } // R: Width ≥ Depth (긴 쪽 = 로컬 X)
        sealed class WallLine { public double Angle, Offset, Thick, Dist, Along, Extent; }     // Offset = 법선 방향 위치 (v·p), Along = 벽 선을 따라 놓인 문 범위 길이, Extent = 벽 방향의 문 범위 길이

        /// <summary>판별 과정 기록 (CLI 디버그용, 보통 null)</summary>
        public static Action<string> Trace;

        /// <summary>맞춘 결과 (CLI 확인용)</summary>
        public struct Result { public int Between, InWall; }

        /// <summary>
        /// doors: 문 물체와 그 탐색 범위 (블록 외곽 등. 문 자신이 얇은 판이라 방향이 틀려도 벽 사이를 찾도록).
        /// walls: 같은 층의 벽·창.
        /// </summary>
        public static Result Fit(List<(SceneObject door, OrientedRect area)> doors, List<SceneObject> walls)
        {
            var pieces = walls.Select(ToPiece).Where(p => p != null).ToList();
            var res = new Result();
            foreach (var (o, area) in doors)
            {
                int k = FitOne(o, area, pieces);
                if (k == 1) res.Between++;
                else if (k == 2) res.InWall++;
            }
            return res;
        }

        static Piece ToPiece(SceneObject w)
        {
            var poly = w.Poly ?? w.Rect.Corners().ToList();
            if (poly.Count < 3) return null;
            var r = Long(w.Poly != null ? PolygonUtil.MinAreaRect(w.Poly) : w.Rect);
            return new Piece { Poly = poly, R = r, B = Bounds2.Of(poly) };
        }

        /// <summary>긴 변이 로컬 X (Width) 가 되도록</summary>
        static OrientedRect Long(OrientedRect r)
        {
            if (r.Depth > r.Width) { (r.Width, r.Depth) = (r.Depth, r.Width); r.Rotation += Math.PI / 2; }
            return r;
        }

        /// <summary>0 = 그대로, 1 = 벽 사이에 맞춤, 2 = 벽 안 (방향을 벽에)</summary>
        static int FitOne(SceneObject o, OrientedRect area, List<Piece> pieces)
        {
            var dp = o.Poly ?? o.Rect.Corners().ToList();
            if (dp.Count < 3) return 0;
            var dr = Long(o.Poly != null ? PolygonUtil.MinAreaRect(o.Poly) : o.Rect); // Width = 도면의 폭, Depth = 두께
            var ac = area.Corners();
            var acl = ac.ToList();
            var foot = dp.Concat(ac).ToList(); // 문 + 탐색 범위
            var fb = Bounds2.Of(foot);
            var near = pieces.Where(p => p.B.Intersects(fb.Expand(NearWall + Math.Max(1.0, 0.5 * Math.Max(fb.Width, fb.Height))))).ToList();

            // 1) 0.5 m 안의 벽 → 벽 선 후보 (방향·중심선·두께)
            var lines = new List<WallLine>();
            foreach (var p in near)
            {
                if (p.R.Width < ShortWall || p.R.Depth > MaxWallThick) continue;
                if (!p.B.Intersects(fb.Expand(NearWall))) continue;
                double d = Math.Min(PolyDistance(dp, p.Poly), PolyDistance(acl, p.Poly)); // 문 + 도면의 문 기호 (블록 외곽) 에서 잰 거리
                if (d > NearWall) continue;
                double ang = Mod(p.R.Rotation, Math.PI);
                var v = new Vec2(-Math.Sin(ang), Math.Cos(ang));
                double off = Vec2.Dot(p.R.Center, v);
                var same = lines.FirstOrDefault(l => AngleDiff(l.Angle, ang) < 2 * Math.PI / 180 && Math.Abs(l.Offset - off) < 0.05);
                if (same != null) { same.Dist = Math.Min(same.Dist, d); continue; }
                lines.Add(new WallLine { Angle = ang, Offset = off, Thick = p.R.Depth, Dist = d });
            }
            if (lines.Count == 0) return 0;

            // 2) 벽 선마다 문 범위를 덮는 벽 사이를 찾음
            var O = area.Center;
            WallLine bestLine = null; double bestL = 0, bestR = 0, bestCover = 0;
            foreach (var l in lines)
            {
                var u = new Vec2(Math.Cos(l.Angle), Math.Sin(l.Angle));
                var v = new Vec2(-u.Y, u.X);
                double off = l.Offset - Vec2.Dot(O, v);
                double h = Math.Max(l.Thick * 0.5 - 0.01, 0.02);
                double f0 = foot.Min(p => Vec2.Dot(p - O, u)), f1 = foot.Max(p => Vec2.Dot(p - O, u));
                // 벽 선 (두께 + 0.5 m 띠) 을 따라 놓인 문 범위의 길이: 벽 끝에 닿기만 한 직각 벽보다 나란한 벽을 고르기 위함
                l.Extent = f1 - f0;
                l.Along = 0;
                foreach (var part in new[] { dp, acl })
                    if (StripRange(part, O, u, v, off - l.Thick * 0.5 - NearWall, off + l.Thick * 0.5 + NearWall, out double pa, out double pb)) l.Along = Math.Max(l.Along, pb - pa);
                var solids = new List<(double a, double b)>();
                var caps = new List<double>();
                foreach (var q in near)
                {
                    if (!StripRange(q.Poly, O, u, v, off - h, off + h, out double a, out double b)) continue;
                    // 짧고 가로지르는 조각 = 벽 끝 마감선: 그 중심선을 경계로 (두께로 잡으면 벽 사이가 좁아짐)
                    if (q.R.Width < ShortWall && AngleDiff(q.R.Rotation, l.Angle) > Math.PI / 4) caps.Add(Vec2.Dot(q.R.Center - O, u));
                    else solids.Add((a, b));
                }
                double share = WallShare(solids, f0, f1);
                Trace?.Invoke($"door {o.Text} {area.Width:F2}x{area.Depth:F2} ({O.X:F2},{O.Y:F2}) line {l.Angle * 180 / Math.PI:F1}° off {off:F2} t {l.Thick:F2} dist {l.Dist:F2} foot [{f0:F2},{f1:F2}] share {share:F2} solids {string.Join(" ", solids.OrderBy(x => x.a).Select(x => $"[{x.a:F2},{x.b:F2}]"))} caps {string.Join(" ", caps.Select(c => c.ToString("F2")))} gaps {string.Join(" ", Gaps(solids, caps).Select(g => $"[{g.L:F2},{g.R:F2}]"))}");
                foreach (var (L, R) in Gaps(solids, caps))
                {
                    if (R - L < MinGap) continue;
                    bool mid = L + (R - L) * MidPart <= 0 && 0 <= R - (R - L) * MidPart; // 문 범위 중심 (O) 이 사이의 가운데
                    if (!mid && share > MaxWallShare) continue;
                    double cover = (Math.Min(R, f1) - Math.Max(L, f0)) / (R - L);
                    if (cover < MinCover) continue;
                    if (bestLine == null || cover > bestCover + 1e-6 || (Math.Abs(cover - bestCover) <= 1e-6 && l.Dist < bestLine.Dist))
                    { bestLine = l; bestL = L; bestR = R; bestCover = cover; }
                }
            }

            if (bestLine != null)
            {
                var u = new Vec2(Math.Cos(bestLine.Angle), Math.Sin(bestLine.Angle));
                var v = new Vec2(-u.Y, u.X);
                double off = bestLine.Offset - Vec2.Dot(O, v);
                Place(o, O + u * ((bestL + bestR) * 0.5) + v * off, bestR - bestL, dr.Depth, Snap(bestLine.Angle, dr.Rotation));
                return 1;
            }

            // 3) 벽 사이가 아님 → 벽 안의 문 (문 범위가 가장 길게 따라 놓인 벽): 방향 = 벽, 위치 = 문 범위 중심을 벽 중심선 위로,
            //    폭 = 도면 (문 범위의 벽 방향 길이. 블록 문은 블록 외곽)
            //    문 범위가 벽과 직각으로 길면 (벽 끝에 닿은 문 등) 돌리지 않음
            double lf = Long(PolygonUtil.MinAreaRect(foot)).Width;
            var w = lines.Where(l => l.Extent >= lf * 0.5).OrderByDescending(l => Math.Round(l.Along / 0.05)).ThenBy(l => l.Dist).FirstOrDefault();
            if (w == null) return 0;
            var wv = new Vec2(-Math.Sin(w.Angle), Math.Cos(w.Angle));
            Place(o, O + wv * (w.Offset - Vec2.Dot(O, wv)), w.Extent, dr.Depth, Snap(w.Angle, dr.Rotation));
            return 2;
        }

        /// <summary>벽 방향이 문 자신의 축 (0·90·180·270° 돌린 것) 과 2° 안이면 문의 축으로 (추정 벽의 작은 기울기를 문에 옮기지 않음)</summary>
        static double Snap(double wall, double door)
        {
            double d = Mod(wall - door, Math.PI / 2);
            if (d > Math.PI / 4) d -= Math.PI / 2;
            return Math.Abs(d) < 2 * Math.PI / 180 ? wall - d : wall;
        }

        static void Place(SceneObject o, Vec2 c, double width, double thick, double angle)
        {
            o.Kind = ObjKind.Box;
            o.Poly = null;
            o.Rect = new OrientedRect { Center = c, Width = width, Depth = thick, Rotation = angle };
        }

        /// <summary>f0 ~ f1 중 벽 조각이 차지하는 비율</summary>
        static double WallShare(List<(double a, double b)> solids, double f0, double f1)
        {
            if (f1 <= f0) return 0;
            double sum = 0, end = f0;
            foreach (var (a, b) in solids.OrderBy(x => x.a))
            {
                double s0 = Math.Max(a, end), s1 = Math.Min(b, f1);
                if (s1 > s0) { sum += s1 - s0; end = s1; }
            }
            return sum / (f1 - f0);
        }

        /// <summary>벽 조각 (구간) 사이의 빈 곳. 빈 곳 안의 마감선은 경계로 나눔</summary>
        static IEnumerable<(double L, double R)> Gaps(List<(double a, double b)> solids, List<double> caps)
        {
            if (solids.Count + caps.Count < 2) yield break;
            // 겹친 구간 합치기
            var s = solids.OrderBy(x => x.a).ToList();
            var merged = new List<(double a, double b)>();
            foreach (var x in s)
            {
                if (merged.Count > 0 && x.a <= merged[merged.Count - 1].b + 0.005)
                    merged[merged.Count - 1] = (merged[merged.Count - 1].a, Math.Max(merged[merged.Count - 1].b, x.b));
                else merged.Add(x);
            }
            // 경계 = 벽 조각의 끝 + 마감선 (벽 조각 안의 마감선은 버림)
            var marks = new List<(double p, int kind)>(); // kind: 0 = 벽 시작, 1 = 벽 끝, 2 = 마감선
            foreach (var m in merged) { marks.Add((m.a, 0)); marks.Add((m.b, 1)); }
            foreach (var c in caps)
                if (!merged.Any(m => c > m.a + 0.005 && c < m.b - 0.005)) marks.Add((c, 2));
            marks = marks.OrderBy(x => x.p).ThenBy(x => x.kind == 0 ? 1 : 0).ToList();
            for (int i = 0; i + 1 < marks.Count; i++)
            {
                var (p0, k0) = marks[i];
                var (p1, k1) = marks[i + 1];
                if (k0 == 0 || k1 == 1) continue; // 벽 안쪽 (벽 시작 → 다음, 또는 → 벽 끝)
                yield return (p0, p1);
            }
        }

        /// <summary>다각형을 띠 (v·(p−O) 가 lo ~ hi) 로 잘라 u 방향 범위를 구함</summary>
        static bool StripRange(List<Vec2> poly, Vec2 O, Vec2 u, Vec2 v, double lo, double hi, out double a, out double b)
        {
            a = b = 0;
            var pts = poly.Select(p => (s: Vec2.Dot(p - O, u), t: Vec2.Dot(p - O, v))).ToList();
            pts = Clip(pts, lo, true);
            if (pts.Count > 0) pts = Clip(pts, hi, false);
            if (pts.Count == 0) return false;
            a = pts.Min(x => x.s); b = pts.Max(x => x.s);
            return true;
        }

        /// <summary>t ≥ lim (above) 또는 t ≤ lim 쪽만 남김 (Sutherland–Hodgman)</summary>
        static List<(double s, double t)> Clip(List<(double s, double t)> p, double lim, bool above)
        {
            var r = new List<(double s, double t)>();
            for (int i = 0; i < p.Count; i++)
            {
                var a = p[i]; var b = p[(i + 1) % p.Count];
                bool ia = above ? a.t >= lim : a.t <= lim, ib = above ? b.t >= lim : b.t <= lim;
                if (ia) r.Add(a);
                if (ia != ib)
                {
                    double k = (lim - a.t) / (b.t - a.t);
                    r.Add((a.s + (b.s - a.s) * k, lim));
                }
            }
            return r;
        }

        static double PolyDistance(List<Vec2> a, List<Vec2> b)
        {
            if (PolygonUtil.PointInPolygon(b, a[0]) || PolygonUtil.PointInPolygon(a, b[0])) return 0;
            double d = double.MaxValue;
            for (int i = 0; i < a.Count; i++)
                for (int j = 0; j < b.Count; j++)
                {
                    d = Math.Min(d, SegDistance(a[i], a[(i + 1) % a.Count], b[j], b[(j + 1) % b.Count]));
                    if (d <= 0) return 0;
                }
            return d;
        }

        static double SegDistance(Vec2 p1, Vec2 p2, Vec2 q1, Vec2 q2)
        {
            double d1 = Vec2.Cross(p2 - p1, q1 - p1), d2 = Vec2.Cross(p2 - p1, q2 - p1);
            double d3 = Vec2.Cross(q2 - q1, p1 - q1), d4 = Vec2.Cross(q2 - q1, p2 - q1);
            if (((d1 > 0) != (d2 > 0)) && ((d3 > 0) != (d4 > 0))) return 0; // 교차
            return Math.Min(Math.Min(PointSeg(q1, p1, p2), PointSeg(q2, p1, p2)), Math.Min(PointSeg(p1, q1, q2), PointSeg(p2, q1, q2)));
        }

        static double PointSeg(Vec2 p, Vec2 a, Vec2 b)
        {
            var ab = b - a;
            double l2 = Vec2.Dot(ab, ab);
            double t = l2 > 0 ? Math.Max(0, Math.Min(1, Vec2.Dot(p - a, ab) / l2)) : 0;
            return (a + ab * t - p).Length;
        }

        static double Mod(double x, double m) { x %= m; return x < 0 ? x + m : x; }

        /// <summary>두 방향 (180도 대칭) 의 차이 0 ~ π/2</summary>
        static double AngleDiff(double a, double b)
        {
            double d = Mod(a - b, Math.PI);
            return Math.Min(d, Math.PI - d);
        }
    }
}
