using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;

namespace DxfScene.Core
{
    /// <summary>
    /// ACadSharp 로 읽은 DXF 를 2D 도형/문자/블록 목록으로 평면화한다.
    /// - 규칙에 걸리는 블록은 하나의 물체(InsertItem)로 남긴다
    /// - 작은 블록은 분해하여 내부 도형을 레이어 규칙으로 인식한다
    /// </summary>
    public class DxfFlattener
    {
        readonly RuleSet _rules;
        readonly FlatDrawing _out = new FlatDrawing();
        readonly Dictionary<string, Bounds2> _blockBounds = new Dictionary<string, Bounds2>();
        long _containerTotal; // 그릇 블록 분해로 읽은 도형 수 합계
        readonly Dictionary<string, int> _blockCounts = new Dictionary<string, int>();
        readonly Dictionary<string, double> _blockZ = new Dictionary<string, double>();
        public Action<string> Log = _ => { };

        // 인식·Draft 에서 빼기 (규칙 global.drop). 개요 그림 (Marks) 에는 남김
        bool _drop;                         // 지금 처리 중인 도형을 뺌 (치수·통심·중심선, 작은 원·큰 원)
        string _blockLt = "";               // 바깥 블록 삽입의 선종류 (ByBlock 상속용)
        readonly Dictionary<string, string> _layerLt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<long, int> _lineKeys = new Dictionary<long, int>(); // 겹친 선 판정: 양 끝 (1mm) → 분류
        readonly List<LineRec> _lines = new List<LineRec>();    // X 표시·선 4개 틀 후보 (LINE)
        readonly List<FrameRec> _frames = new List<FrameRec>(); // 문자 틀 후보 (닫힌 폴리라인)
        int _nDup, _nDropLayer, _nCircle;
        struct LineRec { public Vec2 A, B; public int Draft, Loose, Shape; }
        struct FrameRec { public List<Vec2> Pts; public string Layer; public int Draft, Loose0, LooseN, LooseShape; }
        /// <summary>문자 틀 판정 기록 (CLI ISO=1 에서 출력)</summary>
        public static Action<string> Trace;

        // 기억한 답 "3D 로 만들지 않음" (LearnedRules.Ignore): 인식에서만 뺌 (개요 그림·Draft 에는 남김)
        bool _noRecog;                      // 지금 처리 중인 도형 (무시할 레이어 / 무시할 블록 안)
        int _ignoreDepth;                   // 무시할 블록을 분해하는 중 (중첩 깊이)
        string _candParent;                 // 지금 분해 중인 질문 후보 블록 (안쪽 블록의 Parent)

        public DxfFlattener(RuleSet rules) { _rules = rules; }

