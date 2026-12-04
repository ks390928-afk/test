using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using DxfScene.Core;
using HelixToolkit.Wpf;
using Microsoft.Win32;

namespace DxfViewer.Wpf
{
    /// <summary>
    /// 메인 화면: 파일 열기 → 층/안 확인 → 3D 생성 → 보기
    /// </summary>
    public partial class MainWindow : Window
    {
        string _path;
        RuleSet _rules;
        DxfSceneBuilder _builder;
        SceneModel _model;

        // 층/안 선택 상태
        readonly Dictionary<Region, TextBox> _floorBox = new Dictionary<Region, TextBox>();
        readonly Dictionary<Region, TextBox> _offX = new Dictionary<Region, TextBox>(), _offY = new Dictionary<Region, TextBox>();
        readonly Dictionary<int, Region> _chosen = new Dictionary<int, Region>();

        // 3D 표시 상태: (층, 카테고리) → 비주얼
        readonly Dictionary<(int floor, string cat), ModelVisual3D> _parts = new Dictionary<(int, string), ModelVisual3D>();
        readonly Dictionary<int, BillboardTextGroupVisual3D> _labels = new Dictionary<int, BillboardTextGroupVisual3D>();
        readonly HashSet<int> _hiddenFloors = new HashSet<int>();
        readonly HashSet<string> _hiddenCats = new HashSet<string>();
        readonly Dictionary<int, CheckBox> _floorToggle = new Dictionary<int, CheckBox>();     // 왼쪽 패널 층 체크
        readonly Dictionary<string, CheckBox> _catToggle = new Dictionary<string, CheckBox>(); // 왼쪽 패널 요소 체크
        LayoutExportDialog _exportDlg; // 열려 있는 내보내기 창 (체크 연동)

        // 강조 (내보내기 창에서 종류 콤보를 연 카테고리를 노란색으로 점멸)
        string _hlCat;
        bool _hlOn;
        DispatcherTimer _hlTimer;
        readonly List<(ModelVisual3D v, Model3D orig, Model3D hl)> _hlVisuals = new List<(ModelVisual3D, Model3D, Model3D)>();
        static readonly Material HighlightMaterial = MakeHighlightMaterial();

        // 개요도 좌표 변환용
        Bounds2 _ovBounds;
        double _ovScale;

        readonly ViewportMouseControl _mouse;

        public MainWindow()
        {
            InitializeComponent();
            _mouse = new ViewportMouseControl(Viewport); // 왼쪽 드래그 회전, 왼쪽+오른쪽 드래그 이동
            Loaded += (s, e) =>
            {
                // 명령줄 인수로 파일 지정 가능: DxfViewer.exe "C:\a.dxf"
                var arg = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(IsCadFile);
                if (arg != null && File.Exists(arg)) StartLoad(arg);
            };
        }

        static bool IsCadFile(string p) => p != null && (p.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase));

