using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DxfScene.Core;
using DxfScene.Core.Export;

/// <summary>
/// 코어 처리 검증용 콘솔 도구 (Unity 없이 실행)
/// 사용법: DxfSceneCli &lt;rules.json&gt; &lt;drawing.dxf|dwg&gt; [출력.json] [영역번호들(쉼표)]
/// </summary>
class Program
{
    static int Main(string[] args)
    {
        if (args.Length < 2) { Console.WriteLine("usage: DxfSceneCli <rules.json> <drawing.dxf|dwg> [out.json] [regions]"); return 1; }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var rules = RuleSet.LoadFile(args[0]);
        // LEARNED=파일: 기억한 답 (LearnedRules.json) 적용. STORY=1: 분석 기록·질문 출력
        var learned = Environment.GetEnvironmentVariable("LEARNED");
        if (!string.IsNullOrEmpty(learned)) rules.Learned = LearnedBook.Load(learned).For(LearnedBook.FileHash(args[1]), Path.GetFileName(args[1]));
        bool story = Environment.GetEnvironmentVariable("STORY") != null;
        // ISO=1: 큰 도형의 고립 판정 과정을 출력
        if (Environment.GetEnvironmentVariable("ISO") != null) Recognizer.Trace = s => Console.WriteLine("  " + s);
        if (Environment.GetEnvironmentVariable("ISO") != null) DxfFlattener.Trace = s => Console.WriteLine("  " + s);
        // DOORTRACE=1: 문을 벽에 맞추는 과정을 출력
        if (Environment.GetEnvironmentVariable("DOORTRACE") != null) DoorFitter.Trace = s => Console.WriteLine("  " + s);
        var b = new DxfSceneBuilder(rules);
        // 환경 변수 UNIT = 도면 1 단위가 몇 mm 인지 (기본 1)
        double unit = double.TryParse(Environment.GetEnvironmentVariable("UNIT"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var u) && u > 0 ? u : 1;
        b.Analyze(args[1], s => Console.WriteLine($"[{sw.ElapsedMilliseconds,6}ms] {s}"), unit);
        if (story) foreach (var l in Insight.AnalyzeStory(b)) Console.WriteLine($"  [기록{(l.Region >= 0 ? " #" + l.Region : "")}] {l.Text}");
        var d = b.Drawing;
        Console.WriteLine($"entities={d.EntityCount} shapes={d.Shapes.Count} inserts={d.Inserts.Count} texts={d.Texts.Count} marks={d.Marks.Count} warnings={d.Warnings.Count}");
        foreach (var w in d.Warnings.Take(5)) Console.WriteLine("  warn: " + w);
        if (Environment.GetEnvironmentVariable("DEBUGMARKS") != null)
            foreach (var m in d.Marks.Where(m => !m.IsSegment).OrderByDescending(m => (m.B.X - m.A.X) * (m.B.Y - m.A.Y)).Take(8))
                Console.WriteLine($"  bigbox {m.A} {m.B}");
        if (Environment.GetEnvironmentVariable("DEBUGMARKS") != null)
            foreach (var m in d.Marks.Where(m => m.IsSegment).OrderByDescending(m => (m.B - m.A).Length).Take(5))
                Console.WriteLine($"  bigseg {m.A} {m.B}");
        if (Environment.GetEnvironmentVariable("DEBUGMARKS") != null) foreach (var t in d.Texts.OrderByDescending(t => t.Height).Take(6)) Console.WriteLine($"  bigtext {t.Height:F0} {t.Layer} {t.Pos} [{t.Text.Replace("\n"," ")}]");
        foreach (var i in d.Inserts.Where(i=>i.Cat?.Id=="Unknown")) Console.WriteLine($"  unknown {i.Block} {i.Rect.Center} {i.Rect.Width:F0}x{i.Rect.Depth:F0}");
        var dl = Environment.GetEnvironmentVariable("DUMPLOOSE");
        if (dl != null)
            using (var w = new StreamWriter(dl))
            {
                foreach (var m in d.LooseSegs) w.WriteLine($"S {m.A.X:F0} {m.A.Y:F0} {m.B.X:F0} {m.B.Y:F0}");
                foreach (var t in d.Texts) w.WriteLine($"T {t.Pos.X:F0} {t.Pos.Y:F0} {t.Height:F0} {t.Text.Replace("\n", " ").Replace(" ", "_")}");
            }
        var dm = Environment.GetEnvironmentVariable("DUMPMARKS");
        if (dm != null)
            using (var w = new StreamWriter(dm))
                foreach (var m in d.Marks) w.WriteLine($"{(m.IsSegment ? 1 : 0)} {m.A.X:F0} {m.A.Y:F0} {m.B.X:F0} {m.B.Y:F0}");
        Console.WriteLine("Regions:");
        foreach (var r in b.Regions) Console.WriteLine("  " + r);

        // 영역 선택: 인자로 지정, 없으면 층별 첫 번째 후보 (층 미상은 1층부터 차례로)
        var sel = new Dictionary<int, Region>();
        if (args.Length >= 4)
        {
            int f = 1;
            foreach (var s in args[3].Split(','))
            {
                var r = b.Regions.First(x => x.Index == int.Parse(s));
                int fl = r.Floor ?? f;
                while (sel.ContainsKey(fl)) fl++;
                sel[fl] = r; f = fl + 1;
            }
        }
        else
        {
            foreach (var kv in b.CandidatesByFloor()) sel[kv.Key] = kv.Value[0];
            if (sel.Count == 0 && b.Regions.Count > 0) sel[1] = b.Regions[0];
        }
        // ROT=<도> 이면 모든 층을 그만큼 회전 (층·안 확인 화면의 회전과 같음)
        if (int.TryParse(Environment.GetEnvironmentVariable("ROT"), out int rotDeg)) foreach (var r in sel.Values) r.Rotation = rotDeg;
        // PINS="2:x,y>1:x,y;2:x,y>1:x,y" 이면 점 맞춤 (영역 2 의 점 x,y ↔ 영역 1 의 점, 도면 좌표 mm)
        foreach (var pin in (Environment.GetEnvironmentVariable("PINS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var lr = pin.Split('>'); var h = lr[0].Split(':'); var t = lr[1].Split(':');
            var hp = h[1].Split(',').Select(double.Parse).ToArray(); var tp = t[1].Split(',').Select(double.Parse).ToArray();
            b.Regions.First(x => x.Index == int.Parse(h[0])).Pins.Add(new AlignPin { Here = new Vec2(hp[0], hp[1]), RefIndex = int.Parse(t[0]), There = new Vec2(tp[0], tp[1]) });
        }
        var model = b.Build(sel, s => Console.WriteLine($"[{sw.ElapsedMilliseconds,6}ms] {s}"));
        if (story)
        {
            // ASKED="layer:A;block:B" = 이번 작업에서 이미 답했거나 [나중에] 를 누른 것
            var asked = (Environment.GetEnvironmentVariable("ASKED") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
            var qs = Insight.Questions(model, b, Insight.MaxQuestions, asked);
            Console.WriteLine($"[{sw.ElapsedMilliseconds,6}ms] 질문 {qs.Count}개");
            foreach (var l in Insight.BuildStory(model, b, qs.Count)) Console.WriteLine($"  [기록] {l.Text}");
            foreach (var q in qs)
                Console.WriteLine($"  [질문 {q.Kind}] {q.Text} {q.Detail} → 추천 {q.Suggest} ({q.SuggestWhy}) / 선 {q.Marks.Sum(x => x.Segs.Count / 2)} 물체 {q.Objects.Count} 점수 {q.Score:F1}{(q.Parts != null ? $" (묶음 {q.Parts.Count})" : "")}");
        }
        // TALL=<m> 이면 이 높이보다 높은 물체와 그 안의 문자 (높이 문자 확인용)
        if (double.TryParse(Environment.GetEnvironmentVariable("TALL"), out var tall))
            foreach (var o in model.Objects.Where(o => o.Height > tall && o.Cat != null && o.Cat.Id != "Slab"))
            {
                var bb = o.Poly != null ? Bounds2.Of(o.Poly) : o.Rect.Bounds;
                var f = model.Floors.FirstOrDefault(x => x.Floor == o.Floor);
                var ts = f == null ? new List<string>() : b.Drawing.Texts.Where(t => bb.Expand(0.2).Contains(f.ToScene(t.Pos))).Select(t => t.Text.Replace("\n", " ")).Take(8).ToList();
                Console.WriteLine($"  tall {o.Height:0.##}m {o.Cat.Id} [{o.Source}] {bb.Width:0.##}x{bb.Height:0.##} at ({bb.Center.X:0.#},{bb.Center.Y:0.#}) floor {o.Floor} texts: {string.Join(" | ", ts)}");
            }
        foreach (var l in model.Log) Console.WriteLine("  " + l);
        foreach (var f in model.Floors) Console.WriteLine($"  floor {f.Floor}: #{f.Region?.Index} rot {f.Rotation} offset ({f.Offset.X:F3}, {f.Offset.Y:F3}) {f.Region?.AlignedBy}");
        foreach (var kv in model.CountByCategory().OrderByDescending(k => k.Value)) Console.WriteLine($"  {kv.Key,-18} {kv.Value}");
        Console.WriteLine($"total {sw.ElapsedMilliseconds}ms");

        if (args.Length >= 3) Dump(model, b, args[2]);

        // RAW=<경로> 이면 선택 영역의 원본 도형을 장면 좌표 (m) 로 출력 (인식 결과 비교용)
        var raw = Environment.GetEnvironmentVariable("RAW");
        if (raw != null) DumpRaw(model, d, raw);

        // LAYOUT=<경로> 이면 Layout JSON 출력 (Dxf2Json 형식)
        var lay = Environment.GetEnvironmentVariable("LAYOUT");
        if (lay != null)
        {
            var ls = LayoutExportSettings.FromRules(rules);
            // 요소 트리 경로별 모델 지정 (nodeModels) 을 화면과 같게 적용
            // 겹친 요소 숨기기 (hideContained) 가 켜져 있으면 화면처럼 흡수된 물체를 뺌
            var absorbed = ls.HideContained ? Containment.Absorbed(model, ls.ContainRatio) : null;
            if (absorbed != null)
                Console.WriteLine($"겹친 요소 숨기기 ({ls.ContainRatio:0.##}): {absorbed.Count}개 (" +
                    string.Join(", ", absorbed.GroupBy(o => o.Cat.Name).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")) + ")");
            var doc = LayoutExporter.Build(model, Path.GetFileName(args[1]), ls, DateTime.Now, null, absorbed);
            File.WriteAllText(lay, LayoutJson.Serialize(doc, Environment.GetEnvironmentVariable("ONELINE") != "0"), new UTF8Encoding(false));
            Console.WriteLine("layout: " + string.Join(" ", doc.CountByType().Select(kv => $"T{kv.Key}={kv.Value}")));
            // DRAFT=1 (또는 설정 useDraft) 이면 Layout 파일과 같은 폴더에 층마다 Draft1.json, Draft2.json …
            if (Environment.GetEnvironmentVariable("DRAFT") == "1" || ls.UseDraft)
                foreach (var f in doc.FloorOrigins)
                {
                    var dp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(lay)), DraftExporter.FileName(f.Number));
                    using var w = new StreamWriter(dp, false, new UTF8Encoding(false));
                    int n = DraftExporter.Write(w, doc, d, model, f, ls.DraftMinSize);
                    Console.WriteLine($"draft: {dp} 엔티티 {n}개");
                }
        }
        return 0;
    }

    // 검증용 JSON 출력 (파이썬으로 상면도 렌더링)
    static void Dump(SceneModel m, DxfSceneBuilder b, string path)
    {
        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append("{\"regions\":[");
        sb.Append(string.Join(",", b.Regions.Select(r => string.Format(ci, "[{0},{1},{2},{3},{4},\"{5}\",\"{6}\"]", r.Index, r.Bounds.MinX, r.Bounds.MinY, r.Bounds.MaxX, r.Bounds.MaxY, Esc(r.FloorLabel), Esc(r.AltLabel)))));
        sb.Append("],\"objects\":[");
        bool first = true;
        foreach (var o in m.Objects)
        {
            if (!first) sb.Append(','); first = false;
            var pts = o.Poly ?? (o.Kind == ObjKind.Label ? new List<Vec2> { o.Rect.Center } : o.Rect.Corners().ToList());
            sb.Append("{\"c\":\"").Append(o.Cat?.Id).Append("\",\"k\":\"").Append(o.Kind).Append("\",\"f\":").Append(o.Floor)
              .Append(",\"col\":\"").Append(o.Cat?.Color).Append("\",\"t\":\"").Append(Esc(o.Kind == ObjKind.Label || (o.Text ?? "").StartsWith("형상") ? o.Text : null)).Append("\",\"p\":[");
            sb.Append(string.Join(",", pts.Select(p => string.Format(ci, "[{0:F2},{1:F2}]", p.X, p.Y))));
            sb.Append("]}");
        }
        sb.Append("]}");
        File.WriteAllText(path, sb.ToString());
    }
    static void DumpRaw(SceneModel m, FlatDrawing d, string path)
    {
        var ci = CultureInfo.InvariantCulture;
        using (var w = new StreamWriter(path))
            foreach (var f in m.Floors)
            {
                var rb = f.Region.Bounds;
                Vec2 S(Vec2 p) => f.ToScene(p);
                string P(IEnumerable<Vec2> ps) => string.Join(" ", ps.Select(p => { var q = S(p); return string.Format(ci, "{0:F3},{1:F3}", q.X, q.Y); }));
                foreach (var s in d.Shapes.Where(s => rb.Contains(s.Bounds.Center)))
                    w.WriteLine($"S {f.Floor} {s.Cat?.Id ?? "-"} {(s.Closed ? 1 : 0)} {s.Type} {P(s.Pts)}");
                foreach (var s in d.LooseSegs.Where(s => rb.Contains((s.A + s.B) * 0.5)))
                    w.WriteLine($"L {f.Floor} - 0 {s.Layer.Replace(' ', '_')} {P(new[] { s.A, s.B })}");
                foreach (var mk in d.Marks.Where(mk => mk.IsSegment && rb.Contains((mk.A + mk.B) * 0.5)))
                    w.WriteLine($"M {f.Floor} - 0 - {P(new[] { mk.A, mk.B })}");
                foreach (var i in d.Inserts.Where(i => rb.Contains(i.Rect.Center)))
                    w.WriteLine($"I {f.Floor} {i.Cat?.Id ?? "-"} 1 {i.Block.Replace(' ', '_')} {P(i.Rect.Corners())}");
            }
    }

    static string Esc(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ");
}