        /// <summary>DXF 파일 읽기 + 평면화. unitMm = 도면 1 단위가 몇 mm 인지 (보통 1. 1/10 로 그린 도면이면 10) — 모든 좌표에 곱해 mm 로 맞춤</summary>
        public static FlatDrawing Load(string path, RuleSet rules, Action<string> log = null, double unitMm = 1)
        {
            var f = new DxfFlattener(rules);
            if (log != null) f.Log = log;
            CadDocument doc;
            CheckHeader(path);
            try
            {
                // 확장자에 따라 DWG / DXF 리더 선택 (둘 다 ACadSharp, MIT)
                if (path.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
                {
                    f.Log("DWG 읽는 중…");
                    using (var reader = new DwgReader(path)) doc = reader.Read();
                }
                else
                {
                    f.Log("DXF 읽는 중…");
                    using (var reader = new DxfReader(path)) doc = reader.Read();
                }
            }
            catch (Exception ex) when (ex.Message.StartsWith("File version not recognized"))
            {
                throw new InvalidDataException("도면 버전을 알 수 없습니다. DWG·DXF 파일이 아니거나, 파일이 손상되었거나 끝까지 복사되지 않았을 수 있습니다.", ex);
            }
            catch (Exception ex) when (ex.Message.StartsWith("File version not supported"))
            {
                throw new InvalidDataException($"지원하지 않는 도면 버전입니다 ({ex.Message.Substring("File version not supported".Length).Trim(' ', ':')}). AutoCAD 에서 2000 이후 형식의 DWG·DXF 로 저장해 열어 주세요.", ex);
            }
            f.Log("도형 정리 중…");
            f._out.Path = path;
            f._out.UnitMm = unitMm;
            f.Run(doc, unitMm);
            return f._out;
        }

        /// <summary>
        /// 파일 앞부분 확인: 문서 보안 (DRM) 으로 암호화된 파일은 도면으로 읽을 수 없으므로 알기 쉬운 메시지로 알림
        /// (예: Fasoo DRM 파일은 앞부분이 "DRMONE  This Document is encrypted and protected by Fasoo DRM")
        /// </summary>
        static void CheckHeader(string path)
        {
            var buf = new byte[512];
            int n;
            using (var fs = File.OpenRead(path)) n = fs.Read(buf, 0, buf.Length);
            string head = System.Text.Encoding.ASCII.GetString(buf, 0, n);
            if (head.IndexOf("DRMONE", StringComparison.Ordinal) >= 0 || head.IndexOf("Fasoo DRM", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new InvalidDataException("문서 보안 (Fasoo DRM) 으로 암호화된 파일이라 읽을 수 없습니다. Fasoo 가 설치된 PC 의 AutoCAD 에서 열어 보안이 없는 DWG·DXF 로 다시 저장한 뒤 열어 주세요.");
            if (head.IndexOf("is encrypted", StringComparison.OrdinalIgnoreCase) >= 0 || head.StartsWith("DRM"))
                throw new InvalidDataException("문서 보안 (DRM) 으로 암호화된 파일이라 읽을 수 없습니다. 보안을 해제한 DWG·DXF 로 다시 저장한 뒤 열어 주세요.");
            // DWG 는 앞 6글자가 버전 (AC1015 = 2000, AC1032 = 2018 이후 등)
            if (path.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) && !head.StartsWith("AC10"))
            {
                string v = new string(head.Take(6).Select(c => c >= ' ' && c < 127 ? c : '?').ToArray());
                throw new InvalidDataException($"DWG 파일 형식을 알 수 없습니다 (파일 앞부분: \"{v}\"). DWG 가 아니거나 손상된 파일일 수 있습니다. AutoCAD 에서 DWG·DXF 로 다시 저장해 열어 주세요.");
            }
        }

        void Run(CadDocument doc, double unitMm)
        {
            var root = unitMm > 0 && unitMm != 1 ? new Affine2 { A = unitMm, E = unitMm } : Affine2.Identity; // 도면 단위 → mm
            foreach (var ly in doc.Layers) if (ly?.Name != null) _layerLt[ly.Name] = ly.LineType?.Name ?? "";
            _out.Stats.Layers = _layerLt.Count;
            _out.Stats.BlockDefs = doc.BlockRecords.Count(br => br?.Name != null && !br.Name.StartsWith("*"));
            foreach (var e in doc.ModelSpace.Entities)
            {
                _out.EntityCount++;
                try { Process(e, root, null, 0); }
                catch (Exception ex) { if (_out.Warnings.Count < 50) _out.Warnings.Add($"{e.GetType().Name}: {ex.Message}"); }
            }
            Cleanup();
        }

        // ------------------------------------------------------------
        // 엔티티 처리
        // ------------------------------------------------------------

        /// <param name="xf">블록 좌표 → 월드 좌표 변환</param>
        /// <param name="parentLayer">부모 삽입의 레이어 (레이어 "0" 상속용)</param>
        void Process(Entity e, Affine2 xf, string parentLayer, int depth)
        {
            if (e.IsInvisible) return;
            string layer = e.Layer?.Name ?? "0";
            if (parentLayer != null && layer == "0") layer = parentLayer;
            if (e.Layer != null && (!e.Layer.IsOn || e.Layer.Flags.HasFlag(LayerFlags.Frozen))) return;
            if (_rules.IsIgnoredLayer(layer)) return;
            _noRecog = _ignoreDepth > 0 || _rules.IsLearnedIgnore("layer", layer);

            switch (e)
            {
                case Insert ins: ProcessInsert(ins, xf, layer, depth); return;
                case TextEntity t: AddText(t.Value, Ocs(t.Normal, xf).Apply(XY(t.InsertPoint)), t.Height * xf.ScaleY, layer); return;
                case MText m: AddText(SafePlain(m), Ocs(m.Normal, xf).Apply(XY(m.InsertPoint)), m.Height * xf.ScaleY, layer); return;
            }

            var cat = _rules.ByLayer(layer);
            List<Vec2> pts = null; bool closed = false, filled = false; string type = null;
            // 규칙에 안 걸린 치수·통심·중심선 (레이어 이름 / 선종류) 은 인식·Draft 에서 뺌
            _drop = cat == null && _rules.IsDropped(layer, Linetype(e, layer));
            if (_drop) _nDropLayer++;
            if (_noRecog) _out.Stats.IgnoredShapes++;

            switch (e)
            {
                case Line l:
                    {
                        var a = xf.Apply(XY(l.StartPoint)); var b = xf.Apply(XY(l.EndPoint));
                        // 겹친 선: 같은 분류면 통째로 뺌, 분류가 다르면 인식에만 씀 (그림·Draft 는 이미 있음)
                        bool dup = false;
                        if (_rules.DropDuplicateLines && !_drop)
                        {
                            long k = LineKey(a, b); int ck = cat == null ? 0 : (cat.Id.GetHashCode() | 1);
                            if (_lineKeys.TryGetValue(k, out int first)) { _nDup++; if (first == ck) return; dup = true; }
                            else _lineKeys[k] = ck;
                        }
                        if (!dup) AddSeg(a, b);
                        int d0 = _out.Draft.Count;
                        if (!dup) AddDraft("LINE", new List<Vec2> { a, b }, false);
                        int di = _out.Draft.Count > d0 ? d0 : -1;
                        if (cat == null)
                        {
                            int l0 = _out.LooseSegs.Count;
                            AddLoose(a, b, layer);
                            if (!_drop) _lines.Add(new LineRec { A = a, B = b, Draft = di, Loose = _out.LooseSegs.Count > l0 ? l0 : -1, Shape = -1 });
                            return;
                        }
                        _lines.Add(new LineRec { A = a, B = b, Draft = di, Loose = -1, Shape = _out.Shapes.Count }); // 아래 AddShape 의 번호
                        pts = new List<Vec2> { a, b }; type = "LINE";
                        break;
                    }
                case LwPolyline lw:
                    {
                        var o = Ocs(lw.Normal, xf);
                        var raw = lw.Vertices.Select(v => (new Vec2(v.Location.X, v.Location.Y), v.Bulge)).ToList();
                        pts = BulgePolyline(raw, lw.IsClosed, o);
                        closed = lw.IsClosed || (pts.Count > 2 && (pts[0] - pts[pts.Count - 1]).Length < 1);
                        AddSegs(pts, closed);
                        int d0 = _out.Draft.Count;
                        AddDraft("LWPOLYLINE", pts, closed);
                        if (cat == null)
                        {
                            int l0 = _out.LooseSegs.Count, s0 = _out.LooseShapes.Count;
                            AddLooseSegs(pts, closed, layer); if (closed) AddLooseShape(pts, layer, "POLY", false);
                            if (closed) NoteFrame(pts, layer, d0, l0, s0);
                            return;
                        }
                        type = "POLY";
                        break;
                    }
                case IPolyline pl: // Polyline2D / 3D
                    {
                        var raw = new List<(Vec2, double)>();
                        foreach (var v in pl.Vertices) raw.Add((new Vec2(v.Location[0], v.Location[1]), v.Bulge));
                        pts = BulgePolyline(raw, pl.IsClosed, xf);
                        closed = pl.IsClosed;
                        AddSegs(pts, closed);
                        int d0 = _out.Draft.Count;
                        AddDraft("POLYLINE", pts, closed);
                        if (cat == null)
                        {
                            int l0 = _out.LooseSegs.Count, s0 = _out.LooseShapes.Count;
                            AddLooseSegs(pts, closed, layer); if (closed) AddLooseShape(pts, layer, "POLY", false);
                            if (closed) NoteFrame(pts, layer, d0, l0, s0);
                            return;
                        }
                        type = "POLY";
                        break;
                    }
                case Arc arc:
                    {
                        var o = Ocs(arc.Normal, xf);
                        double a0 = arc.StartAngle, a1 = arc.EndAngle;
                        if (a1 < a0) a1 += Math.PI * 2;
                        int n = Math.Max(4, (int)Math.Ceiling((a1 - a0) / (Math.PI / 12)));
                        pts = new List<Vec2>();
                        for (int i = 0; i <= n; i++)
                        {
                            double t = a0 + (a1 - a0) * i / n;
                            pts.Add(o.Apply(new Vec2(arc.Center.X + arc.Radius * Math.Cos(t), arc.Center.Y + arc.Radius * Math.Sin(t))));
                        }
                        AddBox(Bounds2.Of(pts));
                        if (_rules.Draft) AddDraft("ARC", DraftArc(o, arc.Center.X, arc.Center.Y, arc.Radius, a0, a1, Math.Abs(xf.ScaleX)), false);
                        AddArc(o.Apply(XY(arc.Center)), arc.Radius * xf.ScaleX, pts, layer, cat);
                        if (cat == null) return;
                        type = "ARC";
                        break;
                    }
                case Circle c: // Arc 는 Circle 을 상속하므로 Arc 다음에 둔다
                    {
                        var o = Ocs(c.Normal, xf);
                        pts = new List<Vec2>();
                        for (int i = 0; i < 24; i++)
                        {
                            double t = Math.PI * 2 * i / 24;
                            pts.Add(o.Apply(new Vec2(c.Center.X + c.Radius * Math.Cos(t), c.Center.Y + c.Radius * Math.Sin(t))));
                        }
                        closed = true;
                        AddBox(Bounds2.Of(pts));
                        // 규칙에 안 걸린 작은 원 (볼트·점 표시) 과 반지름 1~3m 원 은 인식·Draft 에서 뺌
                        double rr = c.Radius * Math.Abs(xf.ScaleX);
                        if (cat == null && !_drop && (rr < _rules.DropSmallCircle || (_rules.DropCircleMax > 0 && rr >= _rules.DropCircleMin && rr <= _rules.DropCircleMax)))
                        { _drop = true; _nCircle++; }
                        if (_rules.Draft) AddDraft("CIRCLE", DraftArc(o, c.Center.X, c.Center.Y, c.Radius, 0, Math.PI * 2, Math.Abs(xf.ScaleX)), false);
                        if (cat == null) { AddLooseShape(pts, layer, "CIRCLE", false); return; }
                        type = "CIRCLE";
                        break;
                    }
                case Ellipse el:
                    {
                        if (_rules.Draft) AddDraft("ELLIPSE", el.PolygonalVertexes(64).Select(p => xf.Apply(XY(p))).ToList(), el.IsFullEllipse);
                        if (cat == null) { AddBox(Bounds2.Of(el.PolygonalVertexes(8).Select(p => xf.Apply(XY(p))).ToList())); return; }
                        pts = el.PolygonalVertexes(32).Select(p => xf.Apply(XY(p))).ToList();
                        closed = el.IsFullEllipse;
                        AddBox(Bounds2.Of(pts));
                        type = "ELLIPSE";
                        break;
                    }
                case Spline sp:
                    {
                        if (_rules.Draft && sp.TryPolygonalVertexes(64, out var dv) && dv != null && dv.Count >= 2)
                            AddDraft("SPLINE", dv.Select(p => xf.Apply(XY(p))).ToList(), sp.Flags.HasFlag(SplineFlags.Closed));
                        if (cat == null)
                        {
                            // 제어점 경계 (곡선은 제어점 볼록껍질 안에 있음)
                            var cp = sp.ControlPoints.Count > 0 ? sp.ControlPoints : sp.FitPoints;
                            if (cp.Count > 0) AddBox(Bounds2.Of(cp.Select(p => xf.Apply(XY(p))).ToList()));
                            return;
                        }
                        if (!sp.TryPolygonalVertexes(32, out var vs) || vs == null || vs.Count < 2) return;
                        pts = vs.Select(p => xf.Apply(XY(p))).ToList();
                        closed = sp.Flags.HasFlag(SplineFlags.Closed);
                        AddBox(Bounds2.Of(pts));
                        type = "SPLINE";
                        break;
                    }
                case Hatch h:
                    {
                        var o = Ocs(h.Normal, xf);
                        // 분류되지 않은 해치는 영역 검출에 쓰지 않음 (경계가 부정확한 경우가 있고, 보통 선으로 둘러싸여 있음)
                        if (cat == null)
                        {
                            // 작은 칠한 도형 (기둥 등) 만 형상 판별용으로 남김
                            foreach (var path in h.Paths)
                            {
                                var hp = path.GetPoints(8).Select(p => o.Apply(XY(p))).ToList();
                                var hb = Bounds2.Of(hp);
                                if (hp.Count >= 3 && hb.Width <= 2000 && hb.Height <= 2000) AddLooseShape(hp, layer, "HATCH", true);
                            }
                            return;
                        }
                        foreach (var path in h.Paths)
                        {
                            var hp = path.GetPoints(16).Select(p => o.Apply(XY(p))).ToList();
                            if (hp.Count < 3) continue;
                            AddShape(hp, true, true, layer, "HATCH", cat);
                            AddBox(Bounds2.Of(hp));
                        }
                        return;
                    }
                case Solid so:
                    {
                        var o = Ocs(so.Normal, xf);
                        pts = new List<Vec2> { o.Apply(XY(so.FirstCorner)), o.Apply(XY(so.SecondCorner)), o.Apply(XY(so.FourthCorner)), o.Apply(XY(so.ThirdCorner)) };
                        AddBox(Bounds2.Of(pts));
                        if (cat == null) return;
                        closed = true; filled = true; type = "SOLID";
                        break;
                    }
                default:
                    return; // 치수, 지시선 등은 무시
            }
            if (pts != null && pts.Count >= 2) AddShape(pts, closed, filled, layer, type, cat);
        }

        void ProcessInsert(Insert ins, Affine2 parent, string layer, int depth)
        {
            var block = ins.Block;
            if (block == null) return;
            string name = block.Name ?? "";
            var local = InsertAffine(ins);
            bool noRecog = _noRecog; // 안쪽 도형을 처리하면 _noRecog 가 바뀌므로 먼저 기억

            // 배열 삽입 (MINSERT) 은 행/열만큼 반복
            int cols = Math.Max(1, (int)ins.ColumnCount), rows = Math.Max(1, (int)ins.RowCount);
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    var xf = local;
                    if (rows > 1 || cols > 1)
                    {
                        double dx = c * ins.ColumnSpacing, dy = r * ins.RowSpacing, rot = ins.Rotation;
                        xf.C += dx * Math.Cos(rot) - dy * Math.Sin(rot);
                        xf.F += dx * Math.Sin(rot) + dy * Math.Cos(rot);
                    }
                    ProcessInsertOne(ins, block, name, xf.Then(parent), layer, depth, noRecog);
                }
        }

        void ProcessInsertOne(Insert ins, BlockRecord block, string name, Affine2 xf, string layer, int depth, bool noRecog)
        {
            var st = _out.Stats;
            st.Inserts++;
            bool ignoreBlock = !noRecog && _rules.IsLearnedIgnore("block", name); // 기억한 답: 이 블록은 3D 로 만들지 않음
            // 1) 블록 이름 규칙 (기억한 답 포함) → 2) 삽입 레이어 규칙 (물체형만)
            var cat = ignoreBlock ? null : _rules.ByBlock(name);
            if (cat != null && _rules.Learned.Get("block", name) == cat.Id) st.LearnedInserts++;
            if (cat == null && !ignoreBlock)
            {
                var lc = _rules.ByLayer(layer);
                if (lc != null && lc.Mode != BuildMode.Wall && lc.Mode != BuildMode.Flat && lc.Mode != BuildMode.Fence) cat = lc;
            }

            var lb = BlockBounds(block);
            if (cat != null)
            {
                if (lb.Valid) AddInsertItem(name, layer, lb, xf, cat, block, noRecog);
                if (!noRecog) { st.InsertsByRule++; st.ByCategory[cat.Id] = (st.ByCategory.TryGetValue(cat.Id, out var nc) ? nc : 0) + 1; }
                return;
            }

            // 3) 작은 블록은 분해해서 내부 도형 인식
            //    큰 그릇 블록 (가로·세로가 containerSize 초과, 라인 전체를 담은 블록) 도 개수와 상관없이 분해 (합계 상한까지)
            int count = BlockCount(block);
            bool explode = count <= _rules.ExplodeLimit;
            if (!explode && depth < 8 && lb.Valid && _rules.ContainerSize > 0
                && Math.Max(lb.Width * Math.Abs(xf.ScaleX), lb.Height * Math.Abs(xf.ScaleY)) > _rules.ContainerSize)
            {
                if (_containerTotal + count <= _rules.ContainerTotalLimit) { _containerTotal += count; explode = true; }
                else if (_out.Warnings.Count < 50) _out.Warnings.Add($"{name}: 도형 수가 많아 분해하지 않음 ({count:N0}개, 그릇 블록 합계 상한 {_rules.ContainerTotalLimit:N0})");
            }
            if (depth < 8 && explode)
            {
                // 질문 후보: 규칙에 없는 블록 (그릇 블록·이름 없는 블록·무시할 블록 제외)
                bool container = count > _rules.ExplodeLimit;
                bool cand = !noRecog && !ignoreBlock && !container && lb.Valid && !name.StartsWith("*");
                if (cand) NoteBlock(name, layer, lb, xf, count, false);
                if (ignoreBlock) st.InsertsIgnored++; else if (!noRecog) st.InsertsExploded++;
                string saveLt = _blockLt, saveParent = _candParent;
                _blockLt = Linetype(ins, layer); // 블록 안 ByBlock 도형은 삽입의 선종류
                if (cand) _candParent = name;
                if (ignoreBlock) _ignoreDepth++;
                foreach (var child in block.Entities)
                {
                    try { Process(child, xf, layer, depth + 1); }
                    catch (Exception ex) { if (_out.Warnings.Count < 50) _out.Warnings.Add($"{name}/{child.GetType().Name}: {ex.Message}"); }
                }
                if (ignoreBlock) _ignoreDepth--;
                _blockLt = saveLt; _candParent = saveParent;
                return;
            }

            // 4) 너무 큰 블록은 미분류 물체로
            if (ignoreBlock || noRecog) { if (lb.Valid) AddBox(Xbox(lb, xf)); if (ignoreBlock) st.InsertsIgnored++; return; }
            if (lb.Valid)
            {
                AddInsertItem(name, layer, lb, xf, _rules.Find("Unknown"), block, false);
                if (!name.StartsWith("*")) NoteBlock(name, layer, lb, xf, count, true);
                st.InsertsUnknown++;
            }
        }

        /// <summary>질문 후보 블록 기록 (이름별 삽입 수·크기·위치)</summary>
        void NoteBlock(string name, string layer, Bounds2 lb, Affine2 xf, int count, bool unknown)
        {
            if (!_out.Blocks.TryGetValue(name, out var b))
                _out.Blocks[name] = b = new BlockStat
                {
                    Name = name, Layer = layer, Entities = count, Unknown = unknown, Parent = _candParent,
                    Width = lb.Width * Math.Abs(xf.ScaleX), Depth = lb.Height * Math.Abs(xf.ScaleY),
                };
            b.Count++;
            if (b.Rects.Count < BlockStat.MaxRects)
                b.Rects.Add(new OrientedRect { Center = xf.Apply(lb.Center), Width = lb.Width * Math.Abs(xf.ScaleX), Depth = lb.Height * Math.Abs(xf.ScaleY), Rotation = xf.Rotation });
        }

        static Bounds2 Xbox(Bounds2 lb, Affine2 xf)
        {
            var t = Bounds2.Empty;
            foreach (var p in new[] { new Vec2(lb.MinX, lb.MinY), new Vec2(lb.MaxX, lb.MinY), new Vec2(lb.MaxX, lb.MaxY), new Vec2(lb.MinX, lb.MaxY) }) t.Add(xf.Apply(p));
            return t;
        }

        void AddInsertItem(string name, string layer, Bounds2 lb, Affine2 xf, Category cat, BlockRecord block, bool noRecog)
        {
            if (noRecog) { AddBox(Xbox(lb, xf)); return; } // 무시할 레이어·블록 안: 개요 그림에만
            var c = xf.Apply(lb.Center);
            var item = new InsertItem
            {
                Block = name, Layer = layer, Cat = cat,
                Rect = new OrientedRect { Center = c, Width = lb.Width * xf.ScaleX, Depth = lb.Height * xf.ScaleY, Rotation = xf.Rotation },
                Origin = xf.Apply(BasePoint(block)),
                Height3D = BlockZ(block) * xf.ScaleX,
            };
            _out.Inserts.Add(item);
            var bb = item.Rect.Bounds;
            AddBox(bb);
        }

        // ------------------------------------------------------------
        // 블록 정보 (캐시)
        // ------------------------------------------------------------

        Bounds2 BlockBounds(BlockRecord b)
        {
            if (_blockBounds.TryGetValue(b.Name, out var r)) return r;
            _blockBounds[b.Name] = Bounds2.Empty; // 순환 참조 방지
            var boxes = new List<Bounds2>();
            foreach (var e in b.Entities)
            {
                if (e is AttributeDefinition) continue;
                try
                {
                    if (e is Insert ins && ins.Block != null)
                    {
                        var nb = BlockBounds(ins.Block);
                        if (!nb.Valid) continue;
                        var x = InsertAffine(ins);
                        var t = Bounds2.Empty;
                        foreach (var p in new[] { new Vec2(nb.MinX, nb.MinY), new Vec2(nb.MaxX, nb.MinY), new Vec2(nb.MaxX, nb.MaxY), new Vec2(nb.MinX, nb.MaxY) })
                            t.Add(x.Apply(p));
                        boxes.Add(t);
                    }
                    else
                    {
                        var t = SafeBox(e);
                        if (t.Valid) boxes.Add(t);
                    }
                }
                catch { }
            }
            r = RobustUnion(boxes);
            _blockBounds[b.Name] = r;
            return r;
        }

        /// <summary>
        /// 상자들의 합집합. 개수가 많으면 중심 좌표 1~99% 범위 밖의 상자(멀리 떨어진 잡도형)는 제외.
        /// </summary>
        static Bounds2 RobustUnion(List<Bounds2> boxes)
        {
            var r = Bounds2.Empty;
            if (boxes.Count < 20) { foreach (var x in boxes) r.Add(x); return r; }
            var xs = boxes.Select(x => x.Center.X).OrderBy(v => v).ToList();
            var ys = boxes.Select(x => x.Center.Y).OrderBy(v => v).ToList();
            double Q(List<double> l, double f) => l[Math.Min(l.Count - 1, (int)(l.Count * f))];
            double x0 = Q(xs, 0.01), x1 = Q(xs, 0.99), y0 = Q(ys, 0.01), y1 = Q(ys, 0.99);
            double px = (x1 - x0) * 0.1 + 1, py = (y1 - y0) * 0.1 + 1;
            foreach (var x in boxes)
            {
                var c = x.Center;
                if (c.X < x0 - px || c.X > x1 + px || c.Y < y0 - py || c.Y > y1 + py) continue;
                // 한 개의 상자가 범위보다 훨씬 크면 (잘못된 경계) 제외
                if (x.Width > (x1 - x0 + 2 * px) * 3 || x.Height > (y1 - y0 + 2 * py) * 3) continue;
                r.Add(x);
            }
            return r;
        }

        /// <summary>블록의 Z 방향 크기 (3D 블록이면 높이로 사용)</summary>
        double BlockZ(BlockRecord b)
        {
            if (_blockZ.TryGetValue(b.Name, out var z)) return z;
            _blockZ[b.Name] = 0;
            double zmin = double.MaxValue, zmax = double.MinValue;
            int n = 0;
            foreach (var e in b.Entities)
            {
                if (e is Insert || e is AttributeDefinition || n++ > 500) continue;
                try
                {
                    var bb = e.GetBoundingBox();
                    if (Math.Abs(bb.Min.Z) > 1e9) continue;
                    zmin = Math.Min(zmin, bb.Min.Z); zmax = Math.Max(zmax, bb.Max.Z);
                }
                catch { }
            }
            z = zmax > zmin ? zmax - zmin : 0;
            _blockZ[b.Name] = z;
            return z;
        }

        int BlockCount(BlockRecord b)
        {
            if (_blockCounts.TryGetValue(b.Name, out var n)) return n;
            _blockCounts[b.Name] = int.MaxValue / 2; // 순환 참조 방지
            long cnt = 0;
            foreach (var e in b.Entities)
            {
                cnt++;
                if (e is Insert ins && ins.Block != null) cnt += BlockCount(ins.Block);
                if (cnt > int.MaxValue / 4) break;
            }
            n = (int)Math.Min(cnt, int.MaxValue / 4);
            _blockCounts[b.Name] = n;
            return n;
        }

        // ------------------------------------------------------------
        // 좌표 변환
        // ------------------------------------------------------------

        /// <summary>삽입 엔티티의 블록 좌표 → 부모 좌표 변환</summary>
        /// <summary>블록 기준점 (블록 좌표). 삽입점에 해당</summary>
        static Vec2 BasePoint(BlockRecord block)
        {
            var bp = block?.BlockEntity?.BasePoint ?? XYZ.Zero;
            return new Vec2(bp.X, bp.Y);
        }

        static Affine2 InsertAffine(Insert ins)
        {
            var bp = ins.Block?.BlockEntity?.BasePoint ?? XYZ.Zero;
            double sx = ins.XScale, sy = ins.YScale, r = ins.Rotation;
            double c = Math.Cos(r), s = Math.Sin(r);
            // p' = R * S * (p - base) + ins
            var a = new Affine2 { A = c * sx, B = -s * sy, D = s * sx, E = c * sy };
            a.C = ins.InsertPoint.X - (a.A * bp.X + a.B * bp.Y);
            a.F = ins.InsertPoint.Y - (a.D * bp.X + a.E * bp.Y);
            if (ins.Normal.Z < 0) a = a.Then(MirrorX);
            return a;
        }

        static readonly Affine2 MirrorX = new Affine2 { A = -1, E = 1 };

        /// <summary>OCS(법선이 -Z 인 경우) 보정</summary>
        static Affine2 Ocs(XYZ normal, Affine2 xf) => normal.Z < 0 ? MirrorX.Then(xf) : xf;

        static Vec2 XY(XYZ p) => new Vec2(p.X, p.Y);
        static Vec2 XY(XY p) => new Vec2(p.X, p.Y);

        /// <summary>
        /// 엔티티 경계상자 (블록 좌표). ACadSharp 의 GetBoundingBox 는 스플라인/해치 등에서
        /// 원점을 포함한 잘못된 값을 줄 때가 있어 형태별로 직접 계산한다.
        /// </summary>
        static Bounds2 SafeBox(Entity e)
        {
            var r = Bounds2.Empty;
            switch (e)
            {
                case Spline sp:
                    var cp = sp.ControlPoints.Count > 0 ? sp.ControlPoints : sp.FitPoints;
                    foreach (var p in cp) r.Add(XY(p));
                    return r;
                case Ellipse el:
                    foreach (var p in el.PolygonalVertexes(8)) r.Add(XY(p));
                    return r;
                case Hatch h:
                    foreach (var path in h.Paths) foreach (var p in path.GetPoints(4)) r.Add(XY(p));
                    return r;
                case LwPolyline lw:
                    foreach (var v in lw.Vertices) r.Add(XY(v.Location));
                    return r;
                case Line l:
                    r.Add(XY(l.StartPoint)); r.Add(XY(l.EndPoint));
                    return r;
                case Arc a: // 호: 실제로 그려진 부분만 (양 끝점 + 지나가는 0·90·180·270°). 원 전체로 잡으면 여닫이 문 블록이 2배로 커짐
                    {
                        double a0 = a.StartAngle, sw = a.EndAngle - a0;
                        while (sw <= 0) sw += Math.PI * 2;
                        double mx = a.Normal.Z < 0 ? -1 : 1; // 뒤집힌 OCS = X 반전
                        Vec2 At(double t) => new Vec2(mx * (a.Center.X + a.Radius * Math.Cos(t)), a.Center.Y + a.Radius * Math.Sin(t));
                        r.Add(At(a0)); r.Add(At(a0 + sw));
                        for (int k = 0; k < 4; k++)
                        {
                            double d = (k * Math.PI / 2 - a0) % (Math.PI * 2);
                            if (d < 0) d += Math.PI * 2;
                            if (d <= sw) r.Add(At(k * Math.PI / 2));
                        }
                        return r;
                    }
                case Circle c:
                    {
                        double cx = c.Normal.Z < 0 ? -c.Center.X : c.Center.X;
                        r.Add(new Vec2(cx - c.Radius, c.Center.Y - c.Radius)); r.Add(new Vec2(cx + c.Radius, c.Center.Y + c.Radius));
                    }
                    return r;
                case CadWipeoutBase _:   // 이미지/와이프아웃: 경계값이 부정확
                case PdfUnderlay _:
                case XLine _:
                case Ray _:
                case Viewport _:
                case TextEntity _:
                case MText _:
                case Dimension _:
                    return r; // 문자/치수는 블록 크기에서 제외
            }
            var bb = e.GetBoundingBox();
            if (double.IsNaN(bb.Min.X) || double.IsInfinity(bb.Min.X) || Math.Abs(bb.Min.X) > 1e12) return r;
            r.Add(new Vec2(bb.Min.X, bb.Min.Y)); r.Add(new Vec2(bb.Max.X, bb.Max.Y));
            return r;
        }

        /// <summary>볼록(bulge) 포함 폴리라인 → 점 목록</summary>
        static List<Vec2> BulgePolyline(List<(Vec2 p, double bulge)> v, bool closed, Affine2 xf)
        {
            var r = new List<Vec2>();
            int n = v.Count;
            for (int i = 0; i < n; i++)
            {
                var p0 = v[i].p;
                r.Add(xf.Apply(p0));
                if (!closed && i == n - 1) break;
                double b = v[i].bulge;
                if (Math.Abs(b) < 1e-9) continue;
                var p1 = v[(i + 1) % n].p;
                // 호 보간
                double theta = 4 * Math.Atan(b);
                double chord = (p1 - p0).Length;
                if (chord < 1e-9) continue;
                double radius = chord / (2 * Math.Sin(Math.Abs(theta) / 2));
                var mid = (p0 + p1) * 0.5;
                var dir = (p1 - p0) * (1 / chord);
                var nrm = new Vec2(-dir.Y, dir.X);
                double h = Math.Sqrt(Math.Max(0, radius * radius - chord * chord / 4));
                var center = mid + nrm * (h * Math.Sign(b) * (Math.Abs(theta) > Math.PI ? -1 : 1));
                double a0 = Math.Atan2(p0.Y - center.Y, p0.X - center.X);
                int seg = Math.Max(2, (int)Math.Ceiling(Math.Abs(theta) / (Math.PI / 12)));
                for (int k = 1; k < seg; k++)
                {
                    double t = a0 + theta * k / seg;
                    r.Add(xf.Apply(new Vec2(center.X + radius * Math.Cos(t), center.Y + radius * Math.Sin(t))));
                }
            }
            return r;
        }

        // ------------------------------------------------------------
        // 출력 추가
        // ------------------------------------------------------------

        void AddShape(List<Vec2> pts, bool closed, bool filled, string layer, string type, Category cat)
        {
            if (_noRecog) return;
            if (cat != null && _rules.Learned.Get("layer", layer) == cat.Id) _out.Stats.LearnedShapes++;
            _out.Shapes.Add(new Shape { Pts = pts, Closed = closed, Filled = filled, Layer = layer, Type = type, Cat = cat, Bounds = Bounds2.Of(pts) });
        }

        void AddText(string s, Vec2 pos, double h, string layer)
        {
            if (string.IsNullOrWhiteSpace(s)) return;
            _out.Texts.Add(new TextItem { Text = s.Trim(), Pos = pos, Height = Math.Abs(h), Layer = layer });
            // 영역 검출에는 삽입점만 사용 (글자 높이가 비정상적으로 큰 문자가 있어 상자로 찍지 않음)
            AddBox(new Bounds2 { MinX = pos.X, MinY = pos.Y, MaxX = pos.X, MaxY = pos.Y });
        }

        static string SafePlain(MText m)
        {
            try { return m.PlainText; } catch { return m.Value; }
        }

        /// <summary>규칙에 안 걸린 직선 (벽 자동 추정용)</summary>
        void AddLoose(Vec2 a, Vec2 b, string layer)
        {
            if (_drop || _noRecog || (b - a).Length < 50) return; // 아주 짧은 선은 제외 (벽 추정은 200mm 이상만 사용)
            _out.LooseSegs.Add(new Seg { A = a, B = b, Layer = layer });
        }
        void AddLooseSegs(List<Vec2> p, bool closed, string layer)
        {
            for (int i = 0; i + 1 < p.Count; i++) AddLoose(p[i], p[i + 1], layer);
            if (closed && p.Count > 2) AddLoose(p[p.Count - 1], p[0], layer);
        }

        /// <summary>규칙에 안 걸린 닫힌 도형 (형상 판별용)</summary>
        void AddLooseShape(List<Vec2> pts, string layer, string type, bool filled)
        {
            if (_drop || _noRecog || pts.Count < 3 || pts.Count > 400) return;
            var b = Bounds2.Of(pts);
            if (b.Width < 100 && b.Height < 100) return; // 너무 작은 기호
            _out.LooseShapes.Add(new Shape { Pts = pts, Closed = true, Filled = filled, Layer = layer, Type = type, Bounds = b });
        }

        /// <summary>문 열림 표시 후보 호 (미분류 / 문 / 벽 / 창 레이어, 반지름 300~3000mm)</summary>
        void AddArc(Vec2 center, double radius, List<Vec2> pts, string layer, Category cat)
        {
            if (_drop || _noRecog || radius < 300 || radius > 3000 || pts.Count < 3) return;
            if (cat != null && cat.Mode != BuildMode.Door && cat.Mode != BuildMode.Wall && cat.Mode != BuildMode.Window) return;
            _out.Arcs.Add(new ArcItem { Center = center, Radius = radius, P0 = pts[0], P1 = pts[pts.Count - 1], Mid = pts[pts.Count / 2], Layer = layer, Cat = cat });
        }

        /// <summary>Draft.json 용 선 기록 (규칙 global.draft = false 면 안 함)</summary>
        void AddDraft(string type, List<Vec2> pts, bool closed)
        {
            if (!_rules.Draft || _drop || pts == null || pts.Count < 2) return;
            var xy = new double[pts.Count * 2];
            for (int i = 0; i < pts.Count; i++) { xy[i * 2] = pts[i].X; xy[i * 2 + 1] = pts[i].Y; }
            _out.Draft.Add(new DraftItem { Id = _out.Draft.Count + 1, Type = type, Xy = xy, Closed = closed });
        }

        /// <summary>Draft 용 호 분할: 현의 오차 10mm 이하 (각도 1~30도). o = 엔티티 좌표 → 월드</summary>
        static List<Vec2> DraftArc(Affine2 o, double cx, double cy, double r, double a0, double a1, double scale)
        {
            double rw = Math.Max(1e-9, r * scale);
            double step = rw > 10 ? 2 * Math.Acos(1 - 10 / rw) : Math.PI / 6;
            step = Math.Max(Math.PI / 180, Math.Min(Math.PI / 6, step));
            int n = Math.Max(1, (int)Math.Ceiling((a1 - a0) / step));
            var pts = new List<Vec2>(n + 1);
            for (int i = 0; i <= n; i++)
            {
                double t = a0 + (a1 - a0) * i / n;
                pts.Add(o.Apply(new Vec2(cx + r * Math.Cos(t), cy + r * Math.Sin(t))));
            }
            return pts;
        }

        // ------------------------------------------------------------
        // 인식·Draft 에서 뺄 선 (규칙 global.drop)
        // ------------------------------------------------------------

        /// <summary>도형의 실제 선종류 이름 (ByLayer → 레이어, ByBlock → 바깥 블록 삽입)</summary>
        string Linetype(Entity e, string layer)
        {
            string lt = e.LineType?.Name;
            if (string.IsNullOrEmpty(lt) || lt.Equals("ByLayer", StringComparison.OrdinalIgnoreCase))
                return _layerLt.TryGetValue(layer, out var l) ? l : "";
            if (lt.Equals("ByBlock", StringComparison.OrdinalIgnoreCase)) return _blockLt;
            return lt;
        }

        /// <summary>선의 양 끝 (1mm 반올림, 방향 무관) → 64비트 키</summary>
        static long LineKey(Vec2 a, Vec2 b)
        {
            long ax = (long)Math.Round(a.X), ay = (long)Math.Round(a.Y), bx = (long)Math.Round(b.X), by = (long)Math.Round(b.Y);
            if (ax > bx || (ax == bx && ay > by)) { (ax, bx) = (bx, ax); (ay, by) = (by, ay); }
            ulong h = 0x9E3779B97F4A7C15UL;
            foreach (long v in new[] { ax, ay, bx, by }) h = Mix(h ^ (ulong)v);
            return (long)h;
        }
        static ulong Mix(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }

        /// <summary>문자 틀 후보 기록: 규칙에 안 걸린 닫힌 폴리라인 (꼭짓점 6개 이하. 원은 구덩이·탱크 등 물체일 수 있어 제외)</summary>
        void NoteFrame(List<Vec2> pts, string layer, int draft0, int loose0, int shape0)
        {
            if (!_rules.DropTextFrames || _drop || pts.Count < 3) return;
            int n = pts.Count;
            if (n > 3 && (pts[0] - pts[n - 1]).Length < 1) n--; // 끝점이 시작점과 같으면 한 번만 셈
            if (n > 6) return;
            _frames.Add(new FrameRec
            {
                Pts = pts, Layer = layer,
                Draft = _out.Draft.Count > draft0 ? draft0 : -1,
                Loose0 = loose0, LooseN = _out.LooseSegs.Count - loose0,
                LooseShape = _out.LooseShapes.Count > shape0 ? shape0 : -1
            });
        }

        /// <summary>다 읽은 뒤: X 표시·문자 틀을 찾아 인식용 목록과 Draft 에서 지움</summary>
        void Cleanup()
        {
            var dDraft = new HashSet<int>(); var dLoose = new HashSet<int>(); var dLooseShape = new HashSet<int>(); var dShape = new HashSet<int>();
            var xLine = new bool[_lines.Count];
            int nx = _rules.DropXMarks ? FindXMarks(xLine) : 0;
            for (int i = 0; i < _lines.Count; i++)
                if (xLine[i]) Drop(_lines[i], dDraft, dLoose, dShape);
            int nf = _rules.DropTextFrames ? FindTextFrames(xLine, dDraft, dLoose, dLooseShape) : 0;

            if (dDraft.Count > 0) _out.Draft = _out.Draft.Where((d, i) => !dDraft.Contains(i)).ToList();
            if (dLoose.Count > 0) _out.LooseSegs = _out.LooseSegs.Where((d, i) => !dLoose.Contains(i)).ToList();
            if (dLooseShape.Count > 0) _out.LooseShapes = _out.LooseShapes.Where((d, i) => !dLooseShape.Contains(i)).ToList();
            if (dShape.Count > 0) _out.Shapes = _out.Shapes.Where((d, i) => !dShape.Contains(i)).ToList();
            _lines.Clear(); _frames.Clear(); _lineKeys.Clear();
            var st = _out.Stats;
            st.DupLines = _nDup; st.XMarks = nx; st.Circles = _nCircle; st.DimLines = _nDropLayer; st.TextFrames = nf;
            Log($"인식·Draft 에서 뺀 도형: 겹친 선 {_nDup:N0}, X 표시 {nx:N0}쌍, 작은·큰 원 {_nCircle:N0}, 치수·통심·중심선 {_nDropLayer:N0}, 문자 틀 {nf:N0}");
        }

        static void Drop(LineRec r, HashSet<int> dDraft, HashSet<int> dLoose, HashSet<int> dShape)
        {
            if (r.Draft >= 0) dDraft.Add(r.Draft);
            if (r.Loose >= 0) dLoose.Add(r.Loose);
            if (r.Shape >= 0) dShape.Add(r.Shape);
        }

        /// <summary>
        /// X 표시: 길이가 같고 (±30mm) 중점이 같은 (±20mm) 엇갈린 두 LINE = 사각형의 두 대각선.
        /// 찾은 선은 x[i] = true, 반환값 = 쌍 수
        /// </summary>
        int FindXMarks(bool[] x)
        {
            const double Tol = 20, LenTol = 30, SinMin = 0.26, MinLen = 100; // 15도 이상 엇갈림, 길이 100mm 이상
            int n = _lines.Count, pairs = 0;
            var head = new Dictionary<long, int>();
            var next = new int[n];
            long Key(long cx, long cy) => cx * 73856093L ^ cy * 19349663L;
            for (int i = 0; i < n; i++)
            {
                var li = _lines[i]; var di = li.B - li.A; double len = di.Length;
                next[i] = -1;
                if (len < MinLen) continue; // 아주 작은 + · × 기호 (글자를 분해한 선 등) 는 셈하지 않음
                var m = (li.A + li.B) * 0.5;
                long cx = (long)Math.Floor(m.X / Tol), cy = (long)Math.Floor(m.Y / Tol);
                for (long gx = cx - 1; gx <= cx + 1; gx++)
                    for (long gy = cy - 1; gy <= cy + 1; gy++)
                        if (head.TryGetValue(Key(gx, gy), out int j))
                            for (; j >= 0; j = next[j])
                            {
                                var lj = _lines[j]; var dj = lj.B - lj.A; double lenj = dj.Length;
                                if (Math.Abs(len - lenj) > LenTol || ((lj.A + lj.B) * 0.5 - m).Length > Tol) continue;
                                if (Math.Abs(di.X * dj.Y - di.Y * dj.X) < SinMin * len * lenj) continue; // 나란한 선
                                if (!x[i] || !x[j]) pairs++;
                                x[i] = x[j] = true;
                            }
                long k = Key(cx, cy);
                next[i] = head.TryGetValue(k, out int h) ? h : -1;
                head[k] = i;
            }
            return pairs;
        }

        /// <summary>
        /// 문자 틀: 단순한 사각형 (닫힌 폴리라인 꼭짓점 ≤ 6, LINE 4개) 안에 꼭 맞는 문자 (글자 높이 ≥ 짧은 변의 25%, 폭 ≥ 긴 변의 40%) 와
        /// 다른 선 2개 이하만 있는 것 (방·구역 이름의 틀). "9m x 3m" 처럼 크기를 적은 것은 물체 표시라 남김.
        /// </summary>
        int FindTextFrames(bool[] xLine, HashSet<int> dDraft, HashSet<int> dLoose, HashSet<int> dLooseShape)
        {
            // 후보: 닫힌 도형 + 규칙에 안 걸린 LINE 4개로 된 직사각형
            var cands = new List<(List<Vec2> Pts, string Layer, int Frame, int[] Lines)>();
            for (int i = 0; i < _frames.Count; i++) cands.Add((_frames[i].Pts, _frames[i].Layer, i, null));
            foreach (var q in LineRects(xLine)) cands.Add((q.Pts, _out.LooseSegs[_lines[q.Lines[0]].Loose].Layer, -1, q.Lines));
            if (cands.Count == 0 || _out.Texts.Count == 0) return 0;

            // 문자 격자 (5m 칸)
            const double TC = 5000;
            var tgrid = new Dictionary<long, List<int>>();
            long K(long cx, long cy) => cx * 1000003L + cy;
            for (int i = 0; i < _out.Texts.Count; i++)
            {
                var p = _out.Texts[i].Pos;
                long k = K((long)Math.Floor(p.X / TC), (long)Math.Floor(p.Y / TC));
                if (!tgrid.TryGetValue(k, out var l)) tgrid[k] = l = new List<int>();
                l.Add(i);
            }

            // 글자에 꼭 맞는 틀만 남김: 글자 폭 ≥ 긴 변의 40%, 글자 높이 ≥ 짧은 변의 36% (주석·문자 레이어의 틀은 25%)
            //  (작업대·설비처럼 이름을 적은 작은 물체는 보통 글자가 틀에 비해 작음) → 안쪽 사각형 (틀 자신의 변은 빼려고 조금 안쪽)
            var hit = new List<(int Cand, OrientedRect Inner, string Text)>();
            for (int c = 0; c < cands.Count; c++)
            {
                var poly = cands[c].Pts;
                var r = PolygonUtil.MinAreaRect(poly);
                if (r.Depth < 50) continue;
                var pb = Bounds2.Of(poly);
                double hMin = r.Depth * (_rules.IsTextFrameLayer(cands[c].Layer) ? 0.25 : 0.36);
                bool label = false, size = false; string text = "";
                for (long gx = (long)Math.Floor(pb.MinX / TC); gx <= (long)Math.Floor(pb.MaxX / TC) && !label && !size; gx++)
                    for (long gy = (long)Math.Floor(pb.MinY / TC); gy <= (long)Math.Floor(pb.MaxY / TC) && !label && !size; gy++)
                        if (tgrid.TryGetValue(K(gx, gy), out var l))
                            foreach (int ti in l)
                            {
                                var t = _out.Texts[ti];
                                if (t.Height < hMin || TextWidth(t) < r.Width * 0.4 || !pb.Contains(t.Pos) || !PolygonUtil.PointInPolygon(poly, t.Pos)) continue;
                                if (Recognizer.SizeTextRx.IsMatch(t.Text)) size = true; else { label = true; text = $"'{t.Text.Replace('\n', ' ')}' h={t.Height:F0} 틀 {r.Width:F0}x{r.Depth:F0} 레이어 {cands[c].Layer}/{t.Layer}"; }
                                break;
                            }
                if (!label || size) continue;
                double inset = Math.Min(50, r.Depth * 0.1);
                hit.Add((c, new OrientedRect { Center = r.Center, Width = r.Width - inset * 2, Depth = r.Depth - inset * 2, Rotation = r.Rotation }, text));
            }
            if (hit.Count == 0) return 0;

            // 안쪽에 든 선·도형 수 (개요용 Marks 로 셈. 문자 위치 점은 빼고)
            const double MC = 2000;
            var mgrid = new Dictionary<long, List<int>>();
            for (int h = 0; h < hit.Count; h++)
            {
                var b = hit[h].Inner.Bounds;
                for (long gx = (long)Math.Floor(b.MinX / MC); gx <= (long)Math.Floor(b.MaxX / MC); gx++)
                    for (long gy = (long)Math.Floor(b.MinY / MC); gy <= (long)Math.Floor(b.MaxY / MC); gy++)
                    {
                        long k = K(gx, gy);
                        if (!mgrid.TryGetValue(k, out var l)) mgrid[k] = l = new List<int>();
                        l.Add(h);
                    }
            }
            var inside = new int[hit.Count];
            foreach (var mk in _out.Marks)
            {
                if (!mk.IsSegment && mk.A.X == mk.B.X && mk.A.Y == mk.B.Y) continue; // 문자 삽입점
                var p = (mk.A + mk.B) * 0.5;
                if (!mgrid.TryGetValue(K((long)Math.Floor(p.X / MC), (long)Math.Floor(p.Y / MC)), out var l)) continue;
                foreach (int h in l)
                {
                    var r = hit[h].Inner;
                    double c = Math.Cos(r.Rotation), s = Math.Sin(r.Rotation), dx = p.X - r.Center.X, dy = p.Y - r.Center.Y;
                    if (Math.Abs(dx * c + dy * s) <= r.Width * 0.5 && Math.Abs(-dx * s + dy * c) <= r.Depth * 0.5) inside[h]++;
                }
            }

            int nf = 0;
            for (int h = 0; h < hit.Count; h++)
            {
                var cd = cands[hit[h].Cand];
                var cb = Bounds2.Of(cd.Pts);
                Trace?.Invoke($"textframe ({cb.Center.X:F0},{cb.Center.Y:F0}) {hit[h].Text} 안쪽 선 {inside[h]} → {(inside[h] > 2 ? "유지" : "뺌")}");
                if (inside[h] > 2) continue;
                nf++;
                if (cd.Frame >= 0)
                {
                    var f = _frames[cd.Frame];
                    if (f.Draft >= 0) dDraft.Add(f.Draft);
                    for (int k = 0; k < f.LooseN; k++) dLoose.Add(f.Loose0 + k);
                    if (f.LooseShape >= 0) dLooseShape.Add(f.LooseShape);
                }
                else foreach (int li in cd.Lines) Drop(_lines[li], dDraft, dLoose, new HashSet<int>());
            }
            return nf;
        }

        /// <summary>글자 폭 어림 (한글·한자 = 높이, 그 밖 = 높이의 0.65배. 여러 줄이면 가장 긴 줄)</summary>
        static double TextWidth(TextItem t)
        {
            double best = 0;
            foreach (var line in t.Text.Split('\n'))
            {
                double w = 0;
                foreach (char ch in line) w += ch >= 0x1100 ? 1.0 : 0.65;
                best = Math.Max(best, w);
            }
            return best * t.Height;
        }

        /// <summary>규칙에 안 걸린 LINE 4개가 끝끼리 이어진 직사각형 (각 사각형 한 번씩)</summary>
        IEnumerable<(List<Vec2> Pts, int[] Lines)> LineRects(bool[] xLine)
        {
            const double Snap = 2; // 끝점 맞춤 (mm)
            var head = new Dictionary<long, int>();
            int n = _lines.Count;
            var next = new int[n * 2];
            long PK(Vec2 p) => (long)Math.Round(p.X / Snap) * 1000003L ^ (long)Math.Round(p.Y / Snap) * 19349663L;
            bool Same(Vec2 p, Vec2 q) => Math.Abs(p.X - q.X) <= Snap && Math.Abs(p.Y - q.Y) <= Snap;
            for (int i = 0; i < n; i++)
            {
                next[i * 2] = next[i * 2 + 1] = -1;
                var r = _lines[i];
                if (r.Loose < 0 || xLine[i] || (r.B - r.A).Length > _rules.ShapeEquipMaxSide) continue;
                for (int e = 0; e < 2; e++)
                {
                    long k = PK(e == 0 ? r.A : r.B);
                    next[i * 2 + e] = head.TryGetValue(k, out int h) ? h : -1;
                    head[k] = i * 2 + e;
                }
            }
            // p 에서 시작하는 선들 (자기 자신 제외) 의 (번호, 다른 끝)
            IEnumerable<(int, Vec2)> From(Vec2 p, int not)
            {
                if (!head.TryGetValue(PK(p), out int h)) yield break;
                for (; h >= 0; h = next[h])
                {
                    int li = h / 2; if (li == not) continue;
                    var r = _lines[li]; var at = h % 2 == 0 ? r.A : r.B; var other = h % 2 == 0 ? r.B : r.A;
                    if (Same(at, p)) yield return (li, other);
                }
            }
            bool Perp(Vec2 u, Vec2 v) => Math.Abs(u.X * v.X + u.Y * v.Y) <= 0.02 * u.Length * v.Length;
            for (int i = 0; i < n; i++)
            {
                var r = _lines[i];
                if (r.Loose < 0 || xLine[i] || (r.B - r.A).Length > _rules.ShapeEquipMaxSide || (r.B - r.A).Length < 50) continue;
                var a = r.A; var b = r.B; var ab = b - a;
                foreach (var (j, c) in From(b, i))
                {
                    if (j < i || !Perp(ab, c - b)) continue;
                    foreach (var (k, d) in From(c, j))
                    {
                        if (k < i || k == i || !Perp(c - b, d - c) || (d - c + ab).Length > Snap * 4) continue; // ab 와 반대 방향 같은 길이
                        foreach (var (m, e) in From(d, k))
                        {
                            if (m < i || m == i || m == j || !Same(e, a)) continue;
                            yield return (new List<Vec2> { a, b, c, d }, new[] { i, j, k, m });
                        }
                    }
                }
            }
        }

        void AddSeg(Vec2 a, Vec2 b) => _out.Marks.Add(new Mark { IsSegment = true, A = a, B = b });
        void AddSegs(List<Vec2> p, bool closed)
        {
            for (int i = 0; i + 1 < p.Count; i++) AddSeg(p[i], p[i + 1]);
            if (closed && p.Count > 2) AddSeg(p[p.Count - 1], p[0]);
        }
        void AddBox(Bounds2 b)
        {
            if (!b.Valid) return;
            _out.Marks.Add(new Mark { IsSegment = false, A = new Vec2(b.MinX, b.MinY), B = new Vec2(b.MaxX, b.MaxY) });
        }
    }
}
