using System;

namespace DxfScene.Core
{
    /// <summary>
    /// 물체의 면에 붙이는 그림 (텍스처) 의 규칙. 모양은 상자 그대로이고 그림만 붙인다 (표시 전용).
    /// 그림 파일: Textures/{look}.png (1024×512). 왼쪽 절반 = 옆면 1칸, 오른쪽 절반 = 윗면 1칸 (그림 위쪽 = 물체 뒤쪽)
    /// 옆면은 길이에 맞춰 칸으로 나누어 반복해서 붙이고 (그림이 늘어나지 않게), 윗면은 긴 변 방향으로 칸을 나눈다.
    /// WPF (WpfMeshBuilder) 와 Web (meshes.js) 이 같은 규칙을 쓴다
    /// </summary>
    public static class SurfaceLook
    {
        public static readonly string[] Names = { "machine", "rack", "vehicle" };

        /// <summary>알 수 있는 이름이면 소문자로, 아니면 null</summary>
        public static string Normalize(string s)
        {
            s = s?.Trim().ToLowerInvariant();
            return Array.IndexOf(Names, s) >= 0 ? s : null;
        }

        /// <summary>옆면 칸 수 (면의 길이 len, 높이 h, m). 설비 = 높이의 1.2배 (최소 1m) 마다, 랙 = 2.4m 마다, 차량 = 1칸</summary>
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
    }
}
