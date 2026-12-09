using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using DxfScene.Core;
using DxfScene.Core.Export;
using HelixToolkit.Wpf;
using Microsoft.Win32;

namespace DxfViewer.Wpf
{
    /// <summary>
    /// 메인 화면: 파일 열기 → 층/안 확인 → 3D 생성 → 보기
    /// </summary>
    public partial class MainWindow : Window, IExportHost
    {
        string _path;
        RuleSet _rules;
        DxfSceneBuilder _builder;
        SceneModel _model;

        // 층/안 선택 상태
        readonly Dictionary<Region, TextBox> _floorBox = new Dictionary<Region, TextBox>();
        readonly Dictionary<Region, TextBox> _offX = new Dictionary<Region, TextBox>(), _offY = new Dictionary<Region, TextBox>();
        readonly Dictionary<Region, ComboBox> _rot = new Dictionary<Region, ComboBox>();     // 층 맞춤 회전 (자동 / 0 / 90 / 180 / 270)
        readonly Dictionary<Region, TextBlock> _alignNote = new Dictionary<Region, TextBlock>(); // 층 맞춤 결과 표시
        readonly Dictionary<int, Region> _chosen = new Dictionary<int, Region>();

        // 3D 표시 상태: (층, 카테고리) → 비주얼 / 메시 묶음
        // 메시 묶음 = (층, 카테고리, 면 그림)
        readonly Dictionary<(int floor, string cat, string look), ModelVisual3D> _parts = new Dictionary<(int, string, string), ModelVisual3D>();
        readonly Dictionary<(int floor, string cat, string look), ScenePart> _partData = new Dictionary<(int, string, string), ScenePart>();
        readonly Dictionary<SceneObject, string> _objLook = new Dictionary<SceneObject, string>(); // 물체 → 지금 붙인 면 그림
        readonly Dictionary<MeshGeometry3D, ScenePart> _pick = new Dictionary<MeshGeometry3D, ScenePart>(); // 클릭한 메시 → 물체 찾기
        readonly Dictionary<int, BillboardTextGroupVisual3D> _labels = new Dictionary<int, BillboardTextGroupVisual3D>();
        readonly HashSet<int> _hiddenFloors = new HashSet<int>();
        readonly HashSet<string> _hiddenCats = new HashSet<string>();
        readonly Dictionary<int, CheckBox> _floorToggle = new Dictionary<int, CheckBox>();     // 왼쪽 패널 층 체크
        readonly List<ElementNode> _treeNodes = new List<ElementNode>();                      // 왼쪽 패널 요소 트리 (표시·출력 탭 공용)

        // 하나씩 숨긴 물체 (트리 묶음 / 3D 화면 선택). 되돌리기용으로 이전 상태를 쌓아 둠
        readonly HashSet<SceneObject> _hiddenObjs = new HashSet<SceneObject>();
        readonly List<(HashSet<SceneObject> objs, HashSet<string> cats)> _undo = new List<(HashSet<SceneObject>, HashSet<string>)>();
        const int MaxUndo = 30;
        List<CheckPreset> _presets = new List<CheckPreset>(); // 저장한 체크 상태
        bool _presetFilling;                                  // 목록을 다시 채우는 중 (고름 이벤트 무시)

        // 강조 (출력 탭에서 종류 콤보를 연 카테고리를 노란색으로 점멸)
        string _hlCat;
        bool _hlOn;
        DispatcherTimer _hlTimer;
        readonly List<(ModelVisual3D v, Model3D orig, Model3D hl)> _hlVisuals = new List<(ModelVisual3D, Model3D, Model3D)>();
        Model3D _hlObjModel;          // 묶음 강조 (출력 탭에서 콤보를 연 묶음): 조금 크게 만든 노란 모델
        ModelVisual3D _hlObjVisual;
        static readonly Material HighlightMaterial = MakeHighlightMaterial();
        static readonly Material SelectionMaterial = MakeSelectionMaterial();
        Model3D _selModel;            // 선택 표시: 조금 크게 만든 하늘색 반투명 모델
        List<SceneObject> _menuSel;   // 메뉴 (Ctrl+클릭·범위 선택) 가 열려 있는 동안의 대상 (null = 메뉴 없음)
        ElementNode _treeSel;         // 트리에서 고른 줄 (null = 없음). 그 물체 중 보이는 것을 하늘색으로 표시

        // 개요도: 전체 그림의 범위 (도면 mm), 보기 (가운데 도면 mm + 화면 DIP / mm), 확대 그림
        Bounds2 _ovFull;
        double _ovCx, _ovCy, _ovS, _ovFitS;
        bool _ovHasView;
        Bounds2 _ovCropView;
        DispatcherTimer _ovCropTimer;
        int _ovCropSeq;
        Point? _ovDown; double _ovDownCx, _ovDownCy; bool _ovMoved;
        // 점 맞춤: 점을 고르는 중인 영역과 첫 점 (이 영역의 점)
        Region _pickRegion;
        Vec2? _pickHere;
        readonly Dictionary<Region, Button> _pinBtn = new Dictionary<Region, Button>();
        readonly Dictionary<Region, TextBlock> _pinInfo = new Dictionary<Region, TextBlock>();

        readonly ViewportMouseControl _mouse;

        // 분석 도우미: 개요도 영역 틀을 기록에 맞춰 하나씩 그림 (null = 모두), 질문 강조 (빨간 선), 반영하지 않은 답 수
        HashSet<int> _ovReveal;
        int _ovLatest = -1;
        ModelVisual3D _qMarks;
        int _pendingAnswers;
        Dictionary<int, Region> _lastSel;   // 마지막 3D 생성의 층 → 영역 (답 반영 뒤 이어받기)
        string _drawingHash;                // 지금 도면의 내용 SHA-256 (기억한 답을 도면별로 찾음)
        readonly HashSet<string> _laterKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // [나중에] 를 누른 질문 (이 도면을 여는 동안 다시 묻지 않음)
        string _laterPath;                  // _laterKeys 의 도면
        bool _quiet;                        // [그만 묻기] (이 도면을 여는 동안 묻지 않음)
        (string path, long size, DateTime time) _hashOf; // _drawingHash 를 계산한 파일 (같으면 다시 계산 안 함)
        bool _applying;

