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
    ///  - 형식: 엔티티 1개 = { "entityId", "entityType", "points": [ { "x", "y" } … ] }, 여러 개면 { "entities": [ … ] }, 들여쓰기 2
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
        public static int Write(TextWriter w, FlatDrawing d, SceneModel model, (int Number, int SceneFloor, Vec2 Origin) floor, double minSize)
        {
            var list = Entities(d, model, floor, minSize).ToList();
            w.NewLine = "\n";
            if (list.Count == 1) { WriteEntity(w, list[0], ""); w.WriteLine(); return 1; }
            w.WriteLine("{");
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
        static IEnumerable<(int Id, string Type, List<Vec2> Pts)> Entities(FlatDrawing d, SceneModel model, (int Number, int SceneFloor, Vec2 Origin) floor, double minSize)
        {
            var sf = model.Floors.FirstOrDefault(x => x.Floor == floor.SceneFloor);
            if (sf?.Region == null || d?.Draft == null) yield break;
            var area = sf.Region.Bounds;
            foreach (var it in d.Draft)
            {
                var xy = it.Xy;
                int n = xy.Length / 2;
                if (n < 2) continue;
                // 영역 판정: 선의 외접 사각형 중심
                double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
                for (int i = 0; i < n; i++)
                {
                    x0 = Math.Min(x0, xy[i * 2]); x1 = Math.Max(x1, xy[i * 2]);
                    y0 = Math.Min(y0, xy[i * 2 + 1]); y1 = Math.Max(y1, xy[i * 2 + 1]);
                }
                if (!area.Contains(new Vec2((x0 + x1) / 2, (y0 + y1) / 2))) continue;
                // 최소 크기 (가로·세로 모두 작으면 제외) — 회전해도 크기는 같으므로 도면 좌표로 판정
                if ((x1 - x0) * 0.001 < minSize && (y1 - y0) * 0.001 < minSize) continue;

                // Layout 좌표 (m) 로 바꾸고 같은 점이 이어지면 하나로. 닫힌 선은 처음 점으로 돌아옴
                var pts = new List<Vec2>(n + 1);
                for (int i = 0; i <= n; i++)
                {
                    if (i == n && !it.Closed) break;
                    int k = i % n;
                    var p = sf.ToScene(new Vec2(xy[k * 2], xy[k * 2 + 1])) - floor.Origin;
                    if (pts.Count > 0 && (pts[pts.Count - 1] - p).Length <= SameTol) continue;
                    pts.Add(p);
                }
                if (pts.Count < 2) continue;
                yield return (it.Id, it.Type, pts);
            }
        }

        // JSON.stringify(…, null, 2) 과 같은 모양 (indent = 이 객체가 놓인 줄의 들여쓰기)
        static void WriteEntity(TextWriter w, (int Id, string Type, List<Vec2> Pts) e, string indent)
        {
            string i1 = indent + "  ", i2 = indent + "    ", i3 = indent + "      ";
            w.WriteLine("{");
            w.WriteLine($"{i1}\"entityId\": {e.Id},");
            w.WriteLine($"{i1}\"entityType\": {LayoutJson.Quote(e.Type)},");
            w.WriteLine($"{i1}\"points\": [");
            for (int i = 0; i < e.Pts.Count; i++)
            {
                w.WriteLine($"{i2}{{");
                w.WriteLine($"{i3}\"x\": {Num(e.Pts[i].X)},");
                w.WriteLine($"{i3}\"y\": {Num(e.Pts[i].Y)}");
                w.WriteLine($"{i2}}}" + (i + 1 < e.Pts.Count ? "," : ""));
            }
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
