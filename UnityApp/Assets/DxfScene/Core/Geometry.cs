using System;
using System.Collections.Generic;

namespace DxfScene.Core
{
    /// <summary>2D 벡터 (도면 좌표, 단위 mm)</summary>
    public struct Vec2
    {
        public double X, Y;
        public Vec2(double x, double y) { X = x; Y = y; }
        public static Vec2 operator +(Vec2 a, Vec2 b) => new Vec2(a.X + b.X, a.Y + b.Y);
        public static Vec2 operator -(Vec2 a, Vec2 b) => new Vec2(a.X - b.X, a.Y - b.Y);
        public static Vec2 operator *(Vec2 a, double s) => new Vec2(a.X * s, a.Y * s);
        public double Length => Math.Sqrt(X * X + Y * Y);
        public static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;
        public static double Cross(Vec2 a, Vec2 b) => a.X * b.Y - a.Y * b.X;
        public override string ToString() => $"({X:F0},{Y:F0})";
    }

    /// <summary>축 정렬 2D 경계 상자</summary>
    public struct Bounds2
    {
        public double MinX, MinY, MaxX, MaxY;
        public bool Valid => MinX <= MaxX && MinY <= MaxY;
        public static Bounds2 Empty => new Bounds2 { MinX = double.MaxValue, MinY = double.MaxValue, MaxX = double.MinValue, MaxY = double.MinValue };
        public double Width => MaxX - MinX;
        public double Height => MaxY - MinY;
        public double Area => Valid ? Width * Height : 0;
        public Vec2 Center => new Vec2((MinX + MaxX) * 0.5, (MinY + MaxY) * 0.5);

        public void Add(Vec2 p)
        {
            if (p.X < MinX) MinX = p.X; if (p.X > MaxX) MaxX = p.X;
            if (p.Y < MinY) MinY = p.Y; if (p.Y > MaxY) MaxY = p.Y;
        }
        public void Add(Bounds2 b) { if (!b.Valid) return; Add(new Vec2(b.MinX, b.MinY)); Add(new Vec2(b.MaxX, b.MaxY)); }
        public bool Contains(Vec2 p) => p.X >= MinX && p.X <= MaxX && p.Y >= MinY && p.Y <= MaxY;
        public bool Contains(Bounds2 b) => b.MinX >= MinX && b.MaxX <= MaxX && b.MinY >= MinY && b.MaxY <= MaxY;
        public bool Intersects(Bounds2 b) => !(b.MinX > MaxX || b.MaxX < MinX || b.MinY > MaxY || b.MaxY < MinY);
        public Bounds2 Expand(double d) => new Bounds2 { MinX = MinX - d, MinY = MinY - d, MaxX = MaxX + d, MaxY = MaxY + d };
        public static Bounds2 Of(IList<Vec2> pts) { var b = Empty; foreach (var p in pts) b.Add(p); return b; }
    }

    /// <summary>2D 아핀 변환 (블록 삽입 좌표 변환용)</summary>
    public struct Affine2
    {
        // x' = A*x + B*y + C,  y' = D*x + E*y + F
        public double A, B, C, D, E, F;
        public static Affine2 Identity => new Affine2 { A = 1, E = 1 };

        public Vec2 Apply(Vec2 p) => new Vec2(A * p.X + B * p.Y + C, D * p.X + E * p.Y + F);

        /// <summary>this 다음에 outer 를 적용하는 합성 변환</summary>
        public Affine2 Then(Affine2 o) => new Affine2
        {
            A = o.A * A + o.B * D, B = o.A * B + o.B * E, C = o.A * C + o.B * F + o.C,
            D = o.D * A + o.E * D, E = o.D * B + o.E * E, F = o.D * C + o.E * F + o.F,
        };

        /// <summary>회전각(라디안) 대략값</summary>
        public double Rotation => Math.Atan2(D, A);
        public double ScaleX => Math.Sqrt(A * A + D * D);
        public double ScaleY => Math.Sqrt(B * B + E * E);
        public bool Mirrored => (A * E - B * D) < 0;
    }

    /// <summary>방향이 있는 사각형 (블록 외곽 등)</summary>
    public struct OrientedRect
    {
        public Vec2 Center;
        public double Width, Depth;   // 로컬 X/Y 방향 길이 (mm)
        public double Rotation;       // 라디안
        public Vec2[] Corners()
        {
            double c = Math.Cos(Rotation), s = Math.Sin(Rotation);
            var ux = new Vec2(c, s) * (Width * 0.5);
            var uy = new Vec2(-s, c) * (Depth * 0.5);
            return new[] { Center - ux - uy, Center + ux - uy, Center + ux + uy, Center - ux + uy };
        }
        public Bounds2 Bounds => Bounds2.Of(Corners());
    }

    /// <summary>다각형 관련 유틸리티</summary>
    public static class PolygonUtil
    {
        /// <summary>부호 있는 면적 (반시계 방향이 양수)</summary>
        public static double SignedArea(IList<Vec2> p)
        {
            double a = 0;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) a += (p[j].X * p[i].Y - p[i].X * p[j].Y);
            return a * 0.5;
        }

