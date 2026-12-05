using System;
using System.Collections.Generic;
using System.Linq;

namespace DxfScene.Core
{
    /// <summary>
    /// 층 맞춤: 위·아래층이 90도 단위로 돌아가 있거나 위치가 다르게 그려진 도면을 맞춘다.
    /// 벽·기둥의 위치를 격자에 찍어, 기준층 (이미 놓인 층) 과 가장 많이 겹치는 회전 (0/90/180/270) 과 이동량을 찾는다.
    /// 거친 격자 (2m~) → 중간 (0.5m~) → 0.1m 순으로 좁혀 간다.
    /// </summary>
    public static class FloorAligner
    {
        public sealed class Result
        {
            public int Rotation;     // 도 (반시계)
            public Vec2 Shift;       // 회전 후 더할 이동량 (m)
            public double Score;     // 겹친 정도 (0~1: 이 층의 특징 중 기준층과 겹친 비율)
        }

        /// <summary>특징점 (장면 좌표 m) 과 가중치: 벽 변을 따라 촘촘히, 기둥은 중심을 무겁게</summary>
        public sealed class Features
        {
            public List<Vec2> Pts = new List<Vec2>();
            public List<double> W = new List<double>();
            public bool Empty => Pts.Count == 0;
        }

        const double ColumnWeight = 4;

        public static Features Collect(IEnumerable<SceneObject> objs)
        {
            var f = new Features();
            foreach (var o in objs)
            {
                if (o.Cat == null || o.Kind == ObjKind.Label) continue;
                bool col = o.Cat.Id == "Column";
                if (!col && o.Cat.Mode != BuildMode.Wall) continue;
                if (col)
                {
                    var c = o.Poly != null && o.Poly.Count > 0 ? Bounds2.Of(o.Poly).Center : o.Rect.Center;
                    f.Pts.Add(c); f.W.Add(ColumnWeight);
                    continue;
                }
                IList<Vec2> poly = o.Poly != null && o.Poly.Count >= 2 ? o.Poly : o.Rect.Corners();
                for (int i = 0; i < poly.Count; i++)
                {
                    var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                    double len = (b - a).Length;
                    int n = Math.Max(1, (int)Math.Ceiling(len / 0.05));
                    for (int k = 0; k <= n; k++) { f.Pts.Add(a + (b - a) * ((double)k / n)); f.W.Add(1); }
                }
            }
            return f;
        }

        /// <summary>90도 단위 회전 (반시계, 원점 기준). 정확히 계산</summary>
        public static Vec2 Rotate(Vec2 p, int deg)
        {
            switch (((deg % 360) + 360) % 360)
            {
                case 90: return new Vec2(-p.Y, p.X);
                case 180: return new Vec2(-p.X, -p.Y);
                case 270: return new Vec2(p.Y, -p.X);
                default: return p;
            }
        }

        /// <summary>
        /// 기준층 a 에 대해 층 b (회전 전 좌표) 를 맞추는 회전·이동을 찾는다.
        /// baseline = 예전 방식 (회전 0, 왼쪽 아래 맞춤) 의 이동량. 자동 결과가 뚜렷이 낫지 않으면 baseline 을 돌려준다
        /// </summary>
        public static Result Estimate(Features a, Features b, Vec2 baseline)
        {
            var baseRes = new Result { Rotation = 0, Shift = baseline, Score = 0 };
            if (a.Empty || b.Empty) return baseRes;

            // 점이 아주 많으면 솎아서 씀 (기준층 격자는 모든 점으로)
            b = Thin(b, 40000);
            var ba = BoundsOf(a.Pts);
            double size = Math.Max(ba.Width, ba.Height);

            // 1) 거친 격자 (2m, 큰 도면은 더 크게): 회전 4가지 × 중심을 맞춘 위치 주변 전체
            var coarse = new List<Result>();
            var ga = new Grid(a, Math.Max(2.0, size / 120));
            foreach (int rot in new[] { 0, 90, 180, 270 })
            {
                var rb = Rotated(b, rot);
                var bb = BoundsOf(rb.Pts);
                var s0 = ga.Bounds.Center - bb.Center;
                double range = 0.6 * Math.Max(size, Math.Max(bb.Width, bb.Height));
                coarse.AddRange(Search(ga, rb, rot, s0, range));
                // 예전 방식 위치 주변도 (회전 0 일 때)
                if (rot == 0) coarse.AddRange(Search(ga, rb, rot, baseline, ga.H * 3));
            }

            // 2) 서로 떨어진 좋은 후보 몇 개만 중간 격자 → 0.1m 격자로 다듬기
            var picks = new List<Result>();
            foreach (var c in coarse.OrderByDescending(r => r.Score))
            {
                if (picks.Any(p => p.Rotation == c.Rotation && (p.Shift - c.Shift).Length < ga.H * 3)) continue;
                picks.Add(c);
                if (picks.Count >= 5) break;
            }
            var gm = new Grid(a, Math.Max(0.5, ga.H / 4));
            var gf = new Grid(a, 0.1);
            Result best = null;
            foreach (var c in picks)
            {
                var rb = Rotated(b, c.Rotation);
                var m = Best(Search(gm, rb, c.Rotation, c.Shift, ga.H * 1.5));
                var f = Best(Search(gf, rb, c.Rotation, m.Shift, gm.H * 1.2));
                if (best == null || f.Score > best.Score) best = f;
            }

            // 3) 예전 방식과 비교: 뚜렷이 나을 때만 자동 결과
            baseRes.Score = Score(gf, b, baseline);
            var baseRefined = Best(Search(gf, b, 0, baseline, 0.6));
            if (best == null || best.Score < baseRefined.Score * 1.1 + 0.02) return baseRes;
            return best;
        }

