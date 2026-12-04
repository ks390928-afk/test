using System.Collections.Generic;
using DxfScene.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace DxfScene.Runtime
{
    /// <summary>
    /// 정점/삼각형을 모아서 하나의 Mesh 로 만든다 (면마다 정점을 따로 두어 각진 음영)
    /// 좌표: Unity X = 도면 X, Unity Z = 도면 Y, Unity Y = 높이
    /// </summary>
    public class MeshBuilder
    {
        readonly List<Vector3> _v = new List<Vector3>();
        readonly List<Vector3> _n = new List<Vector3>();
        readonly List<int> _t = new List<int>();

        public int VertexCount => _v.Count;

        static Vector3 P(Vec2 p, double y) => new Vector3((float)p.X, (float)y, (float)p.Y);

        /// <summary>사각형 면 (a,b,c,d 반시계/위에서 볼 때 기준 무관, 법선은 직접 계산)</summary>
        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            var nrm = Vector3.Cross(b - a, c - a).normalized;
            int i = _v.Count;
            _v.Add(a); _v.Add(b); _v.Add(c); _v.Add(d);
            _n.Add(nrm); _n.Add(nrm); _n.Add(nrm); _n.Add(nrm);
            _t.Add(i); _t.Add(i + 1); _t.Add(i + 2);
            _t.Add(i); _t.Add(i + 2); _t.Add(i + 3);
        }

        /// <summary>다각형 돌출 (옆면 + 윗면)</summary>
        public void Prism(IList<Vec2> poly, double y0, double h)
        {
            if (poly.Count < 3) return;
            // 반시계 방향으로 통일
            var p = new List<Vec2>(poly);
            if (PolygonUtil.SignedArea(p) < 0) p.Reverse();
            double y1 = y0 + h;
            // 옆면 (바깥쪽 법선)
            for (int i = 0; i < p.Count; i++)
            {
                var a = p[i]; var b = p[(i + 1) % p.Count];
                Quad(P(a, y0), P(a, y1), P(b, y1), P(b, y0));
            }
            Cap(p, y1, true);
        }

        /// <summary>수평 다각형 면 (up = 위를 향함)</summary>
        public void Cap(IList<Vec2> poly, double y, bool up)
        {
            var tris = PolygonUtil.Triangulate(poly);
            int i0 = _v.Count;
            var nrm = up ? Vector3.up : Vector3.down;
            foreach (var q in poly) { _v.Add(P(q, y)); _n.Add(nrm); }
            for (int k = 0; k < tris.Count; k += 3)
            {
                // 삼각분할은 XY 평면 반시계 → Unity(XZ, 위에서 봄)는 시계 방향이어야 앞면
                if (up) { _t.Add(i0 + tris[k]); _t.Add(i0 + tris[k + 2]); _t.Add(i0 + tris[k + 1]); }
                else { _t.Add(i0 + tris[k]); _t.Add(i0 + tris[k + 1]); _t.Add(i0 + tris[k + 2]); }
            }
        }

        /// <summary>방향 있는 상자</summary>
        public void Box(OrientedRect r, double y0, double h)
        {
            var c = r.Corners(); // 반시계
            Prism(c, y0, h);
        }

        /// <summary>원기둥/원뿔대 (r0 = 아래 반지름, r1 = 위 반지름)</summary>
        public void Frustum(Vec2 center, double r0, double r1, double y0, double h, int seg = 16)
        {
            double y1 = y0 + h;
            var bot = new List<Vec2>(); var top = new List<Vec2>();
            for (int i = 0; i < seg; i++)
            {
                double t = Mathf.PI * 2 * i / seg;
                var d = new Vec2(System.Math.Cos(t), System.Math.Sin(t));
                bot.Add(center + d * r0); top.Add(center + d * r1);
            }
            for (int i = 0; i < seg; i++)
            {
                int j = (i + 1) % seg;
                Quad(P(bot[i], y0), P(top[i], y1), P(top[j], y1), P(bot[j], y0));
            }
            if (r1 > 1e-4) Cap(top, y1, true);
        }

        /// <summary>계단: 진행 방향(로컬 X)으로 단을 쌓는다</summary>
        public void Stair(OrientedRect r, double y0, double h, int steps)
        {
            double c = System.Math.Cos(r.Rotation), s = System.Math.Sin(r.Rotation);
            var ux = new Vec2(c, s); var uy = new Vec2(-s, c);
            double run = r.Width / steps;
            for (int i = 0; i < steps; i++)
            {
                double x0 = -r.Width * 0.5 + run * i;
                var center = r.Center + ux * (x0 + run * 0.5);
                var step = new OrientedRect { Center = center, Width = run, Depth = r.Depth, Rotation = r.Rotation };
                Box(step, y0, h * (i + 1) / steps);
            }
        }

        public Mesh ToMesh(string name)
        {
            var m = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
            m.SetVertices(_v);
            m.SetNormals(_n);
            m.SetTriangles(_t, 0);
            m.RecalculateBounds();
            return m;
        }
    }
}
