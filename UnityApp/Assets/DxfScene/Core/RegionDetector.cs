using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DxfScene.Core
{
    /// <summary>
    /// 도면 안의 떨어져 있는 그림 덩어리(층 / 안)를 찾는다.
    /// 격자에 도형을 찍고 → 팽창 → 연결요소로 묶는 방식.
    /// </summary>
    public static class RegionDetector
    {
        const int GridSize = 1024;

        public static List<Region> Detect(FlatDrawing d, RuleSet rules)
        {
            var regions = new List<Region>();
            if (d.Marks.Count == 0) return regions;

            // 1) 이상치(멀리 떨어진 잡도형)를 뺀 전체 범위
            var all = RobustBounds(d.Marks);
            double longSide = Math.Max(all.Width, all.Height);
            if (longSide <= 0) return regions;
            double cell = longSide / GridSize;
            int nx = (int)Math.Ceiling(all.Width / cell) + 1, ny = (int)Math.Ceiling(all.Height / cell) + 1;
            var grid = new int[nx * ny]; // 셀별 표시 개수

            // 2) 격자에 찍기. 아주 긴 직선(도면 테두리 등)은 서로 다른 그림을 이어버리므로 제외하고 따로 모은다
            double longSeg = longSide * 0.2;
            var longSegs = new List<Mark>();
            foreach (var m in d.Marks)
            {
                if (m.IsSegment)
                {
                    if ((m.B - m.A).Length > longSeg) { longSegs.Add(m); continue; }
                    RasterSeg(grid, nx, ny, all, cell, m.A, m.B);
                }
                else RasterBox(grid, nx, ny, all, cell, m.A, m.B);
            }

            // 3) 팽창 (간격 이하로 떨어진 그림은 하나로)
            int rad = Math.Max(1, (int)Math.Round(rules.RegionGapRatio * longSide / cell / 2));
            var occ = new bool[nx * ny];
            for (int i = 0; i < occ.Length; i++) occ[i] = grid[i] > 0;
            var dil = Dilate(occ, nx, ny, rad);

            // 4) 연결요소
            var label = new int[nx * ny];
            for (int i = 0; i < label.Length; i++) label[i] = -1;
            var comps = new List<(Bounds2 b, int count, bool frame)>();
            var q = new Queue<int>();
            for (int s = 0; s < dil.Length; s++)
            {
                if (!dil[s] || label[s] >= 0) continue;
                int id = comps.Count;
                var b = Bounds2.Empty; int cnt = 0;
                label[s] = id; q.Enqueue(s);
                while (q.Count > 0)
                {
                    int c = q.Dequeue();
                    int cx = c % nx, cy = c / nx;
                    if (occ[c])
                    {
                        cnt += grid[c];
                        b.Add(new Vec2(all.MinX + cx * cell, all.MinY + cy * cell));
                        b.Add(new Vec2(all.MinX + (cx + 1) * cell, all.MinY + (cy + 1) * cell));
                    }
                    if (cx > 0) Visit(c - 1); if (cx < nx - 1) Visit(c + 1);
                    if (cy > 0) Visit(c - nx); if (cy < ny - 1) Visit(c + nx);
                }
                comps.Add((b, cnt, false));

                void Visit(int k)
                {
                    if (dil[k] && label[k] < 0) { label[k] = id; q.Enqueue(k); }
                }
            }

            // 5) 도면 테두리(긴 선으로 된 사각형) 안의 요소는 한 영역으로 묶는다
            var frames = FindFrames(longSegs, longSide * 0.005);
            foreach (var f in frames) comps.Add((f, 0, true));
            // 다른 요소 안에 완전히 들어간 요소는 병합
            var list = comps.Where(c => c.b.Valid).OrderByDescending(c => c.b.Area).ToList();
            var merged = new List<(Bounds2 b, int count, bool frame)>();
            foreach (var c in list)
            {
                int host = merged.FindIndex(m => m.b.Expand(cell).Contains(c.b));
                if (host >= 0) merged[host] = (merged[host].b, merged[host].count + c.count, merged[host].frame);
                else merged.Add(c);
            }

            // 6) 작은 요소(주석, 범례 등) 제거
            double maxArea = merged.Count > 0 ? merged.Max(m => m.b.Area) : 0;
            int maxCount = merged.Count > 0 ? merged.Max(m => m.count) : 0;
            foreach (var m in merged)
            {
                if (m.b.Area < maxArea * rules.RegionMinAreaRatio) continue;
                if (m.count < maxCount * 0.02 && m.count > 0) continue;
                regions.Add(new Region { Bounds = m.b, MarkCount = m.count, HasFrame = m.frame });
            }
            // 위→아래, 왼쪽→오른쪽 순으로 번호
            regions = regions.OrderByDescending(r => Math.Round(r.Bounds.MaxY / (longSide * 0.05)))
                             .ThenBy(r => r.Bounds.MinX).ToList();
            for (int i = 0; i < regions.Count; i++) regions[i].Index = i + 1;

            AssignLabels(d, regions, rules);
            return regions;
        }

        // ------------------------------------------------------------
        // 층/안 문자 할당
        // ------------------------------------------------------------

        static void AssignLabels(FlatDrawing d, List<Region> regions, RuleSet rules)
        {
            if (regions.Count == 0) return;
            var floorCands = new List<(TextItem t, int floor)>();
            var altCands = new List<TextItem>();
            foreach (var t in d.Texts)
            {
                string s = t.Text.Replace("\n", " ").Trim();
                if (s.Length > 40) continue;
                foreach (var rx in rules.FloorLabels)
                {
                    var m = rx.Match(s);
                    if (!m.Success) continue;
                    var g = m.Groups["n"];
                    if (!g.Success || !int.TryParse(g.Value, out int n)) continue;
                    if (m.Groups["neg"].Success) n = -n;
                    floorCands.Add((t, n));
                    break;
                }
                foreach (var rx in rules.AltLabels)
                    if (rx.IsMatch(s)) { altCands.Add(t); break; }
            }

            // 너무 작은 문자(실명 등)는 제외: 최대 높이의 30% 이상만
            if (floorCands.Count > 0)
            {
                double hmax = floorCands.Max(c => c.t.Height);
                foreach (var c in floorCands.Where(c => c.t.Height >= hmax * 0.3).OrderByDescending(c => c.t.Height))
                {
                    var r = Nearest(regions, c.t.Pos);
                    if (r == null || r.Floor.HasValue) continue;
                    r.Floor = c.floor; r.FloorLabel = c.t.Text; r.LabelHeight = c.t.Height;
                }
            }
            if (altCands.Count > 0)
            {
                double hmax = altCands.Max(c => c.Height);
                foreach (var t in altCands.Where(c => c.Height >= hmax * 0.3).OrderByDescending(c => c.Height))
                {
                    var r = Nearest(regions, t.Pos);
                    if (r == null || r.AltLabel != null) continue;
                    r.AltLabel = t.Text.Replace("\n", " ");
                }
            }
            // 층 문자가 없지만 안 문자가 있으면 1층의 안으로 본다
            foreach (var r in regions)
                if (!r.Floor.HasValue && r.AltLabel != null) r.Floor = 1;
            // 영역이 하나뿐이면 1층
            if (regions.Count == 1 && !regions[0].Floor.HasValue) regions[0].Floor = 1;
        }

        /// <summary>
        /// 수평선 2개 + 수직선 2개로 닫힌 축정렬 사각형(도면 테두리) 찾기.
        /// 다른 사각형 안에 있는 사각형(이중 테두리의 안쪽)은 제외.
        /// </summary>
        static List<Bounds2> FindFrames(List<Mark> segs, double tol)
        {
            var hs = new List<(double y, double x0, double x1)>();
            var vs = new List<(double x, double y0, double y1)>();
            foreach (var m in segs)
            {
                var d = m.B - m.A;
                if (Math.Abs(d.Y) < tol) hs.Add(((m.A.Y + m.B.Y) / 2, Math.Min(m.A.X, m.B.X), Math.Max(m.A.X, m.B.X)));
                else if (Math.Abs(d.X) < tol) vs.Add(((m.A.X + m.B.X) / 2, Math.Min(m.A.Y, m.B.Y), Math.Max(m.A.Y, m.B.Y)));
            }
            var rects = new List<Bounds2>();
            if (hs.Count > 400 || vs.Count > 400) return rects; // 너무 많으면 생략
            bool HasV(double x, double y0, double y1) => vs.Any(v => Math.Abs(v.x - x) < tol && v.y0 <= y0 + tol && v.y1 >= y1 - tol);
            for (int i = 0; i < hs.Count; i++)
                for (int j = 0; j < hs.Count; j++)
                {
                    var a = hs[i]; var b = hs[j];
                    if (b.y <= a.y + tol) continue; // a = 아래, b = 위
                    if (Math.Abs(a.x0 - b.x0) > tol || Math.Abs(a.x1 - b.x1) > tol) continue;
                    double x0 = Math.Max(a.x0, b.x0), x1 = Math.Min(a.x1, b.x1);
                    if (!HasV(x0, a.y, b.y) || !HasV(x1, a.y, b.y)) continue;
                    rects.Add(new Bounds2 { MinX = x0, MaxX = x1, MinY = a.y, MaxY = b.y });
                }
            // 바깥쪽 사각형만
            return rects.Where(r => !rects.Any(o => o.Area > r.Area * 1.0001 && o.Expand(tol).Contains(r))).Distinct().ToList();
        }

        /// <summary>점에서 가장 가까운 영역 (영역 크기의 절반 이내)</summary>
        static Region Nearest(List<Region> regions, Vec2 p)
        {
            Region best = null; double bd = double.MaxValue;
            foreach (var r in regions)
            {
                double dx = Math.Max(0, Math.Max(r.Bounds.MinX - p.X, p.X - r.Bounds.MaxX));
                double dy = Math.Max(0, Math.Max(r.Bounds.MinY - p.Y, p.Y - r.Bounds.MaxY));
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double lim = Math.Max(r.Bounds.Width, r.Bounds.Height) * 0.5;
                if (dist <= lim && dist < bd) { bd = dist; best = r; }
            }
            return best;
        }

        // ------------------------------------------------------------
        // 격자 유틸
        // ------------------------------------------------------------

        static Bounds2 RobustBounds(List<Mark> marks)
        {
            var xs = new List<double>(marks.Count); var ys = new List<double>(marks.Count);
            foreach (var m in marks) { xs.Add((m.A.X + m.B.X) * 0.5); ys.Add((m.A.Y + m.B.Y) * 0.5); }
            xs.Sort(); ys.Sort();
            double q(List<double> l, double f) => l[Math.Min(l.Count - 1, Math.Max(0, (int)(l.Count * f)))];
            var b = new Bounds2 { MinX = q(xs, 0.002), MaxX = q(xs, 0.998), MinY = q(ys, 0.002), MaxY = q(ys, 0.998) };
            double pad = Math.Max(b.Width, b.Height) * 0.05 + 1;
            b = b.Expand(pad);
            // 범위 안에 걸치는 실제 도형 경계까지 확장 (잘림 방지, 단 2배 이내)
            var full = Bounds2.Empty;
            foreach (var m in marks)
            {
                var mb = new Bounds2 { MinX = Math.Min(m.A.X, m.B.X), MinY = Math.Min(m.A.Y, m.B.Y), MaxX = Math.Max(m.A.X, m.B.X), MaxY = Math.Max(m.A.Y, m.B.Y) };
                if (b.Intersects(mb)) full.Add(mb);
            }
            double lim = Math.Max(b.Width, b.Height);
            return new Bounds2
            {
                MinX = Math.Max(full.MinX, b.MinX - lim), MinY = Math.Max(full.MinY, b.MinY - lim),
                MaxX = Math.Min(full.MaxX, b.MaxX + lim), MaxY = Math.Min(full.MaxY, b.MaxY + lim),
            };
        }

        static void RasterSeg(int[] g, int nx, int ny, Bounds2 all, double cell, Vec2 a, Vec2 b)
        {
            double len = (b - a).Length;
            int steps = Math.Max(1, (int)Math.Ceiling(len / cell));
            if (steps > 4 * GridSize) steps = 4 * GridSize;
            int last = -1;
            for (int i = 0; i <= steps; i++)
            {
                var p = a + (b - a) * ((double)i / steps);
                int cx = (int)((p.X - all.MinX) / cell), cy = (int)((p.Y - all.MinY) / cell);
                if (cx < 0 || cy < 0 || cx >= nx || cy >= ny) continue;
                int k = cy * nx + cx;
                if (k != last) { g[k]++; last = k; }
            }
        }

        static void RasterBox(int[] g, int nx, int ny, Bounds2 all, double cell, Vec2 a, Vec2 b)
        {
            int x0 = (int)((a.X - all.MinX) / cell), y0 = (int)((a.Y - all.MinY) / cell);
            int x1 = (int)((b.X - all.MinX) / cell), y1 = (int)((b.Y - all.MinY) / cell);
            if (x1 < 0 || y1 < 0 || x0 >= nx || y0 >= ny) return;
            x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(nx - 1, x1); y1 = Math.Min(ny - 1, y1);
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) g[y * nx + x]++;
        }

        static bool[] Dilate(bool[] src, int nx, int ny, int r)
        {
            // 분리형 사각 팽창 (가로 → 세로)
            var tmp = new bool[src.Length]; var dst = new bool[src.Length];
            for (int y = 0; y < ny; y++)
            {
                int last = -100000;
                for (int x = 0; x < nx; x++) { if (src[y * nx + x]) last = x; if (x - last <= r) tmp[y * nx + x] = true; }
                last = 100000;
                for (int x = nx - 1; x >= 0; x--) { if (src[y * nx + x]) last = x; if (last - x <= r) tmp[y * nx + x] = true; }
            }
            for (int x = 0; x < nx; x++)
            {
                int last = -100000;
                for (int y = 0; y < ny; y++) { if (tmp[y * nx + x]) last = y; if (y - last <= r) dst[y * nx + x] = true; }
                last = 100000;
                for (int y = ny - 1; y >= 0; y--) { if (tmp[y * nx + x]) last = y; if (last - y <= r) dst[y * nx + x] = true; }
            }
            return dst;
        }
    }
}