        static Result Best(IEnumerable<Result> rs) => rs.OrderByDescending(r => r.Score).First();

        /// <summary>점이 max 개를 넘으면 일정 간격으로 솎음</summary>
        static Features Thin(Features f, int max)
        {
            if (f.Pts.Count <= max) return f;
            int step = (f.Pts.Count + max - 1) / max;
            var r = new Features();
            for (int i = 0; i < f.Pts.Count; i += step) { r.Pts.Add(f.Pts[i]); r.W.Add(f.W[i]); }
            // 기둥 (무거운 점) 은 모두 남김
            for (int i = 0; i < f.Pts.Count; i++) if (i % step != 0 && f.W[i] > 1) { r.Pts.Add(f.Pts[i]); r.W.Add(f.W[i]); }
            return r;
        }

        static Features Rotated(Features f, int rot)
        {
            if (rot == 0) return f;
            var r = new Features { W = f.W };
            r.Pts = f.Pts.Select(p => Rotate(p, rot)).ToList();
            return r;
        }

        static Bounds2 BoundsOf(List<Vec2> pts) { var b = Bounds2.Empty; foreach (var p in pts) b.Add(p); return b; }

        /// <summary>s0 주변 ±range 를 격자 한 칸 간격으로 훑어 점수 목록</summary>
        static IEnumerable<Result> Search(Grid g, Features b, int rot, Vec2 s0, double range)
        {
            double step = g.H;
            int k = Math.Max(1, (int)Math.Ceiling(range / step));
            // b 를 이 격자의 칸으로 미리 묶어 둔다 (같은 칸의 점은 가중치 합, 칸당 상한)
            var cells = g.Cells(b, s0);
            for (int i = -k; i <= k; i++)
                for (int j = -k; j <= k; j++)
                {
                    double sum = 0;
                    foreach (var (cx, cy, w) in cells) if (g.Hit(cx + i, cy + j)) sum += w;
                    yield return new Result { Rotation = rot, Shift = s0 + new Vec2(i * step, j * step), Score = sum / cells.Total };
                }
        }

        static double Score(Grid g, Features b, Vec2 shift)
        {
            var cells = g.Cells(b, shift);
            double sum = 0;
            foreach (var (cx, cy, w) in cells) if (g.Hit(cx, cy)) sum += w;
            return sum / cells.Total;
        }

        /// <summary>기준층 특징을 찍은 격자 (한 칸 팽창 = 허용 오차)</summary>
        sealed class Grid
        {
            public readonly Bounds2 Bounds;
            public double H => _h;
            readonly double _h;
            readonly int _nx, _ny;
            readonly bool[] _on;

            public Grid(Features a, double h)
            {
                Bounds = BoundsOf(a.Pts);
                // 아주 큰 도면은 칸 수가 너무 많아지지 않게 칸을 키움 (최대 약 1600만 칸)
                _h = Math.Max(h, Math.Sqrt(Math.Max(1, (Bounds.Width + 3 * h) * (Bounds.Height + 3 * h)) / 16e6));
                _nx = (int)Math.Ceiling(Bounds.Width / h) + 3;
                _ny = (int)Math.Ceiling(Bounds.Height / h) + 3;
                var raw = new bool[_nx * _ny];
                foreach (var p in a.Pts) { var (x, y) = Cell(p); if (In(x, y)) raw[y * _nx + x] = true; }
                _on = new bool[_nx * _ny];
                for (int y = 0; y < _ny; y++)
                    for (int x = 0; x < _nx; x++)
                    {
                        if (!raw[y * _nx + x]) continue;
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                                if (In(x + dx, y + dy)) _on[(y + dy) * _nx + x + dx] = true;
                    }
            }

            (int, int) Cell(Vec2 p) => ((int)Math.Floor((p.X - Bounds.MinX) / _h) + 1, (int)Math.Floor((p.Y - Bounds.MinY) / _h) + 1);
            bool In(int x, int y) => x >= 0 && y >= 0 && x < _nx && y < _ny;
            public bool Hit(int x, int y) => In(x, y) && _on[y * _nx + x];

            /// <summary>b 의 점을 shift 만큼 옮겨 이 격자의 칸으로 묶음 (칸마다 가중치 합, 상한 = 기둥 1개)</summary>
            public CellList Cells(Features b, Vec2 shift)
            {
                var d = new Dictionary<long, double>();
                for (int i = 0; i < b.Pts.Count; i++)
                {
                    var (x, y) = Cell(b.Pts[i] + shift);
                    long key = ((long)x << 32) ^ (uint)y;
                    d.TryGetValue(key, out var w);
                    d[key] = Math.Min(ColumnWeight, w + b.W[i]);
                }
                var l = new CellList();
                foreach (var kv in d) { l.Add(((int)(kv.Key >> 32), (int)(kv.Key & 0xffffffff), kv.Value)); l.Total += kv.Value; }
                return l;
            }
        }

        sealed class CellList : List<(int, int, double)> { public double Total; }
    }
}
