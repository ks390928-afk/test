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

        /// <summary>① DXF 읽기 + 층/안 후보 영역 검출. unitMm = 도면 1 단위가 몇 mm 인지 (1/10 로 그린 도면이면 10)</summary>
        public void Analyze(string path, Action<string> log = null, double unitMm = 1)
        {
            Drawing = DxfFlattener.Load(path, Rules, log, unitMm);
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
            // 도면 틀 맞춤: 고른 영역이 모두 도면 틀이고 크기가 거의 같으면 (2% 이내) 틀의 왼쪽 아래끼리 맞춤 (아니면 벽·기둥 범위의 왼쪽 아래)
            bool frames = floors.Count >= 2 && SameFrames(floors.Select(kv => kv.Value).ToList());
            foreach (var kv in floors)
            {
                int fl = kv.Key;
                var region = kv.Value;
                double elev = (fl > 0 ? fl - 1 : fl) * Rules.StoryHeight; // 1층 = 0m, B1 = -층고
                log?.Invoke($"{fl}층 생성 중… (영역 #{region.Index})");
                int before = model.Objects.Count;
                rec.BuildFloor(region, fl, elev, new Vec2(region.Bounds.MinX, region.Bounds.MinY));

                // 층 맞춤 (회전 → 이동 순)
                //  점 맞춤 (Pins): 이미 놓인 기준 영역의 같은 점에 맞춤. 회전 = 지정값, 자동이면 점 2쌍 이상의 방향 (90도 단위), 1쌍이면 기준 영역과 같게
                //  도면 틀 맞춤 (모든 층이 같은 크기의 도면 틀): 그만큼 돌리고 (자동 = 0), 틀의 왼쪽 아래를 원점에 + 사용자 보정값 (m)
                //  수동 (Rotation 지정): 그만큼 돌리고, 벽/기둥 범위의 왼쪽 아래를 원점에 + 사용자 보정값
                //  자동 (Rotation = null): 아래층의 벽·기둥과 가장 많이 겹치는 회전 (90도 단위)·위치를 찾고 + 사용자 보정값
                //   (왼쪽 아래 맞춤보다 뚜렷이 낫지 않으면 왼쪽 아래 맞춤 그대로. 맨 아래층은 기준이므로 회전 0)
                region.AutoAligned = false; region.AlignScore = 0; region.AlignRef = 0;
                region.AlignedBy = prevFrom < 0 ? AlignKind.Base : frames ? AlignKind.Frame : AlignKind.LowerLeft;
                int rot = region.Rotation ?? 0;
                Vec2 shift;
                var refFloor = region.Pins.Count > 0 ? model.Floors.FirstOrDefault(f => f.Region != null && f.Region.Index == region.Pins[0].RefIndex) : null;
                if (refFloor != null)
                {
                    var pins = region.Pins.Where(p => p.RefIndex == refFloor.Region.Index).ToList();
                    rot = region.Rotation ?? PinRotation(pins, refFloor.Rotation);
                    Rotate(model, before, rot);
                    var origin = new Vec2(region.Bounds.MinX, region.Bounds.MinY);
                    var sum = new Vec2(0, 0);
                    foreach (var p in pins) sum = sum + (refFloor.ToScene(p.There) - FloorAligner.Rotate((p.Here - origin) * 0.001, rot));
                    shift = sum * (1.0 / pins.Count) + region.Offset;
                    region.AlignedBy = AlignKind.Pins; region.AlignRef = refFloor.Region.Index;
                }
                else if (region.Rotation == null && prevFrom >= 0 && !frames)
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
                    if (region.AutoAligned) region.AlignedBy = AlignKind.Auto;
                    Rotate(model, before, rot);
                }
                else
                {
                    Rotate(model, before, rot);
                    var min = frames ? FrameMin(region, rot) : CoreMin(model, before);
                    if (!min.HasValue) continue;
                    shift = region.Offset - min.Value; // 모든 층의 기준점 = 원점 (+ 사용자 보정)
                }
                region.AppliedRotation = rot;
                Translate(model, before, shift);
                var fb = FloorBounds(model, before, false);
                var off = shift - FloorAligner.Rotate(new Vec2(region.Bounds.MinX, region.Bounds.MinY) * 0.001, rot);
                model.Floors.Add(new SceneFloor { Floor = fl, Elevation = elev, Region = region, Bounds = fb, Offset = off, Rotation = rot });
                model.Bounds.Add(fb);
                string how = region.AlignedBy == AlignKind.Pins ? $", 점 맞춤: #{region.AlignRef} 기준 · 회전 {rot}°"
                           : region.AutoAligned ? $", 자동 맞춤: 회전 {rot}° · 겹침 {Math.Round(region.AlignScore * 100)}%"
                           : (region.AlignedBy == AlignKind.Frame ? ", 도면 틀 맞춤" : "") + (rot != 0 ? $", 회전 {rot}°" : "");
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

        /// <summary>모든 영역이 도면 틀이고 크기 (긴 변·짧은 변) 가 2% 이내로 같은지</summary>
        static bool SameFrames(List<Region> rs)
        {
            if (rs.Any(r => !r.HasFrame || !r.Bounds.Valid)) return false;
            double l0 = Math.Max(rs[0].Bounds.Width, rs[0].Bounds.Height), s0 = Math.Min(rs[0].Bounds.Width, rs[0].Bounds.Height);
            return rs.All(r => Math.Abs(Math.Max(r.Bounds.Width, r.Bounds.Height) - l0) <= l0 * 0.02
                            && Math.Abs(Math.Min(r.Bounds.Width, r.Bounds.Height) - s0) <= l0 * 0.02);
        }

        /// <summary>도면 틀을 rot 만큼 돌린 뒤의 왼쪽 아래 (장면 좌표 m, 영역 왼쪽 아래 = 0 기준)</summary>
        static Vec2? FrameMin(Region r, int rot)
        {
            var b = Bounds2.Empty;
            foreach (var c in new[] { new Vec2(0, 0), new Vec2(r.Bounds.Width, 0), new Vec2(0, r.Bounds.Height), new Vec2(r.Bounds.Width, r.Bounds.Height) })
                b.Add(FloorAligner.Rotate(c * 0.001, rot));
            return new Vec2(b.MinX, b.MinY);
        }

        /// <summary>점 맞춤의 회전: 점 2쌍 이상이면 두 점을 잇는 방향의 차이 (90도 단위로), 아니면 기준 영역과 같게</summary>
        static int PinRotation(List<AlignPin> pins, int refRot)
        {
            if (pins.Count < 2) return refRot;
            var dh = pins[pins.Count - 1].Here - pins[0].Here;
            var dt = pins[pins.Count - 1].There - pins[0].There;
            if (dh.Length < 1e-6 || dt.Length < 1e-6) return refRot;
            double deg = refRot + (Math.Atan2(dt.Y, dt.X) - Math.Atan2(dh.Y, dh.X)) * 180 / Math.PI;
            int q = (int)Math.Round(deg / 90) * 90;
            return ((q % 360) + 360) % 360;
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
