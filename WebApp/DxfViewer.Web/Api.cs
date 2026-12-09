using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DxfScene.Core;
using DxfScene.Core.Export;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DxfViewer.Web
{
    /// <summary>
    /// 브라우저용 API
    ///  POST /api/files?name=…           도면 업로드 (본문 = 파일) → 분석 시작
    ///  GET  /api/files/{id}/status       진행 상태
    ///  GET  /api/files/{id}/regions      층·안 영역 + 개요도 좌표
    ///  GET  /api/files/{id}/overview.png 개요도
    ///  POST /api/files/{id}/build        선택한 영역으로 3D 생성
    ///  GET  /api/files/{id}/scene        3D 생성 결과
    ///  POST /api/files/{id}/export       Layout JSON 만들기
    ///  GET  /api/files/{id}/draft/{no}   층 no 의 Draft.json (export 뒤)
    ///  GET  /api/files/{id}/insight      분석 도우미: 3D 생성 기록 + 질문 (build 뒤)
    ///  POST /api/files/{id}/answer       질문의 답 기억 (이 도면에, 모든 사용자 공유)
    ///  GET  /api/files/{id}/learned      이 도면에 기억한 답 목록
    ///  POST /api/files/{id}/learned/clear 이 도면의 답 모두 지우기
    /// </summary>
    public static class Api
    {
        public static void Map(WebApplication app, SessionStore store)
        {
            app.MapPost("/api/files", async (HttpRequest req) =>
            {
                try
                {
                    var s = await store.CreateAsync(req.Query["name"], req.Body);
                    store.StartAnalyze(s);
                    return Results.Json(new { id = s.Id });
                }
                catch (Exception ex) { return Error(ex.Message); }
            });

            // 프로그램 버전 (사용설명서 화면에 표시. Directory.Build.props 의 Version)
            app.MapGet("/api/version", () => Results.Json(new { version = typeof(Api).Assembly.GetName().Version?.ToString(3) }));

            app.MapGet("/api/files/{id}/status", (string id) =>
            {
                var s = store.Get(id);
                if (s == null) return NotFound();
                return Results.Json(new { state = s.State, message = s.Message, error = s.Error });
            });

            // 도면 단위를 바꿔 다시 읽기: unit = 도면 1 단위가 몇 mm 인지 (1/10 로 그린 도면이면 10)
            app.MapPost("/api/files/{id}/reanalyze", (string id, HttpRequest req) =>
            {
                var s = store.Get(id);
                if (s == null) return NotFound();
                if (!double.TryParse(req.Query["unit"], NumberStyles.Float, CultureInfo.InvariantCulture, out var unit) || unit <= 0 || unit > 10000)
                    return Error("도면 1 단위는 0 보다 큰 수 (mm) 로 입력하세요");
                store.StartAnalyze(s, unit);
                return Results.Json(new { ok = true });
            });

            app.MapGet("/api/files/{id}/regions", (string id) =>
            {
                var s = store.Get(id);
                if (s?.Builder == null) return NotFound();
                var ov = s.Overview;
                return Results.Json(new
                {
                    fileName = s.FileName,
                    entityCount = s.Builder.Drawing.EntityCount,
                    unitMm = s.Builder.Drawing.UnitMm,
                    learnedCount = s.Rules?.Learned.Count ?? 0,
                    story = s.Story?.Select(l => new { text = l.Text, kind = l.Kind, region = l.Region }),
                    regions = s.Builder.Regions.Select(r => new
                    {
                        index = r.Index,
                        floor = r.Floor,
                        floorLabel = r.FloorLabel,
                        altLabel = r.AltLabel,
                        include = r.Include,
                        bounds = new[] { r.Bounds.MinX, r.Bounds.MinY, r.Bounds.MaxX, r.Bounds.MaxY },
                    }),
                    overview = new { width = ov.Width, height = ov.Height, minX = ov.MinX, maxY = ov.MaxY, scale = ov.Scale },
                });
            });

            app.MapGet("/api/files/{id}/overview.png", (string id, HttpRequest req) =>
            {
                var s = store.Get(id);
                if (s?.Overview == null) return NotFound();
                // ?x0=&y0=&x1=&y1=&w=&h= 이면 그 범위 (도면 좌표 mm) 만 확대해서 그림
                var q = req.Query;
                if (q.ContainsKey("x0") && s.Builder != null)
                {
                    double Q(string k) => double.TryParse(q[k], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
                    int w = Math.Clamp((int)Q("w"), 16, 4096), h = Math.Clamp((int)Q("h"), 16, 4096);
                    var view = new Bounds2 { MinX = Q("x0"), MinY = Q("y0"), MaxX = Q("x1"), MaxY = Q("y1") };
                    if (!(view.Width > 0 && view.Height > 0)) return Error("범위가 잘못되었습니다");
                    return Results.File(OverviewImage.RenderView(s.Builder, view, w, h), "image/png");
                }
                return Results.File(s.Overview.Png, "image/png");
            });

            // 점 맞춤: 클릭한 점 (도면 좌표 mm) 을 r (mm) 안의 가장 가까운 선 끝점에 붙임
            app.MapGet("/api/files/{id}/snap", (string id, HttpRequest req) =>
            {
                var s = store.Get(id);
                if (s?.Builder == null) return NotFound();
                double Q(string k) => double.TryParse(req.Query[k], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
                var p = new Vec2(Q("x"), Q("y"));
                var hit = OverviewRaster.Snap(s.Builder.Drawing, p, Math.Max(0, Q("r")));
                var r = hit ?? p;
                return Results.Json(new { x = r.X, y = r.Y, snapped = hit.HasValue });
            });

            // 본문: { regions: [{ index, include, floor (층 번호 또는 null), offsetX, offsetY, rotation (0/90/180/270 또는 null = 자동),
            //                     pins: [{ x, y, ref, rx, ry }] (점 맞춤: 이 영역의 점 x,y ↔ 영역 ref 의 같은 점 rx,ry, 도면 좌표 mm) }], chosen: { "층": 영역 번호 } }
            app.MapPost("/api/files/{id}/build", async (string id, HttpRequest req) =>
            {
                var s = store.Get(id);
                if (s?.Builder == null) return NotFound();
                if (s.State == "building" || s.State == "analyzing") return Error("처리 중입니다");
                using var doc = await JsonDocument.ParseAsync(req.Body);
                var root = doc.RootElement;
                var byIndex = s.Builder.Regions.ToDictionary(r => r.Index);
                if (root.TryGetProperty("regions", out var regs))
                    foreach (var e in regs.EnumerateArray())
                    {
                        if (!byIndex.TryGetValue(e.GetProperty("index").GetInt32(), out var r)) continue;
                        r.Include = !e.TryGetProperty("include", out var inc) || inc.GetBoolean();
                        r.UserFloor = e.TryGetProperty("floor", out var fl) && fl.ValueKind == JsonValueKind.Number ? fl.GetInt32() : (int?)null;
                        r.Offset = new Vec2(Num(e, "offsetX"), Num(e, "offsetY"));
                        r.Rotation = e.TryGetProperty("rotation", out var ro) && ro.ValueKind == JsonValueKind.Number
                            ? ((int)Math.Round(ro.GetDouble() / 90) * 90 % 360 + 360) % 360 : (int?)null;
                        r.Pins.Clear();
                        if (e.TryGetProperty("pins", out var pe) && pe.ValueKind == JsonValueKind.Array)
                            foreach (var p in pe.EnumerateArray())
                                r.Pins.Add(new AlignPin { Here = new Vec2(Num(p, "x"), Num(p, "y")), RefIndex = (int)Num(p, "ref"), There = new Vec2(Num(p, "rx"), Num(p, "ry")) });
                    }
                var sel = new Dictionary<int, Region>();
                if (root.TryGetProperty("chosen", out var ch))
                    foreach (var p in ch.EnumerateObject())
                        if (int.TryParse(p.Name, out int floor) && byIndex.TryGetValue(p.Value.GetInt32(), out var r) && r.Include) sel[floor] = r;
                if (sel.Count == 0 && s.Builder.Regions.Count == 1) sel[s.Builder.Regions[0].EffectiveFloor ?? 1] = s.Builder.Regions[0];
                if (sel.Count == 0) return Error("생성할 층이 없습니다");
                store.StartBuild(s, sel);
                return Results.Json(new { ok = true });
            });

            app.MapGet("/api/files/{id}/scene", (string id) =>
            {
                var s = store.Get(id);
                if (s?.SceneJson == null) return NotFound();
                return Results.Bytes(s.SceneJson, "application/json");
            });

            // 본문: { settings: { 설정 파일과 같은 키 … }, floors: [층 번호], hidden: [숨긴 물체 번호] }
            app.MapPost("/api/files/{id}/export", async (string id, HttpRequest req) =>
            {
                var s = store.Get(id);
                if (s?.Model == null) return NotFound();
                using var doc = await JsonDocument.ParseAsync(req.Body);
                var root = doc.RootElement;
                var settings = LayoutExportSettings.FromRules(s.Rules);
                if (root.TryGetProperty("settings", out var se))
                    settings.Apply(MiniJson.Parse(se.GetRawText()) as Dictionary<string, object>);
                var floors = root.TryGetProperty("floors", out var fe) ? fe.EnumerateArray().Select(x => x.GetInt32()).ToList() : null;
                var hidden = new HashSet<SceneObject>();
                if (root.TryGetProperty("hidden", out var he))
                    foreach (var x in he.EnumerateArray())
                    {
                        int i = x.GetInt32();
                        if (i >= 0 && i < s.Model.Objects.Count) hidden.Add(s.Model.Objects[i]);
                    }
                if (floors != null && floors.Count == 0) return Error("층을 1개 이상 선택하세요");

                // 물체별 종류·모델은 설정의 트리 경로 지정 (nodeTypes·nodeModels, 깊은 줄 = 작은 묶음이 우선) 으로 정해짐
                var now = DateTime.Now;
                var layout = LayoutExporter.Build(s.Model, s.FileName, settings, now, floors, hidden);
                if (!layout.HasFloor()) return Error("FLOOR 가 없습니다. 바닥 등 FLOOR 종류의 요소를 체크하세요");
                // Draft.json: 층마다 따로 받음 (GET …/draft/{번호}). 이번 출력의 층·원점을 기억
                s.DraftFloors = layout.FloorOrigins; s.DraftMinSize = settings.DraftMinSize; s.DraftDoc = layout;
                return Results.Json(new
                {
                    fileName = LayoutJson.DefaultFileName(s.FileName, now),
                    summary = layout.Summary(),
                    text = LayoutJson.Serialize(layout, settings.OneLineElements),
                    drafts = settings.UseDraft
                        ? layout.FloorOrigins.Select(f => new { fileName = DraftExporter.FileName(f.Number), url = $"/api/files/{id}/draft/{f.Number}" }).ToArray()
                        : Array.Empty<object>(),
                });
            });

            // Draft.json (층 번호 = Layout 의 1, 2, …). 마지막 Layout 출력과 같은 좌표
            app.MapGet("/api/files/{id}/draft/{no:int}", (string id, int no) =>
            {
                var s = store.Get(id);
                if (s?.Model == null || s.Builder?.Drawing == null) return NotFound();
                var f = s.DraftFloors?.FirstOrDefault(x => x.Number == no);
                if (f == null || f.Value.Number != no || s.DraftDoc == null) return Error("먼저 Layout Json 을 출력하세요");
                var sw = new StringWriter();
                DraftExporter.Write(sw, s.DraftDoc, s.Builder.Drawing, s.Model, f.Value, s.DraftMinSize);
                return Results.Text(sw.ToString(), "application/json", System.Text.Encoding.UTF8);
            });
        }

        /// <summary>분석 도우미 API (기록·질문·답)</summary>
        public static void MapInsight(WebApplication app, SessionStore store)
        {
            app.MapGet("/api/files/{id}/insight", (string id) =>
            {
                var s = store.Get(id);
                if (s?.Model == null || s.Questions == null) return NotFound();
                var objIndex = new Dictionary<SceneObject, int>();
                for (int i = 0; i < s.Model.Objects.Count; i++) objIndex[s.Model.Objects[i]] = i;
                double R(double v) => Math.Round(v, 3);
                // 질문 하나 (묶은 질문이면 parts = 원래 질문들, [하나씩 묻기] 용)
                object Q(Question q, bool withParts) => new
                {
                    kind = q.Kind, name = q.Name, names = q.Names, subject = Insight.Subject(q), text = q.Text, detail = q.Detail, suggest = q.Suggest, suggestWhy = q.SuggestWhy, count = q.Count,
                    options = q.Options.Select(o => new { id = o, name = Insight.AnswerName(s.Rules, o) }),
                    marks = q.Marks.Select(m => new { floor = m.Floor, z = R(m.Z), xy = m.Segs.SelectMany(p => new[] { R(p.X), R(p.Y) }) }),
                    bounds = q.Bounds.Valid ? new[] { R(q.Bounds.MinX), R(q.Bounds.MinY), R(q.Bounds.MaxX), R(q.Bounds.MaxY) } : null,
                    minZ = R(q.MinZ), maxZ = R(q.MaxZ),
                    objects = q.Objects.Where(objIndex.ContainsKey).Select(o => objIndex[o]),
                    parts = withParts && q.Parts != null ? q.Parts.Select(p => Q(p, false)) : null,
                };
                return Results.Json(new
                {
                    learnedCount = s.Rules.Learned.Count,
                    story = s.BuildStory.Select(l => new { text = l.Text, kind = l.Kind, region = l.Region }),
                    questions = s.Questions.Select(q => Q(q, true)),
                    // 버튼에 없는 요소로 답할 때 고를 목록
                    categories = s.Rules.Categories.Where(c => c.Id != "Unknown" && c.Id != "Label" && c.Id != "Slab" && c.Id != "WallAuto" && c.Id != "EquipmentAuto")
                                                   .Select(c => new { id = c.Id, name = c.Name }),
                });
            });

            // [나중에] / [그만 묻기]: 이 도면을 여는 동안 다시 묻지 않음 (기억하지 않음). 본문: { kind, names: [...] } 또는 { quiet: true }
            app.MapPost("/api/files/{id}/later", async (string id, HttpRequest req) =>
            {
                var s = store.Get(id);
                if (s?.Builder == null) return NotFound();
                using var doc = await JsonDocument.ParseAsync(req.Body);
                var root = doc.RootElement;
                if (root.TryGetProperty("quiet", out var qt) && qt.ValueKind == JsonValueKind.True) { s.Quiet = true; return Results.Json(new { ok = true }); }
                string kind = root.TryGetProperty("kind", out var k) ? k.GetString() : null;
                if ((kind != "block" && kind != "layer") || !root.TryGetProperty("names", out var ns) || ns.ValueKind != JsonValueKind.Array) return Error("잘못된 요청입니다");
                lock (s.Lock) foreach (var n in ns.EnumerateArray()) if (n.ValueKind == JsonValueKind.String) s.LaterKeys.Add(Insight.Key(kind, n.GetString()));
                return Results.Json(new { ok = true });
            });

            // 본문: { kind: "block" | "layer", name 또는 names: [...] (묶은 질문), value: 요소 Id / "ignore" / "skip" / null (지움) }
            app.MapPost("/api/files/{id}/answer", async (string id, HttpRequest req) =>
            {
                var s = store.Get(id);
                if (s?.Builder == null || s.FileHash == null) return NotFound();
                using var doc = await JsonDocument.ParseAsync(req.Body);
                var root = doc.RootElement;
                string kind = root.TryGetProperty("kind", out var k) ? k.GetString() : null;
                var names = new List<string>();
                if (root.TryGetProperty("names", out var ns) && ns.ValueKind == JsonValueKind.Array)
                    foreach (var x in ns.EnumerateArray()) if (x.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(x.GetString())) names.Add(x.GetString());
                if (names.Count == 0 && root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(n.GetString())) names.Add(n.GetString());
                string value = root.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if ((kind != "block" && kind != "layer") || names.Count == 0) return Error("답이 잘못되었습니다");
                if (value != null && value != LearnedRules.Ignore && value != LearnedRules.Skip && s.Rules.Find(value) == null) return Error("없는 요소입니다: " + value);
                try
                {
                    int count = 0;
                    foreach (var name in names) count = store.SetAnswer(s, kind, name, value);
                    return Results.Json(new { learnedCount = count });
                }
                catch (Exception ex) { return Error("답을 저장하지 못했습니다: " + ex.Message); }
            });

            app.MapGet("/api/files/{id}/learned", (string id) =>
            {
                var s = store.Get(id);
                if (s?.Builder == null || s.FileHash == null) return NotFound();
                var l = store.LearnedFor(s);
                var rules = s.Rules;
                return Results.Json(new
                {
                    file = s.FileName,
                    items = l.Blocks.Select(kv => new { kind = "block", name = kv.Key, value = kv.Value, label = Insight.AnswerName(rules, kv.Value) })
                            .Concat(l.Layers.Select(kv => new { kind = "layer", name = kv.Key, value = kv.Value, label = Insight.AnswerName(rules, kv.Value) })),
                });
            });

            app.MapPost("/api/files/{id}/learned/clear", (string id) =>
            {
                var s = store.Get(id);
                if (s?.Builder == null || s.FileHash == null) return NotFound();
                try { store.ClearAnswers(s); return Results.Json(new { learnedCount = 0 }); }
                catch (Exception ex) { return Error("지우지 못했습니다: " + ex.Message); }
            });
        }

        static double Num(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

        static IResult Error(string msg) => Results.Json(new { error = msg }, statusCode: 400);
        static IResult NotFound() => Results.Json(new { error = "도면을 찾을 수 없습니다 (서버가 다시 시작되었거나 오래되어 지워짐). 파일을 다시 여세요" }, statusCode: 404);
    }
}
