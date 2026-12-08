using System;
using System.Collections.Generic;
using System.Linq;

namespace DxfScene.Core
{
    /// <summary>
    /// 작업자 (WORKER) 방향: 1 m 안 (외곽선끼리의 거리) 에 설비 (MACHINE) 가 있으면 가장 가까운 설비 쪽을 봄.
    /// 바라보는 곳 = 작업자 중심에서 가장 가까운 설비 외곽선 위의 점. 같은 층의 설비만.
    /// 작업자의 정면 = 방향 있는 사각형의 로컬 -Y 쪽 (긴 변 = 어깨 방향, 면 그림의 정면과 같음).
    /// </summary>
    public static class WorkerFacing
    {
        public const double Range = 1.0; // m

        /// <summary>작업자 → 바라볼 방향 (도면 반시계 라디안). 1 m 안에 설비가 없는 작업자는 넣지 않음</summary>
        public static Dictionary<SceneObject, double> Compute(IEnumerable<SceneObject> workers, IEnumerable<SceneObject> machines)
        {
            var res = new Dictionary<SceneObject, double>();
            var ms = machines.Select(m => (m, poly: Outline(m))).Where(x => x.poly.Count >= 3)
                             .Select(x => (x.m, x.poly, b: Bounds2.Of(x.poly))).ToList();
            if (ms.Count == 0) return res;
            foreach (var w in workers)
            {
                var wp = Outline(w);
                if (wp.Count < 3) continue;
                var wb = Bounds2.Of(wp).Expand(Range);
                var c = Bounds2.Of(wp).Center;
                double best = double.MaxValue; Vec2 target = c;
                foreach (var (m, mp, mb) in ms)
                {
                    if (m == w || m.Floor != w.Floor || !mb.Intersects(wb)) continue;
                    double d = Distance(wp, mp);
                    if (d > Range || d >= best) continue;
                    best = d; target = Nearest(mp, c);
                }
                var dir = target - c;
                if (best <= Range && dir.Length > 1e-6) res[w] = Math.Atan2(dir.Y, dir.X);
            }
            return res;
        }

        /// <summary>작업자가 angle 쪽을 보도록 돌린 사각형 (크기 그대로, 긴 변 = 로컬 X, 정면 = 로컬 -Y)</summary>
        public static OrientedRect Rect(SceneObject w, double angle)
        {
            var r = w.Poly != null ? PolygonUtil.MinAreaRect(w.Poly) : w.Rect;
            double a = Math.Max(r.Width, r.Depth), b = Math.Min(r.Width, r.Depth);
            return new OrientedRect { Center = r.Center, Width = a, Depth = b, Rotation = angle + Math.PI / 2 };
        }

        static List<Vec2> Outline(SceneObject o) => o.Poly != null && o.Poly.Count >= 3 ? o.Poly.ToList() : o.Rect.Corners().ToList();

        /// <summary>두 다각형 외곽선 사이의 거리 (겹치거나 안에 들면 0)</summary>
        static double Distance(List<Vec2> a, List<Vec2> b)
        {
            if (PolygonUtil.PointInPolygon(b, a[0]) || PolygonUtil.PointInPolygon(a, b[0])) return 0;
            double d = double.MaxValue;
            for (int i = 0; i < a.Count; i++)
                for (int j = 0; j < b.Count; j++)
                    d = Math.Min(d, SegSeg(a[i], a[(i + 1) % a.Count], b[j], b[(j + 1) % b.Count]));
            return d;
        }

        /// <summary>다각형 외곽선 위에서 p 에 가장 가까운 점</summary>
        static Vec2 Nearest(List<Vec2> poly, Vec2 p)
        {
            double best = double.MaxValue; Vec2 r = poly[0];
            for (int i = 0; i < poly.Count; i++)
            {
                var q = Closest(poly[i], poly[(i + 1) % poly.Count], p);
                double d = (q - p).Length;
                if (d < best) { best = d; r = q; }
            }
            return r;
        }

        static Vec2 Closest(Vec2 a, Vec2 b, Vec2 p)
        {
            var ab = b - a;
            double l2 = Vec2.Dot(ab, ab);
            double t = l2 < 1e-18 ? 0 : Math.Max(0, Math.Min(1, Vec2.Dot(p - a, ab) / l2));
            return a + ab * t;
        }

        static double SegSeg(Vec2 a, Vec2 b, Vec2 c, Vec2 d)
        {
            if (Cross(b - a, c - a) * Cross(b - a, d - a) < 0 && Cross(d - c, a - c) * Cross(d - c, b - c) < 0) return 0; // 교차
            return Math.Min(Math.Min((Closest(a, b, c) - c).Length, (Closest(a, b, d) - d).Length),
                            Math.Min((Closest(c, d, a) - a).Length, (Closest(c, d, b) - b).Length));
        }

        static double Cross(Vec2 u, Vec2 v) => u.X * v.Y - u.Y * v.X;
    }
}
