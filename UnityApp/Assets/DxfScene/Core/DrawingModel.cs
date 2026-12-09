using System;
using System.Collections.Generic;

namespace DxfScene.Core
{
    /// <summary>평면화된 도형 (월드 좌표, mm)</summary>
    public class Shape
    {
        public List<Vec2> Pts;
        public bool Closed;
        public bool Filled;      // 해치/솔리드 (면)
        public string Layer;
        public string Type;      // LINE, POLY, ARC, CIRCLE, HATCH …
        public Category Cat;
        public Bounds2 Bounds;
    }

    /// <summary>문자</summary>
    public class TextItem
    {
        public string Text;
        public Vec2 Pos;
        public double Height; // mm
        public string Layer;
    }

    /// <summary>블록 삽입 (분해하지 않고 하나의 물체로 취급)</summary>
    public class InsertItem
    {
        public string Block;
        public string Layer;
        public OrientedRect Rect;
        public Vec2 Origin;     // 블록 기준점 (삽입점)
        public Category Cat;
        public double Height3D; // 블록에 3D 정보가 있으면 높이(mm), 없으면 0
    }

    /// <summary>영역 검출용 표시 (선분 또는 경계상자)</summary>
    public struct Mark
    {
        public bool IsSegment;
        public Vec2 A, B;      // 선분 끝점 또는 상자 최소/최대
    }

    /// <summary>Draft.json 용 선 하나 (DXF 엔티티 1개, 블록 분해 후. 월드 좌표 mm, x,y 번갈아)</summary>
    public sealed class DraftItem
    {
        public int Id;          // 엔티티 번호 (읽은 순서, 1부터)
        public string Type;     // LINE, LWPOLYLINE, POLYLINE, ARC, CIRCLE, ELLIPSE, SPLINE
        public double[] Xy;
        public bool Closed;
    }

    /// <summary>선분 (벽 자동 추정용)</summary>
    public struct Seg
    {
        public Vec2 A, B;
        public string Layer;
    }

    /// <summary>호 (문 열림 표시 후보, 월드 좌표 mm)</summary>
    public class ArcItem
    {
        public Vec2 Center, P0, P1, Mid;   // 중심, 시작/끝점, 호 가운데 점
        public double Radius;
        public string Layer;
        public Category Cat;               // 레이어 규칙 (없으면 null)
        /// <summary>벌어진 각도 (도)</summary>
        public double SweepDeg
        {
            get
            {
                double a = Math.Atan2(P0.Y - Center.Y, P0.X - Center.X), b = Math.Atan2(P1.Y - Center.Y, P1.X - Center.X);
                double d = Math.Abs(b - a) * 180 / Math.PI;
                if (d > 180) d = 360 - d;
                // 가운데 점이 짧은 쪽 호 위에 없으면 큰 호
                var m = (P0 + P1) * 0.5;
                bool shortSide = Vec2.Dot(Mid - Center, m - Center) > 0;
                return shortSide ? d : 360 - d;
            }
        }
    }

    /// <summary>도면 한 장을 평면화한 결과</summary>
    public class FlatDrawing
    {
        public string Path;
        public List<Shape> Shapes = new List<Shape>();
        public List<TextItem> Texts = new List<TextItem>();
        public List<InsertItem> Inserts = new List<InsertItem>();
        public List<Mark> Marks = new List<Mark>();
        public List<Seg> LooseSegs = new List<Seg>(); // 규칙에 안 걸린 직선
        public List<Shape> LooseShapes = new List<Shape>(); // 규칙에 안 걸린 닫힌 도형 (폴리라인, 원, 작은 해치) — 형상 판별용
        public List<ArcItem> Arcs = new List<ArcItem>();    // 반지름 300~3000mm 의 호 (미분류 / 문 / 벽 / 창 레이어) — 문 열림 판별용
        public List<DraftItem> Draft = new List<DraftItem>(); // 모든 선 (Draft.json 출력용, 문자·해치 제외)
        public int EntityCount;
        public double UnitMm = 1;   // 도면 1 단위 = 몇 mm (읽을 때 좌표에 곱함)
        public List<string> Warnings = new List<string>();
    }

    /// <summary>층/안 후보 영역</summary>
    /// <summary>층 맞춤 방법</summary>
    public enum AlignKind
    {
        None,
        Base,       // 맨 아래층 (기준)
        LowerLeft,  // 벽·기둥 범위의 왼쪽 아래끼리
        Frame,      // 도면 틀의 왼쪽 아래끼리
        Auto,       // 아래층의 벽·기둥에 맞춘 자동 결과
        Pins,       // 점 맞춤 (사용자가 고른 같은 점)
    }

    /// <summary>점 맞춤의 한 쌍: 이 영역의 점 Here 와 기준 영역 (RefIndex) 의 같은 점 There (도면 좌표 mm)</summary>
    public sealed class AlignPin
    {
        public Vec2 Here;
        public int RefIndex;
        public Vec2 There;
    }

    public class Region
    {
        public int Index;
        public Bounds2 Bounds;
        public bool HasFrame;       // Bounds = 도면 틀 (긴 선으로 된 사각형)
        public int MarkCount;
        public string FloorLabel;   // 인식된 층 문자 (예: "2F")
        public int? Floor;          // 인식된 층 번호 (지하는 음수)
        public string AltLabel;     // 인식된 안 문자 (예: "대안_통합배치형")
        public double LabelHeight;

        // ---- 사용자 선택 (UI) ----
        public bool Include = true;
        public int? UserFloor;      // 사용자가 입력한 층 번호
        public Vec2 Offset;         // 층 맞춤 사용자 보정량 (m). 자동 맞춤이면 자동 결과에 더함
        public int? Rotation;       // 층 맞춤 회전 (도, 반시계, 0/90/180/270). null = 자동 (아래층의 벽·기둥에 맞춰 회전·위치 추정)
        public List<AlignPin> Pins = new List<AlignPin>(); // 점 맞춤: 이 영역의 점 ↔ 다른 영역 (아래층) 의 같은 점. 있으면 자동·틀 맞춤 대신 씀

        // ---- 3D 생성 결과 (층 맞춤) ----
        public int AppliedRotation; // 실제로 쓴 회전 (도)
        public bool AutoAligned;    // 자동 맞춤으로 회전·위치를 정했는지 (false = 왼쪽 아래 맞춤)
        public double AlignScore;   // 자동 맞춤의 겹친 정도 (0~1, 기준층과 벽·기둥이 겹친 비율)
        public AlignKind AlignedBy; // 위치를 무엇으로 정했는지
        public int AlignRef;        // 점 맞춤의 기준 영역 번호

        public int? EffectiveFloor => UserFloor ?? Floor;
        public override string ToString()
            => $"#{Index} [{Bounds.MinX:F0},{Bounds.MinY:F0} ~ {Bounds.MaxX:F0},{Bounds.MaxY:F0}] floor={(Floor.HasValue ? Floor.ToString() : "?")} '{FloorLabel}' alt='{AltLabel}' marks={MarkCount}{(HasFrame ? " frame" : "")}";
    }
}
