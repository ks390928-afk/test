using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DxfScene.Core.Export
{
    /// <summary>Layout JSON 의 요소 하나 (Dxf2Json 과 같은 항목). null 항목은 출력하지 않음</summary>
    public class LayoutElement
    {
        public int No, Type, Id;
        public string Name = "", SubName = "";
        public int Floor;
        public int Layer = -1;
        public int Group;
        public double Px, Py, Pz, Qx, Qy, Qz;
        public double? Mx = 0, My = 0, Mz = 0;
        public double Rz;
        public double Cr, Cg, Cb;
        public double Ix, Iy, Iz;
        public double? Ox = 0, Oy = 0;   // null = 키를 쓰지 않음 (BORDER)
        public double Oz;
        // 종류에 따라 추가되는 항목
        public double? Rx, Ry, Wx, Wy, Wz;
        public string Points;
    }

    /// <summary>Layout JSON 문서</summary>
    public class LayoutDocument
    {
        public string Project;
        public string LayoutEditorVersion = EditorVersion; // 출력한 앱 이름 + 그때의 버전

        /// <summary>"Layout Converter 1.0.23" (Core 를 함께 빌드한 앱의 버전 = Directory.Build.props)</summary>
        public static string EditorVersion
        {
            get
            {
                var v = typeof(LayoutDocument).Assembly.GetName().Version;
                return v != null && (v.Major > 0 || v.Minor > 0 || v.Build > 0) ? $"Layout Converter {v.ToString(3)}" : "Layout Converter";
            }
        }
        public int JsonVersion = 102;
        public DateTime SaveDateTime;
        public List<LayoutElement> Elements = new List<LayoutElement>();
        /// <summary>출력한 층: 번호 (1, 2, …), 장면 층 번호, 그 층 요소의 원점 (장면 m) — Draft.json 을 같은 좌표로 내보낼 때 씀</summary>
        public List<(int Number, int SceneFloor, Vec2 Origin, Bounds2 Clip)> FloorOrigins = new List<(int, int, Vec2, Bounds2)>();

        /// <summary>종류별 개수 (Type 번호 → 개수)</summary>
        public Dictionary<int, int> CountByType() =>
            Elements.Where(e => e.Type != 0).GroupBy(e => e.Type).ToDictionary(g => g.Key, g => g.Count());

        /// <summary>FLOOR (91 / 92 / 93) 가 있는지</summary>
        public bool HasFloor() => Elements.Any(e => e.Type == 91 || e.Type == 92 || e.Type == 93);

        /// <summary>출력 결과 요약 (화면 표시용)</summary>
        public string Summary()
        {
            var c = CountByType();
            int Get(int t) => c.TryGetValue(t, out int n) ? n : 0;
            // 나눠 출력하면 93/94 와 함께, 바닥 없는 층 (92 또는 91) 은 있을 때만
            var floor = Get(93) + Get(94) + Get(92) > 0
                ? $"FLOOR 전체(93) {Get(93)} / 바닥(94) {Get(94)}" + (Get(92) > 0 ? $" / 바닥 없는 층(92) {Get(92)}" : Get(91) > 0 ? $" / 바닥 없는 층(91) {Get(91)}" : "")
                : $"FLOOR {Get(91)}";
            return $"{floor} / WALL {Get(43)}" + (Get(42) > 0 ? $" / BORDER {Get(42)}" : "") + (Get(44) > 0 ? $" / ROAD {Get(44)}" : "") + $" / Type22 (MACHINE·RACK·TRUCK·BOX·PILLAR·TREE·DOOR·WORKER) {Get(22)} / CONVEYOR {Get(12)}";
        }
    }

    /// <summary>
    /// 인식 결과(SceneModel) → Layout JSON.
    /// 형식은 Dxf2Json (frontend/src/layoutExport.ts buildLayoutJson) 과 동일:
    ///  [0] 헤더 → FLOOR(93 → 92 → 94, 또는 91) → WALL(43) → MACHINE(22) → BOX(22) → CONVEYOR(82/12) → DOOR(22) → WORKER(22)
    ///  좌표는 m. FLOOR 를 나눠 출력하면 전체 범위 (93) 중심, 예전 형식 (91) 이면 소속 FLOOR 중심을 (0,0) 으로 한 상대 좌표
    /// </summary>
    public static class LayoutExporter
    {
        public const double ThinWallMax = 0.6; // 이 두께 이하의 벽 도형은 중심선 1개로 출력 (m)
        public const double BorderThickness = 0.1, BorderHeight = 0.02; // BORDER (Type 42) 의 Mx / My
        public const double RoadHeight = 0.02, RoadThickness = 0.1;     // ROAD (Type 44) 의 My / Oy
        public const double RoadMx = 0.2;                                 // ROAD (Type 44) 의 Mx
        public const double RoadMinLength = 1.0;                        // 이보다 짧은 선 모양 도로 조각 (점선 등) 은 출력 안 함 (m)
        public const double ThinHeight = 0.1; // 높이가 이것보다 낮은 요소 (바닥 면 등) 는 놓는 높이 Pz 를 이만큼 올림 (Z-fighting 방지)

        /// <summary>높이 (M) 가 0.1 m 미만인 요소의 Pz 에 더할 값 (요소의 높이는 그대로)</summary>
        public static double ThinLift(double height) => height < ThinHeight ? ThinHeight : 0;

        class FloorInfo { public int SceneFloor, Number; public Bounds2 Rect; public Category Cat; public List<Bounds2> Parts = new List<Bounds2>(); }

        /// <summary>
        /// 요소 트리 경로별 지정 (NodeTypes·NodeModels) → 물체별 종류·모델. 깊은 줄 (작은 묶음) 이 우선.
        /// 종류가 바뀌는 줄에서는 위 줄의 모델을 물려받지 않음 (Model = null → 종류의 기본 모델). 지정이 없는 물체는 들어 있지 않음
        /// </summary>
        public static Dictionary<SceneObject, (LayoutType Type, string Model)> NodeAssignments(SceneModel model, LayoutExportSettings s)
        {
            var map = new Dictionary<SceneObject, (LayoutType Type, string Model)>();
            if (s.NodeModels.Count == 0 && s.NodeTypes.Count == 0) return map;
            foreach (var (path, _, objs) in ObjectGrouper.Paths(model)) // 얕은 줄부터 → 깊은 줄이 덮어씀
            {
                bool hasType = s.NodeTypes.TryGetValue(path, out var t);
                bool hasModel = s.NodeModels.TryGetValue(path, out var m) && !string.IsNullOrWhiteSpace(m);
                if (!hasType && !hasModel) continue;
                foreach (var o in objs)
                {
                    var a = map.TryGetValue(o, out var cur) ? cur : (s.TypeOf(o.Cat), null);
                    if (hasType && t != a.Type) a = (t, null);
                    if (hasModel) a.Model = m.Trim();
                    map[o] = a;
                }
            }
            return map;
        }

        /// <param name="floors">출력할 층 (장면 층 번호). null 이면 전체</param>
        /// <param name="exclude">출력하지 않을 물체 (화면에서 하나씩 숨긴 것). null 이면 없음. 설정의 ExcludedNodes (제외한 트리 묶음) 도 따로 빠짐</param>
        /// 물체별 종류·모델은 설정의 Types (카테고리) + NodeTypes·NodeModels (트리 줄) 로 정함
        public static LayoutDocument Build(SceneModel model, string projectName, LayoutExportSettings s, DateTime savedAt, ICollection<int> floors = null,
                                           ICollection<SceneObject> exclude = null)
        {
            var assigned = NodeAssignments(model, s);
            string ModelName(SceneObject o, LayoutType t, double width = 0)
            {
                var m = assigned.TryGetValue(o, out var a) ? a.Model : null;
                if (t == LayoutType.Door) return s.DoorModelFor(width, string.IsNullOrWhiteSpace(m) ? null : m).Trim(); // 문은 폭별 모델 지정도 가능
                return (string.IsNullOrWhiteSpace(m) ? s.DefaultModel(t) ?? "" : m).Trim();
            }
            var doc = new LayoutDocument { Project = projectName, SaveDateTime = savedAt };
            var typeIds = new Dictionary<int, int>();
            int NextId(int type) { typeIds.TryGetValue(type, out int n); typeIds[type] = ++n; return n; }
            LayoutElement Add(LayoutElement e) { e.No = doc.Elements.Count; doc.Elements.Add(e); return e; }

            // 출력 대상 (출력에서 제외한 트리 묶음의 물체는 뺌)
            HashSet<SceneObject> excludedByNode = null;
            if (s.ExcludedNodes.Count > 0)
            {
                excludedByNode = new HashSet<SceneObject>();
                foreach (var (path, _, list) in ObjectGrouper.Paths(model))
                    if (s.ExcludedNodes.Contains(path)) excludedByNode.UnionWith(list);
            }
            var objs = model.Objects.Where(o => o.Cat != null && o.Kind != ObjKind.Label &&
                                                (floors == null || floors.Contains(o.Floor)) &&
                                                (exclude == null || !exclude.Contains(o)) &&
                                                (excludedByNode == null || !excludedByNode.Contains(o)) &&
                                                s.IsEnabled(o.Cat)).ToList();
            LayoutType T(SceneObject o) => assigned.TryGetValue(o, out var a) ? a.Type : s.TypeOf(o.Cat);

            // ---- FLOOR: 층 (아래층부터 1, 2, …) 과 그 층의 FLOOR 종류 물체 (바닥) 범위 ----
            //  나눠 출력: 출력 물체가 있는 층 모두. 예전 형식 (91): 바닥이 있는 층만
            var floorObjs = objs.Where(o => T(o) == LayoutType.Floor).ToLookup(o => o.Floor);
            var levels = (s.SplitFloor ? objs.Select(o => o.Floor) : floorObjs.Select(g => g.Key)).Distinct().OrderBy(f => f).ToList();
            var floorInfos = new List<FloorInfo>();
            foreach (var fl in levels)
            {
                var f = new FloorInfo { SceneFloor = fl, Rect = Bounds2.Empty };
                foreach (var o in floorObjs[fl])
                {
                    var b = BoundsOf(o);
                    if (!b.Valid) continue;
                    f.Cat = f.Cat ?? o.Cat;
                    f.Rect.Add(b);
                    // 같은 사각형은 1번만
                    if (!f.Parts.Any(x => Math.Abs(x.MinX - b.MinX) < 1e-3 && Math.Abs(x.MinY - b.MinY) < 1e-3 && Math.Abs(x.MaxX - b.MaxX) < 1e-3 && Math.Abs(x.MaxY - b.MaxY) < 1e-3))
                        f.Parts.Add(b);
                }
                if (s.SplitFloor || f.Rect.Valid) floorInfos.Add(f);
            }
            for (int i = 0; i < floorInfos.Count; i++) floorInfos[i].Number = i + 1;
            var floorByScene = floorInfos.ToDictionary(f => f.SceneFloor);
            int FloorNo(SceneObject o) => floorByScene.TryGetValue(o.Floor, out var f) ? f.Number : 0;
            // 전체 범위 (93 / 92): 모든 층의 출력 물체 전체를 합친 사각형 (바닥 밖의 도로·경계선 등도 포함). 나눠 출력하면 모든 요소의 원점 = 그 중심
            var overall = Bounds2.Empty;
            foreach (var f in floorInfos) if (f.Rect.Valid) overall.Add(f.Rect);
            if (s.SplitFloor) foreach (var o in objs) { var b = BoundsOf(o); if (b.Valid) overall.Add(b); }
            Vec2 FloorCenter(int no) => s.SplitFloor ? (overall.Valid ? overall.Center : new Vec2(0, 0))
                                                     : no > 0 ? floorInfos[no - 1].Rect.Center : new Vec2(0, 0);
            // Draft.json 용: 원점 + 자를 범위 (FLOOR 93 / 92 = 전체 범위, 91 형식이면 그 층 바닥)
            foreach (var f in floorInfos) doc.FloorOrigins.Add((f.Number, f.SceneFloor, FloorCenter(f.Number), s.SplitFloor ? overall : f.Rect));
            LayoutColor FloorCol(FloorInfo f) => s.UseDisplayColor && f.Cat != null ? HexColor(f.Cat.Color) : s.FloorColor;

            // [0] 헤더 (Mx/My = 바닥 크기: 나눠 출력하면 전체 범위, 아니면 가장 큰 층)
            Add(new LayoutElement
            {
                Type = 0, Id = 0, Name = projectName, Floor = floorInfos.Count,
                Mx = floorInfos.Count == 0 ? 0 : s.SplitFloor ? overall.Width : floorInfos.Max(f => f.Rect.Width),
                My = floorInfos.Count == 0 ? 0 : s.SplitFloor ? overall.Height : floorInfos.Max(f => f.Rect.Height),
            });

            // pz: 층 높이 (91 / 92 / 93). 94 는 그 층 93 에 대한 상대 좌표라 0 (93 이 전체에 1개면 층 높이)
            void FloorElement(int type, FloorInfo f, Bounds2 r, string name, double pz)
            {
                var c = FloorCenter(f.Number);
                var col = FloorCol(f);
                Add(new LayoutElement
                {
                    Type = type, Id = NextId(type), Group = 4, Name = name, Floor = f.Number,
                    Px = r.Center.X - c.X, Py = r.Center.Y - c.Y, Pz = pz, Qx = r.Width, Qy = r.Height,
                    Cr = col.R, Cg = col.G, Cb = col.B,
                });
            }
            string FlrName(FloorInfo f) => $"FLR_{f.Number:00}";
            const double Floor93Dz = -0.05; // Type 93 은 층 높이보다 0.05 m 아래
            double LevelZ(FloorInfo f) => (f.Number - 1) * s.FloorHeight;

            if (!s.SplitFloor)
            {
                // 예전 형식: 층마다 Type 91 1개 (그 층 바닥의 외접 사각형, 각 층 중심 기준)
                foreach (var f in floorInfos) FloorElement(91, f, f.Rect, FlrName(f), LevelZ(f));
            }
            else if (floorInfos.Count > 0)
            {
                var withFloor = floorInfos.Where(f => f.Parts.Count > 0).ToList();
                // Type 93: 전체 범위 (바닥이 있는 층마다 같은 크기·같은 중심, 또는 전체에 1개)
                //  Pz = 층 높이 - 0.05 (1층 = -0.05)
                if (s.OverallPerFloor) foreach (var f in withFloor) FloorElement(93, f, overall, FlrName(f), LevelZ(f) + Floor93Dz);
                else if (withFloor.Count > 0) FloorElement(93, withFloor[0], overall, "FLR_ALL", Floor93Dz);
                // 바닥이 하나도 없는 층: Type 92 (설정으로 91), 크기는 전체 범위
                foreach (var f in floorInfos.Where(f => f.Parts.Count == 0)) FloorElement(s.NoFloorType, f, overall, FlrName(f), LevelZ(f));
                // Type 94: 실제로 바닥이 있는 부분 (바닥 물체마다 외접 사각형). 93 에 대한 상대 좌표 (Pz = 0)
                foreach (var f in withFloor)
                    foreach (var r in f.Parts.OrderBy(b => Math.Round(b.MinY, 3)).ThenBy(b => b.MinX))
                        FloorElement(94, f, r, FlrName(f), s.OverallPerFloor ? 0 : LevelZ(f));
            }

            // ---- WALL: (층, 색) 별로 닫힌 외곽 → 연결된 중심선 순 ----
            //  표시 색 사용 시 카테고리 (벽 / 자동 추정 벽 / 창 …) 마다 따로 연결
            //  겹침 정리 사용 시: 벽 양쪽 선·외곽선·중복 선을 중심선 1개로 (카테고리가 달라도 합침, 색은 긴 쪽)
            var wallGroups = new List<(int no, LayoutColor col)>();
            var closedBy = new Dictionary<(int, LayoutColor), List<List<Vec2>>>();
            var linesBy = new Dictionary<(int, LayoutColor), List<(Vec2, Vec2)>>();
            var optBy = new Dictionary<int, List<(Vec2 a, Vec2 b, int group)>>(); // 층 → 정리 대상 선분
            int KeyIndex((int, LayoutColor) key)
            {
                if (!closedBy.ContainsKey(key))
                {
                    wallGroups.Add(key);
                    closedBy[key] = new List<List<Vec2>>();
                    linesBy[key] = new List<(Vec2, Vec2)>();
                }
                return wallGroups.IndexOf(key);
            }
            foreach (var o in objs.Where(o => T(o) == LayoutType.Wall))
            {
                var key = (FloorNo(o), s.UseDisplayColor ? HexColor(o.Cat.Color) : s.WallColor);
                int gi = KeyIndex(key);
                if (s.OptimizeWalls && IsLinear(o.Cat))
                {
                    if (!optBy.TryGetValue(key.Item1, out var ol)) optBy[key.Item1] = ol = new List<(Vec2 a, Vec2 b, int group)>();
                    foreach (var (a, b) in WallSegments(o)) ol.Add((a, b, gi));
                    continue;
                }
                WallGeometry(o, out var closed, out var line);
                if (closed != null) closedBy[key].Add(closed);
                else if (line.HasValue) linesBy[key].Add(line.Value);
            }
            foreach (var kv in optBy)
                foreach (var (a, b, g) in WallLayout.Optimize(kv.Value, s.WallMergeDistance))
                    linesBy[wallGroups[g]].Add((a, b));
            foreach (var key in wallGroups)
            {
                int no = key.no;
                var wc = key.col;
                var c = FloorCenter(no);
                foreach (var path in closedBy[key].Concat(WallLayout.MergeConnected(linesBy[key])))
                {
                    var rel = path.Select(p => p - c).ToList();
                    var e = Add(new LayoutElement
                    {
                        Type = 43, Id = NextId(43), Group = 2, Name = "WALL", Floor = no,
                        Px = rel[0].X, Py = rel[0].Y, Qx = rel[1].X, Qy = rel[1].Y,
                        Pz = ThinLift(s.WallHeight), Mx = s.WallThickness, My = s.WallHeight, Mz = 0,
                        Cr = wc.R, Cg = wc.G, Cb = wc.B,
                    });
                    SetExtraPoints(e, rel);
                }
            }

            // ---- BORDER (Type 42): WALL 과 같은 방법. (층, 표시 색) 별로 닫힌 외곽 → 연결된 선 순 ----
            //  겹침 정리 사용 시: 선 모양 경계는 WALL 과 같이 정리 (겹친 선 → 1개, 접합부 맞춤) 후 연결. 벽과는 섞지 않음
            var borderGroups = new List<(int no, LayoutColor col)>();
            var borderClosed = new Dictionary<(int, LayoutColor), List<List<Vec2>>>();
            var borderLines = new Dictionary<(int, LayoutColor), List<(Vec2, Vec2)>>();
            var borderOpt = new Dictionary<int, List<(Vec2 a, Vec2 b, int group)>>(); // 층 → 정리 대상 선분
            foreach (var o in objs.Where(o => T(o) == LayoutType.Border))
            {
                var key = (FloorNo(o), HexColor(o.Cat.Color));
                if (!borderClosed.ContainsKey(key))
                {
                    borderGroups.Add(key);
                    borderClosed[key] = new List<List<Vec2>>();
                    borderLines[key] = new List<(Vec2, Vec2)>();
                }
                if (s.OptimizeWalls && IsLinear(o.Cat))
                {
                    if (!borderOpt.TryGetValue(key.Item1, out var ol)) borderOpt[key.Item1] = ol = new List<(Vec2 a, Vec2 b, int group)>();
                    foreach (var (a, b) in WallSegments(o)) ol.Add((a, b, borderGroups.IndexOf(key)));
                    continue;
                }
                WallGeometry(o, out var closed, out var line);
                if (closed != null) borderClosed[key].Add(closed);
                else if (line.HasValue) borderLines[key].Add(line.Value);
            }
            foreach (var kv in borderOpt)
                foreach (var (a, b, g) in WallLayout.Optimize(kv.Value, s.WallMergeDistance))
                    borderLines[borderGroups[g]].Add((a, b));
            foreach (var key in borderGroups)
            {
                var c = FloorCenter(key.no);
                foreach (var path in borderClosed[key].Concat(WallLayout.MergeConnected(borderLines[key])))
                {
                    var rel = path.Select(p => p - c).ToList();
                    var e = Add(new LayoutElement
                    {
                        Type = 42, Id = NextId(42), Group = 2, Name = "BORDER", Floor = key.no,
                        Px = rel[0].X, Py = rel[0].Y, Qx = rel[1].X, Qy = rel[1].Y,
                        Pz = ThinLift(BorderHeight), Mx = BorderThickness, My = BorderHeight, Mz = 0,
                        Cr = key.col.R, Cg = key.col.G, Cb = key.col.B,
                        Ix = 0, Ox = null, Oy = null,
                    });
                    SetExtraPoints(e, rel);
                }
            }

            // ---- ROAD (Type 44): 도로 → 중심선 + 폭 (Ox). 띠·면 = 방향 있는 외접 사각형의 긴 축과 짧은 변 (도면의 폭),
            //      선 (폭 0.6 m 이하) 은 설정의 RoadWidth (기본 3). 1 m 보다 짧은 선 조각 (점선 등) 은 뺌. (층, 폭) 별로 이어진 중심선은 하나로
            var roadGroups = new List<(int no, double width)>();
            var roadLines = new Dictionary<(int, double), List<(Vec2, Vec2)>>();
            foreach (var o in objs.Where(o => T(o) == LayoutType.Road))
            {
                if (o.Path != null && o.Path.Count >= 2) // 중심선을 아는 도로 (두 줄 고리 조각): 그 선과 폭 그대로
                {
                    var pk = (FloorNo(o), Math.Round(o.PathWidth, 3));
                    if (!roadLines.TryGetValue(pk, out var pl)) { roadGroups.Add(pk); roadLines[pk] = pl = new List<(Vec2, Vec2)>(); }
                    for (int k = 0; k + 1 < o.Path.Count; k++) if ((o.Path[k + 1] - o.Path[k]).Length > 1e-6) pl.Add((o.Path[k], o.Path[k + 1]));
                    continue;
                }
                var r = OrientedOf(o);
                if (r.Width <= 0 && r.Depth <= 0) continue;
                if (r.Depth > r.Width) r = new OrientedRect { Center = r.Center, Width = r.Depth, Depth = r.Width, Rotation = r.Rotation + Math.PI / 2 };
                bool line = r.Depth <= ThinWallMax;
                if (line && r.Width < RoadMinLength) continue;
                var key = (FloorNo(o), Math.Round(line ? s.RoadWidth : r.Depth, 3));
                if (!roadLines.TryGetValue(key, out var list)) { roadGroups.Add(key); roadLines[key] = list = new List<(Vec2, Vec2)>(); }
                list.Add(CenterLine(r));
            }
            //  겹침 정리 사용 시: 중심선을 WALL 과 같이 정리 (겹친 선 → 1개, 접합부 맞춤) 후 연결. (층, 폭) 묶음은 섞지 않음
            if (s.OptimizeWalls)
                foreach (var no in roadGroups.Select(k => k.no).Distinct().ToList())
                {
                    var segs = new List<(Vec2 a, Vec2 b, int group)>();
                    for (int gi = 0; gi < roadGroups.Count; gi++)
                        if (roadGroups[gi].no == no) { foreach (var (a, b) in roadLines[roadGroups[gi]]) segs.Add((a, b, gi)); roadLines[roadGroups[gi]].Clear(); }
                    foreach (var (a, b, g) in WallLayout.Optimize(segs, s.WallMergeDistance))
                        roadLines[roadGroups[g]].Add((a, b));
                }
            foreach (var key in roadGroups)
            {
                var c = FloorCenter(key.no);
                foreach (var path in WallLayout.MergeConnected(roadLines[key]))
                {
                    var rel = path.Select(p => p - c).ToList();
                    var e = Add(new LayoutElement
                    {
                        Type = 44, Id = NextId(44), Group = 2, Name = "ROAD", Floor = key.no,
                        Px = rel[0].X, Py = rel[0].Y, Pz = ThinLift(RoadHeight), Qx = rel[1].X, Qy = rel[1].Y,
                        Mx = RoadMx, My = RoadHeight, Mz = 0,
                        Cr = 0.78, Cg = 0.78, Cb = 0,
                        Ix = 0, Iy = 1, Ox = key.width, Oy = RoadThickness,
                        Wx = 0.16, Wy = 0.03, Wz = 0.03,
                    });
                    SetExtraPoints(e, rel);
                }
            }

            // ---- MACHINE·RACK·TRUCK: 외접 사각형 중심 / 크기 (평면만 늘리고 높이는 모델 그대로 Qz = 1) ----
            //  가로·세로가 다른 모델 (설비 기본 모델 2.8 × 3.12·차량·랙 등) 은 방향 있는 사각형으로: 모델의 긴 변을 물체의 긴 변에 맞춰 회전
            //  MACHINE 기본 모델 (M/01/5AM_0) 만 따로: 모델의 긴 변 = 로컬 X 로 보고, 도면에서 가로로 긴 설비 = Rz 180, 세로로 긴 설비 = Rz -90
            foreach (var o in objs.Where(o => T(o) == LayoutType.Machine || T(o) == LayoutType.Rack || T(o) == LayoutType.Truck))
            {
                int no = FloorNo(o);
                var mt = T(o);
                string name = ModelName(o, mt);
                var ms = s.ModelSize(name, mt);
                if (Math.Abs(ms[0] - ms[1]) > 1e-9)
                {
                    var r = OrientedOf(o);
                    if (r.Width <= 0 || r.Depth <= 0) continue;
                    double w = r.Width, d = r.Depth, rot = r.Rotation;
                    var rp = r.Center - FloorCenter(no);
                    if (mt == LayoutType.Machine && name == s.MachineModel.Trim())
                    {
                        // 긴 변 = 로컬 X. Q 는 모델 크기를 설정 순서대로 나눔 (Qx = 긴 변 / X 2.8, Qy = 짧은 변 / Y 3.12)
                        // 높이는 Qx·Qy 중 작은 배율에 맞춤 (Qz = 그 배율, 0.5 ~ 2. Mz = 모델 높이 × Qz)
                        if (d > w) { (w, d) = (d, w); rot += Math.PI / 2; }
                        double qx = w / ms[0], qy = d / ms[1], qz = Math.Max(MachineMinQz, Math.Min(Math.Min(qx, qy), MachineMaxQz));
                        Add(new LayoutElement
                        {
                            Type = 22, Id = NextId(22), Name = name, Floor = no,
                            Px = rp.X, Py = rp.Y, Qx = qx, Qy = qy, Qz = qz,
                            Mx = w, My = d, Mz = ms[2] * qz, Rz = MachineRz(rot),
                        });
                        continue;
                    }
                    if ((w > d) != (ms[0] > ms[1])) { (w, d) = (d, w); rot += Math.PI / 2; } // 로컬 X 를 다른 변으로
                    double gx = w / ms[0], gy = d / ms[1];
                    // TRUCK·차량 모델 (WINCAR) 은 높이를 작은 쪽 배율에 맞춤 (5AM_0 과 같이 Qz 0.5 ~ 2, Mz = 모델 높이 × Qz). 그 밖은 Qz 1, Mz 0
                    bool scaleH = mt == LayoutType.Truck || name == VehicleModel;
                    double gz = scaleH ? Math.Max(MachineMinQz, Math.Min(Math.Min(gx, gy), MachineMaxQz)) : 1;
                    Add(new LayoutElement
                    {
                        Type = 22, Id = NextId(22), Name = name, Floor = no,
                        Px = rp.X, Py = rp.Y, Qx = gx, Qy = gy, Qz = gz,
                        Mx = w, My = d, Mz = scaleH ? ms[2] * gz : 0, Rz = Degrees(rot),
                    });
                    continue;
                }
                var b = BoundsOf(o);
                if (!b.Valid) continue;
                var p = b.Center - FloorCenter(no);
                Add(new LayoutElement
                {
                    Type = 22, Id = NextId(22), Name = name, Floor = no,
                    Px = p.X, Py = p.Y, Qx = b.Width / ms[0], Qy = b.Height / ms[1], Qz = 1,
                    Mx = b.Width, My = b.Height, Mz = 0, Rz = 180,
                });
            }

            // ---- BOX·PILLAR·TREE: 벽이 아닌 물체. 모델을 방향 있는 사각형 + 높이로 늘림 (도면 순서대로 섞어서) ----
            //  Q = 실제 크기 / 모델 크기, M = 실제 크기 (m), Rz = 회전 (도). BOX = 상자 모델, PILLAR = 기둥 모델
            //  TREE 는 모델 모양을 지키도록 가로·세로·높이를 같은 배율로 (배율 = 도면의 지름 / 모델 지름, 높이 = 모델 높이 × 배율)
            //  평면이 정사각형인 모델은 회전을 -45 ~ 45 도로 접음 (90 도 돌린 것 = 가로·세로를 바꾼 Rz 0).
            //  층·안 확인 화면에서 회전한 도면도 회전한 결과를 각도 0 으로 보고, 곧은 물체는 Rz 0 (Mx = X 방향)
            foreach (var o in objs.Where(o => { var t = T(o); return t == LayoutType.Box || t == LayoutType.Pillar || t == LayoutType.Tree; }))
            {
                var r = OrientedOf(o);
                if (r.Width <= 0 || r.Depth <= 0) continue;
                var type = T(o);
                int no = FloorNo(o);
                var p = r.Center - FloorCenter(no);
                double h = Math.Max(o.Height, 0.01); // 바닥 면 등 높이 0 은 최소 두께
                string name = ModelName(o, type);
                var ms = s.ModelSize(name, type);
                if (Math.Abs(ms[0] - ms[1]) < 1e-9) r = FoldQuarter(r);
                // 색: BOX 만 3D 화면의 표시 색. Type 22 의 다른 종류 (PILLAR·TREE 등) 는 0 (모델 자체 색)
                var col = type == LayoutType.Box ? HexColor(o.Cat.Color) : new LayoutColor(0, 0, 0);
                double qx = r.Width / ms[0], qy = r.Depth / ms[1], qz = h / ms[2];
                if (type == LayoutType.Tree)
                {
                    qx = qy = qz = (qx + qy) / 2;
                    h = ms[2] * qz;
                }
                Add(new LayoutElement
                {
                    Type = 22, Id = NextId(22), Name = name, Floor = no,
                    Px = p.X, Py = p.Y, Pz = Math.Max(0, o.Cat.Elevation) + ThinLift(h), // 0.1 m 미만은 0.1 m 위에
                    Qx = qx, Qy = qy, Qz = qz,
                    Mx = r.Width, My = r.Depth, Mz = h, Rz = Degrees(r.Rotation),
                    Cr = col.R, Cg = col.G, Cb = col.B,
                });
            }

            // ---- CONVEYOR: 층별 영역 → 중심선 경로. 층의 첫 경로 앞에 Type 82 ----
            foreach (var g in objs.Where(o => T(o) == LayoutType.Conveyor).GroupBy(FloorNo))
            {
                int no = g.Key;
                var c = FloorCenter(no);
                var regions = g.Select(BoundsOf).Where(b => b.Valid).ToList();
                var paths = ConveyorLayout.FilterShort(ConveyorLayout.MergeNearby(ConveyorLayout.BuildPaths(regions)));
                for (int i = 0; i < paths.Count; i++)
                {
                    var rel = paths[i].Points.Select(p => p - c).ToList();
                    double mx = Math.Min(paths[i].Width, 1);
                    var q = rel.Count > 1 ? rel[1] : new Vec2(0, 0);
                    if (no > 0 && i == 0)
                    {
                        Add(new LayoutElement
                        {
                            Type = 82, Id = NextId(82), Layer = 1, Name = "CONVEYOR", Floor = no,
                            Qx = q.X, Qy = q.Y, Mx = null, My = null, Mz = null,
                            Rx = mx, Ry = 1, Rz = 1, Ix = 0.2, Ox = 1, Oy = 1, Oz = 0,
                            Cr = 0, Cg = 0.5, Cb = 0, Wx = 0.67, Wy = 0.68, Wz = 0.66,
                        });
                    }
                    var e = Add(new LayoutElement
                    {
                        Type = 12, Id = NextId(12), Layer = 1, Name = "CONVEYOR", Floor = no,
                        Px = rel[0].X, Py = rel[0].Y, Qx = q.X, Qy = q.Y,
                        Mx = mx, My = 1, Mz = 1, Ix = 0.2, Ox = 1, Oy = 1,
                        Cr = 0, Cg = 0.5, Cb = 0, Wx = 0.67, Wy = 0.68, Wz = 0.66,
                    });
                    SetExtraPoints(e, rel);
                }
            }

            // ---- DOOR: 문 모델 (폭별: 1.5 m 이하 ACC700000, 3 m 이하 ACC700100, 그 이상 ACC800300) ----
            //  위치 = 문 중심, Rz = 문 방향 (벽 사이·벽 안의 문은 인식 때 벽에 맞춤), 폭 = 도면 (Qx = 폭 / 모델 폭), 두께는 모델 그대로 (Qy = 1)
            //  높이: 도면 (블록 3D 높이·문자) 에 있으면 그 높이 (Qz = 높이 / 모델 높이), 없으면 (규칙의 기본 높이) 모델 그대로 (Qz = 1)
            foreach (var o in objs.Where(o => T(o) == LayoutType.Door))
            {
                var r = OrientedOf(o);
                if (r.Width <= 0 || r.Depth <= 0) continue;
                int no = FloorNo(o);
                double w = r.Width, rot = r.Rotation;
                if (r.Depth > w) { w = r.Depth; rot += Math.PI / 2; } // 로컬 X = 문 폭 (긴 변)
                string name = ModelName(o, LayoutType.Door, w);
                var ms = s.ModelSize(name, LayoutType.Door);
                bool drawnHeight = o.Height > 0 && (o.Cat == null || Math.Abs(o.Height - o.Cat.Height) > 1e-6);
                double h = drawnHeight ? o.Height : ms[2];
                var p = r.Center - FloorCenter(no);
                Add(new LayoutElement
                {
                    Type = 22, Id = NextId(22), Group = 3, Name = name, Floor = no,
                    Px = p.X, Py = p.Y, Qx = w / ms[0], Qy = 1, Qz = h / ms[2],
                    Mx = w, My = ms[1], Mz = h, Rz = Degrees(rot),
                });
            }

            // ---- WORKER: 작업자 모델을 사람 크기 그대로 (Q = 1). 위치 = 중심, Rz = 방향 (도, 모델 정면 = +Y 라서 표시 방향 + 180), M = 표시 상자 크기 ----
            //  1 m 안에 MACHINE 이 있으면 가장 가까운 MACHINE 쪽을 봄 (WorkerFacing, 표시와 같게 숨긴·제외한 MACHINE 도 봄)
            var facing = WorkerFacing.Compute(objs.Where(o => T(o) == LayoutType.Worker),
                                              model.Objects.Where(o => o.Cat != null && o.Kind != ObjKind.Label && T(o) == LayoutType.Machine));
            foreach (var o in objs.Where(o => T(o) == LayoutType.Worker))
            {
                var r = facing.TryGetValue(o, out double fa) ? WorkerFacing.Rect(o, fa) : OrientedOf(o);
                if (r.Width <= 0 || r.Depth <= 0) continue;
                int no = FloorNo(o);
                var p = r.Center - FloorCenter(no);
                Add(new LayoutElement
                {
                    Type = 22, Id = NextId(22), Name = ModelName(o, LayoutType.Worker), Floor = no,
                    Px = p.X, Py = p.Y, Pz = Math.Max(0, o.Cat.Elevation) + ThinLift(Math.Max(o.Height, 0.01)), Qx = 1, Qy = 1, Qz = 1,
                    Mx = r.Width, My = r.Depth, Mz = Math.Max(o.Height, 0.01), Rz = Heading(r.Rotation + Math.PI), // 모델의 정면 (Rz 0) = 도면 위쪽 (+Y), 표시의 정면 = 로컬 -Y → 180도
                });
            }

            return doc;
        }

        /// <summary>세 번째 이후 점 → Oz(개수) / Points("x,y,0,0,…")</summary>
        static void SetExtraPoints(LayoutElement e, List<Vec2> pts)
        {
            if (pts.Count <= 2) { e.Oz = 0; e.Points = null; return; }
            e.Oz = pts.Count - 2;
            e.Points = string.Join(",", pts.Skip(2).Select(p => $"{LayoutJson.Num(p.X)},{LayoutJson.Num(p.Y)},0,0"));
        }

        static Bounds2 BoundsOf(SceneObject o) => o.Poly != null ? Bounds2.Of(o.Poly) : o.Rect.Bounds;

        /// <summary>"#RRGGBB" → RGB (0~1). 읽을 수 없으면 회색</summary>
        public static LayoutColor HexColor(string hex)
        {
            var h = (hex ?? "").Trim().TrimStart('#');
            if (h.Length == 8) h = h.Substring(2); // #AARRGGBB
            if (h.Length == 6 && int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v))
                return new LayoutColor(((v >> 16) & 255) / 255.0, ((v >> 8) & 255) / 255.0, (v & 255) / 255.0);
            return new LayoutColor(0.5, 0.5, 0.5);
        }

        /// <summary>물체의 방향 있는 사각형 (다각형은 최소 면적 외접 사각형)</summary>
        static OrientedRect OrientedOf(SceneObject o)
        {
            if (o.Poly == null) return o.Rect;
            var r = MinAreaRect(o.Poly);
            // 축 정렬 사각형과 거의 같으면 회전 없이 (기둥 등이 비스듬해지지 않도록)
            var b = Bounds2.Of(o.Poly);
            if (b.Area <= r.Width * r.Depth * 1.05) return new OrientedRect { Center = b.Center, Width = b.Width, Depth = b.Height };
            return r;
        }

        const double MachineMinQz = 0.5, MachineMaxQz = 2; // MACHINE 기본 모델·차량 모델 높이 배율의 최소·최대값
        const string VehicleModel = "A/05/WINCAR_01_0";   // 차량 모델 (높이도 배율에 맞춤)

        /// <summary>
        /// MACHINE 기본 모델의 Rz: 긴 변의 도면 각도 (라디안, 반시계) → 가로로 긴 설비 = 180, 세로로 긴 설비 = -90.
        /// 비스듬한 설비는 가로·세로 중 가까운 쪽 기준으로 각도만큼 돌림 (45 도에서 바뀜)
        /// </summary>
        static double MachineRz(double rot)
        {
            double a = Math.Round(rot * 180 / Math.PI, 6); // 계산 오차 정리
            a = ((a + 135) % 180 + 180) % 180 - 135;     // 긴 변 각도를 [-135, 45) 로 (세로 = -90, 가로 = 0)
            return Fold180(180 - a);                     // Type 22 Rz 는 도면 각도의 반대 방향
        }

        /// <summary>방향 없는 사각형의 회전을 (-45, 45] 도로 접음. 90 도 단위로 돌린 만큼 가로·세로를 바꿈 (모양은 그대로)</summary>
        static OrientedRect FoldQuarter(OrientedRect r)
        {
            double a = Math.Round(r.Rotation * 180 / Math.PI, 6); // 계산 오차 정리
            int k = (int)Math.Round(a / 90);
            a -= 90 * k;
            if (a <= -45) { a += 90; k--; }
            bool swap = (k % 2 + 2) % 2 == 1;
            return new OrientedRect
            {
                Center = r.Center,
                Width = swap ? r.Depth : r.Width,
                Depth = swap ? r.Width : r.Depth,
                Rotation = a * Math.PI / 180,
            };
        }

        /// <summary>도 → (-180 ~ 180]</summary>
        static double Fold180(double d)
        {
            d %= 360;
            if (d > 180) d -= 360;
            if (d <= -180) d += 360;
            return d == 0 ? 0 : d; // -0 → 0
        }

        /// <summary>라디안 → 도 (-180 ~ 180, 앞뒤가 있는 물체 = 작업자)</summary>
        static double Heading(double rad)
        {
            double d = -rad * 180 / Math.PI % 360; // Type 22 Rz 는 도면 각도 (반시계) 의 반대 방향
            if (d > 180) d -= 360;
            if (d <= -180) d += 360;
            return d == 0 ? 0 : d; // -0 → 0
        }

        /// <summary>라디안 → 도 (-90 ~ 90 으로 정규화, 상자는 180도 대칭)</summary>
        static double Degrees(double rad)
        {
            double d = Math.Round(-rad * 180 / Math.PI, 6); // Type 22 Rz 는 도면 각도 (반시계) 의 반대 방향. 계산 오차 (-89.9999999 등) 정리
            d %= 180;
            if (d > 90) d -= 180;
            if (d <= -90) d += 180;
            return d == 0 ? 0 : d; // -0 → 0
        }

        /// <summary>
        /// 벽으로 출력할 형태 결정
        ///  - 벽/울타리/띠 같은 얇은 것 → 중심선 1개 (다른 벽과 끝점 연결)
        ///  - 설비 등 면적이 있는 것 → 닫힌 외곽선
        /// </summary>
        static void WallGeometry(SceneObject o, out List<Vec2> closed, out (Vec2, Vec2)? line)
        {
            closed = null; line = null;
            var mode = o.Cat.Mode;
            bool linear = mode == BuildMode.Wall || mode == BuildMode.Fence || mode == BuildMode.Flat || mode == BuildMode.Window;
            if (o.Poly != null)
            {
                var r = MinAreaRect(o.Poly);
                double area = Math.Abs(PolygonUtil.SignedArea(o.Poly));
                if (linear && r.Depth <= ThinWallMax && area >= r.Width * r.Depth * 0.8) { line = CenterLine(r); return; }
                closed = WallLayout.ClosedPath(o.Poly);
                if (closed == null) line = CenterLine(r);
                return;
            }
            var rect = o.Rect;
            if (rect.Depth > rect.Width) rect = new OrientedRect { Center = rect.Center, Width = rect.Depth, Depth = rect.Width, Rotation = rect.Rotation + Math.PI / 2 };
            if (linear && o.Kind == ObjKind.Box && rect.Depth <= ThinWallMax) { line = CenterLine(rect); return; }
            closed = WallLayout.ClosedPath(rect.Corners());
            if (closed == null) line = CenterLine(rect);
        }

        /// <summary>벽처럼 얇은 선형 카테고리 (벽 / 울타리 / 띠 / 창)</summary>
        static bool IsLinear(Category c) => c.Mode == BuildMode.Wall || c.Mode == BuildMode.Fence || c.Mode == BuildMode.Flat || c.Mode == BuildMode.Window;

        /// <summary>
        /// 겹침 정리용 선분: 얇은 상자/사각형 = 중심선, 그 밖의 다각형 = 모든 변 (마주보는 변은 정리 단계에서 중심선으로 합쳐짐)
        /// </summary>
        static IEnumerable<(Vec2, Vec2)> WallSegments(SceneObject o)
        {
            if (o.Poly != null)
            {
                var r = MinAreaRect(o.Poly);
                double area = Math.Abs(PolygonUtil.SignedArea(o.Poly));
                if (r.Depth <= ThinWallMax && area >= r.Width * r.Depth * 0.8) { yield return CenterLine(r); yield break; }
                int n = o.Poly.Count;
                for (int i = 0; i < n; i++) yield return (o.Poly[i], o.Poly[(i + 1) % n]);
                yield break;
            }
            var rect = o.Rect;
            if (rect.Depth > rect.Width) rect = new OrientedRect { Center = rect.Center, Width = rect.Depth, Depth = rect.Width, Rotation = rect.Rotation + Math.PI / 2 };
            if (rect.Depth <= ThinWallMax) { yield return CenterLine(rect); yield break; }
            var cs = rect.Corners();
            for (int i = 0; i < 4; i++) yield return (cs[i], cs[(i + 1) % 4]);
        }

        /// <summary>긴 변 방향 중심선 (Width ≥ Depth 인 사각형)</summary>
        static (Vec2, Vec2) CenterLine(OrientedRect r)
        {
            var ux = new Vec2(Math.Cos(r.Rotation), Math.Sin(r.Rotation)) * (r.Width * 0.5);
            return (r.Center - ux, r.Center + ux);
        }

        /// <summary>최소 면적 외접 사각형 (Width ≥ Depth)</summary>
        public static OrientedRect MinAreaRect(IList<Vec2> pts) => PolygonUtil.MinAreaRect(pts);
    }

    /// <summary>Layout JSON 문자열 출력 (JSON.stringify(…, 2) 와 같은 모양, 숫자는 소수 3자리)</summary>
    public static class LayoutJson
    {
        /// <summary>소수 3자리 반올림 숫자 (JavaScript Number(v.toFixed(3)) 와 같은 표기)</summary>
        public static string Num(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "0";
            double r = Math.Round(v, 3, MidpointRounding.AwayFromZero);
            if (r == 0) return "0"; // -0 방지
            return r.ToString("0.###", CultureInfo.InvariantCulture);
        }

        public static string Quote(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char ch in s ?? "")
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        /// <param name="oneLine">true 면 요소 1개를 1행으로 출력</param>
        public static string Serialize(LayoutDocument doc, bool oneLine = true)
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"Project\": {Quote(doc.Project)},\n");
            sb.Append($"  \"LayoutEditorVersion\": {Quote(doc.LayoutEditorVersion)},\n");
            sb.Append($"  \"JsonVersion\": {doc.JsonVersion},\n");
            sb.Append($"  \"SaveDateTime\": {Quote(doc.SaveDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture))},\n");
            if (doc.Elements.Count == 0) sb.Append("  \"e\": []\n");
            else
            {
                sb.Append("  \"e\": [\n");
                for (int i = 0; i < doc.Elements.Count; i++)
                {
                    WriteElement(sb, doc.Elements[i], oneLine);
                    sb.Append(i + 1 < doc.Elements.Count ? ",\n" : "\n");
                }
                sb.Append("  ]\n");
            }
            sb.Append("}");
            return sb.ToString();
        }

        static void WriteElement(StringBuilder sb, LayoutElement e, bool oneLine)
        {
            var f = new List<string>();
            void N(string k, double v) => f.Add($"\"{k}\": {Num(v)}");
            void O(string k, double? v) { if (v.HasValue) N(k, v.Value); }
            f.Add($"\"No\": {e.No}");
            f.Add($"\"Type\": {e.Type}");
            f.Add($"\"Id\": {e.Id}");
            f.Add($"\"Name\": {Quote(e.Name)}");
            f.Add($"\"SubName\": {Quote(e.SubName)}");
            f.Add($"\"Floor\": {e.Floor}");
            f.Add($"\"Layer\": {e.Layer}");
            f.Add($"\"Group\": {e.Group}");
            N("Px", e.Px); N("Py", e.Py); N("Pz", e.Pz);
            N("Qx", e.Qx); N("Qy", e.Qy); N("Qz", e.Qz);
            O("Mx", e.Mx); O("My", e.My); O("Mz", e.Mz);
            N("Rz", e.Rz);
            N("Cr", e.Cr); N("Cg", e.Cg); N("Cb", e.Cb);
            N("Ix", e.Ix); N("Iy", e.Iy); N("Iz", e.Iz);
            O("Ox", e.Ox); O("Oy", e.Oy); N("Oz", e.Oz);
            O("Rx", e.Rx); O("Ry", e.Ry);
            O("Wx", e.Wx); O("Wy", e.Wy); O("Wz", e.Wz);
            if (e.Points != null) f.Add($"\"Points\": {Quote(e.Points)}");
            if (oneLine)
            {
                sb.Append("    {").Append(string.Join(", ", f)).Append("}");
                return;
            }
            sb.Append("    {\n      ");
            sb.Append(string.Join(",\n      ", f));
            sb.Append("\n    }");
        }

        /// <summary>기본 파일 이름: &lt;도면명&gt;_YYMMDDhhmmss_Layout.json</summary>
        public static string DefaultFileName(string drawingPath, DateTime t) =>
            $"{System.IO.Path.GetFileNameWithoutExtension(drawingPath)}_{t:yyMMddHHmmss}_Layout.json";
    }
}
