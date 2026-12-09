using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DxfScene.Core.Export
{
    /// <summary>
    /// Layout JSON 의 요소 종류.
    /// 새 종류(PILLAR, 크레인, 문자 …)는 여기에 추가하고 LayoutExporter 에 출력 처리를 추가한다.
    /// </summary>
    public enum LayoutType
    {
        None,      // 출력 안 함
        Floor,     // FLOOR: Type 93 (전체 범위) + 94 (바닥 부분), 바닥 없는 층은 92. 또는 Type 91 (SplitFloor = false)
        Wall,      // Type 43
        Door,      // Type 22 (문 모델)
        Conveyor,  // Type 12 (+ 층별 Type 82)
        Machine,   // Type 22 (장비 모델 M/01/5AM_0, 외접 사각형)
        Box,       // Type 22 (상자 모델 A/02/Frame_Box_0, 방향 있는 상자 + 높이) : 벽이 아닌 물체
        Rack,      // Type 22 (랙 모델 W/07/s_truck_0: 모델의 긴 변을 물체의 긴 변에 맞춤, 평면만 늘리고 높이는 모델 그대로 Qz = 1)
        Worker,    // Type 22 (작업자 모델, 사람 크기 그대로 Q = 1, 위치·방향만)
        Pillar,    // Type 22 (기둥 모델 A/02/Pillar_6_0, BOX 처럼 크기·높이에 맞춰 늘림)
        Tree,      // Type 22 (나무 모델 A/02/Tree1_0, 모양 그대로 같은 배율로 늘림)
        Border,    // Type 42 (경계선: WALL 처럼 점 목록, 두께 0.1 / 높이 0.02, Ox·Oy 없음)
        Road,      // Type 44 (도로: 중심선 점 목록, Ox = 도로 폭, Oy = 두께 0.1)
        Truck,     // Type 22 (차량 모델 A/05/WINCAR_01_0: 모델의 긴 변을 물체의 긴 변에 맞춤, 높이는 작은 쪽 배율 Qz 0.5 ~ 2)
    }

    public static class LayoutTypes
    {
        /// <summary>설정 화면에서 고를 수 있는 종류 (None 제외)</summary>
        public static readonly LayoutType[] Selectable = { LayoutType.Floor, LayoutType.Wall, LayoutType.Border, LayoutType.Road, LayoutType.Box, LayoutType.Door, LayoutType.Conveyor,
                                                            LayoutType.Machine, LayoutType.Rack, LayoutType.Truck, LayoutType.Pillar, LayoutType.Tree, LayoutType.Worker };

        /// <summary>모델 (Type 22 의 Name) 을 쓰는 종류</summary>
        public static bool UsesModel(LayoutType t) =>
            t == LayoutType.Machine || t == LayoutType.Rack || t == LayoutType.Truck || t == LayoutType.Box || t == LayoutType.Door || t == LayoutType.Worker || t == LayoutType.Pillar || t == LayoutType.Tree;

        public static string ToName(LayoutType t) => t.ToString().ToUpperInvariant();

        public static LayoutType Parse(string s, LayoutType def)
        {
            if (string.IsNullOrWhiteSpace(s)) return def;
            s = s.Trim().ToUpperInvariant();
            if (s == "CONVEYER") return LayoutType.Conveyor; // 철자 차이 허용
            if (s == "PILLER") return LayoutType.Pillar;
            foreach (LayoutType t in Enum.GetValues(typeof(LayoutType)))
                if (ToName(t) == s) return t;
            return def;
        }
    }

    /// <summary>출력 모델 (Type 22 의 Name) 과 원래 크기 (m). Q = 물체 크기 / 원래 크기</summary>
    public sealed class LayoutModelDef
    {
        public string Name;
        public double X = 1, Y = 1, Z = 1;   // X, Y (평면), Z (높이)
    }

    /// <summary>RGB (0~1)</summary>
    public struct LayoutColor
    {
        public double R, G, B;
        public LayoutColor(double r, double g, double b) { R = r; G = g; B = b; }
    }

    /// <summary>
    /// Layout JSON 출력 설정. 기본값은 Dxf2Json 과 같다.
    /// 적용 순서: 코드 기본값 → DxfRules.json 의 "layoutExport" → 사용자 설정 파일
    /// </summary>
    public class LayoutExportSettings
    {
        public double FloorHeight = 8.0;       // FLOOR Pz = (층 번호 - 1) × 높이
        public double WallHeight = 3.0;        // Type 43 My
        public double WallThickness = 0.1;     // Type 43 Mx
        public LayoutColor FloorColor = new LayoutColor(0.71, 0.81, 0.48);
        public LayoutColor WallColor = new LayoutColor(0.91, 0.51, 0.10);
        public string MachineModel = "M/01/5AM_0";
        // 문 모델: "폭: 모델" 을 쉼표로 나열 → 문 폭이 그 폭 (m) 이하인 첫 모델, 폭 없이 쓴 모델 = 그보다 넓은 문. 모델 이름 하나만 쓰면 모든 문.
        //  원래 크기는 모델 목록. 폭 (와 도면에 높이가 있으면 높이) 만 늘리고 두께는 그대로
        public string DoorModel = "1.5: A/03/ACC700000, 3: A/03/ACC700100, A/03/ACC800300";
        public double[] MachineModelSize = { 2.8, 3.12, 3.3 }; // MACHINE 모델 원래 크기 X, Y(평면), Z(높이) (Qx/Qy = 크기 / 이 값, Qz = 1)
        public string BoxModel = "A/02/Frame_Box_0";
        public double[] BoxModelSize = { 1, 1, 1 };             // BOX 모델 원래 크기 X, Y(평면), Z(높이) (Q = 크기 / 이 값)
        public string RackModel = "W/07/s_truck_0";             // 랙 모델 (원래 크기는 모델 목록, 없으면 1.73 × 1.11 × 1.68)
        public string TruckModel = "A/05/WINCAR_01_0";          // 차량 모델 (원래 크기는 모델 목록, 없으면 2.0 × 5.0 × 2.19)
        public string WorkerModel = "A/07/worker015_0";         // 작업자 모델 (Q = 1). 예전 이름 D/worker015_0 은 읽을 때 바꿈
        public const string OldWorkerModel = "D/worker015_0";
        static readonly double[][] OldMachineModelSizes = { new[] { 2.79, 3.09, 3.3 }, new[] { 2.9, 3.21, 3.3 } }; // 예전 MACHINE 모델 크기 (저장값이면 새 기본값으로 바꿈)
        public string PillarModel = "A/02/Pillar_6_0";          // 기둥 모델 (원래 크기는 모델 목록, 없으면 0.5 × 0.5 × 5)
        public string TreeModel = "A/02/Tree1_0";               // 나무 모델 (원래 크기는 모델 목록, 없으면 5.5 × 5.5 × 9.3)
        public bool OneLineElements = true;                     // JSON 에서 요소 1개를 1행으로 출력
        public bool UseDraft = false;                           // Layout Json 과 함께 층마다 Draft1.json, Draft2.json … 출력 (그 층의 모든 선)
        public double DraftMinSize = 0.1;                       // Draft: 가로·세로 모두 이보다 작은 (m) 선은 제외 (0.01~1)
        public bool UseDisplayColor = true;                     // FLOOR/WALL 색에 3D 표시 색 사용 (false 면 FloorColor/WallColor)
        public bool OptimizeWalls = true;                       // 벽 겹침 정리 (양쪽 선·외곽선·중복 → 중심선 1개)
        public double WallMergeDistance = 0.6;                  // 겹침 정리: 이 거리(m) 이내의 평행선은 같은 벽
        public double RoadWidth = 3;                            // ROAD (Type 44) 의 Ox: 선으로만 그린 도로의 폭 (m). 띠·면은 도면의 폭
        public bool HideContained = true;                       // 겹친 요소 숨기기: 같은 요소의 더 큰 물체에 ContainRatio 이상 들어간 물체는 숨김 (출력에서도 빠짐)
        public double ContainRatio = 0.7;                       // 겹친 요소 숨기기의 기준 (0.5~1)
        // FLOOR 를 나눠 출력: Type 93 = 모든 층의 바닥을 합친 전체 범위 (모든 요소의 공통 원점 = 그 중심),
        //  Type 94 = 실제로 바닥이 있는 부분, 바닥이 하나도 없는 층은 93 대신 NoFloorType (92 또는 91).
        //  false 면 예전 형식 (층마다 Type 91 1개, 각 층 중심 기준 좌표)
        public bool SplitFloor = true;
        public int NoFloorType = 92;                            // 바닥이 하나도 없는 층의 Type (92 또는 91)
        public bool OverallPerFloor = true;                     // Type 93 을 층마다 출력 (false 면 전체에 1개)
        public LayoutType DefaultType = LayoutType.Wall;       // 지정 없는 카테고리의 종류
        public Dictionary<string, LayoutType> Types = new Dictionary<string, LayoutType>();  // 카테고리 Id → 종류
        public Dictionary<string, bool> Enabled = new Dictionary<string, bool>();           // 카테고리 Id → 출력 여부 (false = 출력에서 제외)
        public HashSet<string> ExcludedNodes = new HashSet<string>();                       // 출력에서 제외한 트리 묶음 경로 (카테고리 아래 줄)
        public List<LayoutModelDef> Models = new List<LayoutModelDef>();                   // 모델 목록 (이름 + 원래 크기)
        // 요소 트리 경로 → 모델 이름. 경로 = "카테고리Id" / "카테고리Id > 출처" / "카테고리Id > 출처 > 크기"
        //  깊은 경로가 우선. 지정이 없으면 종류의 기본 모델 (BoxModel / MachineModel / DoorModel / WorkerModel)
        public Dictionary<string, string> NodeModels = new Dictionary<string, string>();
        // 요소 트리 경로 → 종류 (카테고리 아래 줄에서 지정). 깊은 경로가 우선, 지정이 없으면 위 줄 → 카테고리의 종류 (Types)
        public Dictionary<string, LayoutType> NodeTypes = new Dictionary<string, LayoutType>();
        // 모델 이름 → 3D 면 그림 (규칙 파일 전용, 사용자 설정에는 저장 안 함). 종류의 기본 모델 (BOX·MACHINE·WORKER) 은 따로 지정 불필요
        public Dictionary<string, string> ModelLooks = new Dictionary<string, string>();
        public const string PathSep = " > ";

        /// <summary>사용자 설정 파일 버전 (종류 기본값이 바뀌면 올림)</summary>
        public const int FileVersion = 5;

        public LayoutType TypeOf(Category c)
        {
            if (c == null) return LayoutType.None;
            return Types.TryGetValue(c.Id, out var t) ? t : DefaultType;
        }

        public bool IsEnabled(Category c)
        {
            if (c == null || TypeOf(c) == LayoutType.None) return false;
            return !Enabled.TryGetValue(c.Id, out var e) || e;
        }

        /// <summary>트리 경로가 출력에서 제외되었는지 (카테고리 자체 또는 위쪽 묶음 포함)</summary>
        public bool IsPathExcluded(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            int k = path.IndexOf(PathSep, StringComparison.Ordinal);
            string cat = k < 0 ? path : path.Substring(0, k);
            if (Enabled.TryGetValue(cat, out var e) && !e) return true;
            for (var p = path; ; )
            {
                if (ExcludedNodes.Contains(p)) return true;
                int j = p.LastIndexOf(PathSep, StringComparison.Ordinal);
                if (j < 0) return false;
                p = p.Substring(0, j);
            }
        }

        /// <summary>종류의 기본 모델 이름</summary>
        public string DefaultModel(LayoutType t) =>
            t == LayoutType.Machine ? MachineModel : t == LayoutType.Rack ? RackModel : t == LayoutType.Truck ? TruckModel : t == LayoutType.Box ? BoxModel : t == LayoutType.Door ? DoorModel :
            t == LayoutType.Worker ? WorkerModel : t == LayoutType.Pillar ? PillarModel : t == LayoutType.Tree ? TreeModel : null;

        /// <summary>문 모델 지정 ("1.5: 모델A, 3: 모델B, 모델C" 또는 모델 이름 하나) → (폭 상한 m, 모델). 폭 없는 것은 상한 없음</summary>
        public static List<(double MaxWidth, string Name)> ParseDoorModels(string text)
        {
            var r = new List<(double MaxWidth, string Name)>();
            foreach (var part in (text ?? "").Split(','))
            {
                var p = part.Trim();
                if (p.Length == 0) continue;
                int k = p.IndexOf(':');
                if (k > 0 && double.TryParse(p.Substring(0, k).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double w))
                {
                    var n = p.Substring(k + 1).Trim();
                    if (n.Length > 0) r.Add((w, n));
                }
                else r.Add((double.PositiveInfinity, p));
            }
            return r;
        }

        /// <summary>문 모델 지정이 올바른지 (모델 1개 이상, 폭은 0보다 큰 숫자)</summary>
        public static bool ValidDoorModels(string text, out string error)
        {
            error = null;
            foreach (var part in (text ?? "").Split(','))
            {
                var p = part.Trim();
                int k = p.IndexOf(':');
                if (k < 0) continue;
                if (!double.TryParse(p.Substring(0, k).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double w) || !(w > 0))
                { error = $"DOOR 모델 '{p}' 의 폭은 0보다 큰 숫자 (m) 여야 합니다"; return false; }
                if (p.Substring(k + 1).Trim().Length == 0) { error = $"DOOR 모델 '{p}' 에 모델 이름이 없습니다"; return false; }
            }
            if (ParseDoorModels(text).Count == 0) { error = "DOOR 모델을 입력하세요"; return false; }
            return true;
        }

        /// <summary>문 폭 (m) → 문 모델. spec 이 없으면 DoorModel</summary>
        public string DoorModelFor(double width, string spec = null)
        {
            var l = ParseDoorModels(spec ?? DoorModel);
            if (l.Count == 0) return "";
            foreach (var (w, n) in l) if (width <= w + 0.001) return n; // mm 단위 오차 (3.0004 → 3 이하) 는 같은 폭으로
            return l[l.Count - 1].Name;
        }

        /// <summary>모델 이름 → 원래 크기 (X, Y, 높이). 목록에 없으면 종류의 기본 모델 크기</summary>
        public double[] ModelSize(string name, LayoutType t)
        {
            var m = Models.FirstOrDefault(x => x.Name == name);
            if (m != null) return new[] { m.X, m.Y, m.Z };
            return t == LayoutType.Machine ? (double[])MachineModelSize.Clone() : t == LayoutType.Rack ? new[] { 1.73, 1.11, 1.68 } : t == LayoutType.Truck ? new[] { 2.0, 5.0, 2.19 } :
                   t == LayoutType.Pillar ? new[] { 0.5, 0.5, 5.0 } : t == LayoutType.Tree ? new[] { 5.5, 5.5, 9.3 } :
                   t == LayoutType.Door ? new[] { 1.05, 0.05, 2.1 } : (double[])BoxModelSize.Clone();
        }

        public LayoutExportSettings Clone()
        {
            var s = (LayoutExportSettings)MemberwiseClone();
            s.Types = new Dictionary<string, LayoutType>(Types);
            s.Enabled = new Dictionary<string, bool>(Enabled);
            s.ExcludedNodes = new HashSet<string>(ExcludedNodes);
            s.Models = Models.Select(m => new LayoutModelDef { Name = m.Name, X = m.X, Y = m.Y, Z = m.Z }).ToList();
            s.NodeModels = new Dictionary<string, string>(NodeModels);
            s.NodeTypes = new Dictionary<string, LayoutType>(NodeTypes);
            s.ModelLooks = new Dictionary<string, string>(ModelLooks);
            s.BoxModelSize = (double[])BoxModelSize.Clone();
            s.MachineModelSize = (double[])MachineModelSize.Clone();
            return s;
        }

        /// <summary>규칙 파일의 layoutExport 섹션으로 기본값 생성</summary>
        public static LayoutExportSettings FromRules(RuleSet rules)
        {
            var s = new LayoutExportSettings();
            if (rules?.LayoutExport != null) s.Apply(rules.LayoutExport);
            return s;
        }

        /// <summary>JSON 객체 값으로 덮어쓰기 (없는 항목은 유지)</summary>
        public void Apply(Dictionary<string, object> d)
        {
            if (d == null) return;
            FloorHeight = d.GetNum("floorHeight", FloorHeight);
            WallHeight = d.GetNum("wallHeight", WallHeight);
            WallThickness = d.GetNum("wallThickness", WallThickness);
            FloorColor = Color(d, "floorColor", FloorColor);
            WallColor = Color(d, "wallColor", WallColor);
            MachineModel = d.GetStr("machineModel", MachineModel);
            DoorModel = d.GetStr("doorModel", DoorModel);
            var mms = d.GetNumList("machineModelSize"); // 예전 형식 (숫자 하나 = 정사각형) 은 무시하고 기본값
            BoxModel = d.GetStr("boxModel", BoxModel);
            RackModel = d.GetStr("rackModel", RackModel);
            TruckModel = d.GetStr("truckModel", TruckModel);
            WorkerModel = d.GetStr("workerModel", WorkerModel);
            if (WorkerModel == OldWorkerModel) WorkerModel = "A/07/worker015_0"; // 예전 작업자 모델 이름
            PillarModel = d.GetStr("pillarModel", PillarModel);
            TreeModel = d.GetStr("treeModel", TreeModel);
            UseDisplayColor = d.GetBool("useDisplayColor", UseDisplayColor);
            OneLineElements = d.GetBool("oneLineElements", OneLineElements);
            UseDraft = d.GetBool("useDraft", UseDraft);
            DraftMinSize = Math.Max(0.01, Math.Min(1, d.GetNum("draftMinSize", DraftMinSize)));
            OptimizeWalls = d.GetBool("optimizeWalls", OptimizeWalls);
            WallMergeDistance = d.GetNum("wallMergeDistance", WallMergeDistance);
            RoadWidth = d.GetNum("roadWidth", RoadWidth);
            HideContained = d.GetBool("hideContained", HideContained);
            ContainRatio = Math.Max(0.5, Math.Min(1, d.GetNum("containRatio", ContainRatio)));
            SplitFloor = d.GetBool("splitFloor", SplitFloor);
            int nft = (int)d.GetNum("noFloorType", NoFloorType);
            if (nft == 91 || nft == 92) NoFloorType = nft;
            OverallPerFloor = d.GetBool("overallPerFloor", OverallPerFloor);
            var bs = d.GetNumList("boxModelSize");
            if (bs.Count == 3 && bs.TrueForAll(v => v > 0)) BoxModelSize = bs.ToArray();
            if (mms.Count == 3 && mms.TrueForAll(v => v > 0) && !OldMachineModelSizes.Any(o => mms.SequenceEqual(o))) MachineModelSize = mms.ToArray(); // 예전 기본값은 새 기본값으로
            DefaultType = LayoutTypes.Parse(d.GetStr("defaultType", null), DefaultType);
            // "types": { "Slab": "FLOOR", ... }
            if (d.TryGetValue("types", out var to) && to is Dictionary<string, object> td)
                foreach (var kv in td) Types[kv.Key] = LayoutTypes.Parse(kv.Value as string, DefaultType);
            // "disabled": [ "Road", ... ] → 기본 체크 해제
            foreach (var id in d.GetStrList("disabled")) Enabled[id] = false;
            // "enabled": { "Wall": true, ... } (사용자 설정 저장용)
            if (d.TryGetValue("enabled", out var eo) && eo is Dictionary<string, object> ed)
                foreach (var kv in ed) if (kv.Value is bool b) Enabled[kv.Key] = b;
            // "excludedNodes": [ "Road > 형상: 두 줄 고리 (폭 15m)", ... ] → 출력에서 제외한 묶음
            if (d.ContainsKey("excludedNodes"))
            {
                ExcludedNodes.Clear();
                foreach (var p in d.GetStrList("excludedNodes")) if (p.Trim().Length > 0) ExcludedNodes.Add(p);
            }
            // "models": [ { "name": "M/02/RACK_0", "size": [2, 1, 2.5] }, ... ]
            if (d.TryGetValue("models", out var mo) && mo is List<object> ml)
            {
                Models.Clear();
                foreach (var x in ml)
                {
                    if (!(x is Dictionary<string, object> md)) continue;
                    var name = md.GetStr("name", "").Trim();
                    var sz = md.GetNumList("size");
                    if (name.Length == 0 || sz.Count != 3 || !sz.TrueForAll(v => v > 0)) continue;
                    Models.Add(new LayoutModelDef { Name = name, X = sz[0], Y = sz[1], Z = sz[2] });
                }
            }
            // "nodeModels": { "EquipmentAuto > 형상: 닫힌 도형": "M/02/RACK_0", ... }
            if (d.TryGetValue("nodeModels", out var no) && no is Dictionary<string, object> nd)
            {
                NodeModels.Clear();
                foreach (var kv in nd) if (kv.Value is string m && m.Trim().Length > 0) NodeModels[kv.Key] = m.Trim() == OldWorkerModel ? "A/07/worker015_0" : m.Trim();
            }
            // "nodeTypes": { "Equipment > 레이어: EQ > 0.3×0.3m": "WORKER", ... } → 트리 줄별 종류
            if (d.TryGetValue("nodeTypes", out var nto) && nto is Dictionary<string, object> ntd)
            {
                NodeTypes.Clear();
                foreach (var kv in ntd)
                {
                    var t = LayoutTypes.Parse(kv.Value as string, LayoutType.None);
                    if (Array.IndexOf(LayoutTypes.Selectable, t) >= 0) NodeTypes[kv.Key] = t;
                }
            }
            // "modelLooks": { "A/05/WINCAR_01_0": "vehicle" } → 모델별 3D 면 그림
            if (d.TryGetValue("modelLooks", out var mlo) && mlo is Dictionary<string, object> mld)
            {
                ModelLooks.Clear();
                foreach (var kv in mld) if (kv.Value is string l && SurfaceLook.Normalize(l) != null) ModelLooks[kv.Key.Trim()] = SurfaceLook.Normalize(l);
            }
        }

        static LayoutColor Color(Dictionary<string, object> d, string k, LayoutColor def)
        {
            var l = d.GetNumList(k);
            return l.Count == 3 ? new LayoutColor(l[0], l[1], l[2]) : def;
        }

        /// <summary>
        /// 사용자 설정 파일용 JSON.
        /// baseline (규칙 파일 기본값) 을 주면 종류/체크는 기본값과 다른 것만 저장 → 규칙 파일 변경이 반영됨
        /// </summary>
        public string ToJson(LayoutExportSettings baseline = null)
        {
            // 기본값과 같은 항목은 저장하지 않음
            var types = Types.Where(kv => baseline == null || BaseType(baseline, kv.Key) != kv.Value)
                             .ToDictionary(kv => kv.Key, kv => kv.Value);
            var enabled = Enabled.Where(kv => baseline == null || BaseEnabled(baseline, kv.Key) != kv.Value)
                                 .ToDictionary(kv => kv.Key, kv => kv.Value);
            string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
            string C(LayoutColor c) => $"[{N(c.R)}, {N(c.G)}, {N(c.B)}]";
            var b = baseline;
            // 기본값과 다른 값만 쓰기 (기본값이 바뀌면 그대로 반영되도록)
            var lines = new List<string> { $"\"version\": {FileVersion}" };
            void Put(bool differs, string key, string json) { if (b == null || differs) lines.Add($"{LayoutJson.Quote(key)}: {json}"); }
            Put(b != null && b.FloorHeight != FloorHeight, "floorHeight", N(FloorHeight));
            Put(b != null && b.WallHeight != WallHeight, "wallHeight", N(WallHeight));
            Put(b != null && b.WallThickness != WallThickness, "wallThickness", N(WallThickness));
            Put(b != null && b.UseDisplayColor != UseDisplayColor, "useDisplayColor", UseDisplayColor ? "true" : "false");
            Put(b != null && b.OneLineElements != OneLineElements, "oneLineElements", OneLineElements ? "true" : "false");
            Put(b != null && b.UseDraft != UseDraft, "useDraft", UseDraft ? "true" : "false");
            Put(b != null && b.DraftMinSize != DraftMinSize, "draftMinSize", N(DraftMinSize));
            Put(b != null && b.OptimizeWalls != OptimizeWalls, "optimizeWalls", OptimizeWalls ? "true" : "false");
            Put(b != null && b.WallMergeDistance != WallMergeDistance, "wallMergeDistance", N(WallMergeDistance));
            Put(b != null && b.RoadWidth != RoadWidth, "roadWidth", N(RoadWidth));
            Put(b != null && b.HideContained != HideContained, "hideContained", HideContained ? "true" : "false");
            Put(b != null && b.ContainRatio != ContainRatio, "containRatio", N(ContainRatio));
            Put(b != null && b.SplitFloor != SplitFloor, "splitFloor", SplitFloor ? "true" : "false");
            Put(b != null && b.NoFloorType != NoFloorType, "noFloorType", NoFloorType.ToString(CultureInfo.InvariantCulture));
            Put(b != null && b.OverallPerFloor != OverallPerFloor, "overallPerFloor", OverallPerFloor ? "true" : "false");
            Put(b != null && !b.FloorColor.Equals(FloorColor), "floorColor", C(FloorColor));
            Put(b != null && !b.WallColor.Equals(WallColor), "wallColor", C(WallColor));
            Put(b != null && b.MachineModel != MachineModel, "machineModel", LayoutJson.Quote(MachineModel));
            Put(b != null && !b.MachineModelSize.SequenceEqual(MachineModelSize), "machineModelSize", $"[{N(MachineModelSize[0])}, {N(MachineModelSize[1])}, {N(MachineModelSize[2])}]");
            Put(b != null && b.DoorModel != DoorModel, "doorModel", LayoutJson.Quote(DoorModel));
            Put(b != null && b.BoxModel != BoxModel, "boxModel", LayoutJson.Quote(BoxModel));
            Put(b != null && b.RackModel != RackModel, "rackModel", LayoutJson.Quote(RackModel));
            Put(b != null && b.TruckModel != TruckModel, "truckModel", LayoutJson.Quote(TruckModel));
            Put(b != null && b.WorkerModel != WorkerModel, "workerModel", LayoutJson.Quote(WorkerModel));
            Put(b != null && b.PillarModel != PillarModel, "pillarModel", LayoutJson.Quote(PillarModel));
            Put(b != null && b.TreeModel != TreeModel, "treeModel", LayoutJson.Quote(TreeModel));
            Put(b != null && !b.BoxModelSize.SequenceEqual(BoxModelSize), "boxModelSize", $"[{N(BoxModelSize[0])}, {N(BoxModelSize[1])}, {N(BoxModelSize[2])}]");
            var sb = new StringBuilder();
            sb.Append("{\n");
            foreach (var l in lines) sb.Append("  ").Append(l).Append(",\n");
            sb.Append("  \"types\": {");
            sb.Append(string.Join(",", types.OrderBy(k => k.Key, StringComparer.Ordinal)
                .Select(kv => $"\n    {LayoutJson.Quote(kv.Key)}: \"{LayoutTypes.ToName(kv.Value)}\"")));
            sb.Append(types.Count > 0 ? "\n  },\n" : "},\n");
            sb.Append("  \"enabled\": {");
            sb.Append(string.Join(",", enabled.OrderBy(k => k.Key, StringComparer.Ordinal)
                .Select(kv => $"\n    {LayoutJson.Quote(kv.Key)}: {(kv.Value ? "true" : "false")}")));
            sb.Append(enabled.Count > 0 ? "\n  }" : "}");
            // 모델 목록 / 트리 묶음별 모델 (규칙 파일 기본값과 다를 때만)
            string ModelsJson(LayoutExportSettings x) => "[" + string.Join(",", x.Models.Select(m =>
                $"\n    {{ \"name\": {LayoutJson.Quote(m.Name)}, \"size\": [{N(m.X)}, {N(m.Y)}, {N(m.Z)}] }}")) + (x.Models.Count > 0 ? "\n  ]" : "]");
            string NodeJson(LayoutExportSettings x) => "{" + string.Join(",", x.NodeModels.OrderBy(k => k.Key, StringComparer.Ordinal).Select(kv =>
                $"\n    {LayoutJson.Quote(kv.Key)}: {LayoutJson.Quote(kv.Value)}")) + (x.NodeModels.Count > 0 ? "\n  }" : "}");
            if (b == null || ModelsJson(b) != ModelsJson(this)) sb.Append(",\n  \"models\": ").Append(ModelsJson(this));
            if (b == null || NodeJson(b) != NodeJson(this)) sb.Append(",\n  \"nodeModels\": ").Append(NodeJson(this));
            string NodeTypesJson(LayoutExportSettings x) => "{" + string.Join(",", x.NodeTypes.OrderBy(k => k.Key, StringComparer.Ordinal).Select(kv =>
                $"\n    {LayoutJson.Quote(kv.Key)}: \"{LayoutTypes.ToName(kv.Value)}\"")) + (x.NodeTypes.Count > 0 ? "\n  }" : "}");
            if (b == null || NodeTypesJson(b) != NodeTypesJson(this)) sb.Append(",\n  \"nodeTypes\": ").Append(NodeTypesJson(this));
            if (b == null || !b.ExcludedNodes.SetEquals(ExcludedNodes))
                sb.Append(",\n  \"excludedNodes\": [").Append(string.Join(",", ExcludedNodes.OrderBy(x => x, StringComparer.Ordinal)
                    .Select(x => "\n    " + LayoutJson.Quote(x)))).Append(ExcludedNodes.Count > 0 ? "\n  ]" : "]");
            sb.Append("\n}\n");
            return sb.ToString();
        }

        static LayoutType BaseType(LayoutExportSettings b, string id) => b.Types.TryGetValue(id, out var t) ? t : b.DefaultType;
        static bool BaseEnabled(LayoutExportSettings b, string id) => !b.Enabled.TryGetValue(id, out var e) || e;

        public static LayoutExportSettings FromJson(LayoutExportSettings baseSettings, string json)
        {
            var s = baseSettings.Clone();
            var d = MiniJson.Parse(json) as Dictionary<string, object>;
            // 이전 버전 파일에서 기본값이 바뀐 항목은 무시
            double ver = d.GetNum("version", 1);
            if (d != null && ver < 3)
                foreach (var k in new[] { "types", "enabled", "boxModel" }) d.Remove(k);
            if (d != null && ver < 4) d.Remove("boxModelSize"); // (1, 0.36, 1) → (1, 1, 0.36) 축 순서 수정
            if (d != null && ver < 5) d.Remove("enabled");      // 예전 "enabled" = 그때 화면 표시 상태 → 지금은 "출력에서 제외" 만 저장
            s.Apply(d);
            // 규칙 파일의 기본 모델 (나무 등) 은 사용자 목록에 없어도 추가
            foreach (var m in baseSettings.Models)
                if (!s.Models.Any(x => x.Name == m.Name)) s.Models.Add(new LayoutModelDef { Name = m.Name, X = m.X, Y = m.Y, Z = m.Z });
            // 규칙 파일의 기본 모델 지정 (나무·차량 등) 도 사용자 지정이 없는 경로에는 추가 (Web 판과 같음)
            foreach (var kv in baseSettings.NodeModels)
                if (!s.NodeModels.ContainsKey(kv.Key)) s.NodeModels[kv.Key] = kv.Value;
            return s;
        }
    }
}
