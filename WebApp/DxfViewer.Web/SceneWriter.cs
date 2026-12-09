using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using DxfScene.Core;
using DxfScene.Core.Export;

namespace DxfViewer.Web
{
    /// <summary>요소 트리 한 줄 (요소 → 출처 → 크기). 경로는 WPF 판과 같음 (모델 지정 키)</summary>
    public sealed class TreeNodeInfo
    {
        public Category Cat;
        public string Label, Path;
        public int Depth;
        public List<SceneObject> Objs;
        public List<TreeNodeInfo> Children = new List<TreeNodeInfo>();
    }

    /// <summary>3D 생성 결과 → 브라우저용 JSON (요소·층·물체·요소 트리·내보내기 기본 설정)</summary>
    public static class SceneWriter
    {
        /// <summary>요소 트리 (규칙 파일의 요소 순서)</summary>
        public static List<TreeNodeInfo> BuildTree(SceneModel model, RuleSet rules)
        {
            var byCat = model.Objects.Where(o => o.Cat != null).GroupBy(o => o.Cat.Id).ToDictionary(g => g.Key, g => g.ToList());
            var roots = new List<TreeNodeInfo>();
            foreach (var c in rules.Categories)
            {
                if (!byCat.TryGetValue(c.Id, out var objs)) continue;
                var root = new TreeNodeInfo { Cat = c, Label = c.Name, Path = c.Id, Objs = objs };
                foreach (var g in ObjectGrouper.Group(objs)) root.Children.Add(Node(root, g));
                roots.Add(root);
            }
            return roots;
        }

        static TreeNodeInfo Node(TreeNodeInfo parent, ObjGroup g)
        {
            var n = new TreeNodeInfo
            {
                Cat = parent.Cat, Label = g.Label, Depth = parent.Depth + 1, Objs = g.Objs,
                Path = parent.Path + LayoutExportSettings.PathSep + g.Label,
            };
            foreach (var ch in g.Children) n.Children.Add(Node(n, ch));
            return n;
        }

