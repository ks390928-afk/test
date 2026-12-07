using System;
using System.Collections.Generic;
using System.Linq;

namespace DxfScene.Core
{
    /// <summary>요소 목록의 묶음 (출처별 / 크기별)</summary>
    public sealed class ObjGroup
    {
        public string Label;
        public List<SceneObject> Objs = new List<SceneObject>();
        public List<ObjGroup> Children = new List<ObjGroup>();
    }

    /// <summary>
    /// 한 카테고리의 물체를 자동으로 묶는다: 출처 (레이어·블록·형상·문자) → 크기.
    /// 묶음이 1개뿐인 단계는 건너뛴다.
    /// </summary>
    public static class ObjectGrouper
    {
        const int MaxSourceGroups = 20; // 이보다 많은 출처는 "그 밖의 출처" 로
        const int MaxSizeGroups = 15;   // 같은 크기 묶음 최대 수 (나머지는 면적대)

        public static List<ObjGroup> Group(List<SceneObject> objs)
        {
            var src = objs.GroupBy(o => o.Source ?? "기타")
                          .Select(g => new ObjGroup { Label = g.Key, Objs = g.ToList() })
                          .OrderByDescending(g => g.Objs.Count).ToList();
            // 출처가 많으면 1개짜리 출처와 MaxSourceGroups 를 넘는 것은 "그 밖의 출처" 로 합침
            if (src.Count > 8)
            {
                var rest = src.Where((g, i) => g.Objs.Count == 1 || i >= MaxSourceGroups).ToList();
                if (rest.Count >= 2)
                {
                    src = src.Except(rest).ToList();
                    src.Add(new ObjGroup { Label = $"그 밖의 출처 ({rest.Count}종)", Objs = rest.SelectMany(g => g.Objs).ToList() });
                }
            }
            if (src.Count <= 1) return BySize(objs);
            foreach (var g in src) g.Children = BySize(g.Objs);
            return src;
        }

        /// <summary>같은 크기끼리 (2개 이상), 나머지는 면적대로. 묶음이 1개뿐이면 빈 목록</summary>
        static List<ObjGroup> BySize(List<SceneObject> objs)
        {
            var res = new List<ObjGroup>();
            if (objs.Any(o => o.Kind == ObjKind.Label)) return res;
            var rest = new List<SceneObject>();
            foreach (var g in objs.GroupBy(SizeKey).OrderByDescending(g => g.Count()))
            {
                var l = g.ToList();
                if (g.Key != null && l.Count >= 2 && res.Count < MaxSizeGroups) res.Add(new ObjGroup { Label = g.Key, Objs = l });
                else rest.AddRange(l);
            }
            bool exact = res.Count > 0;
            foreach (var b in rest.GroupBy(o => Band(Area(o))).OrderBy(g => g.Key))
                res.Add(new ObjGroup { Label = (exact ? "그 밖: " : "") + BandName(b.Key), Objs = b.ToList() });
            return res.Count <= 1 ? new List<ObjGroup>() : res;
        }

        /// <summary>같은 것 판정용 크기 문자열 (벽·울타리 = 두께, 바닥 면 = 없음)</summary>
        public static string SizeKey(SceneObject o)
        {
            if (o.Kind == ObjKind.Label || o.Kind == ObjKind.Flat) return null;
            bool linear = o.Cat != null && (o.Cat.Mode == BuildMode.Wall || o.Cat.Mode == BuildMode.Fence);
            if (linear && o.Kind == ObjKind.Box) return $"두께 {o.Rect.Depth:0.##}m";
            double a, b;
            if (o.Kind == ObjKind.Prism)
            {
                if (o.Poly == null || o.Poly.Count < 3) return null;
                var r = PolygonUtil.MinAreaRect(o.Poly);
                a = r.Width; b = r.Depth;
            }
            else { a = o.Rect.Width; b = o.Rect.Depth; }
            if (a < b) (a, b) = (b, a);
            return $"{a:0.0}×{b:0.0}m";
        }

        /// <summary>바닥 면적 (㎡)</summary>
        public static double Area(SceneObject o)
        {
            if ((o.Kind == ObjKind.Prism || o.Kind == ObjKind.Flat) && o.Poly != null && o.Poly.Count >= 3)
                return Math.Abs(PolygonUtil.SignedArea(o.Poly));
            return o.Rect.Width * o.Rect.Depth;
        }

        static int Band(double a) => a < 1 ? 0 : a < 10 ? 1 : a < 100 ? 2 : 3;
        static string BandName(int b) => b == 0 ? "1㎡ 미만" : b == 1 ? "1~10㎡" : b == 2 ? "10~100㎡" : "100㎡ 이상";

        /// <summary>
        /// 화면의 요소 트리와 같은 경로 목록 (카테고리Id → 출처 → 크기, 얕은 줄부터).
        /// 묶음은 카테고리의 모든 물체로 만든다 (숨김·층과 무관 → 경로가 화면과 같음)
        /// </summary>
        public static List<(string Path, int Depth, List<SceneObject> Objs)> Paths(SceneModel model)
        {
            const string Sep = " > ";
            var res = new List<(string, int, List<SceneObject>)>();
            void Walk(string parent, int depth, List<ObjGroup> gs)
            {
                foreach (var g in gs)
                {
                    var p = parent + Sep + g.Label;
                    res.Add((p, depth, g.Objs));
                    Walk(p, depth + 1, g.Children);
                }
            }
            foreach (var cg in model.Objects.Where(o => o.Cat != null).GroupBy(o => o.Cat.Id))
            {
                var objs = cg.ToList();
                res.Add((cg.Key, 0, objs));
                Walk(cg.Key, 1, Group(objs));
            }
            return res.OrderBy(x => x.Item2).ToList();
        }

        /// <summary>같은 것 (같은 카테고리·출처·크기)</summary>
        public static bool Same(SceneObject a, SceneObject b) =>
            a.Cat == b.Cat && a.Source == b.Source && SizeKey(a) == SizeKey(b);
    }
}