        // ------------------------------------------------------------
        // 파일 열기
        // ------------------------------------------------------------
        void Open_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Filter = "CAD 도면 (*.dxf;*.dwg)|*.dxf;*.dwg|모든 파일 (*.*)|*.*" };
            if (dlg.ShowDialog(this) == true) StartLoad(dlg.FileName);
        }

        void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.FirstOrDefault(IsCadFile) is string f) StartLoad(f);
        }

        void Reload_Click(object sender, RoutedEventArgs e) { if (_path != null) StartLoad(_path); }

        async void StartLoad(string path)
        {
            _path = path;
            ErrorText.Text = "";
            FileText.Text = System.IO.Path.GetFileName(path);
            try
            {
                _rules = RuleSet.LoadFile(System.IO.Path.Combine(AppContext.BaseDirectory, "DxfRules.json"));
            }
            catch (Exception ex) { ErrorText.Text = "규칙 파일 읽기 실패: " + ex.Message; return; }

            ClearScene();
            ShowMode("busy");
            var b = new DxfSceneBuilder(_rules);
            try
            {
                await Task.Run(() => b.Analyze(path, s => SetStatus(s)));
            }
            catch (Exception ex)
            {
                ErrorText.Text = "읽기 오류: " + ex.Message;
                ShowMode("start");
                return;
            }
            _builder = b;
            SetStatus($"영역 {b.Regions.Count}개 검출 (도형 {b.Drawing.EntityCount:N0}개)");
            if (b.Regions.Count == 0) { ErrorText.Text = "도형을 찾을 수 없습니다"; ShowMode("start"); return; }

            BuildSetupUi();
            DrawOverview();
            // 고를 것이 없으면 (영역 1개 + 층도 인식) 바로 생성
            if (b.Regions.Count == 1 && b.Regions[0].Floor.HasValue) await DoBuild();
            else ShowMode("setup");
        }

        void SetStatus(string s) => Dispatcher.BeginInvoke(new Action(() => StatusText.Text = s));

        void ShowMode(string mode)
        {
            OpenButton.IsEnabled = mode != "busy";
            SetupPanel.Visibility = mode == "setup" ? Visibility.Visible : Visibility.Collapsed;
            ViewPanel.Visibility = mode == "view" ? Visibility.Visible : Visibility.Collapsed;
            OverviewHost.Visibility = mode == "setup" ? Visibility.Visible : Visibility.Collapsed;
            HintText.Visibility = mode == "start" ? Visibility.Visible : Visibility.Collapsed;
            if (mode == "busy") { HintText.Text = "처리 중…"; HintText.Visibility = Visibility.Visible; }
            else HintText.Text = "DXF / DWG 파일을 열거나 여기로 끌어다 놓으세요";
        }

        // ------------------------------------------------------------
        // 층/안 확인 UI
        // ------------------------------------------------------------
        void BuildSetupUi()
        {
            RegionList.Children.Clear();
            _floorBox.Clear(); _offX.Clear(); _offY.Clear(); _chosen.Clear();
            foreach (var r in _builder.Regions)
            {
                var box = new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Padding = new Thickness(6), Margin = new Thickness(0, 3, 0, 3), Background = Brushes.White };
                var sp = new StackPanel();
                var inc = new CheckBox { Content = $"#{r.Index}", IsChecked = r.Include, FontWeight = FontWeights.Bold };
                string det = r.Floor.HasValue && r.FloorLabel != null ? $"층: “{Short(r.FloorLabel)}”" : r.AltLabel != null ? "" : "층: 자동 인식 실패";
                if (r.AltLabel != null) det += $"  안: “{Short(r.AltLabel)}”";
                var head = new DockPanel();
                head.Children.Add(inc);
                head.Children.Add(new TextBlock { Text = "  " + det, Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap });
                sp.Children.Add(head);

                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
                row.Children.Add(new TextBlock { Text = "층", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                var fb = new TextBox { Width = 50, Text = r.Floor.HasValue ? FloorName(r.Floor.Value) : "" };
                row.Children.Add(fb);
                row.Children.Add(new TextBlock { Text = "  위치 보정 X", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                var ox = new TextBox { Width = 45, Text = "0" };
                row.Children.Add(ox);
                row.Children.Add(new TextBlock { Text = " Y", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                var oy = new TextBox { Width = 45, Text = "0" };
                row.Children.Add(oy);
                row.Children.Add(new TextBlock { Text = " m", VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(row);
                box.Child = sp;
                RegionList.Children.Add(box);

                _floorBox[r] = fb; _offX[r] = ox; _offY[r] = oy;
                inc.Checked += (s, e) => { r.Include = true; row.IsEnabled = true; RefreshChoices(); };
                inc.Unchecked += (s, e) => { r.Include = false; row.IsEnabled = false; RefreshChoices(); };
                fb.TextChanged += (s, e) => RefreshChoices();
            }
            RefreshChoices();
        }

        // 층 입력 → 층별 후보 갱신 → 안 선택 라디오 버튼
        void RefreshChoices()
        {
            foreach (var r in _builder.Regions)
            {
                r.UserFloor = ParseFloor(_floorBox[r].Text);
                _floorBox[r].Background = r.Include && !r.UserFloor.HasValue ? new SolidColorBrush(Color.FromRgb(255, 205, 210)) : Brushes.White;
            }
            var cands = _builder.CandidatesByFloor();
            foreach (var k in _chosen.Keys.ToList())
                if (!cands.ContainsKey(k) || !cands[k].Contains(_chosen[k])) _chosen.Remove(k);
            foreach (var kv in cands)
                if (!_chosen.ContainsKey(kv.Key)) _chosen[kv.Key] = kv.Value[0];

            AltList.Children.Clear();
            foreach (var kv in cands.Where(k => k.Value.Count > 1))
            {
                AltList.Children.Add(new TextBlock { Text = $"{FloorName(kv.Key)} 안 선택", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 2) });
                foreach (var r in kv.Value)
                {
                    var rb = new RadioButton
                    {
                        GroupName = "alt" + kv.Key,
                        Content = r.AltLabel != null ? $"#{r.Index} “{Short(r.AltLabel)}”" : $"#{r.Index}",
                        IsChecked = _chosen[kv.Key] == r,
                        Margin = new Thickness(8, 1, 0, 1),
                    };
                    int fl = kv.Key;
                    rb.Checked += (s, e) => { _chosen[fl] = r; DrawOverviewFrames(); };
                    AltList.Children.Add(rb);
                }
            }

            var need = _builder.NeedFloorInput();
            SetupWarning.Text = need.Count > 0 ? $"층이 입력되지 않은 영역이 있습니다: {string.Join(", ", need.Select(r => "#" + r.Index))}" : "";
            BuildButton.IsEnabled = need.Count == 0 && _chosen.Count > 0;
            DrawOverviewFrames();
        }

        // ------------------------------------------------------------
        // 개요도 (도면 축소 그림 + 영역 번호)
        // ------------------------------------------------------------
        void DrawOverview()
        {
            var bb = Bounds2.Empty;
            foreach (var r in _builder.Regions) bb.Add(r.Bounds);
            if (!bb.Valid) return;
            bb = bb.Expand(Math.Max(bb.Width, bb.Height) * 0.02);
            const int maxSide = 1600;
            double scale = maxSide / Math.Max(bb.Width, bb.Height);
            int w = Math.Max(16, (int)(bb.Width * scale)), h = Math.Max(16, (int)(bb.Height * scale));
            var px = new byte[w * h * 4];
            for (int i = 0; i < px.Length; i++) px[i] = 255;
            foreach (var m in _builder.Drawing.Marks)
            {
                if (!m.IsSegment) continue;
                double x0 = (m.A.X - bb.MinX) * scale, y0 = (bb.MaxY - m.A.Y) * scale; // 화면 Y 는 아래로
                double x1 = (m.B.X - bb.MinX) * scale, y1 = (bb.MaxY - m.B.Y) * scale;
                int n = (int)Math.Min(4000, Math.Ceiling(Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0))));
                for (int i = 0; i <= n; i++)
                {
                    double t = n == 0 ? 0 : (double)i / n;
                    int x = (int)(x0 + (x1 - x0) * t), y = (int)(y0 + (y1 - y0) * t);
                    if (x < 0 || y < 0 || x >= w || y >= h) continue;
                    int k = (y * w + x) * 4;
                    px[k] = 70; px[k + 1] = 60; px[k + 2] = 60; // BGR
                }
            }
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            OverviewImage.Source = bmp;
            OverviewCanvas.Width = w; OverviewCanvas.Height = h;
            _ovBounds = bb; _ovScale = scale;
            DrawOverviewFrames();
        }

        void DrawOverviewFrames()
        {
            if (_builder == null || OverviewImage.Source == null) return;
            OverviewCanvas.Children.Clear();
            foreach (var r in _builder.Regions)
            {
                bool chosen = _chosen.ContainsValue(r);
                var col = !r.Include ? Colors.Gray : chosen ? Color.FromRgb(30, 140, 50) : Color.FromRgb(230, 120, 20);
                double x = (r.Bounds.MinX - _ovBounds.MinX) * _ovScale, y = (_ovBounds.MaxY - r.Bounds.MaxY) * _ovScale;
                var rect = new Rectangle { Width = r.Bounds.Width * _ovScale, Height = r.Bounds.Height * _ovScale, Stroke = new SolidColorBrush(col), StrokeThickness = chosen ? 6 : 3 };
                Canvas.SetLeft(rect, x); Canvas.SetTop(rect, y);
                OverviewCanvas.Children.Add(rect);
                string f = r.EffectiveFloor.HasValue ? FloorName(r.EffectiveFloor.Value) : "?";
                var tb = new TextBlock { Text = $"#{r.Index} ({f})", FontSize = 36, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(col), Background = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)) };
                Canvas.SetLeft(tb, x + 6); Canvas.SetTop(tb, y + 4);
                OverviewCanvas.Children.Add(tb);
            }
        }

        // ------------------------------------------------------------
        // 3D 생성
        // ------------------------------------------------------------
        async void Build_Click(object sender, RoutedEventArgs e) => await DoBuild();

        async Task DoBuild()
        {
            foreach (var r in _builder.Regions)
                if (_offX.ContainsKey(r)) r.Offset = new Vec2(ParseD(_offX[r].Text), ParseD(_offY[r].Text));
            var sel = new Dictionary<int, Region>(_chosen);
            if (sel.Count == 0 && _builder.Regions.Count == 1) sel[_builder.Regions[0].EffectiveFloor ?? 1] = _builder.Regions[0];
            ShowMode("busy");
            Dictionary<(int, string), Model3D> models = null;
            try
            {
                await Task.Run(() =>
                {
                    _model = _builder.Build(sel, s => SetStatus(s));
                    SetStatus("메시 생성 중…");
                    models = WpfSceneBuilder.BuildModels(_model);
                });
            }
            catch (Exception ex)
            {
                ErrorText.Text = "생성 오류: " + ex.Message;
                ShowMode("setup");
                return;
            }
            ShowScene(models);
            SetStatus(string.Join("  ", _model.Log));
            ShowMode("view");
        }

        void ClearScene()
        {
            _exportDlg?.Close(); // 장면이 바뀌면 내보내기 창도 닫음
            _hlCat = null; _hlTimer?.Stop(); _hlVisuals.Clear();
            SceneRoot.Children.Clear();
            _parts.Clear(); _labels.Clear(); _hiddenFloors.Clear(); _hiddenCats.Clear();
        }

        void ShowScene(Dictionary<(int, string), Model3D> models)
        {
            ClearScene();
            foreach (var kv in models)
            {
                var v = new ModelVisual3D { Content = kv.Value };
                _parts[kv.Key] = v;
            }
            foreach (var kv in WpfSceneBuilder.BuildLabels(_model)) _labels[kv.Key] = kv.Value;
            foreach (var c in _rules.Categories) if (!c.Visible) _hiddenCats.Add(c.Id);
            ApplyVisibility();
            BuildViewToggles();
            ZoomAll();
        }

        // 표시 상태 반영 (투명한 것은 나중에 그려야 하므로 순서 정렬)
        void ApplyVisibility()
        {
            SceneRoot.Children.Clear();
            _hlVisuals.Clear();
            var order = _rules.Categories.Select((c, i) => (c, i)).ToDictionary(x => x.c.Id, x => (x.c.Alpha < 0.99 ? 1000 : 0) + x.i);
            foreach (var kv in _parts.OrderBy(k => order.TryGetValue(k.Key.cat, out var o) ? o : 0))
            {
                if (_hiddenFloors.Contains(kv.Key.floor)) continue;
                if (kv.Key.cat == _hlCat) continue; // 강조 대상은 맨 뒤에 따로 (숨김 상태여도 표시)
                if (!_hiddenCats.Contains(kv.Key.cat)) SceneRoot.Children.Add(kv.Value);
            }
            foreach (var kv in _parts.Where(k => k.Key.cat == _hlCat && !_hiddenFloors.Contains(k.Key.floor)))
            {
                var orig = (Model3D)kv.Value.Content;
                var hl = MakeHighlightModel(orig);
                var v = new ModelVisual3D { Content = _hlOn ? hl : orig };
                _hlVisuals.Add((v, orig, hl));
                SceneRoot.Children.Add(v);
            }
            foreach (var kv in _labels)
                if (!_hiddenFloors.Contains(kv.Key) && !_hiddenCats.Contains("Label")) SceneRoot.Children.Add(kv.Value);
        }

        /// <summary>카테고리 강조 시작 (null 이면 종료). 0.4초 간격으로 노란색 ↔ 원래 색 점멸</summary>
        void HighlightCategory(string id)
        {
            if (_hlCat == id) return;
            _hlCat = id;
            _hlOn = true;
            if (id == null) _hlTimer?.Stop();
            else
            {
                if (_hlTimer == null)
                {
                    _hlTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                    _hlTimer.Tick += (s, e) =>
                    {
                        _hlOn = !_hlOn;
                        foreach (var h in _hlVisuals) h.v.Content = _hlOn ? h.hl : h.orig;
                    };
                }
                _hlTimer.Start();
            }
            ApplyVisibility();
        }

        // 같은 메시에 강조 재질만 바꾼 모델
        static Model3D MakeHighlightModel(Model3D orig)
        {
            if (!(orig is GeometryModel3D gm)) return orig;
            var m = new GeometryModel3D(gm.Geometry, HighlightMaterial) { BackMaterial = HighlightMaterial };
            m.Freeze();
            return m;
        }

        static Material MakeHighlightMaterial()
        {
            var mg = new MaterialGroup();
            mg.Children.Add(new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(255, 235, 59))));
            mg.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(255, 160, 0)))); // 어두운 면도 밝게
            mg.Freeze();
            return mg;
        }

        void BuildViewToggles()
        {
            FloorToggles.Children.Clear();
            _floorToggle.Clear(); _catToggle.Clear();
            foreach (var f in _model.Floors)
            {
                var cb = new CheckBox { Content = $"{FloorName(f.Floor)}  (영역 #{f.Region.Index})", IsChecked = true, Margin = new Thickness(0, 1, 0, 1) };
                int fl = f.Floor;
                cb.Checked += (s, e) => { _hiddenFloors.Remove(fl); ApplyVisibility(); _exportDlg?.SyncFloor(fl, true); };
                cb.Unchecked += (s, e) => { _hiddenFloors.Add(fl); ApplyVisibility(); _exportDlg?.SyncFloor(fl, false); };
                FloorToggles.Children.Add(cb);
                _floorToggle[fl] = cb;
            }
            CategoryToggles.Children.Clear();
            var counts = _model.CountByCategory();
            foreach (var c in _rules.Categories)
            {
                if (!counts.TryGetValue(c.Id, out int n)) continue;
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
                row.Children.Add(new Rectangle { Width = 12, Height = 12, Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c.Color)), Margin = new Thickness(0, 0, 6, 0) });
                var cb = new CheckBox { Content = $"{c.Name} ({n})", IsChecked = !_hiddenCats.Contains(c.Id) };
                string id = c.Id;
                cb.Checked += (s, e) => { _hiddenCats.Remove(id); ApplyVisibility(); _exportDlg?.SyncCategory(id, true); };
                cb.Unchecked += (s, e) => { _hiddenCats.Add(id); ApplyVisibility(); _exportDlg?.SyncCategory(id, false); };
                row.Children.Add(cb);
                _catToggle[id] = cb;
                CategoryToggles.Children.Add(row);
            }
        }

        void ZoomAll()
        {
            var b = _model?.Bounds ?? Bounds2.Empty;
            if (!b.Valid) { Viewport.ZoomExtents(); return; }
            double top = _model.Floors.Count > 0 ? _model.Floors.Max(f => f.Elevation) + _rules.StoryHeight : 5;
            var rect = new Rect3D(b.MinX, b.MinY, 0, b.Width, b.Height, top);
            Viewport.ZoomExtents(rect, 300);
            Viewport.Camera.NearPlaneDistance = 0.1;
            Viewport.Camera.FarPlaneDistance = Math.Max(5000, Math.Max(b.Width, b.Height) * 20);
        }

        void ZoomAll_Click(object sender, RoutedEventArgs e) => ZoomAll();

        // Layout JSON 내보내기 (Dxf2Json 형식)
        void Export_Click(object sender, RoutedEventArgs e)
        {
            if (_model == null) return;
            if (_exportDlg != null) { _exportDlg.Activate(); return; }
            // 모달리스 창: 연 채로 3D 화면을 돌려 보며 체크 가능. 체크는 왼쪽 패널과 양방향 연동
            _exportDlg = new LayoutExportDialog(_model, _rules, _path, _hiddenFloors, _hiddenCats, SetFloorVisible, SetCategoryVisible, HighlightCategory) { Owner = this };
            _exportDlg.Exported += msg => SetStatus(msg);
            _exportDlg.Closed += (s, a) => { _exportDlg = null; HighlightCategory(null); };
            _exportDlg.Show();
        }

        /// <summary>층 표시 ON/OFF (내보내기 창에서 호출) → 왼쪽 패널 체크도 변경</summary>
        void SetFloorVisible(int fl, bool on)
        {
            if (_floorToggle.TryGetValue(fl, out var cb)) { cb.IsChecked = on; return; } // 체크 이벤트에서 표시 갱신
            if (on) _hiddenFloors.Remove(fl); else _hiddenFloors.Add(fl);
            ApplyVisibility();
        }

        /// <summary>요소 표시 ON/OFF (내보내기 창에서 호출) → 왼쪽 패널 체크도 변경</summary>
        void SetCategoryVisible(string id, bool on)
        {
            if (_catToggle.TryGetValue(id, out var cb)) { cb.IsChecked = on; return; }
            if (on) _hiddenCats.Remove(id); else _hiddenCats.Add(id);
            ApplyVisibility();
        }

        void Reselect_Click(object sender, RoutedEventArgs e)
        {
            ClearScene();
            ShowMode("setup");
        }

        // ------------------------------------------------------------
        // 보조 함수
        // ------------------------------------------------------------

        /// <summary>"1", "1F", "2층", "B1", "-1" → 층 번호</summary>
        static int? ParseFloor(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim().ToUpperInvariant().Replace("F", "").Replace("층", "").Replace("階", "").Trim();
            bool neg = s.StartsWith("B");
            if (neg) s = s.Substring(1);
            if (!int.TryParse(s, out int n) || n == 0) return null;
            return neg ? -Math.Abs(n) : n;
        }

        static double ParseD(string s) => double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
        static string Short(string s) => s.Replace("\n", " ").Length > 24 ? s.Replace("\n", " ").Substring(0, 24) + "…" : s.Replace("\n", " ");
        static string FloorName(int f) => f < 0 ? $"B{-f}" : $"{f}F";
    }
}
