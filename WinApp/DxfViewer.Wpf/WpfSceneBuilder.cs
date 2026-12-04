using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using DxfScene.Core;
using HelixToolkit.Wpf;

namespace DxfViewer.Wpf
{
    /// <summary>
    /// 정점/삼각형을 모아 WPF 메시로 만든다.
    /// 좌표: X = 도면 X, Y = 도면 Y, Z = 높이 (m)
    /// </summary>
    public class WpfMeshBuilder
    {
        readonly Point3DCollection _p = new Point3DCollection();
        readonly Vector3DCollection _n = new Vector3DCollection();
        readonly Int32Collection _t = new Int32Collection();
        public int VertexCount => _p.Count;

        static Point3D P(Vec2 v, double z) => new Point3D(v.X, v.Y, z);

        /// <summary>사각형 면 (반시계 = 앞면)</summary>
        void Quad(Point3D a, Point3D b, Point3D c, Point3D d)
        {
            var nrm = Vector3D.CrossProduct(b - a, c - a);
            nrm.Normalize();
            int i = _p.Count;
            _p.Add(a); _p.Add(b); _p.Add(c); _p.Add(d);
            for (int k = 0; k < 4; k++) _n.Add(nrm);
            _t.Add(i); _t.Add(i + 1); _t.Add(i + 2);
            _t.Add(i); _t.Add(i + 2); _t.Add(i + 3);
        }

        /// <summary>다각형 돌출 (옆면 + 윗면)</summary>
        public void Prism(IList<Vec2> poly, double z0, double h)
        {
            if (poly.Count < 3) return;
            var p = new List<Vec2>(poly);
            if (PolygonUtil.SignedArea(p) < 0) p.Reverse(); // 반시계로 통일
            double z1 = z0 + h;
            for (int i = 0; i < p.Count; i++)
            {
                var a = p[i]; var b = p[(i + 1) % p.Count];
                Quad(P(a, z0), P(b, z0), P(b, z1), P(a, z1));
            }
            Cap(p, z1);
        }

        /// <summary>위를 향한 수평면</summary>
        public void Cap(IList<Vec2> poly, double z)
        {
            var p = new List<Vec2>(poly);
            if (PolygonUtil.SignedArea(p) < 0) p.Reverse();
            var tris = PolygonUtil.Triangulate(p);
            int i0 = _p.Count;
            foreach (var q in p) { _p.Add(P(q, z)); _n.Add(new Vector3D(0, 0, 1)); }
            foreach (var k in tris) _t.Add(i0 + k);
        }

        public void Box(OrientedRect r, double z0, double h) => Prism(r.Corners(), z0, h);

        /// <summary>원기둥/원뿔대</summary>
        public void Frustum(Vec2 c, double r0, double r1, double z0, double h, int seg = 16)
        {
            var bot = new List<Vec2>(); var top = new List<Vec2>();
            for (int i = 0; i < seg; i++)
            {
                double t = Math.PI * 2 * i / seg;
                var d = new Vec2(Math.Cos(t), Math.Sin(t));
                bot.Add(c + d * r0); top.Add(c + d * r1);
            }
            for (int i = 0; i < seg; i++)
            {
                int j = (i + 1) % seg;
                Quad(P(bot[i], z0), P(bot[j], z0), P(top[j], z0 + h), P(top[i], z0 + h));
            }
            if (r1 > 1e-4) Cap(top, z0 + h);
        }

        /// <summary>계단 (로컬 X 방향으로 단을 쌓음)</summary>
        public void Stair(OrientedRect r, double z0, double h, int steps)
        {
            var ux = new Vec2(Math.Cos(r.Rotation), Math.Sin(r.Rotation));
            double run = r.Width / steps;
            for (int i = 0; i < steps; i++)
            {
                var center = r.Center + ux * (-r.Width * 0.5 + run * (i + 0.5));
                Box(new OrientedRect { Center = center, Width = run, Depth = r.Depth, Rotation = r.Rotation }, z0, h * (i + 1) / steps);
            }
        }

        public MeshGeometry3D ToMesh()
        {
            var m = new MeshGeometry3D { Positions = _p, Normals = _n, TriangleIndices = _t };
            m.Freeze();
            return m;
        }
    }

    /// <summary>
    /// (층, 카테고리) 하나의 메시. 정점 번호 → 물체 대응을 함께 가짐 (3D 화면 클릭 선택용)
    /// </summary>
    public sealed class ScenePart
    {
        public Category Cat;
        public List<SceneObject> All;    // 이 묶음의 모든 물체 (숨긴 것 포함)
        public Model3D Model;            // 숨긴 물체를 뺀 모델 (모두 숨기면 null)
        public MeshGeometry3D Mesh;
        public int[] Starts;             // 보이는 물체마다 첫 정점 번호 (오름차순)
        public SceneObject[] Objs;       // 보이는 물체

        /// <summary>정점 번호 → 물체</summary>
        public SceneObject Find(int vertex)
        {
            int i = Array.BinarySearch(Starts, vertex);
            if (i < 0) i = ~i - 1;
            return i >= 0 && i < Objs.Length ? Objs[i] : null;
        }
    }

    /// <summary>SceneModel → WPF 3D 모델 (층 × 카테고리별)</summary>
    public static class WpfSceneBuilder
    {
        /// <summary>(층, 카테고리Id) → 메시 묶음. 백그라운드 스레드에서 호출 가능 (모두 Freeze)</summary>
        public static Dictionary<(int floor, string cat), ScenePart> BuildModels(SceneModel model)
        {
            var result = new Dictionary<(int, string), ScenePart>();
            foreach (var fg in model.Objects.GroupBy(o => o.Floor))
                foreach (var cg in fg.GroupBy(o => o.Cat))
                {
                    var cat = cg.Key;
                    if (cat == null || cat.Id == "Label") continue;
                    var part = BuildPart(cat, cg.ToList(), null);
                    if (part.Model != null) result[(fg.Key, cat.Id)] = part;
                }
            return result;
        }

