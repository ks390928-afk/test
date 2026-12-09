using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace DxfScene.Core
{
    /// <summary>요소를 3D로 만드는 방식</summary>
    public enum BuildMode
    {
        Wall,    // 벽: 닫힌 폴리라인은 돌출, 열린 선은 두께를 준 벽체
        Box,     // 상자: 블록 외곽 / 닫힌 도형을 높이만큼 돌출
        Door,    // 문: 블록 외곽 상자 (반투명)
        Window,  // 창: 바닥에서 띄운 반투명 상자
        Flat,    // 평면: 도로/주차 등 바닥에 깔리는 면, 열린 선은 띠
        Fence,   // 경계선: 얇고 낮은 벽
        Stair,   // 계단: 영역을 계단 형태로 생성
        Marker,  // 표식: 문자 위치 등에 기본 크기 물체 배치
    }

    /// <summary>인식 카테고리 하나 (벽, 문, 설비 …)</summary>
    public class Category
    {
        public string Id;
        public string Name;              // UI 표시용 이름
        public BuildMode Mode;
        public List<Regex> Layers = new List<Regex>();
        public List<Regex> Blocks = new List<Regex>();
        public List<Regex> Texts = new List<Regex>();
        public double Height = 1.5;      // m
        public double Elevation = 0;     // 바닥에서 띄우는 높이 m
        public double Thickness = 0.2;   // 벽/띠/울타리 두께 m
        public double[] MarkerSize = { 1, 1, 1 }; // 표식 크기 (W, D, H) m
        public string Shape = "box";     // box / cylinder / tree
        public string Color = "#BBBBBB";
        public double Alpha = 1.0;
        public bool Visible = true;
        public bool UseSizeText = false; // "4.0 X 4.5", "H : 14m" 같은 문자로 크기 보정
        public string Look;              // 면에 붙일 그림 (표시 전용): machine (설비) / rack (랙) / vehicle (차량) / worker (작업자). 없으면 단색

        public bool MatchLayer(string s) => Any(Layers, s);
        public bool MatchBlock(string s) => Any(Blocks, s);
        public bool MatchText(string s) => Any(Texts, s);
        static bool Any(List<Regex> l, string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var r in l) if (r.IsMatch(s)) return true;
            return false;
        }
    }

    /// <summary>인식 규칙 전체 (JSON 설정 파일에서 로드)</summary>
    public class RuleSet
    {
        public double StoryHeight = 4.5;     // 층고 m
        public double SlabThickness = 0.2;   // 바닥판 두께 m
        public double RegionGapRatio = 0.01; // 영역(층/안) 분리 간격 = 전체 크기 × 비율
        public double RegionMinAreaRatio = 0.04; // 가장 큰 영역 대비 최소 면적 비율
        public bool Draft = true;            // Draft.json 용으로 모든 선을 기록 (false 면 메모리 절약, Draft 출력 불가)
        public int ExplodeLimit = 20000;     // 이 개수 이하 블록은 분해하여 내부 도형 인식
        public double ContainerSize = 5000;  // 이보다 큰 (가로 또는 세로, mm) 블록은 개수와 상관없이 분해 (라인 전체를 담은 "그릇" 블록)
        public int ContainerTotalLimit = 10000000; // 그릇 블록 분해로 늘어나는 도형 수 합계 상한 (넘으면 미분류 블록으로)
        // 인식·Draft 에서 뺄 선 (규칙 global.drop). 개요 그림 (층·안 확인) 에는 그대로 남김
        //  겹친 선·X 표시는 모든 레이어, 나머지는 규칙에 안 걸린 레이어만
        public bool DropDuplicateLines = true;  // 양 끝이 같은 (1mm) LINE 은 하나만
        public bool DropXMarks = true;          // 길이가 같고 중점이 같은 두 LINE (사각형 안 X 표시)
        public bool DropTextFrames = true;      // 문자만 든 틀 (글자 높이 ≥ 짧은 변의 20%, 안쪽 다른 선 ≤ 2개)
        public double DropSmallCircle = 100;    // 반지름이 이 값 (mm) 미만인 원. 0 = 사용 안 함
        public double DropCircleMin = 1000, DropCircleMax = 3000; // 반지름이 이 범위 (mm) 인 원. 0 = 사용 안 함
        public List<Regex> DropLayers = new List<Regex>();    // 치수·통심·중심선 레이어
        public List<Regex> DropLinetypes = new List<Regex>(); // 중심선 (일점쇄선) 선종류
        public List<Regex> DropTextFrameLayers = new List<Regex>(); // 주석·문자 레이어 (이 레이어의 틀은 문자 틀로 보기 쉽게)
        // 벽 자동 추정 (평행선 쌍): off / auto(규칙 벽이 적을 때만) / always
        public string WallAuto = "auto";
        public double WallAutoMinThickness = 80, WallAutoMaxThickness = 600, WallAutoMinOverlap = 500; // mm
        public int WallAutoRuleThreshold = 50;
        public List<Regex> WallAutoLayers = new List<Regex>(); // 비어있으면 모든 미분류 레이어
        // 형상 판별 (레이어 / 블록 이름이 없어도): 문 열림 호, 반복 평행선 (계단), 같은 크기 반복 도형 (기둥), 닫힌 도형·선 덩어리 (설비)
        public bool ShapeDoors = true, ShapeStairs = true, ShapeColumns = true, ShapeEquipment = true, ShapeRoads = true;
        public double ShapeRoadMinLength = 100000, ShapeRoadMinWidth = 2000, ShapeRoadMaxWidth = 40000; // mm
        public double ShapeEquipMinSide = 500, ShapeEquipMaxSide = 30000; // mm
        public int ShapeEquipMinSegs = 4;
        // 밀집 선 덩어리 → 설비 1개: 칸 (mm) 마다 선 길이 합이 denseMinLength 이상인 칸이 이어진 곳 (denseMinCells 칸 이상)
        public bool ShapeDense = true;
        public double ShapeDenseCell = 1000, ShapeDenseMinLength = 15000, ShapeDenseMaxSegLength = 10000, ShapeDenseMaxSize = 10000;
        public int ShapeDenseMinCells = 2;
        public double WallPairMaxThickness = 600;   // 벽 레이어의 평행 두 선을 벽 1개로 묶는 최대 간격 (mm)
        public bool LookTextures = true;            // 설비·랙·차량의 면에 그림 (텍스처) 을 붙여 표시 (false = 단색 상자)
        public List<Regex> FloorLabels = new List<Regex>();
        public List<Regex> AltLabels = new List<Regex>();
        public List<Regex> IgnoreLayers = new List<Regex>();
        public List<Regex> RoomLabelLayers = new List<Regex>(); // 비어있으면 모든 문자 후보
        public List<Category> Categories = new List<Category>();
        public Dictionary<string, object> LayoutExport; // Layout JSON 출력 기본 설정 (원본 JSON 객체)
        public LearnedRules Learned = new LearnedRules(); // 질문에 답해 기억한 규칙 (블록·레이어 이름). 규칙 파일보다 먼저

        public Category Find(string id) => Categories.Find(c => c.Id == id);

        public bool IsIgnoredLayer(string layer)
        {
            foreach (var r in IgnoreLayers) if (r.IsMatch(layer)) return true;
            return false;
        }

        public bool IsTextFrameLayer(string layer)
        {
            foreach (var r in DropTextFrameLayers) if (r.IsMatch(layer ?? "")) return true;
            return false;
        }

        /// <summary>인식·Draft 에서 뺄 레이어 / 선종류인지 (치수·통심·중심선)</summary>
        public bool IsDropped(string layer, string linetype)
        {
            foreach (var r in DropLayers) if (r.IsMatch(layer)) return true;
            if (!string.IsNullOrEmpty(linetype)) foreach (var r in DropLinetypes) if (r.IsMatch(linetype)) return true;
            return false;
        }

        /// <summary>블록 이름으로 카테고리 판정 (기억한 답 → 블록 규칙)</summary>
        public Category ByBlock(string blockName)
        {
            var l = Learned.Get("block", blockName);
            if (l == LearnedRules.Ignore) return null;
            if (l != null && Find(l) is Category lc) return lc;
            foreach (var c in Categories) if (c.MatchBlock(blockName)) return c;
            return null;
        }

        /// <summary>레이어 이름으로 카테고리 판정 (기억한 답 → 레이어 규칙)</summary>
        public Category ByLayer(string layer)
        {
            var l = Learned.Get("layer", layer);
            if (l == LearnedRules.Ignore) return null;
            if (l != null && Find(l) is Category lc) return lc;
            foreach (var c in Categories) if (c.MatchLayer(layer)) return c;
            return null;
        }

        /// <summary>기억한 답이 "3D 로 만들지 않음" 인 블록·레이어인지 (kind = "block" / "layer")</summary>
        public bool IsLearnedIgnore(string kind, string name) => Learned.Get(kind, name) == LearnedRules.Ignore;

        /// <summary>문자 내용으로 카테고리 판정 (표식용)</summary>
        public Category ByText(string text)
        {
            foreach (var c in Categories) if (c.MatchText(text)) return c;
            return null;
        }

        public static RuleSet LoadFile(string path) => LoadJson(File.ReadAllText(path));

        public static RuleSet LoadJson(string json)
        {
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) throw new FormatException("규칙 JSON 최상위는 객체여야 합니다");
            var rs = new RuleSet();
            var g = root.TryGetValue("global", out var go) ? go as Dictionary<string, object> : null;
            rs.StoryHeight = g.GetNum("storyHeight", rs.StoryHeight);
            rs.SlabThickness = g.GetNum("slabThickness", rs.SlabThickness);
            rs.RegionGapRatio = g.GetNum("regionGapRatio", rs.RegionGapRatio);
            rs.RegionMinAreaRatio = g.GetNum("regionMinAreaRatio", rs.RegionMinAreaRatio);
            rs.ExplodeLimit = (int)g.GetNum("explodeLimit", rs.ExplodeLimit);
            rs.Draft = g.GetBool("draft", rs.Draft);
            rs.ContainerSize = g.GetNum("containerSize", rs.ContainerSize);
            rs.ContainerTotalLimit = (int)g.GetNum("containerTotalLimit", rs.ContainerTotalLimit);
            var dr = g != null && g.TryGetValue("drop", out var dro) ? dro as Dictionary<string, object> : null;
            rs.DropDuplicateLines = dr.GetBool("duplicateLines", rs.DropDuplicateLines);
            rs.DropXMarks = dr.GetBool("xMarks", rs.DropXMarks);
            rs.DropTextFrames = dr.GetBool("textFrames", rs.DropTextFrames);
            rs.DropSmallCircle = dr.GetNum("smallCircle", rs.DropSmallCircle);
            rs.DropCircleMin = dr.GetNum("circleMin", rs.DropCircleMin);
            rs.DropCircleMax = dr.GetNum("circleMax", rs.DropCircleMax);
            rs.DropLayers = Rx(dr.GetStrList("layers"));
            rs.DropLinetypes = Rx(dr.GetStrList("linetypes"));
            rs.DropTextFrameLayers = Rx(dr.GetStrList("textFrameLayers"));
            rs.FloorLabels = Rx(g.GetStrList("floorLabels"));
            var wa = g != null && g.TryGetValue("wallAuto", out var wao) ? wao as Dictionary<string, object> : null;
            rs.WallAuto = wa.GetStr("mode", rs.WallAuto);
            rs.WallAutoMinThickness = wa.GetNum("minThickness", rs.WallAutoMinThickness);
            rs.WallAutoMaxThickness = wa.GetNum("maxThickness", rs.WallAutoMaxThickness);
            rs.WallAutoMinOverlap = wa.GetNum("minOverlap", rs.WallAutoMinOverlap);
            rs.WallAutoRuleThreshold = (int)wa.GetNum("ruleWallThreshold", rs.WallAutoRuleThreshold);
            rs.WallAutoLayers = Rx(wa.GetStrList("layers"));
            var sa = g != null && g.TryGetValue("shapeAuto", out var sao) ? sao as Dictionary<string, object> : null;
            rs.ShapeDoors = sa.GetBool("doors", rs.ShapeDoors);
            rs.ShapeStairs = sa.GetBool("stairs", rs.ShapeStairs);
            rs.ShapeColumns = sa.GetBool("columns", rs.ShapeColumns);
            rs.ShapeEquipment = sa.GetBool("equipment", rs.ShapeEquipment);
            rs.ShapeRoads = sa.GetBool("roads", rs.ShapeRoads);
            rs.ShapeRoadMinLength = sa.GetNum("roadMinLength", rs.ShapeRoadMinLength);
            rs.ShapeRoadMinWidth = sa.GetNum("roadMinWidth", rs.ShapeRoadMinWidth);
            rs.ShapeRoadMaxWidth = sa.GetNum("roadMaxWidth", rs.ShapeRoadMaxWidth);
            rs.ShapeEquipMinSide = sa.GetNum("equipmentMinSide", rs.ShapeEquipMinSide);
            rs.ShapeEquipMaxSide = sa.GetNum("equipmentMaxSide", rs.ShapeEquipMaxSide);
            rs.ShapeEquipMinSegs = (int)sa.GetNum("equipmentMinLines", rs.ShapeEquipMinSegs);
            rs.ShapeDense = sa.GetBool("dense", rs.ShapeDense);
            rs.ShapeDenseCell = sa.GetNum("denseCell", rs.ShapeDenseCell);
            rs.ShapeDenseMinLength = sa.GetNum("denseMinLength", rs.ShapeDenseMinLength);
            rs.ShapeDenseMinCells = (int)sa.GetNum("denseMinCells", rs.ShapeDenseMinCells);
            rs.ShapeDenseMaxSegLength = sa.GetNum("denseMaxLine", rs.ShapeDenseMaxSegLength);
            rs.ShapeDenseMaxSize = sa.GetNum("denseMaxSize", rs.ShapeDenseMaxSize);
            rs.WallPairMaxThickness = g.GetNum("wallPairMaxThickness", rs.WallPairMaxThickness);
            rs.LookTextures = g.GetBool("lookTextures", rs.LookTextures);
            rs.AltLabels = Rx(g.GetStrList("alternativeLabels"));
            rs.IgnoreLayers = Rx(g.GetStrList("ignoreLayers"));
            rs.RoomLabelLayers = Rx(g.GetStrList("roomLabelLayers"));

            rs.LayoutExport = root.TryGetValue("layoutExport", out var le) ? le as Dictionary<string, object> : null;

            if (root.TryGetValue("categories", out var co) && co is List<object> cl)
            {
                foreach (var o in cl)
                {
                    var d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    var c = new Category
                    {
                        Id = d.GetStr("id", "Unknown"),
                        Mode = (BuildMode)Enum.Parse(typeof(BuildMode), d.GetStr("mode", "Box"), true),
                        Layers = Rx(d.GetStrList("layers")),
                        Blocks = Rx(d.GetStrList("blocks")),
                        Texts = Rx(d.GetStrList("texts")),
                    };
                    c.Name = d.GetStr("name", c.Id);
                    c.Height = d.GetNum("height", c.Height);
                    c.Elevation = d.GetNum("elevation", c.Elevation);
                    c.Thickness = d.GetNum("thickness", c.Thickness);
                    c.Color = d.GetStr("color", c.Color);
                    c.Alpha = d.GetNum("alpha", c.Alpha);
                    c.Shape = d.GetStr("shape", c.Shape);
                    c.Visible = d.GetBool("visible", c.Visible);
                    c.UseSizeText = d.GetBool("useSizeText", c.UseSizeText);
                    c.Look = rs.LookTextures ? SurfaceLook.Normalize(d.GetStr("look", null)) : null;
                    var ms = d.GetNumList("markerSize");
                    if (ms.Count == 3) c.MarkerSize = ms.ToArray();
                    rs.Categories.Add(c);
                }
            }
            return rs;
        }

        static List<Regex> Rx(List<string> l)
        {
            var r = new List<Regex>();
            foreach (var s in l) r.Add(new Regex(s, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
            return r;
        }
    }
}
