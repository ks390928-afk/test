using System;
using System.Collections.Generic;
using System.Linq;

namespace DxfScene.Core
{
    /// <summary>
    /// 겹친 요소 찾기: 같은 층·같은 요소 (카테고리) 안에서, 더 큰 물체에 평면 면적의 몇 % 가 들어가 있는지.
    /// 화면의 "겹친 요소 숨기기" (큰 요소에 흡수) 와 CLI 출력에서 씀
    /// </summary>
    public static class Containment
    {
        /// <summary>
        /// 물체마다 "자기보다 큰 같은 요소의 물체 하나에 들어간 비율" 의 최댓값 (0~1, minRatio 미만은 0).
        /// 같은 넓이면 앞의 물체를 큰 쪽으로 봄 (같은 것이 두 개면 뒤의 것만 흡수)
        /// </summary>
        public static Dictionary<SceneObject, double> Ratios(SceneModel model, double minRatio = 0.5)
        {
            var result = new Dictionary<SceneObject, double>();
            var items = new List<Item>();
            for (int i = 0; i < model.Objects.Count; i++)
            {
                var o = model.Objects[i];
                if (o.Kind == ObjKind.Label || o.Cat == null) continue;
                var poly = Footprint(o);
                if (poly == null) continue;
                double area = Math.Abs(PolygonUtil.SignedArea(poly));
                if (area < 1e-6) continue;
                items.Add(new Item { Obj = o, Index = i, Poly = poly, Area = area, Box = Bounds2.Of(poly) });
            }
            foreach (var g in items.GroupBy(x => (x.Obj.Floor, x.Obj.Cat.Id)))
            {
                var list = g.ToList();
                if (list.Count < 2) continue;
                var grid = new Grid(list);
                foreach (var a in list)
                {
                    double best = 0;
                    foreach (var b in grid.Near(a))
                    {
                        if (b == a || !Larger(b, a)) continue;
                        // 외접 사각형끼리 겹친 넓이가 이미 부족하면 건너뜀
                        double ox = Math.Min(a.Box.MaxX, b.Box.MaxX) - Math.Max(a.Box.MinX, b.Box.MinX);
                        double oy = Math.Min(a.Box.MaxY, b.Box.MaxY) - Math.Max(a.Box.MinY, b.Box.MinY);
                        if (ox <= 0 || oy <= 0 || ox * oy < minRatio * a.Area) continue;
                        double r = Overlap(a, b) / a.Area;
                        if (r > best) best = r;
                        if (best >= 0.999) break;
                    }
                    best = Math.Floor(Math.Min(best, 1) * 1000 + 1e-6) / 1000; // 0.001 단위 (Web 에 보내는 값과 같게)
                    if (best >= minRatio) result[a.Obj] = best;
                }
            }
            return result;
        }

        /// <summary>ratio 이상 큰 요소에 들어간 물체 (숨길 대상)</summary>
        public static HashSet<SceneObject> Absorbed(SceneModel model, double ratio) =>
            new HashSet<SceneObject>(Ratios(model, ratio).Where(kv => kv.Value >= ratio - 1e-9).Select(kv => kv.Key));

        class Item
        {
            public SceneObject Obj;
            public int Index;
            public List<Vec2> Poly;
            public double Area;
            public Bounds2 Box;
            public List<Vec2[]> Tris; // 삼각분할 (큰 쪽으로 쓸 때 만듦)
        }

        static bool Larger(Item b, Item a) => b.Area > a.Area * (1 + 1e-9) || (Math.Abs(b.Area - a.Area) <= a.Area * 1e-9 && b.Index < a.Index);

        /// <summary>평면 모양: 다각형이 있으면 그것, 원기둥·나무는 원 (16각형), 그 밖은 방향 있는 사각형</summary>
        static List<Vec2> Footprint(SceneObject o)
        {
            if (o.Poly != null && o.Poly.Count >= 3) return o.Poly;
            if (o.Rect.Width <= 0 || o.Rect.Depth <= 0) return null;
            if (o.Kind == ObjKind.Cylinder || o.Kind == ObjKind.Tree)
            {
                double r = o.Rect.Width * 0.5;
                return Enumerable.Range(0, 16).Select(i => o.Rect.Center + new Vec2(Math.Cos(i * Math.PI / 8), Math.Sin(i * Math.PI / 8)) * r).ToList();
            }
            return o.Rect.Corners().ToList();
        }

