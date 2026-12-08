using System.Collections.Generic;

namespace DxfScene.Core
{
    /// <summary>3D 물체 형태</summary>
    public enum ObjKind
    {
        Prism,   // 다각형 돌출
        Box,     // 방향 있는 상자
        Flat,    // 바닥 면 (다각형)
        Stair,   // 계단 (상자 + 단수)
        Cylinder,
        Tree,
        Label,   // 떠 있는 문자
    }

    /// <summary>
    /// 장면 물체. 좌표는 장면 좌표 (m): X = 도면 X, Z = 도면 Y, 높이 = Base ~ Base+Height
    /// </summary>
    public class SceneObject
    {
        public Category Cat;
        public ObjKind Kind;
        public int Floor;
        public List<Vec2> Poly;      // Prism / Flat
        public OrientedRect Rect;    // Box / Stair / Cylinder / Tree / Label (m)
        public double Base;          // 층 바닥 기준 + 띄움 (m, 절대 높이)
        public double Height;        // m
        public int Steps;            // 계단 단수
        public string Text;          // Label 문자 / 원본 블록명 등
        public string Source;        // 출처 (레이어·블록·형상 판별·문자) — 화면에서 묶어 보이기·숨기기용
        public double TextSize;      // Label 글자 높이 (m)
        public List<Vec2> Path;      // 도로 중심선 (m, 두 줄 고리 조각 등). 있으면 출력 (ROAD) 에 이 선을 그대로 씀
        public double PathWidth;     // Path 의 도로 폭 (m)

        /// <summary>3D 화면에서 바닥판 위 요소를 띄우는 높이 (m). 바닥 면과 같은 높이의 면이 깜빡이는 것 (Z-fighting) 방지. 출력에는 영향 없음</summary>
        public const double ViewLift = 0.02;

        /// <summary>3D 화면에 그릴 밑면 높이: 바닥판 (Slab) 은 그대로, 그 밖은 ViewLift 만큼 위로</summary>
        public double ViewBase => Cat != null && Cat.Id == "Slab" ? Base : Base + ViewLift;
    }

    public class SceneFloor
    {
        public int Floor;
        public double Elevation;     // m
        public Region Region;
        public Bounds2 Bounds;       // 장면 좌표 (m)
        public Vec2 Offset;          // 도면 좌표 (mm) → 장면 좌표 (m): Rotation 만큼 돌린 (p × 0.001) + Offset
        public int Rotation;         // 층 맞춤 회전 (도, 반시계)

        /// <summary>도면 좌표 (mm) → 장면 좌표 (m)</summary>
        public Vec2 ToScene(Vec2 p) => FloorAligner.Rotate(p * 0.001, Rotation) + Offset;
    }

    public class SceneModel
    {
        public List<SceneObject> Objects = new List<SceneObject>();
        public List<SceneFloor> Floors = new List<SceneFloor>();
        public Bounds2 Bounds = Bounds2.Empty;
        public List<string> Log = new List<string>();

        /// <summary>카테고리별 개수 요약</summary>
        public Dictionary<string, int> CountByCategory()
        {
            var d = new Dictionary<string, int>();
            foreach (var o in Objects)
            {
                string k = o.Cat?.Id ?? "?";
                d[k] = d.TryGetValue(k, out var n) ? n + 1 : 1;
            }
            return d;
        }
    }
}