        public MainWindow()
        {
            InitializeComponent();
            _mouse = new ViewportMouseControl(Viewport, SelectOverlay); // 왼쪽 드래그 회전, 왼쪽+오른쪽 드래그 이동
            _mouse.MenuClicked += OnViewMenuClick;                      // Ctrl+클릭: 숨기기 메뉴
            _mouse.BoxSelected += OnBoxSelected;                        // Shift+드래그: 범위 선택
            // 트리에서 고른 줄: 포커스가 3D 쪽으로 가도 같은 하늘색으로 보이게
            var selBrush = new SolidColorBrush(Color.FromRgb(0xBF, 0xE6, 0xFF));
            selBrush.Freeze();
            CategoryTree.Resources[SystemColors.HighlightBrushKey] = selBrush;
            CategoryTree.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = selBrush;
            CategoryTree.Resources[SystemColors.HighlightTextBrushKey] = Brushes.Black;
            CategoryTree.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = Brushes.Black;
            CategoryTree.SelectedItemChanged += (s, e) => { _treeSel = (CategoryTree.SelectedItem as TreeViewItem)?.Tag as ElementNode; UpdateSelection(); };
            UpdateTabUi();
            LoadPresets();
            InitAssistant();
            Loaded += (s, e) =>
            {
                // 명령줄 인수로 파일 지정 가능: LayoutConverter.exe "C:\a.dxf"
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

        // unitMm: 도면 1 단위가 몇 mm 인지 (보통 1)
        async void StartLoad(string path, double unitMm = 1) => await LoadAsync(path, unitMm, false);

        /// <summary>도면 읽기 + 영역 검출 → 층·안 확인 화면. keepChat = 분석 도우미 기록을 지우지 않음 (답 반영). 성공하면 true</summary>
        async Task<bool> LoadAsync(string path, double unitMm, bool keepChat)
        {
            _path = path;
            ErrorText.Text = "";
            FileText.Text = System.IO.Path.GetFileName(path);
            try
            {
                _rules = RuleSet.LoadFile(System.IO.Path.Combine(AppContext.BaseDirectory, "DxfRules.json"));
            }
            catch (Exception ex) { ErrorText.Text = "규칙 파일 읽기 실패: " + ex.Message; return false; }

            ClearScene();
            ShowMode("busy");
            if (!keepChat) Assistant.Clear();
            _pendingAnswers = 0; Assistant.SetPending(0);
            if (_laterPath != path) { _laterKeys.Clear(); _quiet = false; _laterPath = path; } // 다른 도면이면 [나중에]·[그만 묻기] 도 처음부터
            Assistant.Progress($"“{System.IO.Path.GetFileName(path)}” 를 엽니다");
            Assistant.EndProgress();
            Assistant.SetBusy("도면 분석 중");
            var b = new DxfSceneBuilder(_rules);
            var rules = _rules;
            try
            {
                await Task.Run(() =>
                {
                    // 이 도면에 기억한 답 (질문에 답한 것, 규칙 파일보다 먼저). 도면은 파일 내용으로 찾고 없으면 같은 이름으로
                    var fi = new System.IO.FileInfo(path);
                    var key = (path, fi.Length, fi.LastWriteTimeUtc);
                    if (_drawingHash == null || _hashOf != key)
                    {
                        Report("도면 확인 중…");
                        _drawingHash = LearnedBook.FileHash(path); _hashOf = key;
                    }
                    rules.Learned = LearnedStore.Load().For(_drawingHash, System.IO.Path.GetFileName(path));
                    b.Analyze(path, Report, unitMm);
                });
            }
            catch (Exception ex)
            {
                ErrorText.Text = "읽기 오류: " + ex.Message;
                Assistant.SetBusy(null);
                Assistant.Error(ErrorText.Text);
                ShowMode("start");
                return false;
            }
            Assistant.SetBusy(null);
            Assistant.SetLearnedCount(_rules.Learned.Count);
            _builder = b;
            SetStatus($"영역 {b.Regions.Count}개 검출 (도형 {b.Drawing.EntityCount:N0}개)");
            if (b.Regions.Count == 0) { ErrorText.Text = "도형을 찾을 수 없습니다"; Assistant.Error(ErrorText.Text); ShowMode("start"); return false; }

            UnitBox.Text = b.Drawing.UnitMm.ToString(System.Globalization.CultureInfo.InvariantCulture);
            // 개요도의 영역 틀은 분석 기록에 맞춰 하나씩 그림
            _ovReveal = new HashSet<int>(); _ovLatest = -1;
            Assistant.SayAll(Insight.AnalyzeStory(b));
            BuildSetupUi();
            DrawOverview();
            // 항상 층·안 확인 화면부터 (축척·층 확인 후 [3D 생성])
            ShowMode("setup");
            return true;
        }

        // 도면 축척 변경 → 같은 파일을 새 단위로 다시 읽기
        void UnitApply_Click(object sender, RoutedEventArgs e)
        {
            if (_path == null) return;
            var t = UnitBox.Text.Trim().Replace(',', '.');
            if (!double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) || v <= 0 || v > 10000)
            {
                SetupWarning.Text = "도면 1 단위는 0 보다 큰 수 (mm) 로 입력하세요";
                return;
            }
            if (_builder != null && v == _builder.Drawing.UnitMm) return;
            SetupWarning.Text = "";
            StartLoad(_path, v);
        }

        public void SetStatus(string s) => Dispatcher.BeginInvoke(new Action(() => StatusText.Text = s));

        /// <summary>처리 중 진행 문구 (상태 줄 + 분석 도우미의 회색 줄). 다른 스레드에서 불러도 됨</summary>
        void Report(string s) => Dispatcher.BeginInvoke(new Action(() => { StatusText.Text = s; Assistant.Progress(s); }));

        void ShowMode(string mode)
        {
            OpenButton.IsEnabled = mode != "busy";
            SetupPanel.Visibility = mode == "setup" ? Visibility.Visible : Visibility.Collapsed;
            ViewPanel.Visibility = mode == "view" ? Visibility.Visible : Visibility.Collapsed;
            ZoomAllButton.Visibility = ViewPanel.Visibility;
            OverviewHost.Visibility = mode == "setup" ? Visibility.Visible : Visibility.Collapsed;
            if (mode != "setup") EndPick();
            HintText.Visibility = mode == "start" ? Visibility.Visible : Visibility.Collapsed;
            if (mode == "busy") { HintText.Text = "처리 중…"; HintText.Visibility = Visibility.Visible; }
            else HintText.Text = "도면 파일 (DXF·DWG) 을 열거나 여기로 끌어다 놓으세요";
        }

        // ------------------------------------------------------------
        // 층/안 확인 UI
        // ------------------------------------------------------------
        void BuildSetupUi()
        {
            RegionList.Children.Clear();
            _floorBox.Clear(); _offX.Clear(); _offY.Clear(); _rot.Clear(); _alignNote.Clear(); _chosen.Clear(); _pinBtn.Clear(); _pinInfo.Clear();
            _pickRegion = null; _pickHere = null;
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
                int? fl0 = r.UserFloor ?? r.Floor; // 답 반영 뒤 다시 읽으면 이전 입력을 이어받음
                var fb = new TextBox { Width = 50, Text = fl0.HasValue ? FloorName(fl0.Value) : "" };
                row.Children.Add(fb);
                row.Children.Add(new TextBlock { Text = "  위치 보정 X", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                var ox = new TextBox { Width = 45, Text = r.Offset.X.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) };
                row.Children.Add(ox);
                row.Children.Add(new TextBlock { Text = " Y", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                var oy = new TextBox { Width = 45, Text = r.Offset.Y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) };
                row.Children.Add(oy);
                row.Children.Add(new TextBlock { Text = " m", VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(row);
                // 회전: 자동 = 아래층의 벽·기둥에 맞춰 회전 (90도 단위)·위치 추정 (위치 보정은 그 결과에 더함)
                var row2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
                row2.Children.Add(new TextBlock { Text = "회전", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                var rot = new ComboBox { Width = 70, ItemsSource = new[] { "자동", "0°", "90°", "180°", "270°" }, SelectedIndex = r.Rotation.HasValue ? 1 + r.Rotation.Value / 90 : 0 };
                row2.Children.Add(rot);
                var note = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), Foreground = new SolidColorBrush(Color.FromRgb(0x15, 0x65, 0xC0)), FontSize = 11 };
                row2.Children.Add(note);
                sp.Children.Add(row2);
                // 점 맞춤: 이 영역의 점과 아래층 영역의 같은 점을 차례로 클릭 (2쌍이면 회전도)
                var row3 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
                var pinBtn = new Button { Content = "점 맞춤", Padding = new Thickness(8, 1, 8, 1), ToolTip = "이 영역의 점 (건물 모서리 등) 과 아래층 영역의 같은 점을 차례로 클릭해 위치를 맞춤. 2쌍을 고르면 회전도 맞춤" };
                var pinInfo = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), Foreground = new SolidColorBrush(Color.FromRgb(0x15, 0x65, 0xC0)), FontSize = 11 };
                var clearLink = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("지우기"));
                var clearText = new TextBlock(clearLink) { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), FontSize = 11, Visibility = Visibility.Collapsed };
                row3.Children.Add(pinBtn); row3.Children.Add(pinInfo); row3.Children.Add(clearText);
                sp.Children.Add(row3);
                box.Child = sp;
                RegionList.Children.Add(box);

                _floorBox[r] = fb; _offX[r] = ox; _offY[r] = oy; _rot[r] = rot; _alignNote[r] = note; _pinBtn[r] = pinBtn; _pinInfo[r] = pinInfo;
                pinInfo.Tag = clearText;
                pinBtn.Click += (s, e) => { if (_pickRegion == r) EndPick(); else StartPick(r); };
                clearLink.Click += (s, e) => { r.Pins.Clear(); if (_pickRegion == r) EndPick(); UpdatePinUi(r); DrawOverviewFrames(); };
                UpdatePinUi(r);
                inc.Checked += (s, e) => { r.Include = true; row.IsEnabled = row2.IsEnabled = row3.IsEnabled = true; RefreshChoices(); };
                inc.Unchecked += (s, e) => { r.Include = false; row.IsEnabled = row2.IsEnabled = row3.IsEnabled = false; if (_pickRegion == r) EndPick(); RefreshChoices(); };
                fb.TextChanged += (s, e) => RefreshChoices();
            }
            RefreshChoices();
        }

        /// <summary>층 맞춤 결과를 층·안 확인 화면의 각 영역에 표시 (다시 선택할 때 참고)</summary>
        void ShowAlignNotes()
        {
            foreach (var n in _alignNote.Values) n.Text = "";
            if (_model == null || _model.Floors.Count == 0) return;
            int lowest = _model.Floors.Min(f => f.Floor);
            foreach (var f in _model.Floors)
            {
                var r = f.Region;
                if (r == null || !_alignNote.TryGetValue(r, out var note)) continue;
                bool auto = !r.Rotation.HasValue;
                note.Text = r.AlignedBy == AlignKind.Pins ? $"→ 점 맞춤 (#{r.AlignRef} 기준, 회전 {f.Rotation}°)"
                    : f.Floor == lowest ? (auto ? "→ 기준층 (맨 아래)" : "")
                    : r.AlignedBy == AlignKind.Auto ? $"→ 자동: {f.Rotation}° (겹침 {Math.Round(r.AlignScore * 100)}%)"
                    : r.AlignedBy == AlignKind.Frame ? "→ 도면 틀 왼쪽 아래 맞춤"
                    : auto ? "→ 왼쪽 아래 맞춤 (자동 결과가 더 낫지 않음)" : "";
            }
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
        // 개요도 (도면 축소 그림 + 영역 번호 + 점 맞춤의 점). 휠 = 확대·축소, 드래그 = 이동
        // 확대하면 보이는 범위만 다시 그려 선명하게 (멈추고 0.25초 뒤)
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
            var view = new Bounds2 { MinX = bb.MinX, MaxX = bb.MinX + w / scale, MinY = bb.MaxY - h / scale, MaxY = bb.MaxY };
            var px = OverviewRaster.Render(_builder.Drawing, view, w, h);
            OverviewImage.Source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, px, w);
            OverviewCrop.Source = null;
            _ovFull = view;
            _ovHasView = false;
            FitOverview();
        }

        /// <summary>도면 전체가 보이도록</summary>
        void FitOverview()
        {
            double W = OverviewHost.ActualWidth, H = OverviewHost.ActualHeight;
            if (W <= 0 || H <= 0 || !_ovFull.Valid) { _ovHasView = false; return; } // 숨겨져 있으면 보일 때 맞춤
            _ovFitS = Math.Min(W / _ovFull.Width, H / _ovFull.Height) * 0.97;
            _ovCx = (_ovFull.MinX + _ovFull.MaxX) / 2; _ovCy = (_ovFull.MinY + _ovFull.MaxY) / 2; _ovS = _ovFitS;
            _ovHasView = true;
            OverviewCrop.Source = null;
            LayoutOverview();
        }

        Point OvToPx(double x, double y)
            => new Point((x - _ovCx) * _ovS + OverviewHost.ActualWidth / 2, (_ovCy - y) * _ovS + OverviewHost.ActualHeight / 2);

        Vec2 OvToDrawing(Point p)
            => new Vec2(_ovCx + (p.X - OverviewHost.ActualWidth / 2) / _ovS, _ovCy - (p.Y - OverviewHost.ActualHeight / 2) / _ovS);

        static void Place(FrameworkElement e, Point tl, double w, double h)
        {
            Canvas.SetLeft(e, tl.X); Canvas.SetTop(e, tl.Y);
            e.Width = Math.Max(0, w); e.Height = Math.Max(0, h);
        }

        /// <summary>그림 위치를 보기에 맞추고 영역 테두리·점을 다시 그림</summary>
        void LayoutOverview()
        {
            if (OverviewImage.Source == null) return;
            if (!_ovHasView) { FitOverview(); return; }
            Place(OverviewImage, OvToPx(_ovFull.MinX, _ovFull.MaxY), _ovFull.Width * _ovS, _ovFull.Height * _ovS);
            if (OverviewCrop.Source != null)
                Place(OverviewCrop, OvToPx(_ovCropView.MinX, _ovCropView.MaxY), _ovCropView.Width * _ovS, _ovCropView.Height * _ovS);
            DrawOverviewFrames();
        }

