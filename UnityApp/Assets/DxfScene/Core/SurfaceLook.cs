using System;
using System.Collections.Generic;
using DxfScene.Core.Export;

namespace DxfScene.Core
{
    /// <summary>
    /// 물체의 면에 붙이는 그림 (텍스처) 의 규칙. 모양은 상자 그대로이고 그림만 붙인다 (표시 전용).
    /// 그림 파일: Textures/{look}.png (2560×512) = 512×512 칸 5개: 정면 | 옆면 | 뒷면 | 윗면 | 옆면 2 (윗면 그림의 위쪽 = 물체 뒤쪽)
    /// 어느 변이 어느 면인지: 가장 긴 변 = 정면, 그 반대쪽 = 뒷면, 나머지 = 옆면
    ///  (랙은 긴 변 양쪽 모두 정면 그림, 차량은 긴 변 = 옆면이고 짧은 변이 정면·뒷면,
    ///   작업자는 정면에서 볼 때 오른쪽 옆면 (사람의 왼쪽) = 옆면, 왼쪽 옆면 (사람의 오른쪽) = 옆면 2)
    /// 각 면에 그림 1장을 면 크기에 맞춰 늘려 붙인다 (반복하지 않음).
    /// 어떤 그림을 붙일지는 출력 종류로 정함 (ForType): MACHINE = 설비 (랙·차량은 제 그림), WORKER = 작업자, BOX = 상자 (요소 색 + 모서리), 나머지 = 단색.
    /// 트리 줄에서 모델을 지정했고 그 모델에 정해진 그림이 있으면 그 그림 (For / ForModel)
    /// WPF (WpfMeshBuilder) 와 Web (meshes.js) 이 같은 규칙을 쓴다
    /// </summary>
    public static class SurfaceLook
    {
        public static readonly string[] Names = { "machine", "rack", "vehicle", "worker", "box" };

        /// <summary>
        /// 출력 종류에 맞춘 그림 이름 (출력되는 모양과 같게 보이도록). 그 밖의 종류는 null (단색).
        /// catLook = 요소의 규칙 파일 "look". MACHINE 이라도 랙·차량은 제 그림을 그대로 씀
        /// </summary>
        public static string ForType(LayoutType type, string catLook)
        {
            switch (type)
            {
                case LayoutType.Machine: return catLook == "rack" || catLook == "vehicle" ? catLook : "machine";
                case LayoutType.Rack: return "rack";
                case LayoutType.Truck: return "vehicle";
                case LayoutType.Worker: return "worker";
                case LayoutType.Box: return "box";
                default: return null;
            }
        }

        /// <summary>
        /// 물체 하나의 그림: 출력 종류 + 트리 줄에서 지정한 모델 (없으면 null).
        /// 지정 모델에 그림이 있으면 (작업자 모델 → 작업자 등) 그 그림, 아니면 종류의 그림. 그림을 쓰는 종류 (MACHINE·BOX·WORKER) 에서만
        /// </summary>
        public static string For(LayoutType type, string catLook, string assignedModel, LayoutExportSettings s)
        {
            if (type != LayoutType.Machine && type != LayoutType.Rack && type != LayoutType.Truck && type != LayoutType.Box && type != LayoutType.Worker) return null;
            return ForModel(assignedModel, s) ?? ForType(type, catLook);
        }

        /// <summary>모델 이름 → 그림 (종류의 기본 모델 = 그 종류의 그림, 규칙 파일 modelLooks). 모르는 모델은 null</summary>
        public static string ForModel(string model, LayoutExportSettings s)
        {
            model = model?.Trim();
            if (string.IsNullOrEmpty(model) || s == null) return null;
            if (model == s.WorkerModel) return "worker";
            if (model == s.MachineModel) return "machine";
            if (model == s.RackModel) return "rack";
            if (model == s.TruckModel) return "vehicle";
            if (model == s.BoxModel) return "box";
            return s.ModelLooks.TryGetValue(model, out var l) ? l : null;
        }

        /// <summary>그림 칸 번호 (옆면 2 = 반대쪽 옆면, 작업자만 씀)</summary>
        public const int TileFront = 0, TileSide = 1, TileBack = 2, TileTop = 3, TileSide2 = 4, TileCount = 5;

        /// <summary>그림에 요소 색을 곱하는 비율 (작업자는 사진 색을 거의 그대로, 상자는 요소 색 그대로 = 출력 색)</summary>
        public static double TintAmount(string look) => look == "worker" ? 0.1 : look == "box" ? 1.0 : 0.35;

        /// <summary>알 수 있는 이름이면 소문자로, 아니면 null</summary>
        public static string Normalize(string s)
        {
            s = s?.Trim().ToLowerInvariant();
            return Array.IndexOf(Names, s) >= 0 ? s : null;
        }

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
                case "worker": return role == 0 ? TileFront : role == 1 ? TileBack : role == 2 ? TileSide : TileSide2;
                default: return role == 0 ? TileFront : role == 1 ? TileBack : TileSide;
            }
        }
    }
}
