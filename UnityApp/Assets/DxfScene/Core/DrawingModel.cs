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
        public Category Cat;
        public double Height3D; // 블록에 3D 정보가 있으면 높이(mm), 없으면 0
    }

    /// <summary>영역 검출용 표시 (선분 또는 경계상자)</summary>
    public struct Mark
    {
        public bool IsSegment;
        public Vec2 A, B;      // 선분 끝점 또는 상자 최소/최대
    }

    /// <summary>선분 (벽 자동 추정용)</summary>
    public struct Seg
    {
        public Vec2 A, B;
        public string Layer;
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
        public int EntityCount;
        public List<string> Warnings = new List<string>();
    }

    /// <summary>층/안 후보 영역</summary>
    public class Region
    {
        public int Index;
        public Bounds2 Bounds;
        public int MarkCount;
        public string FloorLabel;   // 인식된 층 문자 (예: "2F")
        public int? Floor;          // 인식된 층 번호 (지하는 음수)
        public string AltLabel;     // 인식된 안 문자 (예: "대안_통합배치형")
        public double LabelHeight;

        // ---- 사용자 선택 (UI) ----
        public bool Include = true;
        public int? UserFloor;      // 사용자가 입력한 층 번호
        public Vec2 Offset;         // 층 맞춤 사용자 보정량 (m)

        public int? EffectiveFloor => UserFloor ?? Floor;
        public override string ToString()
            => $"#{Index} [{Bounds.MinX:F0},{Bounds.MinY:F0} ~ {Bounds.MaxX:F0},{Bounds.MaxY:F0}] floor={(Floor.HasValue ? Floor.ToString() : "?")} '{FloorLabel}' alt='{AltLabel}' marks={MarkCount}";
    }
}