        void DrawOverviewFrames()
        {
            if (_builder == null || OverviewImage.Source == null || !_ovHasView) return;
            OverviewCanvas.Children.Clear();
            foreach (var r in _builder.Regions)
            {
                if (_ovReveal != null && !_ovReveal.Contains(r.Index)) continue; // 분석 기록이 아직 이 영역까지 오지 않음
                bool chosen = _chosen.ContainsValue(r), latest = _ovReveal != null && r.Index == _ovLatest;
                var col = latest ? Color.FromRgb(30, 136, 229) : !r.Include ? Colors.Gray : chosen ? Color.FromRgb(30, 140, 50) : Color.FromRgb(230, 120, 20);
                var tl = OvToPx(r.Bounds.MinX, r.Bounds.MaxY);
                var rect = new Rectangle { Stroke = new SolidColorBrush(col), StrokeThickness = latest ? 5 : chosen ? 3 : 2 };
                if (latest) rect.Fill = new SolidColorBrush(Color.FromArgb(28, 30, 136, 229));
                Place(rect, tl, r.Bounds.Width * _ovS, r.Bounds.Height * _ovS);
                OverviewCanvas.Children.Add(rect);
                string f = r.EffectiveFloor.HasValue ? FloorName(r.EffectiveFloor.Value) : "?";
                var tb = new TextBlock { Text = $"#{r.Index} ({f})", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(col), Background = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), Padding = new Thickness(3, 0, 3, 0) };
                Canvas.SetLeft(tb, Math.Max(tl.X, 0) + 4); Canvas.SetTop(tb, Math.Max(tl.Y, 0) + 3);
                OverviewCanvas.Children.Add(tb);
            }
            // 점 맞춤: 이 영역의 점 (빨강) ↔ 기준 영역의 같은 점 (파랑), 번호 = 영역#-순서
            var red = Color.FromRgb(220, 40, 40); var blue = Color.FromRgb(25, 100, 220);
            foreach (var r in _builder.Regions)
                for (int i = 0; i < r.Pins.Count; i++)
                {
                    var p = r.Pins[i];
                    Point a = OvToPx(p.Here.X, p.Here.Y), c = OvToPx(p.There.X, p.There.Y);
                    OverviewCanvas.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = c.X, Y2 = c.Y, Stroke = new SolidColorBrush(Color.FromArgb(180, 120, 120, 120)), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 5, 4 } });
                    PinMark(a, red, $"#{r.Index}-{i + 1}");
                    PinMark(c, blue, $"#{p.RefIndex}-{i + 1}");
                }
            if (_pickRegion != null && _pickHere.HasValue)
                PinMark(OvToPx(_pickHere.Value.X, _pickHere.Value.Y), red, $"#{_pickRegion.Index}-{_pickRegion.Pins.Count + 1}");
            DrawScaleBar();
        }

        /// <summary>왼쪽 아래 축척 막대 (1·2·5 × 10^n m, 약 120px). 도면 좌표는 이미 "도면 1 단위" 를 곱한 mm</summary>
        void DrawScaleBar()
        {
            double s = _ovS * 1000;                                   // 화면 px / m
            double raw = 120 / s, p = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double m = new[] { 1, 2, 5, 10 }.Select(k => k * p).FirstOrDefault(v => v >= raw * 0.75);
            if (m <= 0) m = 10 * p;
            double w = m * s, x = 16, y = OverviewHost.ActualHeight - 22;
            double unit = _builder.Drawing.UnitMm;
            string label = (m >= 1 ? $"{m:0} m" : $"{m * 1000:0} mm") + (unit != 1 ? $"   (도면 1 단위 = {unit} mm)" : "");
            var tb = new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Brushes.Black };
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var bg = new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(217, 255, 255, 255)) };
            Place(bg, new Point(x - 8, y - 26), Math.Max(w, tb.DesiredSize.Width) + 16, 38);
            OverviewCanvas.Children.Add(bg);
            var half = new Rectangle { Fill = Brushes.Black };          // 흑백 2칸 막대
            Place(half, new Point(x, y), w / 2, 6);
            OverviewCanvas.Children.Add(half);
            var frame = new Rectangle { Stroke = Brushes.Black, StrokeThickness = 1 };
            Place(frame, new Point(x, y), w, 6);
            OverviewCanvas.Children.Add(frame);
            Canvas.SetLeft(tb, x); Canvas.SetTop(tb, y - 4 - tb.DesiredSize.Height);
            OverviewCanvas.Children.Add(tb);
        }

        void PinMark(Point p, Color col, string label)
        {
            var br = new SolidColorBrush(col);
            var c = new Ellipse { Width = 14, Height = 14, Stroke = br, StrokeThickness = 2 };
            Canvas.SetLeft(c, p.X - 7); Canvas.SetTop(c, p.Y - 7);
            OverviewCanvas.Children.Add(c);
            OverviewCanvas.Children.Add(new Line { X1 = p.X - 11, Y1 = p.Y, X2 = p.X + 11, Y2 = p.Y, Stroke = br, StrokeThickness = 2 });
            OverviewCanvas.Children.Add(new Line { X1 = p.X, Y1 = p.Y - 11, X2 = p.X, Y2 = p.Y + 11, Stroke = br, StrokeThickness = 2 });
            var tb = new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = br, Background = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), Padding = new Thickness(2, 0, 2, 0) };
            Canvas.SetLeft(tb, p.X + 9); Canvas.SetTop(tb, p.Y - 22);
            OverviewCanvas.Children.Add(tb);
        }

        /// <summary>확대했을 때 보이는 범위를 선명하게 다시 그림 (멈추고 0.25초 뒤, 백그라운드에서)</summary>
        void ScheduleOverviewCrop()
        {
            if (_ovCropTimer == null)
            {
                _ovCropTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _ovCropTimer.Tick += async (s, e) =>
                {
                    _ovCropTimer.Stop();
                    double W = OverviewHost.ActualWidth, H = OverviewHost.ActualHeight;
                    if (_builder == null || W <= 0 || H <= 0) return;
                    var dpi = VisualTreeHelper.GetDpi(this);
                    int w = Math.Min(4096, (int)Math.Round(W * dpi.DpiScaleX)), h = Math.Min(4096, (int)Math.Round(H * dpi.DpiScaleY));
                    Vec2 p0 = OvToDrawing(new Point(0, H)), p1 = OvToDrawing(new Point(W, 0));
                    var view = new Bounds2 { MinX = p0.X, MinY = p0.Y, MaxX = p1.X, MaxY = p1.Y };
                    int seq = ++_ovCropSeq;
                    var drawing = _builder.Drawing;
                    var px = await Task.Run(() => OverviewRaster.Render(drawing, view, w, h));
                    if (seq != _ovCropSeq) return;
                    var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, px, w);
                    bmp.Freeze();
                    OverviewCrop.Source = bmp; _ovCropView = view;
                    LayoutOverview();
                };
            }
            _ovCropTimer.Stop();
            if (_ovS <= _ovFitS * 1.3) { _ovCropSeq++; OverviewCrop.Source = null; return; }
            _ovCropTimer.Start();
        }

        void Overview_SizeChanged(object sender, SizeChangedEventArgs e) { if (_builder != null) LayoutOverview(); }

        void OverviewFit_Click(object sender, RoutedEventArgs e) => FitOverview();

        void Overview_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!_ovHasView) return;
            var pt = e.GetPosition(OverviewHost);
            var before = OvToDrawing(pt);
            _ovS = Math.Min(_ovFitS * 400, Math.Max(_ovFitS * 0.5, _ovS * Math.Pow(1.0015, e.Delta)));
            var after = OvToDrawing(pt);
            _ovCx += before.X - after.X; _ovCy += before.Y - after.Y;
            LayoutOverview();
            ScheduleOverviewCrop();
            e.Handled = true;
        }

        void Overview_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!_ovHasView) return;
            _ovDown = e.GetPosition(OverviewHost); _ovDownCx = _ovCx; _ovDownCy = _ovCy; _ovMoved = false;
            OverviewHost.CaptureMouse();
        }

        void Overview_MouseMove(object sender, MouseEventArgs e)
        {
            if (_ovDown == null) return;
            var p = e.GetPosition(OverviewHost);
            double dx = p.X - _ovDown.Value.X, dy = p.Y - _ovDown.Value.Y;
            if (!_ovMoved && Math.Sqrt(dx * dx + dy * dy) < 4) return;
            _ovMoved = true;
            _ovCx = _ovDownCx - dx / _ovS; _ovCy = _ovDownCy + dy / _ovS;
            LayoutOverview();
        }

        void Overview_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_ovDown == null) return;
            _ovDown = null;
            OverviewHost.ReleaseMouseCapture();
            if (_ovMoved) { ScheduleOverviewCrop(); return; }
            OnOverviewPick(OvToDrawing(e.GetPosition(OverviewHost)));
        }

        // ------------------------------------------------------------
        // 점 맞춤: [점 맞춤] → 이 영역에서 점 클릭 → 아래층 영역에서 같은 점 클릭 (= 1쌍, 위치) → 한 쌍 더 고르면 회전도 → 끝
        //  클릭한 점은 가까운 선 끝점 (건물 모서리 등) 에 붙음
        // ------------------------------------------------------------
        void StartPick(Region r)
        {
            EndPick();
            _pickRegion = r; _pickHere = null;
            _pinBtn[r].Content = "점 맞춤 끝";
            _pinBtn[r].Background = new SolidColorBrush(Color.FromRgb(0x15, 0x65, 0xC0)); _pinBtn[r].Foreground = Brushes.White;
            OverviewHost.Cursor = Cursors.Cross;
            PickHint(null);
            DrawOverviewFrames();
        }

        void EndPick()
        {
            var r = _pickRegion;
            if (r == null) return;
            _pickRegion = null; _pickHere = null;
            if (_pinBtn.TryGetValue(r, out var b)) { b.Content = "점 맞춤"; b.ClearValue(Control.BackgroundProperty); b.ClearValue(Control.ForegroundProperty); }
            OverviewHost.Cursor = Cursors.Hand;
            OverviewHint.Visibility = Visibility.Collapsed;
            DrawOverviewFrames();
        }

        void PickHint(string error)
        {
            var r = _pickRegion;
            if (r == null) return;
            int n = r.Pins.Count;
            OverviewHintText.Text = _pickHere.HasValue ? $"아래층 영역에서 같은 점을 클릭하세요 ({n + 1}번째 쌍)"
                : n == 0 ? $"#{r.Index} 안에서 맞출 점 (건물 모서리·기둥 등) 을 클릭하세요"
                : $"회전도 맞추려면 #{r.Index} 에서 떨어진 다른 점을 클릭하세요 (끝내려면 Esc)";
            OverviewHintError.Text = error ?? "";
            OverviewHintError.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
            OverviewHint.Visibility = Visibility.Visible;
        }

        /// <summary>점이 든 영역 (포함한 영역만, 작은 영역 우선)</summary>
        Region RegionAt(Vec2 p)
            => _builder.Regions.Where(r => r.Include && p.X >= r.Bounds.MinX && p.X <= r.Bounds.MaxX && p.Y >= r.Bounds.MinY && p.Y <= r.Bounds.MaxY)
                               .OrderBy(r => r.Bounds.Area).FirstOrDefault();

        void OnOverviewPick(Vec2 p)
        {
            var r = _pickRegion;
            if (r == null) return;
            var pt = OverviewRaster.Snap(_builder.Drawing, p, 14 / _ovS) ?? p;
            var at = RegionAt(pt);
            if (!_pickHere.HasValue)
            {
                if (at != r) { PickHint($"#{r.Index} 영역 안을 클릭하세요"); return; }
                _pickHere = pt;
                PickHint(null); DrawOverviewFrames();
                return;
            }
            if (at == null || at == r || !_chosen.ContainsValue(at) || !at.EffectiveFloor.HasValue || !r.EffectiveFloor.HasValue || at.EffectiveFloor.Value >= r.EffectiveFloor.Value)
            {
                PickHint("기준은 이 층보다 아래층으로 고른 영역 (초록 테두리) 이어야 합니다"); return;
            }
            if (r.Pins.Count > 0 && r.Pins[0].RefIndex != at.Index) r.Pins.Clear(); // 기준 영역이 바뀌면 새로
            r.Pins.Add(new AlignPin { Here = _pickHere.Value, RefIndex = at.Index, There = pt });
            _offX[r].Text = "0"; _offY[r].Text = "0"; // 위치 보정은 점 맞춤 결과에 더해지므로 0 으로
            _pickHere = null;
            UpdatePinUi(r);
            if (r.Pins.Count >= 2) EndPick(); else { PickHint(null); DrawOverviewFrames(); }
        }

        void UpdatePinUi(Region r)
        {
            if (!_pinInfo.TryGetValue(r, out var info)) return;
            int n = r.Pins.Count;
            info.Text = n > 0 ? $"{n}쌍 (#{r.Pins[0].RefIndex} 기준{(n >= 2 ? ", 회전 포함" : "")})" : "";
            if (info.Tag is TextBlock clear) clear.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ------------------------------------------------------------
        // 3D 생성
        // ------------------------------------------------------------
        async void Build_Click(object sender, RoutedEventArgs e) => await DoBuild();

        async Task DoBuild()
        {
            foreach (var r in _builder.Regions)
            {
                if (_offX.ContainsKey(r)) r.Offset = new Vec2(ParseD(_offX[r].Text), ParseD(_offY[r].Text));
                if (_rot.TryGetValue(r, out var rc)) r.Rotation = rc.SelectedIndex <= 0 ? (int?)null : (rc.SelectedIndex - 1) * 90; // null = 자동
            }
            var sel = new Dictionary<int, Region>(_chosen);
            if (sel.Count == 0 && _builder.Regions.Count == 1) sel[_builder.Regions[0].EffectiveFloor ?? 1] = _builder.Regions[0];
            ShowMode("busy");
            Assistant.Flush(); // 층·안 확인의 기록은 바로 모두 보임
            Assistant.EndQuestions(); // 앞 3D 의 질문은 닫음 (새 3D 에서 다시 고름)
            Assistant.SetBusy("3D 생성 중");
            Dictionary<(int, string, string), ScenePart> models = null;
            List<Question> questions = null; List<StoryLine> story = null;
            var looks = _rules.Categories.ToDictionary(c => c, LookOf); // 면 그림 (출력 종류로 정함)
            try
            {
                await Task.Run(() =>
                {
                    _model = _builder.Build(sel, Report);
                    Report("판단이 애매한 것 찾는 중…");
                    questions = _quiet ? new List<Question>() : Insight.Questions(_model, _builder, Insight.MaxQuestions, AskedKeys());
                    story = Insight.BuildStory(_model, _builder, _quiet ? -1 : questions.Count);
                    Report("메시 생성 중…");
                    models = WpfSceneBuilder.BuildModels(_model, c => looks.TryGetValue(c, out var l) ? l : null);
                });
            }
            catch (Exception ex)
            {
                ErrorText.Text = "생성 오류: " + ex.Message;
                Assistant.SetBusy(null);
                Assistant.Error(ErrorText.Text);
                ShowMode("setup");
                return;
            }
            _lastSel = sel;
            Assistant.SetBusy(null);
            Assistant.EndProgress();
            ShowScene(models);
            SetStatus(string.Join("  ", _model.Log));
            ShowAlignNotes();
            ShowMode("view");
            int absorbed = _hiddenObjs.Count;
            if (absorbed > 0 && HideContainedCheck.IsChecked == true) story.Insert(story.Count - 1, new StoryLine($"같은 요소의 큰 물체 안에 든 물체 {absorbed:N0}개는 큰 물체에 합쳐 숨겼습니다 (겹친 요소 숨기기)."));
            Assistant.SayAll(story);
            Assistant.SetQuestions(questions, _rules);
        }

        void ClearScene()
        {
            _qMarks = null;
            _hlCat = null; _hlObjModel = null; _hlTimer?.Stop(); _hlVisuals.Clear();
            _selModel = null; _menuSel = null; _treeSel = null;
            SceneRoot.Children.Clear();
            _parts.Clear(); _labels.Clear(); _hiddenFloors.Clear(); _hiddenCats.Clear();
            _partData.Clear(); _pick.Clear(); _hiddenObjs.Clear(); _undo.Clear(); _objLook.Clear(); _facing.Clear();
            _treeNodes.Clear(); _catObjs.Clear(); CategoryTree.Items.Clear();
        }

        void ShowScene(Dictionary<(int, string, string), ScenePart> models)
        {
            ClearScene();
            foreach (var kv in models)
            {
                AddPart(kv.Key, kv.Value);
                foreach (var o in kv.Value.All) _objLook[o] = kv.Key.Item3;
            }
            foreach (var kv in WpfSceneBuilder.BuildLabels(_model)) _labels[kv.Key] = kv.Value;
            foreach (var c in _rules.Categories) if (!c.Visible) _hiddenCats.Add(c.Id);
            ApplyVisibility();
            ExportPane.Load(this); // 출력 설정 (출력 제외 표시에 필요하므로 트리보다 먼저)
            BuildViewToggles();
            TypesChanged(); // 트리 줄별 종류·모델에 따른 면 그림 (처음에는 카테고리 종류로 만듦)
            InitContainment(); // 겹친 요소 숨기기 (설정대로)
            // 도면을 열거나 3D 를 다시 만들면 항상 표시 탭부터
            if (OutputTab.IsChecked == true) ViewTab.IsChecked = true; // Checked → Tab_Changed → UpdateTabUi
            FrontView();
        }

        void AddPart((int floor, string cat, string look) key, ScenePart part)
        {
            _parts[key] = new ModelVisual3D { Content = part.Model };
            _partData[key] = part;
            if (part.Mesh != null) _pick[part.Mesh] = part;
        }

        // 표시 상태 반영 (투명한 것은 나중에 그려야 하므로 순서 정렬)
        void ApplyVisibility()
        {
            BuildSelModel();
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
            _hlObjVisual = null;
            if (_hlObjModel != null)
            {
                _hlObjVisual = new ModelVisual3D { Content = _hlOn ? _hlObjModel : null };
                SceneRoot.Children.Add(_hlObjVisual);
            }
            if (_qMarks != null) SceneRoot.Children.Add(_qMarks); // 분석 도우미 질문의 빨간 선
            if (_selModel != null) SceneRoot.Children.Add(new ModelVisual3D { Content = _selModel }); // 선택 표시 (반투명이라 맨 뒤)
        }

        /// <summary>카테고리 강조 시작 (null 이면 종료). 0.4초 간격으로 노란색 ↔ 원래 색 점멸</summary>
        public void HighlightCategory(string id)
        {
            if (_hlCat == id) return;
            _hlCat = id;
            UpdateBlink();
        }

        /// <summary>묶음 (물체 목록) 강조 (null 이면 종료). 숨김 상태여도 표시</summary>
        public void HighlightObjects(List<SceneObject> objs)
        {
            if (objs == null && _hlObjModel == null) return;
            _hlObjModel = objs == null ? null : WpfSceneBuilder.BuildHighlight(objs, HighlightMaterial);
            UpdateBlink();
        }

        void UpdateBlink()
        {
            _hlOn = true;
            if (_hlCat == null && _hlObjModel == null) _hlTimer?.Stop();
            else
            {
                if (_hlTimer == null)
                {
                    _hlTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                    _hlTimer.Tick += (s, e) =>
                    {
                        _hlOn = !_hlOn;
                        foreach (var h in _hlVisuals) h.v.Content = _hlOn ? h.hl : h.orig;
                        if (_hlObjVisual != null) _hlObjVisual.Content = _hlOn ? _hlObjModel : null;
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

        static Material MakeSelectionMaterial()
        {
            var mg = new MaterialGroup();
            mg.Children.Add(new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(100, 0, 184, 255))));
            mg.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromArgb(90, 0, 120, 255)))); // 어두운 면도 보이게
            mg.Freeze();
            return mg;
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
            _floorToggle.Clear();
            foreach (var f in _model.Floors)
            {
                var cb = new CheckBox { Content = $"{FloorName(f.Floor)}  (영역 #{f.Region.Index})", IsChecked = true, Margin = new Thickness(0, 1, 0, 1) };
                int fl = f.Floor;
                cb.Checked += (s, e) => { _hiddenFloors.Remove(fl); ApplyVisibility(); ExportPane.UpdateSummary(); };
                cb.Unchecked += (s, e) => { _hiddenFloors.Add(fl); ApplyVisibility(); ExportPane.UpdateSummary(); };
                FloorToggles.Children.Add(cb);
                _floorToggle[fl] = cb;
            }
            BuildCategoryTree();
            UpdateHiddenInfo();
        }

        /// <summary>처음 보기의 내려다보는 각도 (도)</summary>
        const double FrontPitch = 45;

        /// <summary>처음 보기: 도면 아래쪽 (−Y) 에서 정면으로, 좌우 기울기 없이 45도 위에서 전체를 봄</summary>
        void FrontView()
        {
            if (Viewport.Camera is ProjectionCamera cam)
            {
                double a = FrontPitch * Math.PI / 180;
                cam.LookDirection = new Vector3D(0, Math.Cos(a), -Math.Sin(a));
                cam.UpDirection = new Vector3D(0, 0, 1);
            }
            ZoomAll(0);
        }

        /// <summary>전체 보기: 지금 보는 방향 그대로 전체가 들어오게</summary>
        void ZoomAll(double animMs = 300)
        {
            var b = _model?.Bounds ?? Bounds2.Empty;
            if (!b.Valid) { Viewport.ZoomExtents(); return; }
            double top = _model.Floors.Count > 0 ? _model.Floors.Max(f => f.Elevation) + _rules.StoryHeight : 5;
            var rect = new Rect3D(b.MinX, b.MinY, 0, b.Width, b.Height, top);
            Viewport.ZoomExtents(rect, animMs);
            Viewport.Camera.NearPlaneDistance = 0.1;
            Viewport.Camera.FarPlaneDistance = Math.Max(5000, Math.Max(b.Width, b.Height) * 20);
        }

        void ZoomAll_Click(object sender, RoutedEventArgs e) => ZoomAll();

        // ------------------------------------------------------------
        // 탭: 표시 / 출력 (Layout JSON). 트리는 같이 쓰고, 출력 탭에서는 종류·모델 칸과 출력 설정이 보임
        // ------------------------------------------------------------
        bool IsOutputTab => OutputTab?.IsChecked == true;

        void Tab_Changed(object sender, RoutedEventArgs e) => UpdateTabUi();

        void UpdateTabUi()
        {
            if (ExportPane == null || ViewFooter == null || TreeHelp == null) return; // 화면 준비 전
            bool output = IsOutputTab;
            if (!output && ExportPane.ModelsShown) { ExportPane.ModelsShown = false; ModelHeader.Visibility = Visibility.Collapsed; } // 표시 탭으로 바꾸면 모델 칸 닫음
            LeftColumn.Width = new GridLength(output && ExportPane.ModelsShown ? 576 : 400); // 출력 탭도 표시 탭과 같은 폭. 모델 칸을 열었을 때만 넓힘
            ViewFooter.Visibility = output ? Visibility.Collapsed : Visibility.Visible;
            ExportPane.Visibility = output ? Visibility.Visible : Visibility.Collapsed;
            ColumnHeader.Visibility = output ? Visibility.Visible : Visibility.Collapsed;
            TreeHelp.Text = output
                ? "보이는 요소 중 취소선이 없는 것을 출력합니다. 체크 = 보이기·숨기기 (출력에도 반영) / 오른쪽 클릭: 출력에서 제외·다시 포함 (표시는 그대로). 모델 칸은 오른쪽 클릭 → 모델 지정… 으로 열기 (비워 두면 위 줄의 지정 → 종류의 기본 모델. 표시 탭으로 바꾸면 닫힘)"
                : "▶ 를 펼치면 출처 (레이어·블록·형상·문자) 와 크기별로 묶어 보이기·숨기기. 이름 클릭: 3D 에서 하늘색 표시 (다시 클릭·Esc: 해제) / 오른쪽 클릭: 이것만 표시·출력에서 제외. 취소선 = 출력에서 제외";
            if (_model != null) ExportPane.ShowColumns(output);
            if (output) ExportPane.UpdateSummary();
        }

        /// <summary>모델 칸 보이기·숨기기 (기본 숨김. 저장하지 않음)</summary>
        void ShowModels(bool on)
        {
            ModelHeader.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            ExportPane.ModelsShown = on;
            UpdateTabUi();
        }

        /// <summary>출력 탭으로 바꾸고 이 줄의 모델 칸으로 이동</summary>
        void GoToModel(ElementNode node)
        {
            OutputTab.IsChecked = true;
            ShowModels(true);
            RevealNode(node);
            Dispatcher.BeginInvoke(new Action(() => { if (node.ModelBox?.IsEnabled == true) node.ModelBox.Focus(); }), DispatcherPriority.Loaded);
        }

        /// <summary>메뉴에 출력 관련 항목 (출력에서 제외·다시 포함, 모델 지정)</summary>
        void AddOutputItems(ContextMenu menu, ElementNode node, string suffix)
        {
            if (!node.Exportable) return;
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            if (ExportPane.IsExcludedHere(node)) menu.Items.Add(Item("출력에 다시 포함" + suffix, () => ExportPane.SetExcluded(node, false)));
            else if (ExportPane.IsExcluded(node)) menu.Items.Add(new MenuItem { Header = new TextBlock { Text = "출력에서 제외됨 (위 줄에서 제외)" + suffix }, IsEnabled = false });
            else menu.Items.Add(Item("출력에서 제외 (표시는 그대로)" + suffix, () => ExportPane.SetExcluded(node, true)));
            menu.Items.Add(Item("모델 지정…" + suffix, () => GoToModel(node)));
        }

        // 사용설명서 (사용 방법·사용 조건·제3자 고지·버전)
        void Manual_Click(object sender, RoutedEventArgs e) => new ManualWindow { Owner = this }.ShowDialog();

        // ---- IExportHost (출력 탭이 쓰는 것) ----
        public SceneModel Model => _model;
        public FlatDrawing Drawing => _builder?.Drawing;
        public RuleSet Rules => _rules;
        public string DrawingPath => _path;
        public IReadOnlyList<ElementNode> Nodes => _treeNodes;
        public ICollection<int> HiddenFloors => _hiddenFloors;
        public ICollection<string> HiddenCats => _hiddenCats;
        public ICollection<SceneObject> HiddenObjs => _hiddenObjs;
        public void ExclusionChanged() => RefreshTree();

        public string LeafPath(SceneObject o) => _leafPath.TryGetValue(o, out var p) ? p : null;

        /// <summary>처음 메시용: 카테고리 종류에 맞춘 면 그림 (MACHINE·WORKER·BOX). 규칙 파일 lookTextures = false 면 모두 단색</summary>
        string LookOf(Category c) => _rules != null && _rules.LookTextures ? SurfaceLook.ForType(ExportPane.TypeOf(c, _rules), c.Look) : null;

        /// <summary>물체의 면 그림: 트리 줄별 종류 + 지정 모델 (작업자 모델 → 작업자 그림 등)</summary>
        string LookOf(SceneObject o) => _rules != null && _rules.LookTextures ? ExportPane.LookOf(o, LeafPath(o)) : null;

        // 작업자 → 바라볼 방향 (1 m 안의 MACHINE 쪽. 출력과 같은 WorkerFacing)
        Dictionary<SceneObject, double> _facing = new Dictionary<SceneObject, double>();

        /// <summary>작업자 방향을 다시 계산하고, 방향이 바뀐 작업자의 카테고리를 cats 에 넣음</summary>
        void UpdateFacing(HashSet<string> cats)
        {
            var objs = _model.Objects.Where(o => o.Cat != null && o.Kind != ObjKind.Label).ToList();
            var types = objs.ToDictionary(o => o, o => ExportPane.TypeOf(o, LeafPath(o)));
            var nf = WorkerFacing.Compute(objs.Where(o => types[o] == LayoutType.Worker), objs.Where(o => types[o] == LayoutType.Machine));
            foreach (var o in nf.Keys.Concat(_facing.Keys).Distinct())
            {
                bool a = _facing.TryGetValue(o, out double x), b = nf.TryGetValue(o, out double y);
                if (a != b || (a && Math.Abs(x - y) > 1e-9)) cats.Add(o.Cat.Id);
            }
            _facing = nf;
        }

        /// <summary>출력 종류·모델이 바뀜 → 면 그림·작업자 방향이 달라진 물체가 든 카테고리의 메시만 (층, 그림) 별로 다시 나눠 만듦</summary>
        public void TypesChanged()
        {
            if (_model == null) return;
            ExportPane.RefreshAssign();
            var cats = new HashSet<string>();
            UpdateFacing(cats);
            foreach (var o in _model.Objects)
            {
                if (o.Cat == null || o.Cat.Id == "Label") continue;
                string look = LookOf(o);
                _objLook.TryGetValue(o, out var cur);
                if (look == cur) continue;
                _objLook[o] = look;
                cats.Add(o.Cat.Id);
            }
            if (cats.Count == 0) return;
            foreach (var key in _partData.Keys.Where(k => cats.Contains(k.cat)).ToList())
            {
                var old = _partData[key];
                if (old.Mesh != null) _pick.Remove(old.Mesh);
                _partData.Remove(key);
                _parts.Remove(key);
            }
            foreach (var g in _model.Objects.Where(o => o.Cat != null && cats.Contains(o.Cat.Id))
                                            .GroupBy(o => (o.Floor, o.Cat.Id, _objLook.TryGetValue(o, out var l) ? l : null)))
                AddPart(g.Key, WpfSceneBuilder.BuildPart(g.First().Cat, g.ToList(), _hiddenObjs, g.Key.Item3, _facing));
            ApplyVisibility();
        }

        // ------------------------------------------------------------
        // 요소 트리 (카테고리 → 출처 → 크기) 와 물체 하나씩 숨기기
        // ------------------------------------------------------------

        // 카테고리 Id → 그 카테고리의 모든 물체
        readonly Dictionary<string, List<SceneObject>> _catObjs = new Dictionary<string, List<SceneObject>>();
        // 물체 → 그 물체가 든 가장 깊은 트리 줄의 경로 (모델 지정용)
        readonly Dictionary<SceneObject, string> _leafPath = new Dictionary<SceneObject, string>();

        void BuildCategoryTree()
        {
            CategoryTree.Items.Clear();
            _treeNodes.Clear();
            _catObjs.Clear();
            _leafPath.Clear();
            foreach (var g in _model.Objects.Where(o => o.Cat != null).GroupBy(o => o.Cat.Id)) _catObjs[g.Key] = g.ToList();
            foreach (var c in _rules.Categories)
            {
                if (!_catObjs.TryGetValue(c.Id, out var objs)) continue;
                var node = new ElementNode { Cat = c, IsCategory = true, Path = c.Id, Label = c.Name, Objs = objs };
                var item = MakeTreeItem(node);
                foreach (var g in ObjectGrouper.Group(objs)) AddGroupItem(item, node, g);
                CategoryTree.Items.Add(item);
            }
            RefreshTree();
        }

        void AddGroupItem(TreeViewItem parentItem, ElementNode parent, ObjGroup g)
        {
            var node = new ElementNode
            {
                Cat = parent.Cat, Parent = parent, Depth = parent.Depth + 1, Label = g.Label, Objs = g.Objs,
                Path = parent.Path + LayoutExportSettings.PathSep + g.Label,
            };
            var item = MakeTreeItem(node);
            foreach (var ch in g.Children) AddGroupItem(item, node, ch);
            parentItem.Items.Add(item);
        }

        TreeViewItem MakeTreeItem(ElementNode node)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            // 색 견본 (카테고리만. 묶음 줄은 같은 폭의 빈칸 → 출력 탭의 열이 맞음)
            row.Children.Add(new Rectangle
            {
                Width = 12, Height = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                Fill = node.IsCategory ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(node.Cat.Color)) : Brushes.Transparent,
            });
            // 체크 = 보이기·숨기기, 이름 클릭 = 줄 고르기 (3D 에서 하늘색 표시)
            node.Check = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
            node.Check.Click += (s, e) => ToggleNode(node.Cat, node.IsCategory, node.Objs);
            row.Children.Add(node.Check);
            node.Text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            row.Children.Add(node.Text);
            row.Background = Brushes.Transparent; // 글자 사이를 눌러도 줄이 골라지게
            node.Row = row;
            _treeNodes.Add(node);
            foreach (var o in node.Objs) _leafPath[o] = node.Path; // 자식 줄이 나중에 덮어씀 → 가장 깊은 줄

            var menu = new ContextMenu();
            // 열 때마다 만듦 (출력 제외 상태에 따라 항목이 바뀜)
            menu.Opened += (s, e) =>
            {
                menu.Items.Clear();
                menu.Items.Add(Item(node.IsCategory ? "이 요소만 표시" : "이 묶음만 표시", () => ShowOnly(node.Objs)));
                menu.Items.Add(Item("모두 표시", ShowAll));
                AddOutputItems(menu, node, "");
                ShowSelection(node.Objs.Where(IsShown)); // 메뉴가 열려 있는 동안 이 줄의 물체를 하늘색으로
            };
            menu.Closed += (s, e) => ShowSelection(null);
            menu.Items.Add(new MenuItem()); // 비어 있으면 열리지 않으므로 자리만
            var item = new TreeViewItem { Header = row, ContextMenu = menu, Padding = new Thickness(0, 1, 0, 1), Tag = node };
            node.Item = item;
            // 이미 고른 줄을 다시 누르면 고르기 해제 (체크 칸은 CheckBox 가 처리하므로 여기 안 옴)
            row.MouseLeftButtonDown += (s, e) => { if (item.IsSelected && !(e.OriginalSource is DependencyObject d && IsInCombo(d))) { item.IsSelected = false; e.Handled = true; } };
            return item;
        }

        /// <summary>출력 탭의 콤보 안을 누른 것인지 (줄 고르기 해제에서 뺌)</summary>
        static bool IsInCombo(DependencyObject d)
        {
            for (; d != null; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is ComboBox) return true;
            return false;
        }

        /// <summary>켜짐 true / 꺼짐 false / 일부만 보임 null</summary>
        public bool? NodeState(Category cat, List<SceneObject> objs)
        {
            if (_hiddenCats.Contains(cat.Id)) return false;
            int hid = _hiddenObjs.Count == 0 ? 0 : objs.Count(_hiddenObjs.Contains);
            return hid == 0 ? true : hid == objs.Count ? false : (bool?)null;
        }

        /// <summary>트리 체크를 누름: 켜짐 → 끔, 꺼짐·일부 → 모두 켬 (내보내기 창 트리에서도 호출)</summary>
        public void ToggleNode(Category cat, bool isCategory, List<SceneObject> objs)
        {
            bool on = NodeState(cat, objs) != true;
            string id = cat.Id;
            Change(() =>
            {
                if (isCategory)
                {
                    if (!on) _hiddenCats.Add(id);
                    else if (!_hiddenCats.Remove(id)) _hiddenObjs.ExceptWith(objs); // 일부만 보이던 요소 → 모두 보이게
                }
                else if (!on) _hiddenObjs.UnionWith(objs);
                else
                {
                    // 꺼져 있던 요소의 묶음을 켜면 그 묶음만 보이게
                    if (_hiddenCats.Remove(id))
                    {
                        var keep = new HashSet<SceneObject>(objs);
                        _hiddenObjs.UnionWith(_catObjs[id].Where(o => !keep.Contains(o)));
                    }
                    _hiddenObjs.ExceptWith(objs);
                }
            });
        }

        static readonly Brush ExcludedBrush = MakeFrozen(Color.FromRgb(0x9E, 0x9E, 0x9E));
        static Brush MakeFrozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        /// <summary>트리 체크 상태와 개수 (보이는 수/전체), 출력 제외 (회색 취소선) 갱신</summary>
        void RefreshTree()
        {
            foreach (var n in _treeNodes)
            {
                var st = NodeState(n.Cat, n.Objs);
                n.Check.IsChecked = st;
                int hid = _hiddenObjs.Count == 0 ? 0 : n.Objs.Count(_hiddenObjs.Contains);
                n.Text.Text = hid > 0 && st != false ? $"{n.Label} ({n.Objs.Count - hid}/{n.Objs.Count})" : $"{n.Label} ({n.Objs.Count})";
                bool ex = n.Exportable && ExportPane.IsExcluded(n);
                n.Text.TextDecorations = ex ? TextDecorations.Strikethrough : null;
                n.Text.Foreground = ex ? ExcludedBrush : Brushes.Black;
                n.Text.ToolTip = ex ? $"{n.Label}\n출력에서 제외 (오른쪽 클릭으로 다시 포함)" : n.Label;
            }
            ExportPane.UpdateSummary();
        }

        void UpdateHiddenInfo()
        {
            HiddenBar.Visibility = _hiddenObjs.Count > 0 || _undo.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            // 겹친 요소 숨기기로 숨긴 것은 따로 셈
            int absorbed = HideContainedCheck.IsChecked == true ? _absorbed.Count(o => _hiddenObjs.Contains(o)) : 0;
            int own = _hiddenObjs.Count - absorbed;
            var parts = new List<string>();
            if (own > 0) parts.Add($"하나씩 숨긴 물체 {own:N0}개");
            if (absorbed > 0) parts.Add($"겹쳐서 숨긴 물체 {absorbed:N0}개");
            HiddenText.Text = parts.Count > 0 ? string.Join(" · ", parts) + " (출력에서도 제외)" : "";
        }

        // ------------------------------------------------------------
        // 겹친 요소 숨기기: 같은 층·같은 요소의 더 큰 물체에 기준 % 이상 들어간 물체를 숨김 (큰 요소에 흡수)
        //  숨김은 하나씩 숨긴 물체와 같은 목록에 넣으므로 출력·트리 개수·되돌리기에 그대로 반영됨
        // ------------------------------------------------------------
        Dictionary<SceneObject, double> _contain = new Dictionary<SceneObject, double>(); // 물체 → 큰 물체에 들어간 비율 (0.5 이상만)
        HashSet<SceneObject> _absorbed = new HashSet<SceneObject>();                        // 지금 기준으로 숨길 물체
        double _containRatio = 0.7;
        bool _containSync; // 화면 값을 코드에서 바꾸는 중 (이벤트 무시)

        HashSet<SceneObject> AbsorbedAt(double ratio) =>
            new HashSet<SceneObject>(_contain.Where(kv => kv.Value >= ratio - 1e-9).Select(kv => kv.Key));

        /// <summary>새 장면: 비율을 계산하고 저장된 설정대로 체크·숨김</summary>
        void InitContainment()
        {
            _contain = Containment.Ratios(_model, 0.5);
            var s = ExportPane.Settings;
            _containRatio = s.ContainRatio;
            _absorbed = AbsorbedAt(_containRatio);
            ShowContainUi(s.HideContained);
            if (!s.HideContained || _absorbed.Count == 0) { UpdateHiddenInfo(); return; }
            var before = new HashSet<SceneObject>(_hiddenObjs);
            _hiddenObjs.UnionWith(_absorbed);
            ApplyChange(before, new HashSet<string>(_hiddenCats)); // 처음 상태이므로 되돌리기에는 넣지 않음
        }

        void ShowContainUi(bool on)
        {
            _containSync = true;
            HideContainedCheck.IsChecked = on;
            ContainRatioBox.Text = Math.Round(_containRatio * 100).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _containSync = false;
        }

        void HideContained_Click(object sender, RoutedEventArgs e)
        {
            if (_containSync || _model == null) return;
            bool on = HideContainedCheck.IsChecked == true;
            Change(() => { if (on) _hiddenObjs.UnionWith(_absorbed); else _hiddenObjs.ExceptWith(_absorbed); });
            ExportPane.SaveContain(on, _containRatio);
            SetStatus(on ? $"겹친 요소 숨기기: {_absorbed.Count:N0}개 숨김 (Ctrl+Z 로 되돌리기)" : "겹친 요소 숨기기 해제");
        }

        void ContainRatio_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) ApplyContainRatio(); }
        void ContainRatio_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyContainRatio();

        /// <summary>기준 % 변경: 켜져 있으면 숨길 물체를 다시 정함</summary>
        void ApplyContainRatio()
        {
            if (_containSync || _model == null) return;
            if (!double.TryParse(ContainRatioBox.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pct) || pct < 50 || pct > 100)
            {
                SetStatus("겹친 요소 숨기기의 기준은 50~100 (%) 사이 숫자로 입력하세요");
                ShowContainUi(HideContainedCheck.IsChecked == true);
                return;
            }
            double ratio = Math.Round(pct) / 100;
            if (Math.Abs(ratio - _containRatio) < 1e-9) { ShowContainUi(HideContainedCheck.IsChecked == true); return; }
            var old = _absorbed;
            _containRatio = ratio;
            _absorbed = AbsorbedAt(ratio);
            if (HideContainedCheck.IsChecked == true)
                Change(() => { _hiddenObjs.ExceptWith(old); _hiddenObjs.UnionWith(_absorbed); });
            ShowContainUi(HideContainedCheck.IsChecked == true);
            ExportPane.SaveContain(HideContainedCheck.IsChecked == true, _containRatio);
        }

        /// <summary>되돌리기 후: 숨김 목록에 흡수 대상이 모두 들어 있으면 체크, 아니면 해제</summary>
        void SyncContainCheck()
        {
            if (_absorbed.Count == 0) return;
            bool on = _absorbed.All(o => _hiddenObjs.Contains(o));
            if (on == (HideContainedCheck.IsChecked == true)) return;
            ShowContainUi(on);
            ExportPane.SaveContain(on, _containRatio);
            UpdateHiddenInfo();
        }

        /// <summary>출력 설정을 기본값으로 되돌림 → 겹친 요소 숨기기도 설정대로</summary>
        public void ContainSettingsChanged()
        {
            if (_model == null) return;
            var s = ExportPane.Settings;
            bool was = HideContainedCheck.IsChecked == true;
            var old = _absorbed;
            _containRatio = s.ContainRatio;
            _absorbed = AbsorbedAt(_containRatio);
            ShowContainUi(s.HideContained);
            if (was || s.HideContained)
                Change(() => { if (was) _hiddenObjs.ExceptWith(old); if (s.HideContained) _hiddenObjs.UnionWith(_absorbed); });
        }

        /// <summary>숨김 상태 바꾸기: 바뀌기 전 상태를 되돌리기용으로 쌓고 표시 갱신</summary>
        void Change(Action act)
        {
            var objs = new HashSet<SceneObject>(_hiddenObjs);
            var cats = new HashSet<string>(_hiddenCats);
            act();
            if (objs.SetEquals(_hiddenObjs) && cats.SetEquals(_hiddenCats)) { RefreshTree(); return; }
            _undo.Add((objs, cats));
            if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
            ApplyChange(objs, cats);
        }

        /// <summary>이전 상태와 비교해 바뀐 (층, 카테고리) 메시만 다시 만들고 화면·트리·출력 요약 갱신</summary>
        void ApplyChange(HashSet<SceneObject> beforeObjs, HashSet<string> beforeCats)
        {
            var changed = new HashSet<SceneObject>(beforeObjs);
            changed.SymmetricExceptWith(_hiddenObjs);
            foreach (var key in changed.Where(o => o.Cat != null).Select(o => (o.Floor, o.Cat.Id, _objLook.TryGetValue(o, out var l) ? l : null)).Distinct().ToList())
            {
                if (!_partData.TryGetValue(key, out var old)) continue;
                var np = WpfSceneBuilder.BuildPart(old.Cat, old.All, _hiddenObjs, key.Item3, _facing);
                if (old.Mesh != null) _pick.Remove(old.Mesh);
                if (np.Mesh != null) _pick[np.Mesh] = np;
                _partData[key] = np;
                _parts[key].Content = np.Model;
            }
            if (changed.Any(o => o.Kind == ObjKind.Label))
            {
                _labels.Clear();
                foreach (var kv in WpfSceneBuilder.BuildLabels(_model, _hiddenObjs)) _labels[kv.Key] = kv.Value;
            }
            ApplyVisibility();
            RefreshTree();
            UpdateHiddenInfo();
        }

        void Undo()
        {
            if (_undo.Count == 0) return;
            var (objs, cats) = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            var beforeObjs = new HashSet<SceneObject>(_hiddenObjs);
            var beforeCats = new HashSet<string>(_hiddenCats);
            _hiddenObjs.Clear(); _hiddenObjs.UnionWith(objs);
            _hiddenCats.Clear(); _hiddenCats.UnionWith(cats);
            ApplyChange(beforeObjs, beforeCats);
            SyncContainCheck();
        }

        /// <summary>하나씩 숨긴 것을 모두 보이고, 요소도 처음 상태로 (문자 등 기본 숨김 요소는 그대로)</summary>
        void ShowAll() => Change(() =>
        {
            _hiddenObjs.Clear();
            if (HideContainedCheck.IsChecked == true) _hiddenObjs.UnionWith(_absorbed); // 겹친 요소 숨기기는 체크로 끔
            foreach (var c in _rules.Categories) if (c.Visible) _hiddenCats.Remove(c.Id);
        });

        /// <summary>주어진 물체만 보이게 (다른 요소는 끄고, 같은 요소 안의 나머지는 숨김)</summary>
        void ShowOnly(IEnumerable<SceneObject> objs)
        {
            var keep = new HashSet<SceneObject>(objs);
            var cats = new HashSet<string>(keep.Where(o => o.Cat != null).Select(o => o.Cat.Id));
            Change(() =>
            {
                foreach (var id in _catObjs.Keys)
                {
                    if (!cats.Contains(id)) { _hiddenCats.Add(id); continue; }
                    _hiddenCats.Remove(id);
                    foreach (var o in _catObjs[id]) if (keep.Contains(o)) _hiddenObjs.Remove(o); else _hiddenObjs.Add(o);
                }
            });
        }

        void ShowAll_Click(object sender, RoutedEventArgs e) => ShowAll();
        void Undo_Click(object sender, RoutedEventArgs e) => Undo();

        void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Esc: 점 맞춤 끝
            if (e.Key == Key.Escape && _pickRegion != null) { EndPick(); e.Handled = true; return; }
            // Esc: 트리에서 고른 줄 해제
            if (e.Key == Key.Escape && _treeSel != null && !(e.OriginalSource is TextBox) && CategoryTree.SelectedItem is TreeViewItem sel)
            {
                sel.IsSelected = false;
                e.Handled = true;
                return;
            }
            // Ctrl+Z: 숨기기 되돌리기 (입력 칸에서는 원래 동작)
            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && ViewPanel.Visibility == Visibility.Visible && !(e.OriginalSource is TextBox))
            {
                Undo();
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------
        // 3D 화면에서 고르기 (Ctrl+클릭 / Shift+드래그). 메뉴가 열려 있는 동안 대상을 하늘색으로 표시
        // ------------------------------------------------------------

        /// <summary>
        /// 화면 위치의 가장 가까운 물체. 반투명한 바닥 면 (구역 등) 만 건너뜀 (그 아래 물체를 고르도록).
        /// 반투명한 상자 (창·문·크레인 등) 는 뒤에 불투명한 바닥이 있어도 고름. 없으면 null
        /// </summary>
        SceneObject PickAt(Point p)
        {
            var vp3 = Viewport.Viewport;
            var q = Viewport.TranslatePoint(p, vp3);
            var hits = new List<(double d, SceneObject o)>();
            VisualTreeHelper.HitTest(vp3, null, r =>
            {
                if (r is RayMeshGeometry3DHitTestResult h && _pick.TryGetValue(h.MeshHit, out var part) && part.Find(h.VertexIndex1) is SceneObject o)
                    hits.Add((h.DistanceToRayOrigin, o));
                return HitTestResultBehavior.Continue;
            }, new PointHitTestParameters(q));
            if (hits.Count == 0) return null;
            hits.Sort((a, b) => a.d.CompareTo(b.d));
            foreach (var h in hits) if (!(h.o.Kind == ObjKind.Flat && h.o.Cat.Alpha < 0.99)) return h.o;
            return hits[0].o;
        }

        void OnViewMenuClick(Point p)
        {
            if (_model == null) return;
            var o = PickAt(p);
            // 물체가 없는 곳 → 아무것도 고르지 않은 상태로 (트리에서 고른 줄도 해제)
            if (o == null)
            {
                if (CategoryTree.SelectedItem is TreeViewItem sel) sel.IsSelected = false;
                ShowSelection(null);
                return;
            }
            var menu = new ContextMenu { PlacementTarget = Viewport, Placement = PlacementMode.MousePoint };
            {
                var same = _catObjs[o.Cat.Id].Where(x => ObjectGrouper.Same(o, x)).ToList();
                var src = _catObjs[o.Cat.Id].Where(x => x.Source == o.Source).ToList();
                int Vis(List<SceneObject> l) => l.Count(x => !_hiddenObjs.Contains(x));
                string size = ObjectGrouper.SizeKey(o);
                menu.Items.Add(new MenuItem { Header = new TextBlock { Text = $"{o.Cat.Name} · {o.Source ?? "기타"}" + (size != null ? " · " + size : ""), FontWeight = FontWeights.Bold }, IsEnabled = false });
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("이것 숨기기", () => Change(() => _hiddenObjs.Add(o))));
                if (same.Count > 1) menu.Items.Add(Item($"같은 것 모두 숨기기 ({Vis(same):N0}개)", () => Change(() => _hiddenObjs.UnionWith(same))));
                if (src.Count > same.Count) menu.Items.Add(Item($"같은 출처 모두 숨기기 ({Vis(src):N0}개)", () => Change(() => _hiddenObjs.UnionWith(src))));
                menu.Items.Add(Item($"이 요소 ({o.Cat.Name}) 숨기기", () => Change(() => _hiddenCats.Add(o.Cat.Id))));
                menu.Items.Add(Item(same.Count > 1 ? $"같은 것만 표시 ({same.Count:N0}개)" : "이것만 표시", () => ShowOnly(same)));
                if (_leafPath.TryGetValue(o, out var path))
                {
                    menu.Items.Add(new Separator());
                    string shown = path.Contains(LayoutExportSettings.PathSep) ? path.Substring(path.IndexOf(LayoutExportSettings.PathSep, StringComparison.Ordinal) + LayoutExportSettings.PathSep.Length) : o.Cat.Name;
                    var leaf = _treeNodes.FirstOrDefault(n => n.Path == path);
                    if (leaf != null) AddOutputItems(menu, leaf, $" (묶음: {shown})");
                }
            }
            AddUndoItems(menu);
            ShowSelection(new[] { o });
            RevealInTree(o); // 트리에서도 그 물체의 줄을 골라 둠
            menu.Closed += (s, e) => ShowSelection(null);
            menu.IsOpen = true;
        }

        /// <summary>물체가 든 가장 깊은 줄을 펼쳐 보이고 골라 둠 (3D 에서 Ctrl+클릭 → 트리)</summary>
        void RevealInTree(SceneObject o)
        {
            if (!_leafPath.TryGetValue(o, out var path)) return;
            RevealNode(_treeNodes.FirstOrDefault(n => n.Path == path));
        }

        /// <summary>줄을 펼쳐 보이고 골라 둠</summary>
        void RevealNode(ElementNode node)
        {
            if (node?.Item == null) return;
            for (var p = node.Item.Parent as TreeViewItem; p != null; p = p.Parent as TreeViewItem) p.IsExpanded = true;
            node.Item.IsSelected = true;
            // 펼친 뒤 배치가 끝나야 위치를 알 수 있음
            Dispatcher.BeginInvoke(new Action(() => node.Item.BringIntoView()), DispatcherPriority.Loaded);
        }

        /// <summary>메뉴 대상 물체를 하늘색으로 표시. null = 메뉴 닫힘 (트리에서 고른 줄의 표시로 돌아감)</summary>
        void ShowSelection(IEnumerable<SceneObject> objs)
        {
            _menuSel = objs?.ToList();
            UpdateSelection();
        }

        /// <summary>선택 표시를 다시 만들어 화면에 반영</summary>
        void UpdateSelection()
        {
            if (_selModel == null && _menuSel == null && _treeSel == null) return;
            ApplyVisibility(); // 안에서 BuildSelModel
        }

        /// <summary>선택 표시 모델: 메뉴가 열려 있으면 메뉴 대상, 아니면 트리에서 고른 줄의 보이는 물체</summary>
        void BuildSelModel()
        {
            var list = _menuSel ?? _treeSel?.Objs.Where(IsShown).ToList();
            _selModel = list == null || list.Count == 0 ? null : WpfSceneBuilder.BuildHighlight(list, SelectionMaterial);
        }

        /// <summary>지금 화면에 보이는 물체인지 (층·요소·하나씩 숨김)</summary>
        bool IsShown(SceneObject o) =>
            !_hiddenObjs.Contains(o) && !_hiddenFloors.Contains(o.Floor) && (o.Cat == null || !_hiddenCats.Contains(o.Cat.Id));

        void OnBoxSelected(Rect r)
        {
            if (_model == null) return;
            var vp3 = Viewport.Viewport;
            var rect = new Rect(Viewport.TranslatePoint(r.TopLeft, vp3), Viewport.TranslatePoint(r.BottomRight, vp3));
            var m = Viewport3DHelper.GetTotalTransform(vp3); // 장면 좌표 → 화면 좌표
            var sel = new List<SceneObject>();
            foreach (var kv in _partData)
            {
                if (_hiddenFloors.Contains(kv.Key.floor) || _hiddenCats.Contains(kv.Key.cat)) continue;
                foreach (var o in kv.Value.Objs) if (InsideScreenRect(o, m, rect)) sel.Add(o);
            }
            var menu = new ContextMenu { PlacementTarget = Viewport, Placement = PlacementMode.MousePoint };
            if (sel.Count == 0)
                menu.Items.Add(new MenuItem { Header = new TextBlock { Text = "범위 안에 완전히 들어간 물체가 없습니다" }, IsEnabled = false });
            else
            {
                string summary = string.Join(" · ", sel.GroupBy(o => o.Cat.Name).OrderByDescending(g => g.Count()).Take(4).Select(g => $"{g.Key} {g.Count():N0}"));
                menu.Items.Add(new MenuItem { Header = new TextBlock { Text = $"선택 {sel.Count:N0}개: {summary}", FontWeight = FontWeights.Bold }, IsEnabled = false });
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("선택한 것 숨기기", () => Change(() => _hiddenObjs.UnionWith(sel))));
                menu.Items.Add(Item("선택한 것만 표시", () => ShowOnly(sel)));
            }
            AddUndoItems(menu);
            if (sel.Count > 0) ShowSelection(sel);
            menu.Closed += (s, e) => ShowSelection(null);
            menu.IsOpen = true;
        }

        /// <summary>물체의 바닥·윗면 꼭짓점이 모두 화면 사각형 안에 있는지</summary>
        static bool InsideScreenRect(SceneObject o, Matrix3D m, Rect r)
        {
            IList<Vec2> pts = o.Kind == ObjKind.Prism || o.Kind == ObjKind.Flat ? o.Poly : o.Rect.Corners();
            if (pts == null || pts.Count == 0) return false;
            foreach (double z in new[] { o.ViewBase, o.ViewBase + o.Height })
                foreach (var p in pts)
                {
                    var s = m.Transform(new Point3D(p.X, p.Y, z));
                    if (double.IsNaN(s.X) || !r.Contains(new Point(s.X, s.Y))) return false;
                }
            return true;
        }

        void AddUndoItems(ContextMenu menu)
        {
            if (_undo.Count == 0 && _hiddenObjs.Count == 0) return;
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            if (_undo.Count > 0) menu.Items.Add(Item("되돌리기 (Ctrl+Z)", Undo));
            menu.Items.Add(Item("모두 표시", ShowAll));
        }

        static MenuItem Item(string text, Action act)
        {
            var mi = new MenuItem { Header = new TextBlock { Text = text } };
            mi.Click += (s, e) => act();
            return mi;
        }

        void Reselect_Click(object sender, RoutedEventArgs e)
        {
            ClearScene();
            ShowMode("setup");
        }

        // ------------------------------------------------------------
        // 저장한 체크 상태 (표시 + 출력 제외). 고르면 바로 적용, Ctrl+Z 로 되돌리기
        // ------------------------------------------------------------
        void LoadPresets()
        {
            _presets = CheckPresetStore.Load();
            FillPresetCombo(null);
        }

        void FillPresetCombo(string select)
        {
            _presetFilling = true;
            PresetCombo.Items.Clear();
            foreach (var p in _presets) PresetCombo.Items.Add(p.Name);
            PresetCombo.SelectedItem = select;
            _presetFilling = false;
        }

        void Preset_Selected(object sender, SelectionChangedEventArgs e)
        {
            if (_presetFilling || _model == null || !(PresetCombo.SelectedItem is string name)) return;
            var p = _presets.FirstOrDefault(x => x.Name == name);
            if (p != null) ApplyPreset(p);
        }

        void PresetSave_Click(object sender, RoutedEventArgs e)
        {
            if (_model == null) return;
            var cur = PresetCombo.SelectedItem as string;
            var name = InputDialog.Ask(this, "체크 상태 저장", "이름 (같은 이름이 있으면 덮어씀)", cur ?? $"체크 상태 {_presets.Count + 1}");
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            var p = CapturePreset(name);
            int i = _presets.FindIndex(x => x.Name == name);
            if (i >= 0) _presets[i] = p; else _presets.Add(p);
            try { CheckPresetStore.Save(_presets); }
            catch (Exception ex) { ErrorText.Text = "체크 상태 저장 실패: " + ex.Message; return; }
            FillPresetCombo(name);
            SetStatus($"체크 상태 \"{name}\" 저장");
        }

        void PresetDelete_Click(object sender, RoutedEventArgs e)
        {
            if (!(PresetCombo.SelectedItem is string name)) return;
            if (MessageBox.Show(this, $"체크 상태 \"{name}\" 를 지울까요?", "체크 상태 삭제", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            _presets.RemoveAll(x => x.Name == name);
            try { CheckPresetStore.Save(_presets); } catch (Exception ex) { ErrorText.Text = "체크 상태 저장 실패: " + ex.Message; }
            FillPresetCombo(null);
        }

        /// <summary>지금의 체크 상태</summary>
        CheckPreset CapturePreset(string name)
        {
            var p = new CheckPreset { Name = name, Drawing = System.IO.Path.GetFileName(_path) };
            p.HiddenFloors = _hiddenFloors.OrderBy(x => x).ToList();
            foreach (var id in _catObjs.Keys) p.Cats[id] = !_hiddenCats.Contains(id);
            // 통째로 숨긴 묶음 (위 줄이 통째로 숨겨져 있으면 위 줄만). 트리 줄은 위 줄 → 아래 줄 순서
            var covered = new HashSet<SceneObject>();
            foreach (var n in _treeNodes.Where(n => !n.IsCategory))
            {
                if (n.Objs.Count == 0 || n.Objs.All(covered.Contains) || !n.Objs.All(_hiddenObjs.Contains)) continue;
                p.HiddenPaths.Add(n.Path);
                covered.UnionWith(n.Objs);
            }
            // 나머지 하나씩 숨긴 물체: 가장 깊은 줄 경로 + 그 줄 안의 순번 (같은 도면에서만 적용)
            var index = new Dictionary<string, Dictionary<SceneObject, int>>();
            foreach (var o in _hiddenObjs)
            {
                if (covered.Contains(o) || !_leafPath.TryGetValue(o, out var lp)) continue;
                if (!index.TryGetValue(lp, out var map))
                {
                    var leaf = _treeNodes.FirstOrDefault(n => n.Path == lp);
                    if (leaf == null) continue;
                    index[lp] = map = leaf.Objs.Select((x, i) => (x, i)).ToDictionary(t => t.x, t => t.i);
                }
                if (map.TryGetValue(o, out int k)) p.Objs.Add(new PresetObj { Path = lp, Index = k });
            }
            var (en, nodes) = ExportPane.GetExclusions(_catObjs.Keys);
            p.Output = en;
            p.ExcludedPaths = nodes;
            return p;
        }

        /// <summary>저장한 체크 상태 적용 (이 도면에 없는 층·요소·묶음은 건너뜀)</summary>
        void ApplyPreset(CheckPreset p)
        {
            var byPath = new Dictionary<string, ElementNode>();
            foreach (var n in _treeNodes) byPath[n.Path] = n;
            bool sameDrawing = p.Drawing == System.IO.Path.GetFileName(_path);
            foreach (var kv in _floorToggle) kv.Value.IsChecked = !p.HiddenFloors.Contains(kv.Key);
            int missing = 0;
            Change(() =>
            {
                _hiddenObjs.Clear();
                foreach (var id in _catObjs.Keys)
                {
                    bool vis = p.Cats.TryGetValue(id, out var v) ? v : (_rules.Find(id)?.Visible ?? true);
                    if (vis) _hiddenCats.Remove(id); else _hiddenCats.Add(id);
                }
                foreach (var path in p.HiddenPaths)
                    if (byPath.TryGetValue(path, out var n)) _hiddenObjs.UnionWith(n.Objs); else missing++;
                if (sameDrawing)
                    foreach (var po in p.Objs)
                        if (byPath.TryGetValue(po.Path ?? "", out var n) && po.Index >= 0 && po.Index < n.Objs.Count) _hiddenObjs.Add(n.Objs[po.Index]);
                if (HideContainedCheck.IsChecked == true) _hiddenObjs.UnionWith(_absorbed); // 겹친 요소 숨기기는 그대로
            });
            ExportPane.SetExclusions(p.Output, p.ExcludedPaths);
            var note = new List<string>();
            if (missing > 0) note.Add($"이 도면에 없는 묶음 {missing}개는 건너뜀");
            if (!sameDrawing && p.Objs.Count > 0) note.Add($"하나씩 숨긴 물체 {p.Objs.Count}개는 다른 도면 ({p.Drawing}) 것이라 적용 안 함");
            SetStatus($"체크 상태 \"{p.Name}\" 적용" + (note.Count > 0 ? " (" + string.Join(", ", note) + ")" : ""));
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
