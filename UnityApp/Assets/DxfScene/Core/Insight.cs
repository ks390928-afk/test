using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DxfScene.Core
{
    /// <summary>분석 기록 한 줄 (화면의 분석 도우미에 차례로 보임)</summary>
    public sealed class StoryLine
    {
        public string Text;
        public string Kind = "say"; // say: 보통 / region: 영역 하나 (Region 번호의 틀을 개요도에 그림) / ask: 사용자에게 부탁
        public int Region = -1;
        public StoryLine(string text, string kind = "say", int region = -1) { Text = text; Kind = kind; Region = region; }
    }

    /// <summary>판단이 애매해 사용자에게 묻는 것 하나 (규칙에 없는 블록 / 레이어)</summary>
    public sealed class Question
    {
        public string Kind;             // "block" / "layer"
        public string Name;             // 블록·레이어 이름 (묶은 질문이면 첫 이름)
        public List<string> Names = new List<string>(); // 답을 기억할 이름 모두 (같은 모양의 블록·레이어를 한 번에 물음)
        public List<Question> Parts;    // 묶은 질문의 원래 질문들 ([하나씩 묻기] 용, 묶지 않았으면 null)
        public string Text;             // 질문
        public string Detail;           // 근거 (개수·크기·지금 결과·안쪽 문자)
        public string Suggest;          // 추천 답 (요소 Id / ignore / skip)
        public string SuggestWhy;       // 추천 이유
        public List<string> Options = new List<string>(); // 버튼으로 보일 답 (요소 Id / ignore / skip)
        public int Count;               // 고른 영역 안의 개수 (블록 삽입 / 선)
        public double Score;            // 영향 크기 (정렬용)
        public double Length;           // 레이어: 선 길이 합 (mm)
        public double W, D;             // 블록: 크기 (m, W ≥ D)
        public double Purity;           // 레이어: 이 선으로 만든 물체 중 추천 요소 모양의 비율 (묶을지 판단)
        public List<(int Floor, double Z, List<Vec2> Segs)> Marks = new List<(int, double, List<Vec2>)>(); // 강조할 선 (층 번호, 층 높이 m, 장면 m 의 점 2개씩)
        public Bounds2 Bounds = Bounds2.Empty; // 강조 범위 (장면 m)
        public double MinZ, MaxZ;
        public List<SceneObject> Objects = new List<SceneObject>(); // 이것으로 만든 3D 물체 (노란색 점멸)
    }

    /// <summary>
    /// 분석 도우미: 분석 단계마다 실제 개수로 기록 문장을 만들고, 판단이 애매한 블록·레이어를 영향이 큰 순으로 고름.
    /// 인식은 규칙·형상 판별 그대로 (기계 학습 아님). 답은 LearnedRules 로 기억해 다음부터 규칙보다 먼저 적용
    /// </summary>
    public static class Insight
    {
        public const int MaxQuestions = 5; // 한 번에 묻는 수 (많으면 귀찮음)
        const int MaxMarkSegs = 20000;  // 질문 하나의 강조 선 상한

        public static string FloorName(int f) => f < 0 ? $"B{-f}" : $"{f}F";

        /// <summary>답 이름 (버튼 글자)</summary>
        public static string AnswerName(RuleSet rules, string id)
        {
            if (id == LearnedRules.Ignore) return "무시 (3D 로 안 만듦)";
            if (id == LearnedRules.Skip) return "지금 그대로 (다시 묻지 않음)";
            return rules.Find(id)?.Name ?? id;
        }

        // ------------------------------------------------------------
        // 기록 문장
        // ------------------------------------------------------------

        /// <summary>① 읽기 + 영역 검출 뒤의 기록</summary>
        public static List<StoryLine> AnalyzeStory(DxfSceneBuilder b)
        {
            var d = b.Drawing; var st = d.Stats; var rules = b.Rules;
            var list = new List<StoryLine>();
            string unit = d.UnitMm != 1 ? $" 도면 1 단위를 {d.UnitMm:0.###} mm 로 계산했습니다." : "";
            list.Add(new StoryLine($"도면을 읽었습니다. 도형 {d.EntityCount:N0}개, 레이어 {st.Layers:N0}개, 블록 정의 {st.BlockDefs:N0}개가 있습니다.{unit}"));

            if (rules.Learned.Count > 0)
            {
                var parts = new List<string>();
                if (st.LearnedInserts > 0) parts.Add($"블록 {st.LearnedInserts:N0}개");
                if (st.LearnedShapes > 0) parts.Add($"도형 {st.LearnedShapes:N0}개");
                string ign = st.IgnoredShapes + st.InsertsIgnored > 0 ? $", 무시하기로 한 도형·블록 {st.IgnoredShapes + st.InsertsIgnored:N0}개는 뺐습니다" : "";
                if (parts.Count > 0 || ign.Length > 0)
                    list.Add(new StoryLine($"이 도면에 기억한 답 {rules.Learned.Count}개를 먼저 적용했습니다: " + (parts.Count > 0 ? $"{string.Join("·", parts)}를 답대로 판정{ign}." : $"{ign.TrimStart(',', ' ')}.")));
            }

            if (st.Inserts > 0)
            {
                var cats = Top(st.ByCategory.Select(kv => (CatName(rules, kv.Key), kv.Value)), 3);
                string s = $"블록 {st.Inserts:N0}개를 살펴봤습니다. 이름·레이어 규칙으로 알아본 것 {st.InsertsByRule:N0}개" + (cats.Length > 0 ? $" ({cats})" : "")
                         + $", 분해해서 안쪽 선을 본 것 {st.InsertsExploded:N0}개";
                if (st.InsertsUnknown > 0) s += $", 도형이 너무 많아 그대로 둔 것 {st.InsertsUnknown:N0}개";
                list.Add(new StoryLine(s + "."));
            }

            var shapeCats = Top(d.Shapes.Where(x => x.Cat != null).GroupBy(x => x.Cat.Id).Select(g => (CatName(rules, g.Key), g.Count())), 4);
            list.Add(new StoryLine((d.Shapes.Count > 0 ? $"레이어 규칙으로 알아본 도형 {d.Shapes.Count:N0}개" + (shapeCats.Length > 0 ? $" ({shapeCats})" : "") + ". " : "레이어 규칙에 맞는 도형은 없었습니다. ")
                                   + $"규칙에 없는 선 {d.LooseSegs.Count:N0}개와 닫힌 도형 {d.LooseShapes.Count:N0}개는 모양을 보고 판단합니다."));

            var drops = new List<string>();
            if (st.DupLines > 0) drops.Add($"겹친 선 {st.DupLines:N0}개");
            if (st.XMarks > 0) drops.Add($"X 표시 {st.XMarks:N0}쌍");
            if (st.Circles > 0) drops.Add($"작은·큰 원 {st.Circles:N0}개");
            if (st.DimLines > 0) drops.Add($"치수·통심·중심선 {st.DimLines:N0}개");
            if (st.TextFrames > 0) drops.Add($"문자 틀 {st.TextFrames:N0}개");
            if (drops.Count > 0) list.Add(new StoryLine($"필요 없는 선을 걸러냈습니다: {string.Join(", ", drops)}."));

            var labels = b.Regions.Where(r => r.FloorLabel != null).Select(r => Short(r.FloorLabel)).Distinct().Take(6).ToList();
            list.Add(new StoryLine($"문자 {d.Texts.Count:N0}개를 읽었습니다." + (labels.Count > 0 ? $" 층 표기 {string.Join(", ", labels.Select(l => $"“{l}”"))} 를 찾았습니다." : "")));

            list.Add(new StoryLine($"선이 모인 곳을 보고 도면을 영역 {b.Regions.Count}개로 나눴습니다."));
            foreach (var r in b.Regions.Take(12))
            {
                string s = $"#{r.Index}: " + (r.Floor.HasValue ? $"{FloorName(r.Floor.Value)}" + (r.FloorLabel != null ? $" (“{Short(r.FloorLabel)}”)" : "") : "층 표기 없음");
                if (r.AltLabel != null) s += $", 안 “{Short(r.AltLabel)}”";
                if (r.HasFrame) s += ", 도면 틀";
                s += $" — 크기 {r.Bounds.Width * 0.001:N0} × {r.Bounds.Height * 0.001:N0} m";
                list.Add(new StoryLine(s, "region", r.Index));
            }
            if (b.Regions.Count > 12) list.Add(new StoryLine($"… 외 {b.Regions.Count - 12}개"));

            var need = b.NeedFloorInput();
            if (need.Count > 0) list.Add(new StoryLine($"층을 알 수 없는 영역: {string.Join(", ", need.Select(r => "#" + r.Index))}. 왼쪽에서 층 번호를 입력해 주세요.", "ask"));
            foreach (var kv in b.CandidatesByFloor().Where(k => k.Value.Count > 1))
                list.Add(new StoryLine($"{FloorName(kv.Key)} 에 안이 {kv.Value.Count}개 ({string.Join(", ", kv.Value.Select(r => "#" + r.Index))}) 있습니다. 쓸 안을 골라 주세요.", "ask"));
            list.Add(new StoryLine("층·안을 확인하고 [3D 생성] 을 눌러 주세요.", "ask"));
            return list;
        }

        /// <summary>③ 3D 생성 뒤의 기록. questions = 이어서 물을 질문 수</summary>
        public static List<StoryLine> BuildStory(SceneModel m, DxfSceneBuilder b, int questions)
        {
            var rules = b.Rules;
            var list = new List<StoryLine>();
            foreach (var f in m.Floors)
            {
                var objs = m.Objects.Where(o => o.Floor == f.Floor && o.Cat != null && o.Kind != ObjKind.Label && o.Cat.Id != "Slab" && o.Cat.Id != "Label").ToList();
                var cats = Top(objs.GroupBy(o => o.Cat.Name).Select(g => (g.Key, g.Count())), 5);
                list.Add(new StoryLine($"{FloorName(f.Floor)} (영역 #{f.Region?.Index}): 물체 {objs.Count:N0}개를 만들었습니다" + (cats.Length > 0 ? $" — {cats}." : "."), "region", f.Region?.Index ?? -1));
                var r = f.Region;
                if (r == null) continue;
                string how = r.AlignedBy == AlignKind.Pins ? $"점 맞춤으로 #{r.AlignRef} 에 맞췄습니다 (회전 {f.Rotation}°)."
                           : r.AlignedBy == AlignKind.Auto ? $"아래층의 벽·기둥과 가장 많이 겹치는 위치를 찾았습니다 (회전 {f.Rotation}°, 겹침 {Math.Round(r.AlignScore * 100)}%)."
                           : r.AlignedBy == AlignKind.Frame ? "도면 틀의 왼쪽 아래끼리 맞췄습니다."
                           : r.AlignedBy == AlignKind.LowerLeft ? "벽·기둥 범위의 왼쪽 아래끼리 맞췄습니다." : null;
                if (how != null) list.Add(new StoryLine($"{FloorName(f.Floor)} 위치: {how}"));
            }

            // 모양으로 추정한 것: 출처 "형상: …" 별 개수
            var shapes = m.Objects.Where(o => o.Source != null && o.Source.StartsWith("형상:") && o.Cat != null)
                .GroupBy(o => (Rx.ShapeName.Replace(o.Source.Substring(3).Trim(), ""), o.Cat.Name))
                .Select(g => ($"{g.Key.Item1} → {g.Key.Name}", g.Count()));
            var sh = Top(shapes, 7);
            if (sh.Length > 0) list.Add(new StoryLine($"규칙에 없는 선은 모양으로 추정했습니다: {sh}."));
            foreach (var l in m.Log)
            {
                var dm = Rx.DoorLog.Match(l);
                if (dm.Success) list.Add(new StoryLine($"{FloorName(int.Parse(dm.Groups[1].Value))}: 문 {dm.Groups[2].Value}개 중 {int.Parse(dm.Groups[3].Value) + int.Parse(dm.Groups[4].Value)}개를 가까운 벽에 맞췄습니다 (벽 사이 {dm.Groups[3].Value}개, 벽 방향 {dm.Groups[4].Value}개)."));
            }

            list.Add(new StoryLine(questions > 0
                ? $"판단이 애매한 것이 {questions}개 있습니다. 영향이 큰 것부터 하나씩 물어볼게요. 답은 이 도면에 기억해 두었다가 다시 열 때 먼저 적용합니다."
                : questions < 0 ? "[그만 묻기] 를 눌러 이 도면에서는 더 묻지 않습니다. 결과를 확인해 주세요." // -1 = 그만 묻기
                : "따로 여쭤볼 만큼 애매한 것은 찾지 못했습니다. 결과를 확인해 주세요.", questions > 0 ? "ask" : "say"));
            return list;
        }

        // ------------------------------------------------------------
        // 질문 고르기
        // ------------------------------------------------------------

        static readonly string[] BlockOptions = { "Equipment", "Rack", "Conveyor", "Desk", "Vehicle", "Column", "Door", LearnedRules.Ignore, LearnedRules.Skip };
        static readonly string[] LayerOptions = { "Wall", "Equipment", "Rack", "Conveyor", "Road", "Boundary", LearnedRules.Ignore, LearnedRules.Skip };

        /// <summary>③ 3D 생성 뒤, 고른 영역 안에서 판단이 애매한 블록·레이어 (영향이 큰 순, 최대 max 개)</summary>
        /// <summary>질문 키 (이번 작업에서 이미 답했거나 [나중에] 를 누른 것을 다시 묻지 않음)</summary>
        public static string Key(string kind, string name) => kind + ":" + name;

        /// <summary>
        /// 판단이 애매한 것 (영향이 큰 순, 최대 max).
        /// asked = 이번 작업에서 이미 답했거나 [나중에] 를 누른 것의 Key (다시 묻지 않음).
        /// 같은 모양 (같은 추천·같은 크기) 의 블록·레이어는 한 질문으로 묶고, 앞 질문과 같은 물체를 대부분 가리키는 질문은 뺌
        /// </summary>
        public static List<Question> Questions(SceneModel m, DxfSceneBuilder b, int max = MaxQuestions, ICollection<string> asked = null)
        {
            var d = b.Drawing; var rules = b.Rules;
            var floors = m.Floors.Where(f => f.Region != null).ToList();
            if (floors.Count == 0) return new List<Question>();
            var done = new HashSet<string>(asked ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var areas = floors.Select(f => f.Region.Bounds.Expand(Math.Max(f.Region.Bounds.Width, f.Region.Bounds.Height) * 0.002)).ToList();
            int FloorOf(Vec2 p) { for (int i = 0; i < areas.Count; i++) if (areas[i].Contains(p)) return i; return -1; }

            // 층별 물체 격자 (장면 m, 2m 칸, 물체 범위로 등록)
            var grids = floors.Select(f => new ObjGrid(m.Objects.Where(o => o.Floor == f.Floor && o.Cat != null && o.Kind != ObjKind.Label && o.Cat.Id != "Slab"))).ToList();
            var autoGrids = floors.Select(f => new ObjGrid(m.Objects.Where(o => o.Floor == f.Floor && o.Cat != null && o.Source != null && o.Source.StartsWith("형상:")))).ToList();
            var textGrid = new TextGrid(d.Texts);

            // ---- 블록 ----
            var blockQ = new List<(Question q, BlockStat s)>();
            foreach (var s in d.Blocks.Values)
            {
                if (rules.Learned.Get("block", s.Name) != null || done.Contains(Key("block", s.Name))) continue;
                double lng = Math.Max(s.Width, s.Depth), sht = Math.Min(s.Width, s.Depth);
                if (lng < 300 || lng > 20000) continue; // 기호·그릇 블록은 묻지 않음
                var q = new Question { Kind = "block", Name = s.Name, Names = { s.Name } };
                var inst = new List<(int fi, OrientedRect r)>();
                foreach (var r in s.Rects) { int fi = FloorOf(r.Center); if (fi >= 0) inst.Add((fi, r)); }
                if (inst.Count == 0 || (inst.Count < 2 && !s.Unknown)) continue;
                q.Count = inst.Count;
                q.Score = inst.Count * Math.Max(s.Width * s.Depth * 1e-6, 0.25);
                if (q.Score < 2 && !s.Unknown) continue; // 작은 기호가 몇 개뿐이면 묻지 않음 (영향이 작음)
                blockQ.Add((q, s));
            }
            // 다른 후보 블록 안에 든 블록은 바깥 블록을 물음. 묶을 것을 생각해 넉넉히 채움
            var names = new HashSet<string>(blockQ.Select(x => x.s.Name), StringComparer.OrdinalIgnoreCase);
            blockQ = blockQ.Where(x => x.s.Parent == null || !names.Contains(x.s.Parent)).OrderByDescending(x => x.q.Score).Take(max * 4).ToList();
            foreach (var (q, s) in blockQ) FillBlock(q, s, rules, floors, areas, grids, textGrid);

            // ---- 레이어 ----
            var byLayer = new Dictionary<string, LayerAcc>(StringComparer.OrdinalIgnoreCase);
            foreach (var sg in d.LooseSegs)
            {
                var mid = (sg.A + sg.B) * 0.5;
                int fi = FloorOf(mid);
                if (fi < 0) continue;
                string ly = sg.Layer ?? "0";
                if (!byLayer.TryGetValue(ly, out var acc)) byLayer[ly] = acc = new LayerAcc();
                acc.Count++; acc.Length += (sg.B - sg.A).Length;
                var f = floors[fi];
                var a = f.ToScene(sg.A); var c = f.ToScene(sg.B);
                if (acc.Segs.Count < MaxMarkSegs * 2) { acc.Segs.Add((fi, a)); acc.Segs.Add((fi, c)); }
                var o = autoGrids[fi].At(f.ToScene(mid));
                if (o != null) acc.Objs.Add(o);
            }
            var layerQ = new List<Question>();
            foreach (var kv in byLayer)
            {
                string ly = kv.Key; var acc = kv.Value;
                if (rules.Learned.Get("layer", ly) != null || done.Contains(Key("layer", ly)) || ly == "0" || ly.Equals("DEFPOINTS", StringComparison.OrdinalIgnoreCase)) continue;
                if (acc.Count < 30 || (acc.Objs.Count < 3 && acc.Count < 300)) continue;
                var q = new Question { Kind = "layer", Name = ly, Names = { ly }, Count = acc.Count, Length = acc.Length, Score = acc.Objs.Count * 3 + acc.Count * 0.02 };
                FillLayer(q, acc, rules, floors);
                layerQ.Add(q);
            }

            // ---- 같은 모양끼리 묶기 ----
            // 블록: 추천이 같고 크기가 같은 (5% 또는 5cm 안) 블록 = 이름만 다른 같은 물체
            var blocks = GroupBy(blockQ.Select(x => x.q).OrderByDescending(q => q.Score).ToList(),
                (a, c) => a.Suggest == c.Suggest && Near(a.W, c.W) && Near(a.D, c.D), rules);
            // 레이어: 추천 요소가 같고 거의 그 모양만 (80% 이상) 나온 레이어. 모양이 섞인 레이어는 하나씩 물음
            var layers = GroupBy(layerQ.OrderByDescending(q => q.Score).ToList(),
                (a, c) => a.Suggest == c.Suggest && a.Suggest != LearnedRules.Skip && a.Suggest != LearnedRules.Ignore && a.Purity >= 0.8 && c.Purity >= 0.8, rules);

            // ---- 영향이 큰 순, 추천이 '지금 그대로' (모양이 섞임·얇은 선) 인 것과 앞 질문과 같은 물체를 절반 이상 가리키는 것은 뺌 ----
            // (블록 = 삽입 수 × 면적 ㎡, 레이어 = 이 선으로 추정한 물체 × 3 + 선 수 × 0.02. 묶은 질문은 합)
            var all = new List<Question>();
            var seen = new HashSet<SceneObject>();
            foreach (var q in blocks.Concat(layers).OrderByDescending(q => q.Score))
            {
                if (all.Count >= max) break;
                if (q.Suggest == LearnedRules.Skip) continue; // 지금 결과를 두는 것이 추천이면 묻지 않음
                if (q.Objects.Count > 0 && q.Objects.Count(seen.Contains) >= q.Objects.Count * 0.5) continue;
                foreach (var o in q.Objects) seen.Add(o);
                all.Add(q);
            }
            foreach (var q in all) { Finish(q, floors, rules); if (q.Parts != null) foreach (var p in q.Parts) Finish(p, floors, rules); }
            return all;
        }

        static bool Near(double a, double b) => Math.Abs(a - b) <= Math.Max(0.05, Math.Max(a, b) * 0.05);

        /// <summary>같다고 본 질문끼리 묶음 (점수 순서 유지, 묶음은 첫 질문 자리)</summary>
        static List<Question> GroupBy(List<Question> qs, Func<Question, Question, bool> same, RuleSet rules)
        {
            var groups = new List<List<Question>>();
            foreach (var q in qs)
            {
                var g = groups.FirstOrDefault(x => same(x[0], q));
                if (g != null) g.Add(q); else groups.Add(new List<Question> { q });
            }
            return groups.Select(g => g.Count == 1 ? g[0] : Merge(g, rules)).ToList();
        }

        /// <summary>여러 질문을 하나로 (답은 모든 이름에 적용)</summary>
        static Question Merge(List<Question> g, RuleSet rules)
        {
            var f = g[0];
            var q = new Question
            {
                Kind = f.Kind, Name = f.Name, Names = g.SelectMany(x => x.Names).ToList(), Parts = g,
                Suggest = f.Suggest, Options = f.Options.ToList(),
                Count = g.Sum(x => x.Count), Score = g.Sum(x => x.Score), Length = g.Sum(x => x.Length), W = f.W, D = f.D,
            };
            foreach (var x in g)
                foreach (var mk in x.Marks) AddMark(q, mk.Floor, mk.Z, mk.Segs);
            q.Objects = g.SelectMany(x => x.Objects).Distinct().ToList();
            string list = NameList(q.Names);
            string cur = q.Objects.Count > 0 ? Top(q.Objects.GroupBy(o => o.Cat.Name).Select(x => (x.Key, x.Count())), 3) : null;
            if (q.Kind == "layer")
            {
                q.Text = $"레이어 {list} 의 선은 무엇인가요?";
                q.Detail = $"규칙에 없는 레이어 {q.Names.Count}개입니다. 고른 영역에 선 {q.Count:N0}개 (모두 {q.Length * 0.001:N0} m)."
                         + (cur != null ? $" 이 선으로 추정한 것: {cur}." : "")
                         + " 모양이 같아 한 번에 묻습니다 (답은 모든 레이어에 적용).";
                q.SuggestWhy = f.SuggestWhy;
            }
            else
            {
                q.Text = $"블록 {list} 의 종류를 알려 주세요.";
                q.Detail = $"이름만 다르고 크기가 같은 블록 {q.Names.Count}종, 고른 영역에 모두 {q.Count:N0}개 (크기 {f.W:0.##} × {f.D:0.##} m)."
                         + (cur != null ? $" 지금 결과: {cur}." : " 지금은 이 블록으로 3D 물체를 만들지 않았습니다.")
                         + " 한 번에 묻습니다 (답은 모든 블록에 적용).";
                q.SuggestWhy = f.SuggestWhy;
            }
            return q;
        }

        /// <summary>“A”·“B”·“C” 등 n개</summary>
        public static string NameList(IList<string> names, int show = 3)
        {
            string s = string.Join("·", names.Take(show).Select(n => $"“{n}”"));
            return names.Count > show ? $"{s} 등 {names.Count}개" : s;
        }

        /// <summary>답 메시지의 주어 (레이어 “A” 의 선 / 블록 “A”·“B”)</summary>
        public static string Subject(Question q) =>
            q.Kind == "layer" ? $"레이어 {NameList(q.Names)} 의 선" : $"블록 {NameList(q.Names)}";

        sealed class LayerAcc
        {
            public int Count; public double Length;
            public List<(int fi, Vec2 p)> Segs = new List<(int, Vec2)>();
            public HashSet<SceneObject> Objs = new HashSet<SceneObject>();
        }

        static void FillBlock(Question q, BlockStat s, RuleSet rules, List<SceneFloor> floors, List<Bounds2> areas, List<ObjGrid> grids, TextGrid texts)
        {
            q.Text = $"블록 “{s.Name}” 의 종류를 알려 주세요.";
            var objs = new HashSet<SceneObject>();
            var textCount = new Dictionary<string, int>();
            int sampled = 0;
            foreach (var r in s.Rects)
            {
                int fi = -1;
                for (int i = 0; i < areas.Count; i++) if (areas[i].Contains(r.Center)) { fi = i; break; }
                if (fi < 0) continue;
                var f = floors[fi];
                // 장면 좌표의 삽입 범위 + 강조 선 (외곽 4변)
                var sr = new OrientedRect { Center = f.ToScene(r.Center), Width = r.Width * 0.001, Depth = r.Depth * 0.001, Rotation = r.Rotation + f.Rotation * Math.PI / 180 };
                var cs = sr.Corners();
                AddMark(q, f.Floor, f.Elevation, new List<Vec2> { cs[0], cs[1], cs[1], cs[2], cs[2], cs[3], cs[3], cs[0] });
                foreach (var o in grids[fi].Inside(sr, 0.05)) objs.Add(o);
                if (sampled++ < 200)
                    foreach (var t in texts.Inside(r))
                    {
                        string k = t.Text.Replace("\n", " ").Trim();
                        if (k.Length == 0 || k.Length > 24 || Rx.Numeric.IsMatch(k)) continue;
                        textCount[k] = (textCount.TryGetValue(k, out var n) ? n : 0) + 1;
                    }
            }
            q.Objects = objs.ToList();
            double w = s.Width * 0.001, dp = s.Depth * 0.001, lng = Math.Max(w, dp), sht = Math.Min(w, dp);
            q.W = lng; q.D = sht;
            string det = $"고른 영역에 {q.Count:N0}개 (크기 {Math.Max(w, dp):0.##} × {Math.Min(w, dp):0.##} m).";
            if (s.Unknown) det += " 안쪽 도형이 많아 분해하지 않고 미분류 블록 (숨김) 으로 두었습니다.";
            else if (q.Objects.Count == 0) det += " 지금은 이 블록으로 3D 물체를 만들지 않았습니다.";
            else det += $" 지금 결과: {Top(q.Objects.GroupBy(o => o.Cat.Name).Select(g => (g.Key, g.Count())), 3)}.";
            var top = textCount.OrderByDescending(kv => kv.Value).FirstOrDefault();
            if (top.Key != null && top.Value >= Math.Max(2, Math.Min(q.Count, 200) * 0.3)) det += $" 안쪽에 “{top.Key}” 문자가 자주 있습니다.";
            else if (top.Key != null) det += $" 안쪽 문자 예: “{top.Key}”.";
            q.Detail = det;

            // 추천: 안쪽 문자가 요소 문자 규칙에 맞으면 그 요소 → 얇은 선 → 지금 결과의 대부분 → 크기·모양
            var tc = top.Key != null ? rules.ByText(top.Key) : null;
            var cur = Dominant(q.Objects, rules, c => c.Mode != BuildMode.Flat && c.Mode != BuildMode.Wall && c.Mode != BuildMode.Fence && c.Id != "Unknown");
            if (tc != null && tc.Mode != BuildMode.Flat && tc.Mode != BuildMode.Wall && tc.Id != "Label" && tc.Id != "Zone")
            { q.Suggest = tc.Id; q.SuggestWhy = $"안쪽 문자 “{top.Key}” 가 ‘{tc.Name}’ 규칙에 맞음"; }
            else if (sht < 0.25 && lng >= 0.6) { q.Suggest = LearnedRules.Skip; q.SuggestWhy = "얇은 선 모양 (벽·창 기호일 수 있음)"; }
            else if (cur != null && cur.Value.n >= Math.Max(3, q.Count * 0.5)) { q.Suggest = cur.Value.cat.Id; q.SuggestWhy = $"지금 결과의 대부분이 ‘{cur.Value.cat.Name}’"; }
            else if (lng >= 2.5 && lng >= sht * 3.5) { q.Suggest = "Conveyor"; q.SuggestWhy = "가늘고 긴 모양"; }
            else if (lng <= 0.6) { q.Suggest = LearnedRules.Ignore; q.SuggestWhy = "0.6 m 이하의 작은 기호로 보임"; }
            else if (q.Count >= 6 && lng <= 3) { q.Suggest = "Rack"; q.SuggestWhy = $"같은 크기가 {q.Count}개 반복"; }
            else { q.Suggest = "Equipment"; q.SuggestWhy = "설비 정도의 크기"; }
            q.Options.AddRange(BlockOptions);
        }

        static void FillLayer(Question q, LayerAcc acc, RuleSet rules, List<SceneFloor> floors)
        {
            q.Text = $"레이어 “{q.Name}” 의 선은 무엇인가요?";
            for (int i = 0; i + 1 < acc.Segs.Count; i += 2)
                AddMark(q, floors[acc.Segs[i].fi].Floor, floors[acc.Segs[i].fi].Elevation, new List<Vec2> { acc.Segs[i].p, acc.Segs[i + 1].p });
            q.Objects = acc.Objs.ToList();
            string det = $"규칙에 없는 레이어입니다. 고른 영역에 선 {acc.Count:N0}개 (모두 {acc.Length * 0.001:N0} m).";
            int wall = q.Objects.Count(o => o.Cat.Mode == BuildMode.Wall), eq = q.Objects.Count(o => o.Cat.Id == "EquipmentAuto");
            det += q.Objects.Count > 0 ? $" 이 선으로 추정한 것: {Top(q.Objects.GroupBy(o => o.Cat.Name).Select(g => (g.Key, g.Count())), 3)}." : " 이 선으로는 3D 물체를 만들지 않았습니다.";
            q.Detail = det;
            int n = Math.Max(1, q.Objects.Count);
            var cur = Dominant(q.Objects, rules, c => true);
            if (wall >= 3 && wall >= n * 0.6) { q.Suggest = "Wall"; q.SuggestWhy = "평행선 쌍 (벽 모양) 이 대부분"; q.Purity = wall / (double)n; }
            else if (eq >= 3 && eq >= n * 0.6) { q.Suggest = "Equipment"; q.SuggestWhy = "닫힌 도형·선 덩어리 (설비 모양) 가 대부분"; q.Purity = eq / (double)n; }
            else if (cur != null && cur.Value.n >= 3 && cur.Value.n >= n * 0.6) { q.Suggest = cur.Value.cat.Id; q.SuggestWhy = $"이 선으로 만든 것의 대부분이 ‘{cur.Value.cat.Name}’"; q.Purity = cur.Value.n / (double)n; }
            else { q.Suggest = LearnedRules.Skip; q.SuggestWhy = "여러 모양이 섞여 있음"; }
            q.Options.AddRange(LayerOptions);
        }

        /// <summary>없는 요소는 빼고, 추천 답은 맨 앞에. 강조 범위·높이</summary>
        static void Finish(Question q, List<SceneFloor> floors, RuleSet rules)
        {
            q.Options = q.Options.Where(o => o == LearnedRules.Ignore || o == LearnedRules.Skip || rules.Find(o) != null).Distinct().ToList();
            if (q.Suggest != null && (q.Suggest == LearnedRules.Ignore || q.Suggest == LearnedRules.Skip || rules.Find(q.Suggest) != null))
            { q.Options.Remove(q.Suggest); q.Options.Insert(0, q.Suggest); }
            else q.Suggest = null;
            q.MinZ = double.MaxValue; q.MaxZ = double.MinValue;
            foreach (var mk in q.Marks) { q.MinZ = Math.Min(q.MinZ, mk.Z); q.MaxZ = Math.Max(q.MaxZ, mk.Z + rules.StoryHeight * 0.5); }
            foreach (var o in q.Objects) q.Bounds.Add(o.Poly != null ? Bounds2.Of(o.Poly) : o.Rect.Bounds);
            if (q.MinZ > q.MaxZ) { q.MinZ = 0; q.MaxZ = 1; }
        }

        static void AddMark(Question q, int floor, double z, List<Vec2> segs)
        {
            int k = q.Marks.FindIndex(x => x.Floor == floor);
            if (k < 0) { q.Marks.Add((floor, z, new List<Vec2>())); k = q.Marks.Count - 1; }
            var l = q.Marks[k].Segs;
            if (l.Count >= MaxMarkSegs * 2) return;
            l.AddRange(segs);
            foreach (var p in segs) q.Bounds.Add(p);
        }

        // ------------------------------------------------------------
        // 다시 읽은 뒤 층·안 선택 이어받기
        // ------------------------------------------------------------

        /// <summary>
        /// 다시 읽기 (기억한 답 반영) 전의 영역 선택을 새 영역으로 옮김 (범위가 90% 이상 겹치는 영역끼리).
        /// 모든 선택 영역을 찾으면 새 선택 (층 → 영역) 을, 못 찾으면 null
        /// </summary>
        public static Dictionary<int, Region> CarryOver(List<Region> old, Dictionary<int, Region> oldSel, List<Region> now)
        {
            var map = new Dictionary<int, Region>();
            foreach (var o in old)
            {
                Region best = null; double bestIou = 0;
                foreach (var n in now)
                {
                    double iou = Iou(o.Bounds, n.Bounds);
                    if (iou > bestIou) { bestIou = iou; best = n; }
                }
                if (best != null && bestIou >= 0.9 && !map.Values.Contains(best)) map[o.Index] = best;
            }
            foreach (var o in old)
            {
                if (!map.TryGetValue(o.Index, out var n)) continue;
                n.Include = o.Include; n.UserFloor = o.UserFloor; n.Offset = o.Offset; n.Rotation = o.Rotation;
                n.Pins = o.Pins.Where(p => map.ContainsKey(p.RefIndex)).Select(p => new AlignPin { Here = p.Here, RefIndex = map[p.RefIndex].Index, There = p.There }).ToList();
            }
            var sel = new Dictionary<int, Region>();
            foreach (var kv in oldSel)
            {
                if (!map.TryGetValue(kv.Value.Index, out var n)) return null;
                sel[kv.Key] = n;
            }
            return sel;
        }

        static double Iou(Bounds2 a, Bounds2 b)
        {
            double ix = Math.Min(a.MaxX, b.MaxX) - Math.Max(a.MinX, b.MinX), iy = Math.Min(a.MaxY, b.MaxY) - Math.Max(a.MinY, b.MinY);
            if (ix <= 0 || iy <= 0) return 0;
            double i = ix * iy;
            return i / (a.Area + b.Area - i);
        }

        // ------------------------------------------------------------
        // 도우미
        // ------------------------------------------------------------

        static class Rx
        {
            public static readonly Regex ShapeName = new Regex(@"\s*\(.*\)\s*$", RegexOptions.Compiled);
            public static readonly Regex DoorLog = new Regex(@"^(-?\d+)층 문 (\d+)개: 벽 사이에 맞춤 (\d+)개, 벽 방향에 맞춤 (\d+)개", RegexOptions.Compiled);
            public static readonly Regex Numeric = new Regex(@"^[\d\s\.\,\-\+%@=/~:()X×xØ∅]*$", RegexOptions.Compiled);
        }

        static string CatName(RuleSet rules, string id) => rules.Find(id)?.Name ?? id;

        /// <summary>물체의 가장 많은 요소 (자동 추정 요소는 원래 요소로: 벽 (자동 추정) → 벽, 설비 (형상 추정) → 설비)</summary>
        static (Category cat, int n)? Dominant(List<SceneObject> objs, RuleSet rules, Func<Category, bool> filter)
        {
            var g = objs.Where(o => o.Cat != null)
                .Select(o => o.Cat.Id == "WallAuto" ? rules.Find("Wall") ?? o.Cat : o.Cat.Id == "EquipmentAuto" ? rules.Find("Equipment") ?? o.Cat : o.Cat)
                .Where(filter).GroupBy(c => c).OrderByDescending(x => x.Count()).FirstOrDefault();
            return g == null ? ((Category, int)?)null : (g.Key, g.Count());
        }

        /// <summary>"벽 392, 문 40, …" (많은 순 n 개)</summary>
        static string Top(IEnumerable<(string name, int n)> items, int n)
            => string.Join(", ", items.Where(x => x.n > 0).OrderByDescending(x => x.n).Take(n).Select(x => $"{x.name} {x.n:N0}"));

        static string Short(string s)
        {
            s = (s ?? "").Replace("\n", " ").Trim();
            return s.Length > 20 ? s.Substring(0, 20) + "…" : s;
        }

        static bool InRect(OrientedRect r, Vec2 p, double margin)
        {
            var d = p - r.Center;
            double c = Math.Cos(r.Rotation), s = Math.Sin(r.Rotation);
            double lx = d.X * c + d.Y * s, ly = -d.X * s + d.Y * c;
            return Math.Abs(lx) <= r.Width * 0.5 + margin && Math.Abs(ly) <= r.Depth * 0.5 + margin;
        }

        /// <summary>물체 격자 (장면 m, 2m 칸). 점을 덮는 물체 / 사각형 안에 중심이 든 물체 찾기</summary>
        sealed class ObjGrid
        {
            const double G = 2.0;
            readonly Dictionary<long, List<(SceneObject o, Bounds2 b)>> _g = new Dictionary<long, List<(SceneObject, Bounds2)>>();
            static long Key(long x, long y) => x * 1000003L + y;

            public ObjGrid(IEnumerable<SceneObject> objs)
            {
                foreach (var o in objs)
                {
                    var b = o.Poly != null ? Bounds2.Of(o.Poly) : o.Rect.Bounds;
                    if (!b.Valid || b.Width > 200 || b.Height > 200) continue; // 아주 큰 면 (바닥·도로) 은 빼고
                    for (long x = (long)Math.Floor(b.MinX / G); x <= (long)Math.Floor(b.MaxX / G); x++)
                        for (long y = (long)Math.Floor(b.MinY / G); y <= (long)Math.Floor(b.MaxY / G); y++)
                        {
                            if (!_g.TryGetValue(Key(x, y), out var l)) _g[Key(x, y)] = l = new List<(SceneObject, Bounds2)>();
                            l.Add((o, b));
                        }
                }
            }

            /// <summary>점 p 를 덮는 물체 (가장 작은 것). 없으면 null</summary>
            public SceneObject At(Vec2 p)
            {
                if (!_g.TryGetValue(Key((long)Math.Floor(p.X / G), (long)Math.Floor(p.Y / G)), out var l)) return null;
                SceneObject best = null; double area = double.MaxValue;
                foreach (var (o, b) in l)
                {
                    if (!b.Expand(0.05).Contains(p) || b.Area >= area) continue;
                    bool inside = o.Poly != null ? PolygonUtil.PointInPolygon(o.Poly, p) || b.Width < 0.3 || b.Height < 0.3 : InRect(o.Rect, p, 0.05);
                    if (inside) { best = o; area = b.Area; }
                }
                return best;
            }

            /// <summary>사각형 r 안에 중심이 든 물체</summary>
            public IEnumerable<SceneObject> Inside(OrientedRect r, double margin)
            {
                var rb = r.Bounds.Expand(margin);
                var seen = new HashSet<SceneObject>();
                for (long x = (long)Math.Floor(rb.MinX / G); x <= (long)Math.Floor(rb.MaxX / G); x++)
                    for (long y = (long)Math.Floor(rb.MinY / G); y <= (long)Math.Floor(rb.MaxY / G); y++)
                        if (_g.TryGetValue(Key(x, y), out var l))
                            foreach (var (o, b) in l)
                                if (seen.Add(o) && rb.Contains(b.Center) && InRect(r, b.Center, margin)) yield return o;
            }
        }

        /// <summary>문자 격자 (도면 mm, 5m 칸)</summary>
        sealed class TextGrid
        {
            const double G = 5000;
            readonly Dictionary<long, List<TextItem>> _g = new Dictionary<long, List<TextItem>>();
            static long Key(long x, long y) => x * 1000003L + y;

            public TextGrid(List<TextItem> texts)
            {
                foreach (var t in texts)
                {
                    long k = Key((long)Math.Floor(t.Pos.X / G), (long)Math.Floor(t.Pos.Y / G));
                    if (!_g.TryGetValue(k, out var l)) _g[k] = l = new List<TextItem>();
                    l.Add(t);
                }
            }

            public IEnumerable<TextItem> Inside(OrientedRect r)
            {
                var b = r.Bounds;
                for (long x = (long)Math.Floor(b.MinX / G); x <= (long)Math.Floor(b.MaxX / G); x++)
                    for (long y = (long)Math.Floor(b.MinY / G); y <= (long)Math.Floor(b.MaxY / G); y++)
                        if (_g.TryGetValue(Key(x, y), out var l))
                            foreach (var t in l) if (b.Contains(t.Pos) && InRect(r, t.Pos, 0)) yield return t;
            }
        }
    }
}
