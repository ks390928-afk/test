using System;
using System.Collections.Generic;

namespace DxfScene.Core
{
    /// <summary>
    /// 물체의 면에 붙이는 그림 (텍스처) 의 규칙. 모양은 상자 그대로이고 그림만 붙인다 (표시 전용).
    /// 그림 파일: Textures/{look}.png (2048×512) = 512×512 칸 4개: 정면 | 옆면 | 뒷면 | 윗면 (윗면 그림의 위쪽 = 물체 뒤쪽)
    /// 어느 변이 어느 면인지: 가장 긴 변 = 정면, 그 반대쪽 = 뒷면, 나머지 = 옆면
    ///  (랙은 긴 변 양쪽 모두 정면 그림, 차량은 긴 변 = 옆면이고 짧은 변이 정면·뒷면)
    /// 면은 길이에 맞춰 칸으로 나누어 반복해서 붙인다 (그림이 늘어나지 않게).
    /// WPF (WpfMeshBuilder) 와 Web (meshes.js) 이 같은 규칙을 쓴다
    /// </summary>
    public static class SurfaceLook
    {
        public static readonly string[] Names = { "machine", "rack", "vehicle" };

        /// <summary>그림 칸 번호</summary>
        public const int TileFront = 0, TileSide = 1, TileBack = 2, TileTop = 3, TileCount = 4;

        /// <summary>알 수 있는 이름이면 소문자로, 아니면 null</summary>
        public static string Normalize(string s)
        {
            s = s?.Trim().ToLowerInvariant();
            return Array.IndexOf(Names, s) >= 0 ? s : null;
        }

        /// <summary>면 칸 수 (면의 길이 len, 높이 h, m). 설비 = 높이의 1.2배 (최소 1m) 마다, 랙 = 2.4m 마다, 차량 = 1칸</summary>
        public static int SideCount(string look, double len, double h)
        {
            double unit = look == "rack" ? 2.4 : look == "machine" ? Math.Max(h * 1.2, 1.0) : double.PositiveInfinity;
            return Count(len / unit);
        }

        /// <summary>윗면 칸 수 (긴 변 L, 짧은 변 S, m). 설비 = 짧은 변 길이 (최소 1m) 마다, 랙 = 2.4m 마다, 차량 = 1칸</summary>
        public static int TopCount(string look, double L, double S)
        {
            double unit = look == "rack" ? 2.4 : look == "machine" ? Math.Max(S, 1.0) : double.PositiveInfinity;
            return Count(L / unit);
        }

        // 반올림은 JavaScript 의 Math.round 와 같게 (x.5 는 올림)
        static int Count(double v) => double.IsNaN(v) ? 1 : Math.Max(1, Math.Min(64, (int)Math.Floor(v + 0.5)));

        /// <summary>
        /// 가장 긴 변의 방향 t0 와 바깥쪽 법선 n0 (다각형은 반시계). 정면 = n0 쪽, 윗면 그림의 위쪽 (뒤) = -n0 쪽
        /// </summary>
        public static void Frame(IList<Vec2> p, out Vec2 t0, out Vec2 n0)
        {
            int n = p.Count, i0 = 0;
            double best = -1;
            for (int i = 0; i < n; i++)
            {
                double l = (p[(i + 1) % n] - p[i]).Length;
                if (l > best + 1e-9) { best = l; i0 = i; }
            }
            t0 = best > 0 ? (p[(i0 + 1) % n] - p[i0]) * (1 / best) : new Vec2(1, 0);
            n0 = new Vec2(t0.Y, -t0.X);
        }

        /// <summary>다각형 (반시계) 의 변마다 붙일 그림 칸 번호</summary>
        public static int[] EdgeTiles(string look, IList<Vec2> p)
        {
            Frame(p, out var t0, out var n0);
            int n = p.Count;
            var r = new int[n];
            for (int i = 0; i < n; i++)
            {
                var d = p[(i + 1) % n] - p[i];
                double l = d.Length;
                if (l < 1e-12) { r[i] = TileSide; continue; }
                var nrm = new Vec2(d.Y / l, -d.X / l); // 바깥쪽 법선
                double dn = Vec2.Dot(nrm, n0);
                // 0 = 정면쪽 긴 변, 1 = 그 반대 (뒤), 2 = 옆 (긴 변 방향 쪽), 3 = 옆 (반대쪽)
                int role = dn > 0.7 ? 0 : dn < -0.7 ? 1 : Vec2.Dot(nrm, t0) > 0 ? 2 : 3;
                r[i] = Tile(look, role);
            }
            return r;
        }

        static int Tile(string look, int role)
        {
            switch (look)
            {
                case "rack": return role < 2 ? TileFront : TileSide;
                case "vehicle": return role < 2 ? TileSide : role == 2 ? TileFront : TileBack;
                default: return role == 0 ? TileFront : role == 1 ? TileBack : TileSide;
            }
        }
    }
}
