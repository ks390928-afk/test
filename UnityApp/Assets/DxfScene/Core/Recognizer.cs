using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DxfScene.Core
{
    /// <summary>
    /// 선택된 영역(층)의 도형/블록/문자를 카테고리별 3D 물체로 변환한다.
    /// </summary>
    public class Recognizer
    {
        readonly FlatDrawing _d;
        readonly RuleSet _rules;
        readonly SceneModel _model;

        // 크기 문자: "4.0 X 4.5", "(9m x 3m)", "2100x500"
        static readonly Regex SizeRx = new Regex(@"(\d+(?:\.\d+)?)\s*(m|M)?\s*[xX×\*]\s*(\d+(?:\.\d+)?)\s*(m|M)?(?![\d])", RegexOptions.Compiled);
        // 높이 문자: "H : 14m", "H=2000", "450H". 품번 속의 H ("V600-H11", "ATP38XL050-A-H37", "MY1B32-460H-Z73") 는 높이가 아님:
        // 앞뒤에 글자·숫자·'-'·'.' 이 붙은 것은 제외
        static readonly Regex HeightRx = new Regex(@"(?:(?<![\w\-.])H\s*[:=]?\s*(\d+(?:\.\d+)?)\s*(m|mm)?(?![\w\-]|\.\w))|(?:(?<![\w\-.])(\d+(?:\.\d+)?)\s*H(?![\w\-]|\.\w))", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // MText 서식 코드 (\H0.5x; \fArial|b0; \P {…}) — 높이 문자로 읽지 않도록 먼저 지움
        static readonly Regex MTextCodeRx = new Regex(@"\\[A-Za-z][^;\\]*;|\\[PpNn~]|[{}]", RegexOptions.Compiled);
        static readonly Regex NumericRx = new Regex(@"^[\d\s\.\,\-\+%@=/~:()X×xØ∅]*$", RegexOptions.Compiled);

        public Recognizer(FlatDrawing d, RuleSet rules, SceneModel model) { _d = d; _rules = rules; _model = model; }

        /// <summary>판별 과정 기록 (CLI 디버그용, 보통 null)</summary>
        public static Action<string> Trace;

        /// <summary>한 영역을 한 층으로 변환</summary>
        public void BuildFloor(Region region, int floor, double elevation, Vec2 originMm)
        {
            var area = region.Bounds.Expand(Math.Max(region.Bounds.Width, region.Bounds.Height) * 0.002);
            Func<Vec2, Vec2> S = p => (p - originMm) * 0.001; // mm → 장면 m (층 맞춤 이동은 나중에)
            int before = _model.Objects.Count;

            var shapes = _d.Shapes.Where(s => s.Cat != null && area.Contains(s.Bounds.Center)).ToList();
            var inserts = _d.Inserts.Where(i => i.Cat != null && area.Contains(i.Rect.Center)).ToList();
            var texts = _d.Texts.Where(t => area.Contains(t.Pos)).ToList();

            // ---- 도형 (레이어 규칙) ----
            foreach (var g in shapes.GroupBy(s => s.Cat))
            {
                var cat = g.Key;
                int st = _model.Objects.Count;
                switch (cat.Mode)
                {
                    case BuildMode.Wall: BuildWalls(cat, g.ToList(), floor, elevation, S); break;
                    case BuildMode.Fence: BuildFence(cat, g.ToList(), floor, elevation, S); break;
                    case BuildMode.Flat: BuildFlat(cat, g.ToList(), floor, elevation, S); break;
                    case BuildMode.Stair: break; // 아래에서 블록과 함께 처리
                    default: BuildSolids(cat, g.ToList(), floor, elevation, S, texts); break;
                }
                // 도형마다 출처를 못 붙인 것 (벽: 여러 선을 짝지음) 은 레이어 목록으로
                var layers = g.Select(x => x.Layer).Distinct().ToList();
                Tag(st, "레이어: " + layers[0] + (layers.Count > 1 ? $" 외 {layers.Count - 1}개" : ""));
            }

            // ---- 블록 ----
            foreach (var ins in inserts)
            {
                if (ins.Cat.Mode == BuildMode.Stair) continue;
                int st = _model.Objects.Count;
                AddInsert(ins, floor, elevation, S);
                Tag(st, "블록: " + ins.Block);
            }

            // ---- 계단 (도형 + 블록을 묶어서) ----
            int stairStart = _model.Objects.Count;
            BuildStairs(shapes.Where(s => s.Cat.Mode == BuildMode.Stair).Select(s => s.Bounds)
                        .Concat(inserts.Where(i => i.Cat.Mode == BuildMode.Stair).Select(i => i.Rect.Bounds)).ToList(),
                        _rules.Categories.FirstOrDefault(c => c.Mode == BuildMode.Stair), floor, elevation, S);

            Tag(stairStart, "레이어·블록");

            // ---- 형상 판별 + 벽 자동 추정 (평행선 쌍) ----
            BuildByShape(area, floor, elevation, S, before, texts);

            // ---- 문자 ----
            BuildFromTexts(texts, floor, elevation, S, before);

            // ---- 문: 0.5 m 안의 벽에 맞춤 (벽 사이 → 그 사이의 폭, 벽 안 → 방향만) ----
            FitDoors(before, floor);

            // ---- 바닥판 ----
            int slabStart = _model.Objects.Count;
            BuildSlab(floor, elevation, before);
            Tag(slabStart, "자동 (영역 외곽)");
        }

        /// <summary>블록 문의 탐색 범위 (블록 외곽, 장면 m). 얇은 판으로 바꾼 뒤에도 벽 사이를 찾을 수 있도록</summary>
        readonly Dictionary<SceneObject, OrientedRect> _doorArea = new Dictionary<SceneObject, OrientedRect>();

        /// <summary>start 이후에 만든 문을 같은 층의 벽·창에 맞춤</summary>
        void FitDoors(int start, int floor)
        {
            var doors = new List<(SceneObject, OrientedRect)>();
            var walls = new List<SceneObject>();
            for (int i = start; i < _model.Objects.Count; i++)
            {
                var o = _model.Objects[i];
                if (o.Cat == null || (o.Kind != ObjKind.Box && o.Kind != ObjKind.Prism)) continue;
                if (o.Cat.Mode == BuildMode.Door)
                    doors.Add((o, _doorArea.TryGetValue(o, out var a) ? a : (o.Poly != null ? PolygonUtil.MinAreaRect(o.Poly) : o.Rect)));
                else if (o.Cat.Mode == BuildMode.Wall || o.Cat.Mode == BuildMode.Window) walls.Add(o);
            }
            if (doors.Count == 0 || walls.Count == 0) return;
            var r = DoorFitter.Fit(doors, walls);
            if (r.Between + r.InWall > 0) _model.Log.Add($"{floor}층 문 {doors.Count}개: 벽 사이에 맞춤 {r.Between}개, 벽 방향에 맞춤 {r.InWall}개");
        }

        /// <summary>start 이후에 추가된 물체 중 출처가 없는 것에 출처를 붙임</summary>
        void Tag(int start, string src)
        {
            for (int i = start; i < _model.Objects.Count; i++)
                if (_model.Objects[i].Source == null) _model.Objects[i].Source = src;
        }

        // ------------------------------------------------------------
        // 벽
        // ------------------------------------------------------------
        void BuildWalls(Category cat, List<Shape> list, int floor, double elev, Func<Vec2, Vec2> S)
        {
            var lines = new List<Seg>(); // 도면 mm
            void AddLines(List<Vec2> p, bool closed, string layer)
            {
                for (int i = 0; i < (closed ? p.Count : p.Count - 1); i++) lines.Add(new Seg { A = p[i], B = p[(i + 1) % p.Count], Layer = layer });
            }
            foreach (var s in list)
            {
                var pts = s.Pts.Select(S).ToList();
                if ((s.Closed || s.Filled) && pts.Count >= 3)
                {
                    var clean = PolygonUtil.Clean(pts, 0.005);
                    double area = Math.Abs(PolygonUtil.SignedArea(clean));
                    double perim = Perimeter(clean, true);
                    // 얇은 닫힌 도형 = 벽 외곽선 → 돌출, 넓은 닫힌 도형 = 중심선 루프 → 변마다 벽
                    if (clean.Count >= 3 && perim > 0 && area / (perim / 2) < 0.6)
                    {
                        if (area > 1e-4) AddPrism(cat, clean, floor, elev, cat.Height, "레이어: " + s.Layer);
                        continue;
                    }
                    AddLines(s.Pts, true, s.Layer);
                }
                else AddLines(s.Pts, s.Closed, s.Layer);
            }
            // 나란한 두 선 (간격 50mm ~ wallPairMaxThickness) → 실제 두께의 벽 1개, 짝 없는 부분 → 기본 두께
            var wallSeg = new List<int>(); var restSeg = new List<int>();
            var (walls, rest) = WallDetector.PairLines(lines, 50, _rules.WallPairMaxThickness, 300, 200, wallSeg, restSeg);
            for (int k = 0; k < walls.Count; k++)
            {
                var w = walls[k];
                _model.Objects.Add(new SceneObject
                {
                    Cat = cat, Kind = ObjKind.Box, Floor = floor, Base = elev, Height = cat.Height,
                    Rect = new OrientedRect { Center = S(w.Center), Width = w.Width * 0.001, Depth = w.Depth * 0.001, Rotation = w.Rotation },
                    Source = "레이어: " + lines[wallSeg[k]].Layer,
                });
            }
            for (int k = 0; k < rest.Count; k++)
            {
                int st = _model.Objects.Count;
                AddSegmentsAsBoxes(cat, new List<Vec2> { S(rest[k].a), S(rest[k].b) }, false, floor, elev, cat.Height, cat.Thickness);
                Tag(st, "레이어: " + lines[restSeg[k]].Layer);
            }
        }

        // ------------------------------------------------------------
        // 형상 판별 (레이어 / 블록 이름이 없어도)
        // ------------------------------------------------------------
        void BuildByShape(Bounds2 area, int floor, double elev, Func<Vec2, Vec2> S, int from, List<TextItem> texts)
        {
            var segs = _d.LooseSegs.Where(sg => area.Contains((sg.A + sg.B) * 0.5)).ToList();
            var loose = _d.LooseShapes.Where(sh => area.Contains(sh.Bounds.Center)).ToList();
            var exclude = new HashSet<int>();          // 벽 추정에서 뺄 선 (계단 디딤판 등)
            var found = new RectGrid();                // 이번에 판별한 물체 (m): 그 안의 추정 벽·작은 도형은 무시
            var existing = new RectGrid();             // 규칙으로 이미 만든 물체 (벽·바닥 면·문자 제외)
            var pattern = new RectGrid();              // 무늬 (바닥 블록 등): 그 위의 추정 벽은 지움
            for (int i = from; i < _model.Objects.Count; i++)
            {
                var o = _model.Objects[i];
                if (o.Cat == null || o.Kind == ObjKind.Label || o.Kind == ObjKind.Flat || o.Cat.Mode == BuildMode.Wall || o.Cat.Mode == BuildMode.Fence) continue;
                existing.Add(o.Poly != null ? Bounds2.Of(o.Poly) : o.Rect.Bounds, o.Poly, o.Poly == null ? o.Rect : (OrientedRect?)null, o.Cat);
            }

            // 1) 문: 약 90도 호 + 문짝 선
            var door = _rules.Find("Door");
            if (_rules.ShapeDoors && door != null)
            {
                var arcs = _d.Arcs.Where(a => area.Contains(a.Center)).ToList();
                if (arcs.Count > 0)
                {
                    var all = _d.Marks.Where(m => m.IsSegment && area.Contains((m.A + m.B) * 0.5)).Select(m => (m.A, m.B)).ToList();
                    var grid = new ShapeDetector.SegGrid(all, 1000);
                    foreach (var h in ShapeDetector.Doors(arcs, grid))
                    {
                        var c = S(h.Rect.Center);
                        if (existing.Any(c, h.Radius * 0.001, cat => cat.Mode == BuildMode.Door)) continue; // 블록 / 레이어로 찾은 문
                        var r = new OrientedRect { Center = c, Width = h.Rect.Width * 0.001, Depth = door.Thickness, Rotation = h.Rect.Rotation };
                        _model.Objects.Add(new SceneObject { Cat = door, Kind = ObjKind.Box, Floor = floor, Base = elev + door.Elevation, Height = door.Height, Rect = r, Text = "형상: 문 열림", Source = "형상: 문 열림" });
                        existing.Add(r.Bounds, null, r, door);
                    }
                }
            }

            // 1-2) 도로: 일정한 간격으로 나란히 한 바퀴 도는 닫힌 고리 두 개 (트랙·순환 도로) → 사이를 도로 띠로
            var road = _rules.Find("Road");
            if (_rules.ShapeRoads && road != null)
                foreach (var ring in RoadDetector.Find(segs, _rules.ShapeRoadMinLength, _rules.ShapeRoadMinWidth, _rules.ShapeRoadMaxWidth))
                {
                    exclude.UnionWith(ring.Segs); // 벽·설비 추정에 쓰지 않음
                    string src = $"형상: 두 줄 고리 (폭 {ring.Gap * 0.001:0.#}m)";
                    for (int pi = 0; pi < ring.Pieces.Count; pi++)
                    {
                        var poly = PolygonUtil.Clean(ring.Pieces[pi].Select(S).ToList(), 0.005);
                        if (poly.Count < 3 || Math.Abs(PolygonUtil.SignedArea(poly)) < 0.01) continue;
                        _model.Objects.Add(new SceneObject
                        {
                            Cat = road, Kind = ObjKind.Flat, Floor = floor, Poly = poly, Base = elev + road.Elevation, Text = "형상: 도로", Source = src,
                            Path = ring.Centers[pi].Select(S).ToList(), PathWidth = ring.Gap * 0.001, // 출력: 조각 중심선을 이어 고리 하나로
                        });
                    }
                }

            // 2) 반복 평행선 → 벽 추정에서 제외. 간격·길이가 계단 같으면 계단
            var stair = _rules.Categories.FirstOrDefault(c => c.Mode == BuildMode.Stair);
            foreach (var ld in ShapeDetector.Ladders(segs))
            {
                foreach (int i in ld.Segs) exclude.Add(i);
                if (!_rules.ShapeStairs || stair == null) continue;
                if (ld.Spacing < 200 || ld.Spacing > 400 || ld.Segs.Count < 5 || ld.Rect.Depth < 600 || ld.Rect.Depth > 5000) continue;
                var c = S(ld.Rect.Center);
                if (existing.Any(c, 0.5, cat => cat.Mode == BuildMode.Stair) || found.Any(c, 0.5, cat => cat == stair)) continue; // 이미 있는 계단 / 겹쳐 그린 선
                var r = new OrientedRect { Center = c, Width = (ld.Rect.Width + ld.Spacing) * 0.001, Depth = ld.Rect.Depth * 0.001, Rotation = ld.Rect.Rotation };
                _model.Objects.Add(new SceneObject { Cat = stair, Kind = ObjKind.Stair, Floor = floor, Base = elev, Height = Math.Min(stair.Height, _rules.StoryHeight), Steps = ld.Segs.Count, Rect = r, Text = "형상: 계단", Source = "형상: 계단" });
                found.Add(r.Bounds, null, r, stair);
            }

            // 3) 기둥: 같은 크기의 작은 도형이 격자 위에 반복
            var col = _rules.Find("Column");
            if (_rules.ShapeColumns && col != null)
                foreach (var (i, r0) in ShapeDetector.Columns(loose))
                {
                    var c = S(r0.Center);
                    var r = new OrientedRect { Center = c, Width = r0.Width * 0.001, Depth = r0.Depth * 0.001, Rotation = r0.Rotation };
                    found.Add(r.Bounds, null, r, col);
                    if (existing.Any(c, 0.3, cat => cat == col)) continue;
                    _model.Objects.Add(new SceneObject { Cat = col, Kind = ObjKind.Box, Floor = floor, Base = elev + col.Elevation, Height = col.Height, Rect = r, Text = "형상: 기둥", Source = "형상: 기둥" });
                }

            // 3-2) 밀집 선 덩어리: 복잡하게 얽힌 선은 덩어리 전체를 설비 1개로 (그 선은 벽 추정·다른 설비 판별에 쓰지 않음)
            var eqDense = _rules.Find("EquipmentAuto");
            if (_rules.ShapeEquipment && _rules.ShapeDense && eqDense != null)
            {
                var ds = new List<(Vec2 a, Vec2 b)>(); var dIdx = new List<int>();
                var whole = WholeShapes(loose);
                for (int i = 0; i < segs.Count; i++) { if (exclude.Contains(i)) continue; ds.Add((segs[i].A, segs[i].B)); dIdx.Add(i); }
                foreach (var g in ShapeDetector.DenseClusters(ds, _rules.ShapeDenseCell, _rules.ShapeDenseMinLength, _rules.ShapeDenseMinCells, _rules.ShapeDenseMaxSegLength, _rules.ShapeDenseMaxSize, whole))
                {
                    var r0 = g.Rect;
                    if (r0.Depth < 300) continue; // 가는 선 다발 (배관 등) 은 설비로 만들지 않음 (선은 그대로 다른 판별에)
                    var r = new OrientedRect { Center = S(r0.Center), Width = r0.Width * 0.001, Depth = r0.Depth * 0.001, Rotation = r0.Rotation };
                    foreach (int k in g.Segs) exclude.Add(dIdx[k]);
                    if (existing.Any(r.Center, 0, null)) continue; // 규칙으로 이미 만든 물체 위
                    var poly = r.Corners().ToList();
                    double h = eqDense.UseSizeText ? HeightFromTexts(texts, poly, r.Bounds, S) ?? eqDense.Height : eqDense.Height;
                    AddPrism(eqDense, poly, floor, elev + eqDense.Elevation, h, "형상: 밀집 선 덩어리");
                    found.Add(r.Bounds, poly, null, eqDense);
                }
            }

            // 4) 벽 자동 추정 (평행선 쌍)
            int wallStart = _model.Objects.Count;
            var wallUsed = new HashSet<int>();
            BuildAutoWalls(segs, exclude, wallUsed, floor, elev, S, from);
            int wallEnd = _model.Objects.Count;
            Tag(wallStart, "형상: 평행선 쌍");

            // 5) 설비: 닫힌 도형 → 이어진 선 덩어리
            var eq = _rules.Find("EquipmentAuto");
            if (_rules.ShapeEquipment && eq != null)
            {
                var walls = new RectGrid();
                for (int i = from; i < _model.Objects.Count; i++)
                {
                    var o = _model.Objects[i];
                    if (o.Cat?.Mode == BuildMode.Wall) walls.Add(o.Poly != null ? Bounds2.Of(o.Poly) : o.Rect.Bounds, o.Poly, o.Poly == null ? o.Rect : (OrientedRect?)null, o.Cat);
                }
                double minS = _rules.ShapeEquipMinSide, maxS = _rules.ShapeEquipMaxSide;
                // 문자 위치 격자 (장면 m) — 문자가 많이 든 도형은 표제란·범례·표로 보고 제외
                var textPts = texts.Select(t => S(t.Pos)).ToList();
                var textGrid = new Dictionary<long, List<int>>();
                for (int i = 0; i < textPts.Count; i++)
                {
                    long k = (long)Math.Floor(textPts[i].X / 2.0) * 1000003L + (long)Math.Floor(textPts[i].Y / 2.0);
                    if (!textGrid.TryGetValue(k, out var l)) textGrid[k] = l = new List<int>();
                    l.Add(i);
                }
                int TextsIn(List<Vec2> poly)
                {
                    var b = Bounds2.Of(poly);
                    int n = 0;
                    for (long x = (long)Math.Floor(b.MinX / 2.0); x <= (long)Math.Floor(b.MaxX / 2.0); x++)
                        for (long y = (long)Math.Floor(b.MinY / 2.0); y <= (long)Math.Floor(b.MaxY / 2.0); y++)
                            if (textGrid.TryGetValue(x * 1000003L + y, out var l))
                                foreach (int i in l) if (b.Contains(textPts[i]) && PolygonUtil.PointInPolygon(poly, textPts[i])) n++;
                    return n;
                }
                // 후보를 먼저 모은 뒤 판정
                // 5-1 후보) 닫힌 도형 (다른 도형 안에 든 것 제외). 해치·원 제외 (원은 축 번호·수목 등의 기호인 경우가 많음)
                var cand = Enumerable.Range(0, loose.Count).Where(i => loose[i].Type != "HATCH" && loose[i].Type != "CIRCLE");
                var tiles = new List<int>();
                var closed = new List<List<Vec2>>();
                foreach (int i in ShapeDetector.OuterClosed(loose, cand, minS, maxS, tiles))
                {
                    var poly = PolygonUtil.Clean(loose[i].Pts.Select(S).ToList(), 0.005);
                    if (poly.Count >= 3) closed.Add(poly);
                }
                // 5-2 후보) 서로 이어진 선 덩어리 (벽으로 쓰인 선이 절반 이상이면 벽 무리로 보고 제외)
                var cl = new List<(Vec2 a, Vec2 b)>();
                var clIdx = new List<int>();
                for (int i = 0; i < segs.Count; i++)
                {
                    if (exclude.Contains(i) || (segs[i].B - segs[i].A).Length > maxS) continue;
                    cl.Add((segs[i].A, segs[i].B)); clIdx.Add(i);
                }
                var clusters = new List<(OrientedRect r, int lines)>();
                var wholeCl = WholeShapes(loose);
                foreach (var g0 in ShapeDetector.LineClusters(cl))
                foreach (var g in SplitCluster(g0, cl, wholeCl))
                {
                    if (g.Segs.Count < _rules.ShapeEquipMinSegs) continue;
                    var r0 = g.Rect;
                    if (r0.Depth < minS || r0.Width > maxS || r0.Width > r0.Depth * 8) continue; // 가늘고 긴 것 (배관·선) 제외
                    double wallLen = g.Segs.Where(k => wallUsed.Contains(clIdx[k])).Sum(k => (cl[k].b - cl[k].a).Length);
                    if (wallLen > g.Length * 0.5) continue;
                    clusters.Add((new OrientedRect { Center = S(r0.Center), Width = r0.Width * 0.001, Depth = r0.Depth * 0.001, Rotation = r0.Rotation }, g.Segs.Count));
                }

                // 큰 도형 (100㎡ 이상) 인데 중심 ±30m 안의 벽이 12개 미만이면 건물 밖의 외형·주차장·도면 틀로 보고 제외
                //  (건물 안이면 둘레·주변에 벽이 수십 개 이상 있음)
                const double IsoArea = 100; const int IsoWalls = 12;
                bool Isolated(List<Vec2> poly)
                {
                    double ar = Math.Abs(PolygonUtil.SignedArea(poly));
                    if (ar < IsoArea) return false;
                    var pb = Bounds2.Of(poly);
                    int n = walls.Count(pb.Center, 30, IsoWalls);
                    Trace?.Invoke($"isolated? c=({pb.Center.X:F1},{pb.Center.Y:F1}) {PolygonUtil.MinAreaRect(poly).Width:F1}x{PolygonUtil.MinAreaRect(poly).Depth:F1} {ar:F0}m2 " +
                                  $"walls30={walls.Count(pb.Center, 30, int.MaxValue)} → {(n < IsoWalls ? "제외" : "유지")}");
                    return n < IsoWalls;
                }
                // 이름표 틀: 단순한 사각형 안에 큰 문자 (글자 높이 ≥ 짧은 변의 20%) 만 든 것 (방 이름·구역 이름의 틀) → 설비 아님
                //  (틀 안에 문자 말고 다른 선이 있으면 설비 그림으로 봄)
                Dictionary<long, List<Vec2>> midGrid = null; // 선 중점 격자 (장면 m, 2m 칸) — 필요할 때 만듦
                int LinesInside(OrientedRect r)
                {
                    if (midGrid == null)
                    {
                        midGrid = new Dictionary<long, List<Vec2>>();
                        foreach (var sg in segs)
                        {
                            var m = S((sg.A + sg.B) * 0.5);
                            long k = (long)Math.Floor(m.X / 2.0) * 1000003L + (long)Math.Floor(m.Y / 2.0);
                            if (!midGrid.TryGetValue(k, out var l)) midGrid[k] = l = new List<Vec2>();
                            l.Add(m);
                        }
                    }
                    if (r.Width < 0.2 || r.Depth < 0.2) return 0;
                    var inner = new OrientedRect { Center = r.Center, Width = r.Width - 0.1, Depth = r.Depth - 0.1, Rotation = r.Rotation }.Corners().ToList(); // 틀 자신의 변은 빼려고 조금 안쪽
                    var b = Bounds2.Of(inner);
                    int n = 0;
                    for (long x = (long)Math.Floor(b.MinX / 2.0); x <= (long)Math.Floor(b.MaxX / 2.0); x++)
                        for (long y = (long)Math.Floor(b.MinY / 2.0); y <= (long)Math.Floor(b.MaxY / 2.0); y++)
                            if (midGrid.TryGetValue(x * 1000003L + y, out var l))
                                foreach (var m in l) if (b.Contains(m) && PolygonUtil.PointInPolygon(inner, m)) n++;
                    return n;
                }
                bool LabelFrame(List<Vec2> poly, int lines)
                {
                    if (lines > 6) return false;
                    var r = PolygonUtil.MinAreaRect(poly);
                    if (r.Depth <= 0) return false;
                    var pb = Bounds2.Of(poly);
                    foreach (var t in texts)
                    {
                        var p = S(t.Pos);
                        if (pb.Contains(p) && PolygonUtil.PointInPolygon(poly, p) && t.Height * 0.001 >= r.Depth * 0.2)
                        {
                            if (SizeTextRx.IsMatch(t.Text)) return false; // "(9m x 3m)" 처럼 크기를 적은 것은 물체 표시
                            int inside = LinesInside(r);
                            Trace?.Invoke($"labelframe {r.Width:F2}x{r.Depth:F2} h={t.Height * 0.001:F2} '{t.Text}' inside={inside}");
                            return inside <= 2;
                        }
                    }
                    return false;
                }
                bool Skip(Vec2 c, List<Vec2> poly, int lines) =>
                    found.Any(c, 0, null) || existing.Any(c, 0, null) || IsRoom(poly, walls) || TextsIn(poly) >= 6 || Isolated(poly) || LabelFrame(poly, lines);

                // 5-1) 닫힌 도형
                foreach (var poly in closed)
                {
                    var b = Bounds2.Of(poly);
                    if (Skip(b.Center, poly, poly.Count)) continue;
                    double h = eq.UseSizeText ? HeightFromTexts(texts, poly, b, S) ?? eq.Height : eq.Height;
                    AddPrism(eq, poly, floor, elev + eq.Elevation, h, "형상: 닫힌 도형");
                    found.Add(b, poly, null, eq);
                }

                // 무늬 (줄지은 같은 크기 도형) 는 물체로 만들지 않고, 그 위의 추정 벽만 지움
                foreach (int i in tiles)
                {
                    var tp = loose[i].Pts.Select(S).ToList();
                    pattern.Add(Bounds2.Of(tp), tp, null, null);
                }

                // 5-2) 선 덩어리
                foreach (var (r, lines) in clusters)
                {
                    var poly = r.Corners().ToList();
                    if (Skip(r.Center, poly, lines)) continue;
                    double h = eq.UseSizeText ? HeightFromTexts(texts, poly, r.Bounds, S) ?? eq.Height : eq.Height;
                    AddPrism(eq, poly, floor, elev + eq.Elevation, h, "형상: 선 덩어리");
                    found.Add(r.Bounds, null, r, eq);
                }
            }

            // 6) 형상으로 판별한 물체 안의 추정 벽은 지움 (설비·계단의 상세선)
            //    + 두 긴 변이 모두 판별 물체의 외곽선 위인 추정 벽 (나란히 놓인 설비 사이 틈)
            var drop = new HashSet<SceneObject>();
            for (int i = wallStart; i < wallEnd; i++)
            {
                var w = _model.Objects[i].Rect;
                if (found.Any(w.Center, 0, null) || pattern.Any(w.Center, 0.3, null)) { drop.Add(_model.Objects[i]); continue; }
                var n = new Vec2(-Math.Sin(w.Rotation), Math.Cos(w.Rotation)) * (w.Depth * 0.5);
                if (found.NearEdge(w.Center + n, 0.05) && found.NearEdge(w.Center - n, 0.05)) drop.Add(_model.Objects[i]);
            }
            if (drop.Count > 0) _model.Objects.RemoveAll(o => drop.Contains(o));
        }

        /// <summary>둘레의 절반 이상이 벽 (0.5m 이내) 을 따라가면 방 (설비 아님). 폭 1.5m 미만은 방으로 보지 않음</summary>
        static bool IsRoom(List<Vec2> poly, RectGrid walls)
        {
            if (PolygonUtil.MinAreaRect(poly).Depth < 1.5) return false;
            int n = 0, near = 0;
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                double len = (b - a).Length;
                int k = Math.Max(1, (int)(len / 0.5));
                for (int j = 0; j < k; j++)
                {
                    var p = a + (b - a) * ((j + 0.5) / k);
                    n++;
                    if (walls.Any(p, 0.5, null)) near++;
                }
            }
            return n > 0 && near >= n * 0.5;
        }

        /// <summary>물체 범위 격자 색인 (장면 m). 점이 (margin 안에) 들어가는 물체가 있는지 조회</summary>
        class RectGrid
        {
            const double G = 2.0;
            readonly Dictionary<long, List<int>> _g = new Dictionary<long, List<int>>();
            readonly List<(Bounds2 b, List<Vec2> poly, OrientedRect? rect, Category cat)> _items = new List<(Bounds2, List<Vec2>, OrientedRect?, Category)>();

            public void Add(Bounds2 b, List<Vec2> poly, OrientedRect? rect, Category cat)
            {
                if (!b.Valid) return;
                int id = _items.Count;
                _items.Add((b, poly, rect, cat));
                for (long x = (long)Math.Floor(b.MinX / G); x <= (long)Math.Floor(b.MaxX / G); x++)
                    for (long y = (long)Math.Floor(b.MinY / G); y <= (long)Math.Floor(b.MaxY / G); y++)
                    {
                        long k = x * 1000003L + y;
                        if (!_g.TryGetValue(k, out var l)) _g[k] = l = new List<int>();
                        l.Add(id);
                    }
            }

            /// <summary>점에서 margin 안에 범위가 걸치는 물체 수 (limit 에 이르면 중단)</summary>
            public int Count(Vec2 p, double margin, int limit, Func<Bounds2, Category, bool> filter = null)
            {
                var seen = new HashSet<int>();
                int n = 0;
                var q = new Bounds2 { MinX = p.X - margin, MinY = p.Y - margin, MaxX = p.X + margin, MaxY = p.Y + margin };
                for (long x = (long)Math.Floor(q.MinX / G); x <= (long)Math.Floor(q.MaxX / G); x++)
                    for (long y = (long)Math.Floor(q.MinY / G); y <= (long)Math.Floor(q.MaxY / G); y++)
                    {
                        if (!_g.TryGetValue(x * 1000003L + y, out var l)) continue;
                        foreach (int id in l)
                            if (seen.Add(id) && _items[id].b.Intersects(q) && (filter == null || filter(_items[id].b, _items[id].cat)) && ++n >= limit) return n;
                    }
                return n;
            }

            /// <summary>점이 어떤 물체의 외곽선에서 tol 이내인지</summary>
            public bool NearEdge(Vec2 p, double tol)
            {
                long k = (long)Math.Floor(p.X / G) * 1000003L + (long)Math.Floor(p.Y / G);
                if (!_g.TryGetValue(k, out var l)) return false;
                foreach (int id in l)
                {
                    var it = _items[id];
                    if (!it.b.Expand(tol).Contains(p)) continue;
                    IList<Vec2> e = it.rect.HasValue ? it.rect.Value.Corners() : (IList<Vec2>)it.poly;
                    if (e == null) continue;
                    for (int i = 0; i < e.Count; i++)
                        if (ShapeDetector.PointSeg(p, e[i], e[(i + 1) % e.Count]) <= tol) return true;
                }
                return false;
            }

            public bool Any(Vec2 p, double margin, Func<Category, bool> filter)
            {
                var seen = new HashSet<int>();
                for (long x = (long)Math.Floor((p.X - margin) / G); x <= (long)Math.Floor((p.X + margin) / G); x++)
                    for (long y = (long)Math.Floor((p.Y - margin) / G); y <= (long)Math.Floor((p.Y + margin) / G); y++)
                    {
                        if (!_g.TryGetValue(x * 1000003L + y, out var l)) continue;
                        foreach (int id in l)
                        {
                            if (!seen.Add(id)) continue;
                            var it = _items[id];
                            if (filter != null && !filter(it.cat)) continue;
                            if (!it.b.Expand(margin).Contains(p)) continue;
                            if (it.rect.HasValue) { if (InRect(it.rect.Value, p, margin)) return true; }
                            else if (it.poly != null) { if (margin > 0 || PolygonUtil.PointInPolygon(it.poly, p)) return true; }
                            else return true;
                        }
                    }
                return false;
            }
        }

        /// <summary>
        /// 벽 자동 추정 (규칙에 안 걸린 평행선 쌍). exclude = 다른 형상으로 판별된 선 (계단 등).
        /// 쓰인 선 번호를 used 에 넣는다.
        /// </summary>
        void BuildAutoWalls(List<Seg> segs, HashSet<int> exclude, HashSet<int> used, int floor, double elev, Func<Vec2, Vec2> S, int from)
        {
            var cat = _rules.Find("WallAuto");
            if (cat == null || _rules.WallAuto == "off") return;
            if (_rules.WallAuto == "auto")
            {
                int ruleWalls = 0;
                for (int i = from; i < _model.Objects.Count; i++) if (_model.Objects[i].Cat?.Mode == BuildMode.Wall) ruleWalls++;
                if (ruleWalls >= _rules.WallAutoRuleThreshold) return;
            }
            var idx = new List<int>();
            for (int i = 0; i < segs.Count; i++)
                if (!exclude.Contains(i) && (segs[i].B - segs[i].A).Length >= 200 &&
                    (_rules.WallAutoLayers.Count == 0 || _rules.WallAutoLayers.Any(r => r.IsMatch(segs[i].Layer)))) idx.Add(i);
            var cand = idx.Select(i => segs[i]).ToList();
            var pairs = new List<(int a, int b)>();
            var walls = WallDetector.Detect(cand, _rules.WallAutoMinThickness, _rules.WallAutoMaxThickness, _rules.WallAutoMinOverlap, pairs);
            // 규칙으로 이미 만든 벽과 겹치는 추정 벽은 제외 (격자 색인)
            var grid = new Dictionary<long, List<OrientedRect>>();
            const double G = 2.0;
            for (int i = from; i < _model.Objects.Count; i++)
            {
                var o = _model.Objects[i];
                if (o.Cat?.Mode != BuildMode.Wall) continue;
                var b = o.Poly != null ? Bounds2.Of(o.Poly) : o.Rect.Bounds;
                for (int gx = (int)Math.Floor(b.MinX / G); gx <= (int)Math.Floor(b.MaxX / G); gx++)
                    for (int gy = (int)Math.Floor(b.MinY / G); gy <= (int)Math.Floor(b.MaxY / G); gy++)
                    {
                        long k = gx * 1000003L + gy;
                        if (!grid.TryGetValue(k, out var l)) grid[k] = l = new List<OrientedRect>();
                        l.Add(o.Poly != null ? new OrientedRect { Center = b.Center, Width = b.Width, Depth = b.Height } : o.Rect);
                    }
            }
            for (int k = 0; k < walls.Count; k++)
            {
                var w = walls[k];
                // 길이가 두께의 2배 미만인 짧은 조각은 벽으로 보지 않음
                if (w.Width < w.Depth * 2) continue;
                var c = S(w.Center);
                long key = (long)Math.Floor(c.X / G) * 1000003L + (long)Math.Floor(c.Y / G);
                if (grid.TryGetValue(key, out var near) && near.Any(r => InRect(r, c, 0.3))) continue;
                used.Add(idx[pairs[k].a]); used.Add(idx[pairs[k].b]);
                _model.Objects.Add(new SceneObject
                {
                    Cat = cat, Kind = ObjKind.Box, Floor = floor, Base = elev, Height = cat.Height,
                    Rect = new OrientedRect { Center = c, Width = w.Width * 0.001, Depth = w.Depth * 0.001, Rotation = w.Rotation },
                });
            }
        }

        static bool InRect(OrientedRect r, Vec2 p, double margin)
        {
            var d = p - r.Center;
            double c = Math.Cos(r.Rotation), s = Math.Sin(r.Rotation);
            double lx = d.X * c + d.Y * s, ly = -d.X * s + d.Y * c;
            return Math.Abs(lx) <= r.Width * 0.5 + margin && Math.Abs(ly) <= r.Depth * 0.5 + margin;
        }

        void BuildFence(Category cat, List<Shape> list, int floor, double elev, Func<Vec2, Vec2> S)
        {
            foreach (var s in list)
            {
                int st = _model.Objects.Count;
                AddSegmentsAsBoxes(cat, s.Pts.Select(S).ToList(), s.Closed, floor, elev + cat.Elevation, cat.Height, cat.Thickness);
                Tag(st, "레이어: " + s.Layer);
            }
        }

        void AddSegmentsAsBoxes(Category cat, List<Vec2> pts, bool closed, int floor, double baseZ, double h, double t)
        {
            int n = pts.Count;
            for (int i = 0; i < (closed ? n : n - 1); i++)
            {
                var a = pts[i]; var b = pts[(i + 1) % n];
                double len = (b - a).Length;
                if (len < 0.05) continue;
                _model.Objects.Add(new SceneObject
                {
                    Cat = cat, Kind = ObjKind.Box, Floor = floor, Base = baseZ, Height = h,
                    Rect = new OrientedRect { Center = (a + b) * 0.5, Width = len + t * 0.5, Depth = t, Rotation = Math.Atan2(b.Y - a.Y, b.X - a.X) },
                });
            }
        }

        // ------------------------------------------------------------
        // 바닥 면 (도로, 주차, 구역)
        // ------------------------------------------------------------
        void BuildFlat(Category cat, List<Shape> list, int floor, double elev, Func<Vec2, Vec2> S)
        {
            foreach (var s in list)
            {
                var pts = s.Pts.Select(S).ToList();
                int st = _model.Objects.Count;
                if ((s.Closed || s.Filled) && pts.Count >= 3)
                {
                    var clean = PolygonUtil.Clean(pts, 0.005);
                    if (clean.Count >= 3 && Math.Abs(PolygonUtil.SignedArea(clean)) > 0.01)
                    {
                        _model.Objects.Add(new SceneObject { Cat = cat, Kind = ObjKind.Flat, Floor = floor, Poly = clean, Base = elev + cat.Elevation, Source = "레이어: " + s.Layer });
                        continue;
                    }
                }
                // 열린 선 → 바닥에 칠한 띠
                AddSegmentsAsBoxes(cat, pts, s.Closed, floor, elev + cat.Elevation, 0.01, cat.Thickness);
                Tag(st, "레이어: " + s.Layer);
            }
        }

        // ------------------------------------------------------------
        // 설비 등 돌출 물체
        // ------------------------------------------------------------
        void BuildSolids(Category cat, List<Shape> list, int floor, double elev, Func<Vec2, Vec2> S, List<TextItem> texts)
        {
            // 닫힌 도형만 사용, 너무 작은 것 제외
            var polys = new List<(List<Vec2> p, Bounds2 b, double a, string layer)>();
            foreach (var s in list)
            {
                if (!(s.Closed || s.Filled) || s.Pts.Count < 3) continue;
                var p = PolygonUtil.Clean(s.Pts.Select(S).ToList(), 0.005);
                if (p.Count < 3) continue;
                double a = Math.Abs(PolygonUtil.SignedArea(p));
                if (a < 0.04) continue;
                polys.Add((p, Bounds2.Of(p), a, s.Layer));
            }
            // 다른 도형 안에 들어간 도형은 제외 (같은 설비의 상세선)
            polys = polys.OrderByDescending(x => x.a).ToList();
            var keep = new List<(List<Vec2> p, Bounds2 b, double a, string layer)>();
            foreach (var x in polys)
            {
                bool inside = polys.Count <= 4000 && keep.Any(k => k.b.Contains(x.b) && PolygonUtil.PointInPolygon(k.p, x.b.Center));
                if (!inside) keep.Add(x);
            }
            foreach (var k in keep)
            {
                double h = cat.Height;
                if (cat.UseSizeText) h = HeightFromTexts(texts, k.p, k.b, S) ?? h;
                AddPrism(cat, k.p, floor, elev + cat.Elevation, h, "레이어: " + k.layer);
            }

            // 선으로만 그린 물체: 닫힌 도형으로 덮이지 않은 선 덩어리 → 외접 사각형
            // (상자형 카테고리만. 기둥 레이어는 보조선이 섞이는 경우가 많아 제외)
            if (cat.Mode != BuildMode.Box || cat.Id == "Column") return;
            var segs = new List<(Vec2 a, Vec2 b)>();
            var segLayer = new List<string>();
            foreach (var s in list)
            {
                if (s.Closed || s.Filled) continue;
                for (int i = 0; i + 1 < s.Pts.Count; i++)
                    if ((s.Pts[i + 1] - s.Pts[i]).Length <= 15000) { segs.Add((s.Pts[i], s.Pts[i + 1])); segLayer.Add(s.Layer); }
            }
            if (segs.Count == 0) return;
            foreach (var g in ShapeDetector.LineClusters(segs))
            {
                var r0 = g.Rect;
                if (g.Segs.Count < 3 || r0.Depth < 200 || r0.Width > 20000) continue; // 너무 큰 덩어리는 여러 물체가 이어진 것
                if (r0.Width > r0.Depth * 8) continue; // 배관·선 같은 가늘고 긴 것
                var r = new OrientedRect { Center = S(r0.Center), Width = r0.Width * 0.001, Depth = r0.Depth * 0.001, Rotation = r0.Rotation };
                var c = r.Center;
                if (keep.Any(k => (k.b.Contains(c) && PolygonUtil.PointInPolygon(k.p, c)) || InRect(r, k.b.Center, 0))) continue;
                var poly = r.Corners().ToList();
                double h = cat.UseSizeText ? HeightFromTexts(texts, poly, r.Bounds, S) ?? cat.Height : cat.Height;
                string layer = g.Segs.GroupBy(k => segLayer[k]).OrderByDescending(x => x.Count()).First().Key; // 가장 많은 레이어
                AddPrism(cat, poly, floor, elev + cat.Elevation, h, "레이어: " + layer + " (선 덩어리)");
            }
        }

        /// <summary>하나의 요소로 그린 닫힌 도형 (닫힌 Polyline·해치 등) 의 범위 (mm): 이것이 감싼 덩어리는 나누지 않음</summary>
        static List<Bounds2> WholeShapes(List<Shape> loose) => loose.Where(s => s.Closed).Select(s => s.Bounds).ToList();

        /// <summary>이어진 선 덩어리가 denseMaxSize 보다 크면 선이 가장 적은 줄 (통로) 에서 나눔 (닫힌 도형 하나가 감싼 것은 그대로)</summary>
        IEnumerable<ShapeDetector.Cluster> SplitCluster(ShapeDetector.Cluster g, List<(Vec2 a, Vec2 b)> cl, List<Bounds2> whole)
        {
            double max = _rules.ShapeDenseMaxSize;
            // 원래 설비가 될 크기 (equipmentMaxSide 이하) 만 나눔. 더 큰 것 (건물 선 무리 등) 은 그대로 (뒤에서 제외됨)
            if (max <= 0 || g.Rect.Width <= max || g.Rect.Width > _rules.ShapeEquipMaxSide) { yield return g; yield break; }
            var sub = g.Segs.Select(k => cl[k]).ToList();
            // 선이 지나는 칸은 모두 덩어리 칸 (minLen ≈ 0), 1칸도 허용
            var parts = ShapeDetector.DenseClusters(sub, _rules.ShapeDenseCell, 1e-6, 1, double.MaxValue, max, whole);
            if (parts.Count <= 1) { yield return g; yield break; }
            foreach (var p in parts)
            {
                var c = new ShapeDetector.Cluster { Rect = p.Rect, Segs = p.Segs.Select(k => g.Segs[k]).ToList() };
                foreach (int k in c.Segs) c.Length += (cl[k].b - cl[k].a).Length;
                yield return c;
            }
        }

        internal static readonly System.Text.RegularExpressions.Regex SizeTextRx =
            new System.Text.RegularExpressions.Regex(@"\d+(\.\d+)?\s*(m|mm)?\s*[xX×*]\s*\d+(\.\d+)?\s*(m|mm)?", System.Text.RegularExpressions.RegexOptions.Compiled);

        double? HeightFromTexts(List<TextItem> texts, List<Vec2> poly, Bounds2 b, Func<Vec2, Vec2> S)
        {
            foreach (var t in texts)
            {
                var p = S(t.Pos);
                if (!b.Contains(p) || !PolygonUtil.PointInPolygon(poly, p)) continue;
                var m = HeightRx.Match(MTextCodeRx.Replace(t.Text, " "));
                if (!m.Success) continue;
                double v = double.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
                string unit = m.Groups[2].Value.ToLowerInvariant();
                double meters = unit == "m" ? v : (unit == "mm" || v > 100 ? v / 1000 : v);
                if (meters > 0.1 && meters < 60) return meters;
            }
            return null;
        }

        // ------------------------------------------------------------
        // 블록 → 물체
        // ------------------------------------------------------------
        void AddInsert(InsertItem ins, int floor, double elev, Func<Vec2, Vec2> S)
        {
            var cat = ins.Cat;
            var r = ins.Rect;
            var rect = new OrientedRect { Center = S(r.Center), Width = r.Width * 0.001, Depth = r.Depth * 0.001, Rotation = r.Rotation };
            if (rect.Width < 0.01 || rect.Depth < 0.01) return;
            double h = ins.Height3D > 100 ? ins.Height3D * 0.001 : cat.Height;
            OrientedRect? doorArea = null;

            switch (cat.Mode)
            {
                case BuildMode.Flat:
                    _model.Objects.Add(new SceneObject { Cat = cat, Kind = ObjKind.Flat, Floor = floor, Poly = rect.Corners().ToList(), Base = elev + cat.Elevation, Text = ins.Block });
                    return;
                case BuildMode.Fence:
                    AddSegmentsAsBoxes(cat, rect.Corners().ToList(), true, floor, elev, cat.Height, cat.Thickness);
                    return;
                case BuildMode.Door:
                    doorArea = rect;
                    // 여닫이 문 블록은 호(arc) 때문에 정사각형에 가까움 → 블록 로컬 아래쪽 변에 얇은 판으로 (벽이 가까우면 나중에 벽에 맞춤)
                    if (rect.Depth > rect.Width * 0.5)
                    {
                        double c = Math.Cos(rect.Rotation), s = Math.Sin(rect.Rotation);
                        var uy = new Vec2(-s, c);
                        double t = cat.Thickness;
                        rect.Center = rect.Center - uy * (rect.Depth * 0.5 - t * 0.5);
                        rect.Depth = t;
                    }
                    break;
                case BuildMode.Marker:
                    if (cat.Shape == "tree")
                    {
                        double dia = Math.Max(rect.Width, rect.Depth);
                        if (dia < 0.5 || dia > 20) dia = cat.MarkerSize[0];
                        _model.Objects.Add(new SceneObject { Cat = cat, Kind = ObjKind.Tree, Floor = floor, Base = elev, Height = Math.Max(cat.Height, dia * 1.6), Rect = new OrientedRect { Center = rect.Center, Width = dia, Depth = dia }, Text = ins.Block });
                        return;
                    }
                    if (cat.Shape == "cylinder")
                    {
                        _model.Objects.Add(new SceneObject { Cat = cat, Kind = ObjKind.Cylinder, Floor = floor, Base = elev, Height = cat.MarkerSize[2], Rect = new OrientedRect { Center = rect.Center, Width = cat.MarkerSize[0], Depth = cat.MarkerSize[1] }, Text = ins.Block });
                        return;
                    }
                    // 상자 표식 (작업자 등): 도면의 그림 크기와 관계없이 정한 크기. 위치 = 블록 기준점, 방향 = 블록 회전 (블록의 아래쪽 = 정면)
                    _model.Objects.Add(new SceneObject { Cat = cat, Kind = ObjKind.Box, Floor = floor, Base = elev + cat.Elevation, Height = cat.MarkerSize[2], Rect = new OrientedRect { Center = S(ins.Origin), Width = cat.MarkerSize[0], Depth = cat.MarkerSize[1], Rotation = rect.Rotation }, Text = ins.Block });
                    return;
            }
            var obj = new SceneObject
            {
                Cat = cat, Kind = ObjKind.Box, Floor = floor, Rect = rect, Text = ins.Block,
                Base = elev + cat.Elevation, Height = h,
            };
            _model.Objects.Add(obj);
            if (doorArea.HasValue) _doorArea[obj] = doorArea.Value;
        }

        // ------------------------------------------------------------
        // 계단
        // ------------------------------------------------------------
        void BuildStairs(List<Bounds2> boxes, Category cat, int floor, double elev, Func<Vec2, Vec2> S)
        {
            if (cat == null || boxes.Count == 0) return;
            // 겹치거나 가까운(0.3m) 상자끼리 묶기
            var clusters = new List<Bounds2>();
            foreach (var b0 in boxes.OrderByDescending(b => b.Area))
            {
                var b = b0;
                bool merged;
                do
                {
                    merged = false;
                    for (int i = 0; i < clusters.Count; i++)
                    {
                        if (clusters[i].Expand(300).Intersects(b)) { b.Add(clusters[i]); clusters.RemoveAt(i); merged = true; break; }
                    }
                } while (merged);
                clusters.Add(b);
            }
            foreach (var c in clusters)
            {
                var min = S(new Vec2(c.MinX, c.MinY)); var max = S(new Vec2(c.MaxX, c.MaxY));
                double w = max.X - min.X, d = max.Y - min.Y;
                if (w * d < 1.0 || w > 30 || d > 30) continue; // 너무 작거나 큰 것은 계단 아님
                bool alongX = w >= d;
                double run = alongX ? w : d;
                int steps = Math.Max(3, Math.Min(30, (int)Math.Round(run / 0.28)));
                _model.Objects.Add(new SceneObject
                {
                    Cat = cat, Kind = ObjKind.Stair, Floor = floor, Base = elev, Height = Math.Min(cat.Height, _rules.StoryHeight),
                    Steps = steps,
                    Rect = new OrientedRect { Center = (min + max) * 0.5, Width = alongX ? w : d, Depth = alongX ? d : w, Rotation = alongX ? 0 : Math.PI / 2 },
                });
            }
        }

        // ------------------------------------------------------------
        // 문자 → 표식 / 구역 / 라벨
        // ------------------------------------------------------------
        void BuildFromTexts(List<TextItem> texts, int floor, double elev, Func<Vec2, Vec2> S, int firstObj)
        {
            var zone = _rules.Find("Zone");
            var label = _rules.Find("Label");
            var labels = new List<SceneObject>();
            foreach (var t in texts)
            {
                string s = t.Text.Replace("\n", " ").Trim();
                var p = S(t.Pos);

                // 1) 텍스트 규칙 (소화기, 책상 …) → 기본 크기 물체
                var cat = _rules.ByText(s);
                if (cat != null)
                {
                    if (AlreadyCovered(cat, p, firstObj)) continue;
                    var ms = cat.MarkerSize;
                    var kind = cat.Shape == "cylinder" ? ObjKind.Cylinder : cat.Shape == "tree" ? ObjKind.Tree : ObjKind.Box;
                    _model.Objects.Add(new SceneObject { Cat = cat, Kind = kind, Floor = floor, Base = elev, Height = ms[2], Rect = new OrientedRect { Center = p, Width = ms[0], Depth = ms[1] }, Text = s, Source = "문자: " + s });
                    continue;
                }

                // 2) 크기 문자가 어떤 물체 안에도 없으면 → 구역 표시
                var m = SizeRx.Match(s);
                if (zone != null && m.Success && !InsideAnySolid(p, firstObj))
                {
                    double a = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    double b = double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
                    if (a > 100 || b > 100) { a /= 1000; b /= 1000; }
                    if (a >= 0.5 && b >= 0.5 && a <= 300 && b <= 300)
                    {
                        var r = new OrientedRect { Center = p, Width = a, Depth = b };
                        _model.Objects.Add(new SceneObject { Cat = zone, Kind = ObjKind.Flat, Floor = floor, Poly = r.Corners().ToList(), Base = elev + zone.Elevation, Text = s, Source = "문자: 크기 표기" });
                    }
                }

                // 3) 실명/설비명 라벨 (숫자만인 문자, 너무 긴 문자 제외)
                if (label != null && s.Length >= 2 && s.Length <= 40 && !NumericRx.IsMatch(s))
                    labels.Add(new SceneObject { Cat = label, Kind = ObjKind.Label, Floor = floor, Base = elev + label.Height, Rect = new OrientedRect { Center = p }, Text = s, TextSize = t.Height * 0.001, Source = "문자" });
            }
            // 큰 문자 위주로 최대 400개
            foreach (var l in labels.OrderByDescending(l => l.TextSize).Take(400))
            {
                l.TextSize = Math.Max(0.3, Math.Min(l.TextSize, 3.0));
                _model.Objects.Add(l);
            }
        }

        bool AlreadyCovered(Category cat, Vec2 p, int from)
        {
            for (int i = from; i < _model.Objects.Count; i++)
            {
                var o = _model.Objects[i];
                if (o.Cat == cat && (o.Rect.Center - p).Length < Math.Max(1.0, Math.Max(o.Rect.Width, o.Rect.Depth))) return true;
            }
            return false;
        }

        bool InsideAnySolid(Vec2 p, int from)
        {
            for (int i = from; i < _model.Objects.Count; i++)
            {
                var o = _model.Objects[i];
                if (o.Cat == null || o.Cat.Mode == BuildMode.Wall || o.Cat.Mode == BuildMode.Fence) continue;
                if (o.Kind == ObjKind.Prism || (o.Kind == ObjKind.Flat && o.Poly != null))
                {
                    var b = Bounds2.Of(o.Poly);
                    if (b.Contains(p) && PolygonUtil.PointInPolygon(o.Poly, p)) return true;
                }
                else if (o.Kind == ObjKind.Box && o.Rect.Bounds.Contains(p)) return true;
            }
            return false;
        }

        // ------------------------------------------------------------
        // 바닥판
        // ------------------------------------------------------------
        void BuildSlab(int floor, double elev, int from)
        {
            var slab = _rules.Find("Slab");
            if (slab == null) return;
            // 벽/기둥 범위 (멀리 떨어진 잡선 제외: 중심 좌표 1~99% 구간)
            var boxes = new List<Bounds2>();
            for (int i = from; i < _model.Objects.Count; i++)
            {
                var o = _model.Objects[i];
                if (o.Cat == null || (o.Cat.Mode != BuildMode.Wall && o.Cat.Id != "Column")) continue;
                boxes.Add(o.Poly != null ? Bounds2.Of(o.Poly) : o.Rect.Bounds);
            }
            if (boxes.Count < 4)
                for (int i = from; i < _model.Objects.Count; i++)
                {
                    var o = _model.Objects[i];
                    if (o.Kind == ObjKind.Label) continue;
                    boxes.Add(o.Poly != null ? Bounds2.Of(o.Poly) : o.Rect.Bounds);
                }
            if (boxes.Count == 0) return;
            var xs = boxes.Select(x => x.Center.X).OrderBy(v => v).ToList();
            var ys = boxes.Select(x => x.Center.Y).OrderBy(v => v).ToList();
            double Q(List<double> l, double f) => l[Math.Min(l.Count - 1, (int)(l.Count * f))];
            double x0 = Q(xs, 0.01), x1 = Q(xs, 0.99), y0 = Q(ys, 0.01), y1 = Q(ys, 0.99);
            double padX = (x1 - x0) * 0.05 + 1, padY = (y1 - y0) * 0.05 + 1;
            var b = Bounds2.Empty;
            foreach (var x in boxes)
            {
                var c = x.Center;
                if (c.X >= x0 - padX && c.X <= x1 + padX && c.Y >= y0 - padY && c.Y <= y1 + padY) b.Add(x);
            }
            if (!b.Valid) return;
            var poly = new List<Vec2> { new Vec2(b.MinX, b.MinY), new Vec2(b.MaxX, b.MinY), new Vec2(b.MaxX, b.MaxY), new Vec2(b.MinX, b.MaxY) };
            _model.Objects.Add(new SceneObject { Cat = slab, Kind = ObjKind.Prism, Floor = floor, Poly = poly, Base = elev - _rules.SlabThickness, Height = _rules.SlabThickness });
        }

        // ------------------------------------------------------------
        void AddPrism(Category cat, List<Vec2> p, int floor, double baseZ, double h, string source = null)
        {
            _model.Objects.Add(new SceneObject { Cat = cat, Kind = ObjKind.Prism, Floor = floor, Poly = p, Base = baseZ, Height = h, Source = source });
        }

        static double Perimeter(List<Vec2> p, bool closed)
        {
            double l = 0;
            for (int i = 0; i + 1 < p.Count; i++) l += (p[i + 1] - p[i]).Length;
            if (closed && p.Count > 2) l += (p[0] - p[p.Count - 1]).Length;
            return l;
        }
    }
}