        /// <summary>a 와 b 가 겹친 넓이: b 를 삼각형으로 나눠 각 삼각형으로 a 를 잘라 넓이를 더함 (a 는 오목해도 됨)</summary>
        static double Overlap(Item a, Item b)
        {
            if (b.Tris == null)
            {
                b.Tris = new List<Vec2[]>();
                var idx = PolygonUtil.Triangulate(b.Poly);
                for (int i = 0; i + 2 < idx.Count; i += 3)
                {
                    var t = new[] { b.Poly[idx[i]], b.Poly[idx[i + 1]], b.Poly[idx[i + 2]] };
                    if (Vec2.Cross(t[1] - t[0], t[2] - t[0]) < 0) (t[1], t[2]) = (t[2], t[1]); // 반시계로
                    b.Tris.Add(t);
                }
            }
            double sum = 0;
            foreach (var t in b.Tris)
            {
                var tb = Bounds2.Of(t);
                if (tb.MaxX < a.Box.MinX || tb.MinX > a.Box.MaxX || tb.MaxY < a.Box.MinY || tb.MinY > a.Box.MaxY) continue;
                var clipped = ClipConvex(a.Poly, t);
                if (clipped.Count >= 3) sum += Math.Abs(PolygonUtil.SignedArea(clipped));
            }
            return sum;
        }

        /// <summary>Sutherland–Hodgman: 다각형을 볼록 다각형 (반시계) 안쪽으로 자름</summary>
        static List<Vec2> ClipConvex(IList<Vec2> subject, Vec2[] clip)
        {
            var output = new List<Vec2>(subject);
            for (int i = 0; i < clip.Length && output.Count > 0; i++)
            {
                var a = clip[i]; var b = clip[(i + 1) % clip.Length];
                var input = output;
                output = new List<Vec2>(input.Count + 2);
                for (int k = 0; k < input.Count; k++)
                {
                    var p = input[k]; var q = input[(k + 1) % input.Count];
                    double dp = Vec2.Cross(b - a, p - a), dq = Vec2.Cross(b - a, q - a);
                    if (dp >= 0) output.Add(p);
                    if ((dp >= 0) != (dq >= 0))
                    {
                        double t = dp / (dp - dq);
                        output.Add(p + (q - p) * t);
                    }
                }
            }
            return output;
        }

        /// <summary>격자 색인: 외접 사각형이 걸친 칸마다 물체를 넣어 둠 (아주 큰 물체는 따로)</summary>
        class Grid
        {
            readonly double _cell;
            readonly Dictionary<(int, int), List<Item>> _cells = new Dictionary<(int, int), List<Item>>();
            readonly List<Item> _big = new List<Item>();

            public Grid(List<Item> items)
            {
                // 칸 크기 = 물체 크기의 중앙값 (1~50 m)
                var sizes = items.Select(x => Math.Max(x.Box.MaxX - x.Box.MinX, x.Box.MaxY - x.Box.MinY)).OrderBy(v => v).ToList();
                _cell = Math.Max(1, Math.Min(50, sizes[sizes.Count / 2]));
                foreach (var it in items)
                {
                    int x0 = C(it.Box.MinX), x1 = C(it.Box.MaxX), y0 = C(it.Box.MinY), y1 = C(it.Box.MaxY);
                    if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > 4096) { _big.Add(it); continue; }
                    for (int x = x0; x <= x1; x++)
                        for (int y = y0; y <= y1; y++)
                        {
                            if (!_cells.TryGetValue((x, y), out var l)) _cells[(x, y)] = l = new List<Item>();
                            l.Add(it);
                        }
                }
            }

            int C(double v) => (int)Math.Floor(v / _cell);

            /// <summary>a 의 외접 사각형이 걸친 칸의 물체 + 큰 물체 (중복 없이)</summary>
            public IEnumerable<Item> Near(Item a)
            {
                var seen = new HashSet<Item>();
                int x0 = C(a.Box.MinX), x1 = C(a.Box.MaxX), y0 = C(a.Box.MinY), y1 = C(a.Box.MaxY);
                if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) <= 4096)
                {
                    for (int x = x0; x <= x1; x++)
                        for (int y = y0; y <= y1; y++)
                            if (_cells.TryGetValue((x, y), out var l))
                                foreach (var b in l) if (seen.Add(b)) yield return b;
                }
                else
                {
                    // a 가 아주 크면 모든 칸을 돌기보다 전체에서 찾음
                    foreach (var l in _cells.Values) foreach (var b in l) if (seen.Add(b)) yield return b;
                }
                foreach (var b in _big) if (seen.Add(b)) yield return b;
            }
        }
    }
}
