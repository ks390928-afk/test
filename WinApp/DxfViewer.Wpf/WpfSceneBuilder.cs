using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
        readonly PointCollection _uv;    // 텍스처 좌표 (면 그림을 붙일 때만)
        public int VertexCount => _p.Count;

        /// <param name="textured">true = 텍스처 좌표도 만듦 (면 그림용)</param>
        public WpfMeshBuilder(bool textured = false) { if (textured) _uv = new PointCollection(); }

        static Point3D P(Vec2 v, double z) => new Point3D(v.X, v.Y, z);

        // 면 그림 (Textures/{look}.png, 2560×512): 칸 5개 = 정면 | 옆면 | 뒷면 | 윗면 | 옆면 2. 규칙은 SurfaceLook / meshes.js 와 같음
        // WPF 의 텍스처 좌표는 그림 위쪽이 v = 0 이므로 위아래를 뒤집음
        const double EpsU = 3.0 / 2560, EpsV = 2.0 / 512;   // 칸 가장자리에서 옆 칸 색이 번지지 않게 조금 안쪽만 씀
        static Point TileUV(int t, double u, double v) =>
            new Point(t / (double)SurfaceLook.TileCount + EpsU + u * (1.0 / SurfaceLook.TileCount - 2 * EpsU), 1 - (EpsV + v * (1 - 2 * EpsV)));
        static Point TopUV(double u, double v) => TileUV(SurfaceLook.TileTop, u, v);
        static readonly Point DefaultUV = TileUV(SurfaceLook.TileSide, 0.5, 0.5); // 그림 규칙이 없는 형태 (옆면 판 가운데 색)

        /// <summary>사각형 면 (반시계 = 앞면). uv = 꼭짓점별 텍스처 좌표 (없으면 기본)</summary>
        void Quad(Point3D a, Point3D b, Point3D c, Point3D d, Point[] uv = null)
        {
            var nrm = Vector3D.CrossProduct(b - a, c - a);
            nrm.Normalize();
            int i = _p.Count;
            _p.Add(a); _p.Add(b); _p.Add(c); _p.Add(d);
            for (int k = 0; k < 4; k++) { _n.Add(nrm); _uv?.Add(uv != null ? uv[k] : DefaultUV); }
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

        /// <summary>위를 향한 수평면. uv = 점 → 텍스처 좌표 (없으면 기본)</summary>
        public void Cap(IList<Vec2> poly, double z, Func<Vec2, Point> uv = null)
        {
            var p = new List<Vec2>(poly);
            if (PolygonUtil.SignedArea(p) < 0) p.Reverse();
            var tris = PolygonUtil.Triangulate(p);
            int i0 = _p.Count;
            foreach (var q in p) { _p.Add(P(q, z)); _n.Add(new Vector3D(0, 0, 1)); _uv?.Add(uv != null ? uv(q) : DefaultUV); }
            foreach (var k in tris) _t.Add(i0 + k);
        }

        public void Box(OrientedRect r, double z0, double h) => Prism(r.Corners(), z0, h);

        /// <summary>그림을 붙인 옆면: 변마다 정면·옆면·뒷면 그림 1장을 골라 면 크기에 맞춰 붙임 (p 는 반시계)</summary>
        void SidesLook(IList<Vec2> p, double z0, double h, string look)
        {
            double z1 = z0 + h;
            var tiles = SurfaceLook.EdgeTiles(look, p);
            for (int i = 0; i < p.Count; i++)
            {
                var a = p[i]; var b = p[(i + 1) % p.Count]; int t = tiles[i];
                Quad(P(a, z0), P(b, z0), P(b, z1), P(a, z1), new[] { TileUV(t, 0, 0), TileUV(t, 1, 0), TileUV(t, 1, 1), TileUV(t, 0, 1) });
            }
        }

        /// <summary>그림을 붙인 다각형 돌출 (윗면은 가장 긴 변 방향에 맞춰 윗면 그림 1장)</summary>
        public void PrismLook(IList<Vec2> poly, double z0, double h, string look)
        {
            if (poly.Count < 3) return;
            var p = new List<Vec2>(poly);
            if (PolygonUtil.SignedArea(p) < 0) p.Reverse();
            SidesLook(p, z0, h, look);
            SurfaceLook.Frame(p, out var t0, out var n0);
            double U(Vec2 q) => Vec2.Dot(q, t0);
            double V(Vec2 q) => -Vec2.Dot(q, n0); // V 가 클수록 뒤
            double u0 = p.Min(U), u1 = p.Max(U), v0 = p.Min(V), v1 = p.Max(V);
            double w = u1 - u0 > 0 ? u1 - u0 : 1, d = v1 - v0 > 0 ? v1 - v0 : 1;
            Cap(p, z0 + h, q => TopUV((U(q) - u0) / w, (V(q) - v0) / d));
        }

        /// <summary>그림을 붙인 상자 (윗면 그림 1장, 그림의 가로 = 긴 변)</summary>
        public void BoxLook(OrientedRect r, double z0, double h, string look)
        {
            SidesLook(r.Corners(), z0, h, look);
            double c = Math.Cos(r.Rotation), s = Math.Sin(r.Rotation);
            // ux × uy 가 위를 향하도록
            Vec2 ux = new Vec2(c, s), uy = new Vec2(-s, c);
            double L = r.Width, S = r.Depth;
            if (r.Depth > r.Width) { ux = new Vec2(-s, c); uy = new Vec2(-c, -s); L = r.Depth; S = r.Width; }
            double z1 = z0 + h;
            Point3D Pt(double al, double ac) => P(r.Center + ux * al + uy * ac, z1);
            Quad(Pt(-L / 2, -S / 2), Pt(L / 2, -S / 2), Pt(L / 2, S / 2), Pt(-L / 2, S / 2), new[] { TopUV(0, 0), TopUV(1, 0), TopUV(1, 1), TopUV(0, 1) });
        }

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
            if (_uv != null && _p.Count > 0)
            {
                // 텍스처 좌표의 범위가 그림 전체 (0~1) 가 되도록 삼각형에 쓰지 않는 점 2개를 덧붙임 (그림이 늘어나지 않게)
                var last = _p[_p.Count - 1]; var ln = _n[_n.Count - 1];
                _p.Add(last); _n.Add(ln); _uv.Add(new Point(0, 0));
                _p.Add(last); _n.Add(ln); _uv.Add(new Point(1, 1));
                m.TextureCoordinates = _uv;
            }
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
        public string Look;              // 붙인 면 그림 (출력 종류·지정 모델로 정함, null = 단색)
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
        /// <summary>(층, 카테고리Id) → 메시 묶음. 백그라운드 스레드에서 호출 가능 (모두 Freeze). lookOf = 요소의 면 그림 (출력 종류로 정함)</summary>
        public static Dictionary<(int floor, string cat, string look), ScenePart> BuildModels(SceneModel model, Func<Category, string> lookOf)
        {
            var result = new Dictionary<(int, string, string), ScenePart>();
            foreach (var fg in model.Objects.GroupBy(o => o.Floor))
                foreach (var cg in fg.GroupBy(o => o.Cat))
                {
                    var cat = cg.Key;
                    if (cat == null || cat.Id == "Label") continue;
                    var look = lookOf(cat);
                    var part = BuildPart(cat, cg.ToList(), null, look);
                    if (part.Model != null) result[(fg.Key, cat.Id, look)] = part;
                }
            return result;
        }

        /// <summary>물체 목록 → 메시 (hidden 에 든 물체는 뺌). look = 면 그림 이름 (null = 단색)</summary>
        /// <param name="facing">작업자 → 바라볼 방향 (WorkerFacing). 있으면 그 쪽을 보도록 돌려서 그림</param>
        public static ScenePart BuildPart(Category cat, List<SceneObject> all, ICollection<SceneObject> hidden, string look,
                                          IDictionary<SceneObject, double> facing = null)
        {
            // 면 그림이 있으면 그림 재질, 그림 파일이 없으면 단색
            var lookMat = LookMaterial(cat, look);
            string wanted = look;
            look = lookMat != null ? look : null;
            var mb = new WpfMeshBuilder(look != null);
            var starts = new List<int>();
            var objs = new List<SceneObject>();
            foreach (var o in all)
            {
                if (hidden != null && hidden.Contains(o)) continue;
                int v = mb.VertexCount;
                if (facing != null && facing.TryGetValue(o, out double fa))
                {
                    var fr = WorkerFacing.Rect(o, fa);
                    if (look != null) mb.BoxLook(fr, o.ViewBase, o.Height, look); else mb.Box(fr, o.ViewBase, o.Height);
                }
                else Add(mb, o, look);
                if (mb.VertexCount > v) { starts.Add(v); objs.Add(o); }
            }
            var part = new ScenePart { Cat = cat, All = all, Look = wanted, Starts = starts.ToArray(), Objs = objs.ToArray() };
            if (mb.VertexCount == 0) return part;
            var mesh = mb.ToMesh();
            var mat = lookMat ?? MakeMaterial(cat);
            var gm = new GeometryModel3D(mesh, mat) { BackMaterial = mat };
            gm.Freeze();
            part.Model = gm;
            part.Mesh = mesh;
            return part;
        }

        /// <param name="look">면 그림 이름 (없으면 단색)</param>
        static void Add(WpfMeshBuilder mb, SceneObject o, string look)
        {
            double z = o.ViewBase; // 화면용 밑면 (바닥판 위 요소는 조금 띄움)
            switch (o.Kind)
            {
                case ObjKind.Prism: if (look != null) mb.PrismLook(o.Poly, z, o.Height, look); else mb.Prism(o.Poly, z, o.Height); break;
                case ObjKind.Box: if (look != null) mb.BoxLook(o.Rect, z, o.Height, look); else mb.Box(o.Rect, z, o.Height); break;
                case ObjKind.Flat: mb.Cap(o.Poly, z); break;
                case ObjKind.Stair: mb.Stair(o.Rect, z, o.Height, o.Steps); break;
                case ObjKind.Cylinder: mb.Frustum(o.Rect.Center, o.Rect.Width * 0.5, o.Rect.Width * 0.5, z, o.Height); break;
                case ObjKind.Tree:
                    double r = o.Rect.Width * 0.5;
                    mb.Frustum(o.Rect.Center, r * 0.08, r * 0.08, z, o.Height * 0.3, 6);        // 줄기
                    mb.Frustum(o.Rect.Center, r, 0.0, z + o.Height * 0.25, o.Height * 0.75, 10); // 수관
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

        // ------------------------------------------------------------
        // 면 그림 재질
        // ------------------------------------------------------------
        static readonly ConcurrentDictionary<string, BitmapSource> _lookImages = new ConcurrentDictionary<string, BitmapSource>();
        static readonly ConcurrentDictionary<string, Material> _lookMats = new ConcurrentDictionary<string, Material>();

        /// <summary>요소의 면 그림 재질 (그림에 요소 색을 살짝 곱함). 그림이 없으면 null</summary>
        static Material LookMaterial(Category cat, string look)
        {
            if (string.IsNullOrEmpty(look)) return null;
            string key = $"{look}|{cat.Color}|{cat.Alpha}";
            if (_lookMats.TryGetValue(key, out var cached)) return cached;
            var img = _lookImages.GetOrAdd(look, LoadLookImage);
            Material mat = null;
            if (img != null)
            {
                var c = (Color)ColorConverter.ConvertFromString(cat.Color);
                var tinted = Tint(img, c, SurfaceLook.TintAmount(look));
                // 텍스처 좌표를 그대로 (0~1 = 그림 전체) 쓰도록 Absolute
                var brush = new ImageBrush(tinted)
                {
                    ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1),
                    TileMode = TileMode.None, Stretch = Stretch.Fill,
                    Opacity = Math.Clamp(cat.Alpha, 0, 1),
                };
                RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
                brush.Freeze();
                var mg = new MaterialGroup();
                mg.Children.Add(new DiffuseMaterial(brush));
                if (cat.Alpha >= 0.99) mg.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), 20));
                mg.Freeze();
                mat = mg;
            }
            _lookMats[key] = mat;
            return mat;
        }

        /// <summary>실행 폴더의 Textures/{look}.png 읽기 (없거나 읽기 실패면 null)</summary>
        static BitmapSource LoadLookImage(string look)
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "Textures", look + ".png");
                if (!File.Exists(path)) return null;
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.UriSource = new Uri(path);
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.EndInit();
                bi.Freeze();
                var conv = new FormatConvertedBitmap(bi, PixelFormats.Bgra32, null, 0);
                conv.Freeze();
                return conv;
            }
            catch { return null; }
        }

        /// <summary>그림에 색을 곱함 (흰색과 c 를 amount 비율로 섞은 색)</summary>
        static BitmapSource Tint(BitmapSource src, Color c, double amount)
        {
            int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            src.CopyPixels(px, stride, 0);
            double tr = (255 + (c.R - 255) * amount) / 255, tg = (255 + (c.G - 255) * amount) / 255, tb = (255 + (c.B - 255) * amount) / 255;
            for (int i = 0; i < px.Length; i += 4)
            {
                px[i] = (byte)(px[i] * tb);         // B
                px[i + 1] = (byte)(px[i + 1] * tg); // G
                px[i + 2] = (byte)(px[i + 2] * tr); // R
            }
            var r = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            r.Freeze();
            return r;
        }

        /// <summary>강조용 모델: 물체를 조금 크게 (겹친 면이 깜빡이지 않게) 만들어 한 메시로</summary>
        public static Model3D BuildHighlight(IEnumerable<SceneObject> objs, Material mat)
        {
            const double Grow = 0.05; // m
            var mb = new WpfMeshBuilder();
            foreach (var o in objs)
            {
                if (o.Kind == ObjKind.Label) continue;
                double z0 = o.ViewBase - Grow, h = Math.Max(o.Height, 0.02) + Grow * 2;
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
                    Position = new Point3D(o.Rect.Center.X, o.Rect.Center.Y, o.ViewBase),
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