        public static IEnumerable<TreeNodeInfo> Flatten(IEnumerable<TreeNodeInfo> nodes) =>
            nodes.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));

        public static byte[] Write(SceneModel model, RuleSet rules, string fileName)
        {
            var catIndex = new Dictionary<Category, int>();
            for (int i = 0; i < rules.Categories.Count; i++) catIndex[rules.Categories[i]] = i;
            var objIndex = new Dictionary<SceneObject, int>();
            for (int i = 0; i < model.Objects.Count; i++) objIndex[model.Objects[i]] = i;
            // 자주 반복되는 문자열 (출처·크기) 은 번호로
            var strings = new List<string>();
            var strIndex = new Dictionary<string, int>();
            int Str(string s)
            {
                if (s == null) return -1;
                if (!strIndex.TryGetValue(s, out int k)) { k = strings.Count; strings.Add(s); strIndex[s] = k; }
                return k;
            }

            using (var ms = new MemoryStream())
            {
                using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                {
                    w.WriteStartObject();
                    w.WriteString("fileName", fileName);
                    w.WriteNumber("storyHeight", rules.StoryHeight);
                    w.WriteBoolean("lookTextures", rules.LookTextures); // 면 그림 사용 (그림은 출력 종류로 정함)

                    // 요소 (카테고리)
                    w.WriteStartArray("categories");
                    foreach (var c in rules.Categories)
                    {
                        w.WriteStartObject();
                        w.WriteString("id", c.Id);
                        w.WriteString("name", c.Name);
                        w.WriteString("color", c.Color);
                        w.WriteNumber("alpha", c.Alpha);
                        w.WriteBoolean("visible", c.Visible);
                        w.WriteString("mode", c.Mode.ToString());
                        w.WriteNumber("elevation", c.Elevation);
                        if (c.Look != null) w.WriteString("look", c.Look); // 면에 붙일 그림 (textures/{look}.png)
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();

                    // 층
                    w.WriteStartArray("floors");
                    foreach (var f in model.Floors)
                    {
                        w.WriteStartObject();
                        w.WriteNumber("floor", f.Floor);
                        w.WriteNumber("region", f.Region?.Index ?? 0);
                        w.WriteNumber("elevation", f.Elevation);
                        w.WriteNumber("rotation", f.Rotation);                       // 층 맞춤 회전 (도)
                        w.WriteBoolean("autoAligned", f.Region?.AutoAligned ?? false); // 자동 맞춤으로 정했는지
                        w.WriteNumber("alignScore", Math.Round(f.Region?.AlignScore ?? 0, 3));
                        w.WriteString("alignedBy", (f.Region?.AlignedBy ?? AlignKind.None).ToString()); // Base / LowerLeft / Frame / Auto / Pins
                        w.WriteNumber("alignRef", f.Region?.AlignRef ?? 0);                         // 점 맞춤의 기준 영역
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();

                    var b = model.Bounds;
                    w.WriteStartArray("bounds");
                    foreach (var v in b.Valid ? new[] { b.MinX, b.MinY, b.MaxX, b.MaxY } : new[] { 0.0, 0, 1, 1 }) w.WriteNumberValue(R(v));
                    w.WriteEndArray();

                    // 물체: c = 요소 번호, k = 종류 (ObjKind 순서), f = 층, b/h = 바닥·높이,
                    //       p = 다각형 [x,y,…] 또는 r = [중심 x, y, 폭, 깊이, 회전(rad)], s/z = 출처·크기 문자열 번호
                    //       ct = 같은 요소의 더 큰 물체에 들어간 비율 (0.5 이상만. 겹친 요소 숨기기용)
                    var contain = Containment.Ratios(model, 0.5);
                    w.WriteStartArray("objects");
                    foreach (var o in model.Objects)
                    {
                        w.WriteStartObject();
                        w.WriteNumber("c", o.Cat != null && catIndex.TryGetValue(o.Cat, out int ci) ? ci : -1);
                        w.WriteNumber("k", (int)o.Kind);
                        w.WriteNumber("f", o.Floor);
                        w.WriteNumber("b", R(o.ViewBase)); // 화면용 밑면 (바닥판 위 요소는 0.02 m 띄움)
                        w.WriteNumber("h", R(o.Height));
                        if (contain.TryGetValue(o, out double ct)) w.WriteNumber("ct", ct);
                        if (o.Poly != null && (o.Kind == ObjKind.Prism || o.Kind == ObjKind.Flat))
                        {
                            w.WriteStartArray("p");
                            foreach (var p in o.Poly) { w.WriteNumberValue(R(p.X)); w.WriteNumberValue(R(p.Y)); }
                            w.WriteEndArray();
                        }
                        else
                        {
                            w.WriteStartArray("r");
                            w.WriteNumberValue(R(o.Rect.Center.X)); w.WriteNumberValue(R(o.Rect.Center.Y));
                            w.WriteNumberValue(R(o.Rect.Width)); w.WriteNumberValue(R(o.Rect.Depth));
                            w.WriteNumberValue(Math.Round(o.Rect.Rotation, 6));
                            w.WriteEndArray();
                        }
                        if (o.Kind == ObjKind.Stair) w.WriteNumber("n", o.Steps);
                        if (o.Kind == ObjKind.Label) { w.WriteString("t", o.Text ?? ""); w.WriteNumber("ts", R(o.TextSize)); }
                        w.WriteNumber("s", Str(o.Source ?? "기타"));
                        w.WriteNumber("z", Str(ObjectGrouper.SizeKey(o)));
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();

                    // 요소 트리: 맨 아래 줄만 물체 번호 (o), 위 줄은 자식의 합
                    w.WriteStartArray("tree");
                    foreach (var n in BuildTree(model, rules)) WriteNode(w, n, catIndex, objIndex);
                    w.WriteEndArray();

                    w.WriteStartArray("strings");
                    foreach (var s in strings) w.WriteStringValue(s);
                    w.WriteEndArray();

                    // Layout JSON 내보내기 기본 설정 (규칙 파일의 layoutExport)
                    w.WritePropertyName("exportDefaults");
                    WriteSettings(w, LayoutExportSettings.FromRules(rules), rules);
                    w.WriteEndObject();
                }
                return ms.ToArray();
            }
        }

        static void WriteNode(Utf8JsonWriter w, TreeNodeInfo n, Dictionary<Category, int> catIndex, Dictionary<SceneObject, int> objIndex)
        {
            w.WriteStartObject();
            w.WriteString("l", n.Label);
            w.WriteString("p", n.Path);
            w.WriteNumber("c", catIndex[n.Cat]);
            if (n.Children.Count > 0)
            {
                w.WriteStartArray("ch");
                foreach (var ch in n.Children) WriteNode(w, ch, catIndex, objIndex);
                w.WriteEndArray();
            }
            else
            {
                w.WriteStartArray("o");
                foreach (var o in n.Objs) w.WriteNumberValue(objIndex[o]);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }

        /// <summary>내보내기 설정 → JSON (설정 파일과 같은 키. 종류는 모든 요소에 대해 풀어서 씀)</summary>
        static void WriteSettings(Utf8JsonWriter w, LayoutExportSettings s, RuleSet rules)
        {
            w.WriteStartObject();
            w.WriteNumber("floorHeight", s.FloorHeight);
            w.WriteNumber("wallHeight", s.WallHeight);
            w.WriteNumber("wallThickness", s.WallThickness);
            Arr(w, "floorColor", s.FloorColor.R, s.FloorColor.G, s.FloorColor.B);
            Arr(w, "wallColor", s.WallColor.R, s.WallColor.G, s.WallColor.B);
            w.WriteString("machineModel", s.MachineModel);
            Arr(w, "machineModelSize", s.MachineModelSize);
            w.WriteString("doorModel", s.DoorModel);
            w.WriteString("boxModel", s.BoxModel);
            w.WriteString("rackModel", s.RackModel);
            w.WriteString("truckModel", s.TruckModel);
            Arr(w, "boxModelSize", s.BoxModelSize);
            w.WriteString("workerModel", s.WorkerModel);
            w.WriteString("pillarModel", s.PillarModel);
            w.WriteString("treeModel", s.TreeModel);
            w.WriteBoolean("useDisplayColor", s.UseDisplayColor);
            w.WriteBoolean("oneLineElements", s.OneLineElements);
            w.WriteBoolean("useDraft", s.UseDraft);
            w.WriteNumber("draftMinSize", s.DraftMinSize);
            w.WriteBoolean("optimizeWalls", s.OptimizeWalls);
            w.WriteNumber("wallMergeDistance", s.WallMergeDistance);
            w.WriteNumber("roadWidth", s.RoadWidth);
            w.WriteBoolean("hideContained", s.HideContained);
            w.WriteNumber("containRatio", s.ContainRatio);
            w.WriteBoolean("splitFloor", s.SplitFloor);
            w.WriteNumber("noFloorType", s.NoFloorType);
            w.WriteBoolean("overallPerFloor", s.OverallPerFloor);
            w.WriteString("defaultType", LayoutTypes.ToName(s.DefaultType));
            w.WriteStartObject("types");
            foreach (var c in rules.Categories) w.WriteString(c.Id, LayoutTypes.ToName(s.TypeOf(c)));
            w.WriteEndObject();
            w.WriteStartArray("models");
            foreach (var m in s.Models)
            {
                w.WriteStartObject();
                w.WriteString("name", m.Name);
                Arr(w, "size", m.X, m.Y, m.Z);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartObject("nodeModels");
            foreach (var kv in s.NodeModels) w.WriteString(kv.Key, kv.Value);
            w.WriteEndObject();
            w.WriteStartObject("nodeTypes"); // 트리 줄별 종류 (카테고리 아래 줄)
            foreach (var kv in s.NodeTypes) w.WriteString(kv.Key, LayoutTypes.ToName(kv.Value));
            w.WriteEndObject();
            w.WriteStartObject("modelLooks"); // 모델 → 3D 면 그림
            foreach (var kv in s.ModelLooks) w.WriteString(kv.Key, kv.Value);
            w.WriteEndObject();
            // 출력 여부 (규칙 파일의 "disabled" = 처음부터 출력에서 제외) 와 제외한 묶음
            w.WriteStartObject("enabled");
            foreach (var c in rules.Categories) w.WriteBoolean(c.Id, !(s.Enabled.TryGetValue(c.Id, out var en) && !en));
            w.WriteEndObject();
            w.WriteStartArray("excludedNodes");
            foreach (var p in s.ExcludedNodes) w.WriteStringValue(p);
            w.WriteEndArray();
            w.WriteStartArray("selectableTypes");
            foreach (var t in LayoutTypes.Selectable) w.WriteStringValue(LayoutTypes.ToName(t));
            w.WriteEndArray();
            w.WriteEndObject();
        }

        static void Arr(Utf8JsonWriter w, string name, params double[] v)
        {
            w.WriteStartArray(name);
            foreach (var x in v) w.WriteNumberValue(x);
            w.WriteEndArray();
        }

        static double R(double v) => Math.Round(v, 3);
    }
}