        /// <summary>물체 목록 → 메시 (hidden 에 든 물체는 뺌)</summary>
        public static ScenePart BuildPart(Category cat, List<SceneObject> all, ICollection<SceneObject> hidden)
        {
            var mb = new WpfMeshBuilder();
            var starts = new List<int>();
            var objs = new List<SceneObject>();
            foreach (var o in all)
            {
                if (hidden != null && hidden.Contains(o)) continue;
                int v = mb.VertexCount;
                Add(mb, o);
                if (mb.VertexCount > v) { starts.Add(v); objs.Add(o); }
            }
            var part = new ScenePart { Cat = cat, All = all, Starts = starts.ToArray(), Objs = objs.ToArray() };
            if (mb.VertexCount == 0) return part;
            var mesh = mb.ToMesh();
            var mat = MakeMaterial(cat);
            var gm = new GeometryModel3D(mesh, mat) { BackMaterial = mat };
            gm.Freeze();
            part.Model = gm;
            part.Mesh = mesh;
            return part;
        }

        static void Add(WpfMeshBuilder mb, SceneObject o)
        {
            switch (o.Kind)
            {
                case ObjKind.Prism: mb.Prism(o.Poly, o.Base, o.Height); break;
                case ObjKind.Box: mb.Box(o.Rect, o.Base, o.Height); break;
                case ObjKind.Flat: mb.Cap(o.Poly, o.Base); break;
                case ObjKind.Stair: mb.Stair(o.Rect, o.Base, o.Height, o.Steps); break;
                case ObjKind.Cylinder: mb.Frustum(o.Rect.Center, o.Rect.Width * 0.5, o.Rect.Width * 0.5, o.Base, o.Height); break;
                case ObjKind.Tree:
                    double r = o.Rect.Width * 0.5;
                    mb.Frustum(o.Rect.Center, r * 0.08, r * 0.08, o.Base, o.Height * 0.3, 6);        // 줄기
                    mb.Frustum(o.Rect.Center, r, 0.0, o.Base + o.Height * 0.25, o.Height * 0.75, 10); // 수관
                    break;
            }
        }

        static Material MakeMaterial(Category cat)
        {
            var c = (Color)ColorConverter.ConvertFromString(cat.Color);
            c.A = (byte)Math.Round(Math.Clamp(cat.Alpha, 0, 1) * 255);
            var brush = new SolidColorBrush(c);
            brush.Freeze();
            var mg = new MaterialGroup();
            mg.Children.Add(new DiffuseMaterial(brush));
            if (cat.Alpha >= 0.99) mg.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 20));
            mg.Freeze();
            return mg;
        }

        /// <summary>강조용 모델: 물체를 조금 크게 (겹친 면이 깜빡이지 않게) 만들어 한 메시로</summary>
        public static Model3D BuildHighlight(IEnumerable<SceneObject> objs, Material mat)
        {
            const double Grow = 0.05; // m
            var mb = new WpfMeshBuilder();
            foreach (var o in objs)
            {
                if (o.Kind == ObjKind.Label) continue;
                double z0 = o.Base - Grow, h = Math.Max(o.Height, 0.02) + Grow * 2;
                if (o.Poly != null && o.Poly.Count >= 3)
                {
                    // 중심에서 바깥쪽으로 Grow 만큼 밀어낸 다각형
                    var c = new Vec2(o.Poly.Average(p => p.X), o.Poly.Average(p => p.Y));
                    var grown = o.Poly.Select(p => { var d = p - c; double l = d.Length; return l < 1e-9 ? p : p + d * (Grow / l); }).ToList();
                    mb.Prism(grown, z0, h);
                }
                else
                {
                    var r = o.Rect;
                    mb.Box(new OrientedRect { Center = r.Center, Width = Math.Max(r.Width, 0.05) + Grow * 2, Depth = Math.Max(r.Depth, 0.05) + Grow * 2, Rotation = r.Rotation }, z0, h);
                }
            }
            if (mb.VertexCount == 0) return null;
            var gm = new GeometryModel3D(mb.ToMesh(), mat) { BackMaterial = mat };
            gm.Freeze();
            return gm;
        }

        /// <summary>떠 있는 문자 (층별 1개 그룹). hidden 에 든 문자는 뺌</summary>
        public static Dictionary<int, BillboardTextGroupVisual3D> BuildLabels(SceneModel model, ICollection<SceneObject> hidden = null)
        {
            var r = new Dictionary<int, BillboardTextGroupVisual3D>();
            foreach (var fg in model.Objects.Where(o => o.Kind == ObjKind.Label && (hidden == null || !hidden.Contains(o))).GroupBy(o => o.Floor))
            {
                var items = fg.Select(o => new BillboardTextItem
                {
                    Text = o.Text,
                    Position = new Point3D(o.Rect.Center.X, o.Rect.Center.Y, o.Base),
                    DepthOffset = 1e-3,
                    WorldDepthOffset = 0.2,
                }).ToList();
                r[fg.Key] = new BillboardTextGroupVisual3D
                {
                    Items = items,
                    Background = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)),
                    Foreground = Brushes.Black,
                    FontSize = 11,
                    Padding = new Thickness(2),
                };
            }
            return r;
        }
    }
}
