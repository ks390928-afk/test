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
            Vec2? refMin = null;
            foreach (var kv in floors)
            {
                int fl = kv.Key;
                var region = kv.Value;
                double elev = (fl > 0 ? fl - 1 : fl) * Rules.StoryHeight; // 1층 = 0m, B1 = -층고
                log?.Invoke($"{fl}층 생성 중… (영역 #{region.Index})");
                int before = model.Objects.Count;
                rec.BuildFloor(region, fl, elev, new Vec2(region.Bounds.MinX, region.Bounds.MinY));

                // 층 맞춤: 벽/기둥 범위의 왼쪽 아래를 1번째 층에 맞추고, 사용자 보정값(m)을 더한다
                var core = FloorBounds(model, before, true);
                if (!core.Valid) core = FloorBounds(model, before, false);
                if (!core.Valid) continue;
                var min = new Vec2(core.MinX, core.MinY);
                if (refMin == null) refMin = min;
                var shift = region.Offset - min; // 모든 층의 왼쪽 아래 = 원점 (+ 사용자 보정)
                Translate(model, before, shift);
                var fb = FloorBounds(model, before, false);
                var off = shift - new Vec2(region.Bounds.MinX, region.Bounds.MinY) * 0.001;
                model.Floors.Add(new SceneFloor { Floor = fl, Elevation = elev, Region = region, Bounds = fb, Offset = off });
                model.Bounds.Add(fb);
                model.Log.Add($"{fl}F: 영역#{region.Index} 물체 {model.Objects.Count - before}개");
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

        static void Translate(SceneModel m, int from, Vec2 d)
        {
            for (int i = from; i < m.Objects.Count; i++)
            {
                var o = m.Objects[i];
                if (o.Poly != null) for (int k = 0; k < o.Poly.Count; k++) o.Poly[k] = o.Poly[k] + d;
                o.Rect.Center = o.Rect.Center + d;
            }
        }
    }
}
