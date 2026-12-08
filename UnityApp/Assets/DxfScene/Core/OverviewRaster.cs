using System;

namespace DxfScene.Core
{
    /// <summary>
    /// 층·안 확인 화면의 개요도: 도면 선을 회색조 그림으로 그리기 (전체 또는 확대한 범위) + 클릭한 점을 가까운 선 끝점에 붙이기
    /// </summary>
    public static class OverviewRaster
    {
        /// <summary>
        /// view (도면 좌표 mm) 범위를 w × h 회색조 그림으로 (255 = 흰색, 64 = 선). 위쪽 행 = view 의 MaxY.
        /// 범위 밖의 선은 잘라서 그림 (확대해도 빠름)
        /// </summary>
        public static byte[] Render(FlatDrawing d, Bounds2 view, int w, int h)
        {
            var px = new byte[w * h];
            for (int i = 0; i < px.Length; i++) px[i] = 255;
            if (!view.Valid || view.Width <= 0 || view.Height <= 0) return px;
            double sx = w / view.Width, sy = h / view.Height;
            foreach (var m in d.Marks)
            {
                if (!m.IsSegment) continue;
                // 범위 밖이면 건너뜀
                if (Math.Max(m.A.X, m.B.X) < view.MinX || Math.Min(m.A.X, m.B.X) > view.MaxX ||
                    Math.Max(m.A.Y, m.B.Y) < view.MinY || Math.Min(m.A.Y, m.B.Y) > view.MaxY) continue;
                double x0 = (m.A.X - view.MinX) * sx, y0 = (view.MaxY - m.A.Y) * sy; // 화면 Y 는 아래로
                double x1 = (m.B.X - view.MinX) * sx, y1 = (view.MaxY - m.B.Y) * sy;
                if (!Clip(ref x0, ref y0, ref x1, ref y1, w, h)) continue;
                int n = (int)Math.Ceiling(Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)));
                for (int i = 0; i <= n; i++)
                {
                    double t = n == 0 ? 0 : (double)i / n;
                    int x = (int)(x0 + (x1 - x0) * t), y = (int)(y0 + (y1 - y0) * t);
                    if (x < 0 || y < 0 || x >= w || y >= h) continue;
                    px[y * w + x] = 64;
                }
            }
            return px;
        }

        /// <summary>선분을 0 ~ w, 0 ~ h 사각형으로 자름 (Liang–Barsky). 전부 밖이면 false</summary>
        static bool Clip(ref double x0, ref double y0, ref double x1, ref double y1, int w, int h)
        {
            double t0 = 0, t1 = 1, dx = x1 - x0, dy = y1 - y0;
            bool Edge(double p, double q)
            {
                if (Math.Abs(p) < 1e-12) return q >= 0;
                double r = q / p;
                if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
                else { if (r < t0) return false; if (r < t1) t1 = r; }
                return true;
            }
            if (!Edge(-dx, x0) || !Edge(dx, w - x0) || !Edge(-dy, y0) || !Edge(dy, h - y0)) return false;
            double ax = x0 + dx * t0, ay = y0 + dy * t0, bx = x0 + dx * t1, by = y0 + dy * t1;
            x0 = ax; y0 = ay; x1 = bx; y1 = by;
            return true;
        }

        /// <summary>p 에서 radius (mm) 안의 가장 가까운 선 끝점 (건물 모서리 등). 없으면 null</summary>
        public static Vec2? Snap(FlatDrawing d, Vec2 p, double radius)
        {
            double best = radius * radius;
            Vec2? hit = null;
            foreach (var m in d.Marks)
            {
                if (!m.IsSegment) continue;
                double ax = m.A.X - p.X, ay = m.A.Y - p.Y, da = ax * ax + ay * ay;
                if (da < best) { best = da; hit = m.A; }
                double bx = m.B.X - p.X, by = m.B.Y - p.Y, db = bx * bx + by * by;
                if (db < best) { best = db; hit = m.B; }
            }
            return hit;
        }
    }
}