        public static bool PointInPolygon(IList<Vec2> poly, Vec2 pt)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                if (((poly[i].Y > pt.Y) != (poly[j].Y > pt.Y)) &&
                    (pt.X < (poly[j].X - poly[i].X) * (pt.Y - poly[i].Y) / (poly[j].Y - poly[i].Y + 1e-12) + poly[i].X))
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>중복점/일직선 점 제거</summary>
        public static List<Vec2> Clean(IList<Vec2> pts, double tol)
        {
            var r = new List<Vec2>();
            foreach (var p in pts)
                if (r.Count == 0 || (p - r[r.Count - 1]).Length > tol) r.Add(p);
            if (r.Count > 1 && (r[0] - r[r.Count - 1]).Length <= tol) r.RemoveAt(r.Count - 1);
            // 일직선 점 제거
            bool changed = true;
            while (changed && r.Count > 3)
            {
                changed = false;
                for (int i = 0; i < r.Count && r.Count > 3; i++)
                {
                    var a = r[(i + r.Count - 1) % r.Count]; var b = r[i]; var c = r[(i + 1) % r.Count];
                    double cr = Math.Abs(Vec2.Cross(b - a, c - b));
                    if (cr < tol * Math.Max((c - a).Length, 1)) { r.RemoveAt(i); changed = true; i--; }
                }
            }
            return r;
        }

        /// <summary>
        /// 귀 자르기(Ear clipping) 삼각분할. 반환값은 입력 점 인덱스의 삼각형 목록(반시계).
        /// 실패 시 부채꼴 분할로 대체.
        /// </summary>
        public static List<int> Triangulate(IList<Vec2> pts)
        {
            var tris = new List<int>();
            int n = pts.Count;
            if (n < 3) return tris;
            var idx = new List<int>(n);
            bool ccw = SignedArea(pts) > 0;
            for (int i = 0; i < n; i++) idx.Add(ccw ? i : n - 1 - i);

            int guard = 0;
            while (idx.Count > 3 && guard++ < n * n)
            {
                bool clipped = false;
                for (int i = 0; i < idx.Count; i++)
                {
                    int i0 = idx[(i + idx.Count - 1) % idx.Count], i1 = idx[i], i2 = idx[(i + 1) % idx.Count];
                    var a = pts[i0]; var b = pts[i1]; var c = pts[i2];
                    if (Vec2.Cross(b - a, c - b) <= 0) continue; // 오목 정점
                    bool contains = false;
                    for (int k = 0; k < idx.Count; k++)
                    {
                        int ik = idx[k];
                        if (ik == i0 || ik == i1 || ik == i2) continue;
                        if (InTriangle(pts[ik], a, b, c)) { contains = true; break; }
                    }
                    if (contains) continue;
                    tris.Add(i0); tris.Add(i1); tris.Add(i2);
                    idx.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (!clipped) break; // 자기교차 등 → 나머지는 부채꼴로
            }
            for (int i = 1; i + 1 < idx.Count; i++) { tris.Add(idx[0]); tris.Add(idx[i]); tris.Add(idx[i + 1]); }
            return tris;
        }

        static bool InTriangle(Vec2 p, Vec2 a, Vec2 b, Vec2 c)
        {
            double d1 = Vec2.Cross(b - a, p - a), d2 = Vec2.Cross(c - b, p - b), d3 = Vec2.Cross(a - c, p - c);
            return d1 >= 0 && d2 >= 0 && d3 >= 0;
        }

        /// <summary>볼록 껍질 (모노톤 체인)</summary>
        public static List<Vec2> ConvexHull(List<Vec2> pts)
        {
            var p = new List<Vec2>(pts);
            p.Sort((u, v) => u.X != v.X ? u.X.CompareTo(v.X) : u.Y.CompareTo(v.Y));
            if (p.Count < 3) return p;
            var h = new Vec2[p.Count * 2]; int k = 0;
            for (int i = 0; i < p.Count; i++) { while (k >= 2 && Vec2.Cross(h[k - 1] - h[k - 2], p[i] - h[k - 2]) <= 0) k--; h[k++] = p[i]; }
            for (int i = p.Count - 2, t = k + 1; i >= 0; i--) { while (k >= t && Vec2.Cross(h[k - 1] - h[k - 2], p[i] - h[k - 2]) <= 0) k--; h[k++] = p[i]; }
            var r = new List<Vec2>(); for (int i = 0; i < k - 1; i++) r.Add(h[i]);
            return r;
        }

        /// <summary>최소 면적 외접 사각형 (Width ≥ Depth)</summary>
        public static OrientedRect MinAreaRect(IList<Vec2> pts)
        {
            var hull = ConvexHull(new List<Vec2>(pts));
            var best = new OrientedRect { Center = Bounds2.Of(pts).Center, Width = Bounds2.Of(pts).Width, Depth = Bounds2.Of(pts).Height };
            double bestArea = double.MaxValue;
            for (int i = 0; i < hull.Count; i++)
            {
                var d = hull[(i + 1) % hull.Count] - hull[i];
                if (d.Length < 1e-9) continue;
                double ang = Math.Atan2(d.Y, d.X), c = Math.Cos(ang), sn = Math.Sin(ang);
                double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
                foreach (var p in hull)
                {
                    double lx = p.X * c + p.Y * sn, ly = -p.X * sn + p.Y * c;
                    x0 = Math.Min(x0, lx); x1 = Math.Max(x1, lx); y0 = Math.Min(y0, ly); y1 = Math.Max(y1, ly);
                }
                double a = (x1 - x0) * (y1 - y0);
                if (a >= bestArea) continue;
                bestArea = a;
                double mx = (x0 + x1) / 2, my = (y0 + y1) / 2;
                best = new OrientedRect { Center = new Vec2(mx * c - my * sn, mx * sn + my * c), Width = x1 - x0, Depth = y1 - y0, Rotation = ang };
            }
            if (best.Depth > best.Width)
                best = new OrientedRect { Center = best.Center, Width = best.Depth, Depth = best.Width, Rotation = best.Rotation + Math.PI / 2 };
            return best;
        }
    }
}
