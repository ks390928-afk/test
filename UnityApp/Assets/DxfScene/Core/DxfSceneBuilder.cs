using System;
using System.Collections.Generic;
using System.Linq;

namespace DxfScene.Core
{
    /// <summary>
    /// 전체 흐름: ① Analyze(읽기 + 영역 검출) → ② 사용자 선택 → ③ Build(3D 모델 생성)
    /// </summary>
    public class DxfSceneBuilder
    {
        public RuleSet Rules { get; }
        public FlatDrawing Drawing { get; private set; }
        public List<Region> Regions { get; private set; } = new List<Region>();

        public DxfSceneBuilder(RuleSet rules) { Rules = rules; }

        /// <summary>① DXF 읽기 + 층/안 후보 영역 검출</summary>
        public void Analyze(string path, Action<string> log = null)
        {
            Drawing = DxfFlattener.Load(path, Rules, log);
            log?.Invoke("층/안 영역 검출 중…");
            Regions = RegionDetector.Detect(Drawing, Rules);
        }

        /// <summary>층 번호가 같은 영역이 여러 개 = 안(案) 후보</summary>
        public Dictionary<int, List<Region>> CandidatesByFloor()
        {
            return Regions.Where(r => r.Include && r.EffectiveFloor.HasValue)
                          .GroupBy(r => r.EffectiveFloor.Value)
                          .OrderBy(g => g.Key)
                          .ToDictionary(g => g.Key, g => g.ToList());
        }

        /// <summary>층 번호를 모르는 포함 영역 (사용자 입력 필요)</summary>
        public List<Region> NeedFloorInput() => Regions.Where(r => r.Include && !r.EffectiveFloor.HasValue).ToList();

        /// <summary>
        /// ③ 선택된 영역들로 3D 모델 생성.
        /// selection: 층 번호 → 그 층에 쓸 영역 (안 선택 결과)
        /// </summary>
        public SceneModel Build(Dictionary<int, Region> selection, Action<string> log = null)
        {
            var model = new SceneModel();
            if (selection.Count == 0) return model;
            var floors = selection.OrderBy(k => k.Key).ToList();
            var rec = new Recognizer(Drawing, Rules, model);
            int prevFrom = -1, prevTo = -1; // 바로 아래층 (이미 놓인 층) 의 물체 범위 = 자동 맞춤 기준
            foreach (var kv in floors)
            {
                int fl = kv.Key;
                var region = kv.Value;
                double elev = (fl > 0 ? fl - 1 : fl) * Rules.StoryHeight; // 1층 = 0m, B1 = -층고
                log?.Invoke($"{fl}층 생성 중… (영역 #{region.Index})");
                int before = model.Objects.Count;
                rec.BuildFloor(region, fl, elev, new Vec2(region.Bounds.MinX, region.Bounds.MinY));

                // 층 맞춤
                //  수동 (Rotation 지정): 그만큼 돌리고, 벽/기둥 범위의 왼쪽 아래를 원점에 + 사용자 보정값 (m)
                //  자동 (Rotation = null): 아래층의 벽·기둥과 가장 많이 겹치는 회전 (90도 단위)·위치를 찾고 + 사용자 보정값
                //   (뚜렷이 낫지 않으면 왼쪽 아래 맞춤 그대로. 맨 아래층은 기준이므로 회전 0)
                region.AutoAligned = false; region.AlignScore = 0;
                int rot = region.Rotation ?? 0;
                Vec2 shift;
                if (region.Rotation == null && prevFrom >= 0)
                {
                    var baseMin = CoreMin(model, before);
                    if (!baseMin.HasValue) continue;
                    var a = FloorAligner.Collect(model.Objects.Skip(prevFrom).Take(prevTo - prevFrom));
                    var b = FloorAligner.Collect(model.Objects.Skip(before));
                    var est = FloorAligner.Estimate(a, b, (baseMin.Value * -1));
                    rot = est.Rotation;
                    shift = est.Shift + region.Offset;
                    region.AutoAligned = est.Rotation != 0 || (est.Shift - ((baseMin.Value * -1))).Length > 1e-9;
                    region.AlignScore = est.Score;
                    Rotate(model, before, rot);
                }
                else
                {
                    Rotate(model, before, rot);
                    var min = CoreMin(model, before);
                    if (!min.HasValue) continue;
                    shift = region.Offset - min.Value; // 모든 층의 왼쪽 아래 = 원점 (+ 사용자 보정)
                }
                region.AppliedRotation = rot;
                Translate(model, before, shift);
                var fb = FloorBounds(model, before, false);
                var off = shift - FloorAligner.Rotate(new Vec2(region.Bounds.MinX, region.Bounds.MinY) * 0.001, rot);
                model.Floors.Add(new SceneFloor { Floor = fl, Elevation = elev, Region = region, Bounds = fb, Offset = off, Rotation = rot });
                model.Bounds.Add(fb);
                string how = region.AutoAligned ? $", 자동 맞춤: 회전 {rot}° · 겹침 {Math.Round(region.AlignScore * 100)}%" : rot != 0 ? $", 회전 {rot}°" : "";
                model.Log.Add($"{fl}F: 영역#{region.Index} 물체 {model.Objects.Count - before}개{how}");
                prevFrom = before; prevTo = model.Objects.Count;
            }
            return model;
        }

        static Bounds2 FloorBounds(SceneModel m, int from, bool wallsOnly)
        {
            var b = Bounds2.Empty;
            for (int i = from; i < m.Objects.Count; i++)
            {
                var o = m.Objects[i];
                if (o.Kind == ObjKind.Label) continue;
                if (wallsOnly && (o.Cat == null || (o.Cat.Mode != BuildMode.Wall && o.Cat.Id != "Column"))) continue;
                if (o.Poly != null) b.Add(Bounds2.Of(o.Poly)); else b.Add(o.Rect.Bounds);
            }
            return b;
        }

        /// <summary>벽/기둥 (없으면 전체) 범위의 왼쪽 아래. 물체가 없으면 null</summary>
        static Vec2? CoreMin(SceneModel m, int from)
        {
            var core = FloorBounds(m, from, true);
            if (!core.Valid) core = FloorBounds(m, from, false);
            return core.Valid ? new Vec2(core.MinX, core.MinY) : (Vec2?)null;
        }

        /// <summary>원점 기준 90도 단위 회전 (반시계)</summary>
        static void Rotate(SceneModel m, int from, int deg)
        {
            if (((deg % 360) + 360) % 360 == 0) return;
            double rad = deg * Math.PI / 180;
            for (int i = from; i < m.Objects.Count; i++)
            {
                var o = m.Objects[i];
                if (o.Poly != null) for (int k = 0; k < o.Poly.Count; k++) o.Poly[k] = FloorAligner.Rotate(o.Poly[k], deg);
                if (o.Path != null) for (int k = 0; k < o.Path.Count; k++) o.Path[k] = FloorAligner.Rotate(o.Path[k], deg);
                o.Rect.Center = FloorAligner.Rotate(o.Rect.Center, deg);
                o.Rect.Rotation += rad;
            }
        }

        static void Translate(SceneModel m, int from, Vec2 d)
        {
            for (int i = from; i < m.Objects.Count; i++)
            {
                var o = m.Objects[i];
                if (o.Poly != null) for (int k = 0; k < o.Poly.Count; k++) o.Poly[k] = o.Poly[k] + d;
                if (o.Path != null) for (int k = 0; k < o.Path.Count; k++) o.Path[k] = o.Path[k] + d;
                o.Rect.Center = o.Rect.Center + d;
            }
        }
    }
}
