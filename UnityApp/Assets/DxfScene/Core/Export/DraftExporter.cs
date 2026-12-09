using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace DxfScene.Core.Export
{
    /// <summary>
    /// Draft.json (D:\Dxf2Json 의 Draft.json 과 같은 형식) 을 층마다 Draft1.json, Draft2.json … 으로 출력.
    ///  - 내용: 그 층 영역 안의 모든 선 (선·폴리라인·호·원·타원·스플라인, 블록 분해 후. 문자·해치 제외)
    ///  - 좌표: Layout Json 과 같음 (층 맞춤 회전·이동 후, 93 중심 = 원점), m, 소수 3자리
    ///  - 형식: { "Project", "LayoutEditorVersion", "SaveDateTime" (Layout Json 과 같은 값), "entities": [ { "entityId", "entityType", "points": [ { "x", "y", "z" } … ] } … ] }, 들여쓰기 2, 점은 1행씩
    ///  - 가로·세로 모두 최소 크기 (기본 0.1 m) 보다 작은 선은 제외. 0.01 m 이내의 같은 점이 이어지면 하나로
    /// </summary>
    public static class DraftExporter
    {
        const double SameTol = 0.01; // m

        /// <summary>층 번호 (Layout 의 1, 2, …) 마다 출력할 엔티티 수</summary>
        public static Dictionary<int, int> Count(FlatDrawing d, SceneModel model, LayoutDocument doc, double minSize)
        {
            var r = new Dictionary<int, int>();
            foreach (var f in doc.FloorOrigins) r[f.Number] = Entities(d, model, f, minSize).Count();
            return r;
        }

        /// <summary>층 하나의 Draft.json 쓰기. 쓴 엔티티 수를 돌려줌</summary>
        /// <param name="doc">같이 출력한 Layout Json (머리의 Project·LayoutEditorVersion·SaveDateTime 을 같게)</param>
        public static int Write(TextWriter w, LayoutDocument doc, FlatDrawing d, SceneModel model, (int Number, int SceneFloor, Vec2 Origin, Bounds2 Clip) floor, double minSize)
        {
            var list = Entities(d, model, floor, minSize).ToList();
            w.NewLine = "\n";
            w.WriteLine("{");
            // 머리 (Layout Json 과 같은 값)
            w.WriteLine($"  \"Project\": {LayoutJson.Quote(doc.Project)},");
            w.WriteLine($"  \"LayoutEditorVersion\": {LayoutJson.Quote(doc.LayoutEditorVersion)},");
            w.WriteLine($"  \"SaveDateTime\": {LayoutJson.Quote(doc.SaveDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture))},");
            if (list.Count == 0) { w.WriteLine("  \"entities\": []"); w.WriteLine("}"); return 0; }
            w.WriteLine("  \"entities\": [");
            for (int i = 0; i < list.Count; i++)
            {
                w.Write("    ");
                WriteEntity(w, list[i], "    ");
                w.WriteLine(i + 1 < list.Count ? "," : "");
            }
            w.WriteLine("  ]");
            w.WriteLine("}");
            return list.Count;
        }

        /// <summary>파일 이름: Draft1.json, Draft2.json …</summary>
        public static string FileName(int floorNumber) => $"Draft{floorNumber}.json";

        // 그 층 영역 안의 선 → (번호, 종류, 점 목록 m)
        static IEnumerable<(int Id, string Type, List<Vec2> Pts)> Entities(FlatDrawing d, SceneModel model, (int Number, int SceneFloor, Vec2 Origin, Bounds2 Clip) floor, double minSize)
        {
            var sf = model.Floors.FirstOrDefault(x => x.Floor == floor.SceneFloor);
            if (sf?.Region == null || d?.Draft == null) yield break;
            var area = sf.Region.Bounds;
            // FLOOR 범위 (Layout 좌표) 밖은 잘라냄 → Draft 전체 범위 = FLOOR 범위 (중심 = 원점)
            var clip = floor.Clip.Valid
                ? new Bounds2 { MinX = floor.Clip.MinX - floor.Origin.X, MinY = floor.Clip.MinY - floor.Origin.Y, MaxX = floor.Clip.MaxX - floor.Origin.X, MaxY = floor.Clip.MaxY - floor.Origin.Y }
                : Bounds2.Empty;
            int nextId = d.Draft.Count > 0 ? d.Draft.Max(x => x.Id) + 1 : 1; // 잘려서 둘 이상으로 나뉜 선의 뒷부분 번호
            foreach (var it in d.Draft)
            {
                var xy = it.Xy;
                int n = xy.Length / 2;
                if (n < 2) continue;
                double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
                for (int i = 0; i < n; i++)
                {
                    x0 = Math.Min(x0, xy[i * 2]); x1 = Math.Max(x1, xy[i * 2]);
                    y0 = Math.Min(y0, xy[i * 2 + 1]); y1 = Math.Max(y1, xy[i * 2 + 1]);
                }
                if (!area.Contains(new Vec2((x0 + x1) / 2, (y0 + y1) / 2))) continue;
                if ((x1 - x0) * 0.001 < minSize && (y1 - y0) * 0.001 < minSize) continue;

                var all = new List<Vec2>(n + 1);
                for (int i = 0; i <= n; i++)
                {
                    if (i == n && !it.Closed) break;
                    all.Add(sf.ToScene(new Vec2(xy[(i % n) * 2], xy[(i % n) * 2 + 1])) - floor.Origin);
                }
                var pieces = clip.Valid ? ClipPolyline(all, clip) : new List<List<Vec2>> { all };
                bool cut = pieces.Count != 1 || pieces[0].Count != all.Count;
                bool first = true;
                foreach (var piece in pieces)
                {
                    var pts = new List<Vec2>(piece.Count);
                    foreach (var p in piece)
                        if (pts.Count == 0 || (pts[pts.Count - 1] - p).Length > SameTol) pts.Add(p);
                    if (pts.Count < 2) continue;
                    if (cut)
                    {
                        var pb = Bounds2.Of(pts);
                        if (pb.Width < minSize && pb.Height < minSize) continue;
                    }
                    string type = cut && it.Type == "CIRCLE" ? "ARC" : it.Type; // 잘린 원은 호
                    yield return (first ? it.Id : nextId++, type, pts);
                    first = false;
                }
            }
        }

        /// <summary>꺾은선을 사각형으로 자름 (Liang–Barsky). 안에 든 부분들을 이어진 조각마다 돌려줌</summary>
        static List<List<Vec2>> ClipPolyline(List<Vec2> pts, Bounds2 r)
        {
            var res = new List<List<Vec2>>();
            List<Vec2> cur = null;
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                var a = pts[i]; var b = pts[i + 1];
                double t0 = 0, t1 = 1, dx = b.X - a.X, dy = b.Y - a.Y;
                bool Edge(double p, double q)
                {
                    if (Math.Abs(p) < 1e-12) return q >= 0;
                    double t = q / p;
                    if (p < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
                    else { if (t < t0) return false; if (t < t1) t1 = t; }
                    return true;
                }
                if (!(Edge(-dx, a.X - r.MinX) && Edge(dx, r.MaxX - a.X) && Edge(-dy, a.Y - r.MinY) && Edge(dy, r.MaxY - a.Y))) { cur = null; continue; }
                var ca = t0 > 0 ? new Vec2(a.X + dx * t0, a.Y + dy * t0) : a;
                var cb = t1 < 1 ? new Vec2(a.X + dx * t1, a.Y + dy * t1) : b;
                if (cur == null || t0 > 0) { cur = new List<Vec2> { ca }; res.Add(cur); }
                cur.Add(cb);
                if (t1 < 1) cur = null;
            }
            return res;
        }

        // 들여쓰기 2, 점은 1행씩 (indent = 이 객체가 놓인 줄의 들여쓰기)
        static void WriteEntity(TextWriter w, (int Id, string Type, List<Vec2> Pts) e, string indent)
        {
            string i1 = indent + "  ", i2 = indent + "    ";
            w.WriteLine("{");
            w.WriteLine($"{i1}\"entityId\": {e.Id},\"entityType\": {LayoutJson.Quote(e.Type)},");
            w.WriteLine($"{i1}\"points\": [");
            // 점 1개 = 1행: { "x": 1.234,"y": 5.678,"z": 0 } (z 는 평면이라 0)
            for (int i = 0; i < e.Pts.Count; i++)
                w.WriteLine($"{i2}{{ \"x\": {Num(e.Pts[i].X)},\"y\": {Num(e.Pts[i].Y)},\"z\": 0 }}" + (i + 1 < e.Pts.Count ? "," : ""));
            w.WriteLine($"{i1}]");
            w.Write($"{indent}}}");
        }

        // Number(v.toFixed(3)) 과 같게: 소수 3자리, 끝의 0 은 뺌
        static string Num(double v)
        {
            double r = Math.Round(v, 3, MidpointRounding.AwayFromZero);
            if (r == 0) r = 0; // -0 → 0
            return r.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
