using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DxfScene.Core;
using DxfScene.Core.Export;
using Microsoft.Win32;

namespace DxfViewer.Wpf
{
    /// <summary>메인 화면의 표시 상태 (내보내기 창의 요소 트리 체크와 연동)</summary>
    public interface IVisibilityHost
    {
        /// <summary>켜짐 true / 꺼짐 false / 일부만 보임 null</summary>
        bool? NodeState(Category cat, List<SceneObject> objs);
        /// <summary>트리 한 줄의 체크를 누름 (메인 화면 트리와 같은 동작)</summary>
        void ToggleNode(Category cat, bool isCategory, List<SceneObject> objs);
        /// <summary>물체 강조 (null = 해제)</summary>
        void HighlightObjects(List<SceneObject> objs);
    }

    /// <summary>
    /// Layout JSON 내보내기 대화상자: 층/요소 선택 + 종류·모델 지정 + 출력 설정 → 파일 저장
    /// 요소 목록은 메인 화면과 같은 트리 (요소 → 출처 → 크기) 이고 체크도 메인 화면과 같음
    /// </summary>
    public partial class LayoutExportDialog : Window
    {
        /// <summary>요소 트리 한 줄</summary>
        sealed class ExportNode
        {
            public Category Cat;
            public bool IsCategory;
            public string Path;        // 모델 지정 키: 카테고리Id > 출처 > 크기
            public string Label;
            public int Depth;
            public ExportNode Parent;
            public List<SceneObject> Objs;
            public CheckBox Check;
            public TextBlock Text;
            public ComboBox Model;
            public TreeViewItem Item;
        }
        readonly List<ExportNode> _nodes = new List<ExportNode>();
        const double LabelWidth = 290, Indent = 19; // 들여쓰기만큼 이름 칸을 줄여 오른쪽 콤보 열을 맞춤
        readonly IVisibilityHost _host;

        readonly SceneModel _model;
        readonly RuleSet _rules;
        readonly string _drawingPath;
        readonly ICollection<int> _hiddenFloors;     // 메인 화면에서 숨긴 층
        readonly ICollection<string> _hiddenCats;    // 메인 화면에서 숨긴 카테고리
        readonly ICollection<SceneObject> _hiddenObjs; // 메인 화면에서 하나씩 숨긴 물체 (출력 안 함)
        LayoutExportSettings _settings;

        // 화면 항목
        readonly Dictionary<int, CheckBox> _floorChecks = new Dictionary<int, CheckBox>();
        readonly Dictionary<string, (CheckBox check, ComboBox type)> _catRows = new Dictionary<string, (CheckBox, ComboBox)>();

        readonly Action<int, bool> _onFloor;       // 층 체크 변경 → 메인 화면 표시
        readonly Action<string, bool> _onCategory; // 요소 체크 변경 → 메인 화면 표시
        readonly Action<string> _onHighlight;      // 종류 콤보를 연 카테고리 → 메인 화면에서 점멸 (null = 해제)

        /// <summary>저장 완료 (결과 문구)</summary>
        public event Action<string> Exported;

        /// <param name="hiddenFloors">메인 화면에서 체크 해제된 층 (처음 체크 상태에 반영)</param>
        /// <param name="hiddenCats">메인 화면에서 체크 해제된 카테고리</param>
        /// <param name="onFloor">층 체크 변경 시 호출 (메인 화면 표시 연동)</param>
        /// <param name="onCategory">요소 체크 변경 시 호출</param>
        /// <param name="hiddenObjs">메인 화면에서 하나씩 숨긴 물체 (출력에서 제외)</param>
        /// <param name="host">메인 화면 (요소 트리 체크 연동·물체 강조)</param>
        public LayoutExportDialog(SceneModel model, RuleSet rules, string drawingPath, ICollection<int> hiddenFloors, ICollection<string> hiddenCats,
                                  Action<int, bool> onFloor = null, Action<string, bool> onCategory = null, Action<string> onHighlight = null,
                                  ICollection<SceneObject> hiddenObjs = null, IVisibilityHost host = null)
        {
            _host = host;
            InitializeComponent();
            _onFloor = onFloor; _onCategory = onCategory; _onHighlight = onHighlight;
            _model = model; _rules = rules; _drawingPath = drawingPath;
            _hiddenFloors = hiddenFloors ?? new HashSet<int>();
            _hiddenCats = hiddenCats ?? new HashSet<string>();
            _hiddenObjs = hiddenObjs;
            _settings = ExportSettingsStore.Load(rules);
            BuildFloorList();
            ShowSettings();
        }

        // ------------------------------------------------------------
        // 화면 구성
        // ------------------------------------------------------------
        void BuildFloorList()
        {
            FloorPanel.Children.Clear();
            _floorChecks.Clear();
            foreach (var f in _model.Floors.OrderBy(f => f.Floor))
            {
                var cb = new CheckBox { Content = $"{FloorName(f.Floor)} (영역 #{f.Region.Index})", IsChecked = !_hiddenFloors.Contains(f.Floor), Margin = new Thickness(0, 2, 16, 2) };
                _floorChecks[f.Floor] = cb;
                int fl = f.Floor;
                cb.Checked += (s, e) => _onFloor?.Invoke(fl, true);
                cb.Unchecked += (s, e) => _onFloor?.Invoke(fl, false);
                FloorPanel.Children.Add(cb);
            }
        }

        void ShowSettings()
        {
            var s = _settings;
            FloorHeightBox.Text = Num(s.FloorHeight);
            WallHeightBox.Text = Num(s.WallHeight);
            WallThicknessBox.Text = Num(s.WallThickness);
            FloorColorBox.Text = ColorText(s.FloorColor);
            WallColorBox.Text = ColorText(s.WallColor);
            DoorModelBox.Text = s.DoorModel;
            MachineModelBox.Text = s.MachineModel;
            MachineSizeBox.Text = Num(s.MachineModelSize);
            BoxModelBox.Text = s.BoxModel;
            BoxSizeBox.Text = string.Join(", ", s.BoxModelSize.Select(Num));
            DisplayColorCheck.IsChecked = s.UseDisplayColor;
            OneLineCheck.IsChecked = s.OneLineElements;
            SplitFloorCheck.IsChecked = s.SplitFloor;
            NoFloorTypeCombo.SelectedIndex = s.NoFloorType == 91 ? 1 : 0;
            SplitFloor_Changed(null, null);
            OptimizeWallsCheck.IsChecked = s.OptimizeWalls;
            WallMergeBox.Text = Num(s.WallMergeDistance);
            DisplayColor_Changed(null, null);

            ModelListBox.Text = string.Join(Environment.NewLine, s.Models.Select(m => $"{m.Name}, {Num(m.X)}, {Num(m.Y)}, {Num(m.Z)}"));
            BuildTree();
            Color_TextChanged(null, null);
        }

        // ------------------------------------------------------------
        // 요소 트리 (메인 화면과 같은 묶음) + 종류 + 모델
        // ------------------------------------------------------------
        void BuildTree()
        {
            CategoryTree.Items.Clear();
            _nodes.Clear();
            _catRows.Clear();
            // 장면에 있는 카테고리만 (문자 라벨은 형태가 없어 제외)
            var byCat = _model.Objects.Where(o => o.Cat != null && o.Kind != ObjKind.Label)
                              .GroupBy(o => o.Cat.Id).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var c in _rules.Categories)
            {
                if (!byCat.TryGetValue(c.Id, out var objs)) continue;
                var node = new ExportNode { Cat = c, IsCategory = true, Path = c.Id, Label = c.Name, Objs = objs };
                var item = MakeRow(node);
                foreach (var g in ObjectGrouper.Group(objs)) AddGroup(item, node, g);
                CategoryTree.Items.Add(item);
            }
            RefreshChecks();
            UpdateModelRows();
        }

        void AddGroup(TreeViewItem parentItem, ExportNode parent, ObjGroup g)
        {
            var node = new ExportNode
            {
                Cat = parent.Cat, Parent = parent, Depth = parent.Depth + 1, Label = g.Label, Objs = g.Objs,
                Path = parent.Path + LayoutExportSettings.PathSep + g.Label,
            };
            var item = MakeRow(node);
            foreach (var ch in g.Children) AddGroup(item, node, ch);
            parentItem.Items.Add(item);
        }

        TreeViewItem MakeRow(ExportNode n)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            // 색 견본 (카테고리만)
            row.Children.Add(new Border
            {
                Width = 12, Height = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = n.IsCategory ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(n.Cat.Color)) : Brushes.Transparent,
            });
            // 체크 (메인 화면 트리와 같은 동작)
            n.Text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = n.Label };
            n.Check = new CheckBox { Content = n.Text, Width = Math.Max(90, LabelWidth - Indent * n.Depth), VerticalAlignment = VerticalAlignment.Center };
            n.Check.Click += (s, e) => { _host?.ToggleNode(n.Cat, n.IsCategory, n.Objs); RefreshChecks(); };
            row.Children.Add(n.Check);
            // 종류 (카테고리만)
            if (n.IsCategory)
            {
                var type = new ComboBox { Width = 100, Margin = new Thickness(6, 0, 0, 0) };
                foreach (var t in LayoutTypes.Selectable) type.Items.Add(LayoutTypes.ToName(t));
                var cur = _settings.TypeOf(n.Cat);
                type.SelectedItem = LayoutTypes.ToName(cur == LayoutType.None ? _settings.DefaultType : cur);
                type.SelectionChanged += (s, e) => UpdateModelRows();
                HighlightWhileOpen(type, row, n);
                _catRows[n.Cat.Id] = (n.Check, type);
                row.Children.Add(type);
            }
            else row.Children.Add(new Border { Width = 106 });
            // 모델 (비우면 위 줄의 지정 → 종류의 기본 모델)
            n.Model = new ComboBox { Width = 170, Margin = new Thickness(6, 0, 0, 0), IsEditable = true };
            n.Model.Text = _settings.NodeModels.TryGetValue(n.Path, out var m) ? m : "";
            n.Model.DropDownOpened += (s, e) => FillModelItems(n.Model);
            n.Model.LostKeyboardFocus += (s, e) => UpdateModelRows();
            n.Model.SelectionChanged += (s, e) => Dispatcher.BeginInvoke(new Action(UpdateModelRows), DispatcherPriority.Background);
            HighlightWhileOpen(n.Model, row, n);
            row.Children.Add(n.Model);

            n.Item = new TreeViewItem { Header = row, Padding = new Thickness(0, 1, 0, 1) };
            _nodes.Add(n);
            return n.Item;
        }

        /// <summary>콤보를 연 동안: 이 행을 노란 배경으로, 3D 화면에서는 해당 요소·묶음을 점멸</summary>
        void HighlightWhileOpen(ComboBox combo, Panel row, ExportNode n)
        {
            var normalBg = row.Background;
            combo.DropDownOpened += (s, e) =>
            {
                row.Background = new SolidColorBrush(Color.FromRgb(255, 241, 118));
                if (n.IsCategory) _onHighlight?.Invoke(n.Cat.Id); else _host?.HighlightObjects(n.Objs);
            };
            combo.DropDownClosed += (s, e) =>
            {
                row.Background = normalBg;
                if (n.IsCategory) _onHighlight?.Invoke(null); else _host?.HighlightObjects(null);
            };
        }

        /// <summary>모델 콤보의 선택지: 종류별 기본 모델 + 모델 목록</summary>
        void FillModelItems(ComboBox combo)
        {
            string text = combo.Text;
            combo.Items.Clear();
            var names = new List<string> { "" };
            names.AddRange(new[] { BoxModelBox.Text.Trim(), MachineModelBox.Text.Trim(), DoorModelBox.Text.Trim() });
            if (TryParseModels(ModelListBox.Text, out var list, out _)) names.AddRange(list.Select(x => x.Name));
            foreach (var nm in names.Where(x => x != null).Distinct()) combo.Items.Add(nm);
            combo.Text = text;
        }

        /// <summary>종류가 모델을 쓰지 않으면 (WALL·FLOOR·CONVEYOR) 모델 칸 비활성, 도움말에 실제로 쓰일 모델 표시</summary>
        void UpdateModelRows()
        {
            foreach (var n in _nodes)
            {
                var type = CatType(n.Cat);
                bool uses = type == LayoutType.Machine || type == LayoutType.Box || type == LayoutType.Door;
                n.Model.IsEnabled = uses;
                n.Model.ToolTip = uses ? $"출력 모델: {EffectiveModel(n, type)}  (비우면 위 줄의 지정 → {LayoutTypes.ToName(type)} 기본 모델)" : $"{LayoutTypes.ToName(type)} 는 모델을 쓰지 않음";
            }
        }

        LayoutType CatType(Category c) =>
            _catRows.TryGetValue(c.Id, out var r) ? LayoutTypes.Parse(r.type.SelectedItem as string, _settings.DefaultType) : _settings.TypeOf(c);

        string EffectiveModel(ExportNode n, LayoutType type)
        {
            for (var x = n; x != null; x = x.Parent)
                if (x.Model.Text.Trim().Length > 0) return x.Model.Text.Trim();
            return type == LayoutType.Machine ? MachineModelBox.Text.Trim() : type == LayoutType.Box ? BoxModelBox.Text.Trim() : DoorModelBox.Text.Trim();
        }

        /// <summary>메인 화면의 표시 상태 → 트리 체크와 개수 (보이는 수/전체)</summary>
        public void RefreshChecks()
        {
            foreach (var n in _nodes)
            {
                var st = _host != null ? _host.NodeState(n.Cat, n.Objs) : !_hiddenCats.Contains(n.Cat.Id);
                n.Check.IsChecked = st;
                int hid = _hiddenObjs == null || _hiddenObjs.Count == 0 ? 0 : n.Objs.Count(_hiddenObjs.Contains);
                n.Text.Text = hid > 0 && st != false ? $"{n.Label} ({n.Objs.Count - hid}/{n.Objs.Count})" : $"{n.Label} ({n.Objs.Count})";
            }
        }

        /// <summary>트리에서 이 경로의 줄을 펼쳐 보이고 모델 칸에 초점 (없으면 가장 가까운 위 줄)</summary>
        public void FocusNode(string path)
        {
            if (path == null) return;
            ExportNode n = null;
            for (var p = path; n == null && p.Length > 0; )
            {
                n = _nodes.FirstOrDefault(x => x.Path == p);
                int k = p.LastIndexOf(LayoutExportSettings.PathSep, StringComparison.Ordinal);
                if (n == null) p = k > 0 ? p.Substring(0, k) : "";
            }
            if (n == null) return;
            for (var x = n.Parent; x != null; x = x.Parent) x.Item.IsExpanded = true;
            n.Item.IsSelected = true;
            Activate();
            Dispatcher.BeginInvoke(new Action(() => { n.Item.BringIntoView(); n.Model.Focus(); }), DispatcherPriority.Loaded);
        }

        /// <summary>모델 목록 문자열 ("이름, X, Y, 높이" 한 줄에 1개) → 목록</summary>
        static bool TryParseModels(string text, out List<LayoutModelDef> list, out string error)
        {
            list = new List<LayoutModelDef>();
            error = null;
            int ln = 0;
            foreach (var raw in (text ?? "").Split('\n'))
            {
                ln++;
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var parts = line.Split(new[] { ',', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
                var v = new double[3];
                if (parts.Length != 4 || parts[0].Length == 0 || !Enumerable.Range(0, 3).All(i => TryPositive(parts[i + 1], out v[i])))
                {
                    error = $"모델 목록 {ln}번째 줄: \"이름, X, Y, 높이\" (크기는 0보다 큰 숫자) 로 입력하세요";
                    return false;
                }
                list.Add(new LayoutModelDef { Name = parts[0], X = v[0], Y = v[1], Z = v[2] });
            }
            return true;
        }

        // ------------------------------------------------------------
        // 입력 → 설정
        // ------------------------------------------------------------
        /// <summary>화면 값을 설정으로 읽기. 잘못된 값이면 null 과 오류 문구</summary>
        LayoutExportSettings ReadSettings(out string error)
        {
            error = null;
            var s = _settings.Clone();
            if (!TryPositive(FloorHeightBox.Text, out s.FloorHeight)) { error = "FLOOR 높이는 0보다 큰 숫자여야 합니다"; return null; }
            if (!TryPositive(WallHeightBox.Text, out s.WallHeight) || s.WallHeight < 0.001) { error = "WALL 높이는 0.001 m 이상이어야 합니다"; return null; }
            if (!TryPositive(WallThicknessBox.Text, out s.WallThickness) || s.WallThickness < 0.001) { error = "WALL 두께는 0.001 m 이상이어야 합니다"; return null; }
            if (!TryColor(FloorColorBox.Text, out s.FloorColor)) { error = "FLOOR 색은 0~1 사이 숫자 3개 (R,G,B) 로 입력하세요"; return null; }
            if (!TryColor(WallColorBox.Text, out s.WallColor)) { error = "WALL 색은 0~1 사이 숫자 3개 (R,G,B) 로 입력하세요"; return null; }
            s.DoorModel = DoorModelBox.Text.Trim();
            s.MachineModel = MachineModelBox.Text.Trim();
            if (s.DoorModel.Length == 0) { error = "DOOR 모델을 입력하세요"; return null; }
            if (s.MachineModel.Length == 0) { error = "MACHINE 모델을 입력하세요"; return null; }
            if (!TryPositive(MachineSizeBox.Text, out s.MachineModelSize)) { error = "MACHINE 모델 크기는 0보다 큰 숫자여야 합니다"; return null; }
            s.BoxModel = BoxModelBox.Text.Trim();
            if (s.BoxModel.Length == 0) { error = "BOX 모델을 입력하세요"; return null; }
            var bs = BoxSizeBox.Text.Split(new[] { ',', ' ', '/' }, StringSplitOptions.RemoveEmptyEntries);
            var bv = new double[3];
            if (bs.Length != 3 || !Enumerable.Range(0, 3).All(i => TryPositive(bs[i], out bv[i]))) { error = "BOX 모델 크기는 0보다 큰 숫자 3개 (X,Y,Z) 로 입력하세요"; return null; }
            s.BoxModelSize = bv;
            s.UseDisplayColor = DisplayColorCheck.IsChecked == true;
            s.OneLineElements = OneLineCheck.IsChecked == true;
            s.SplitFloor = SplitFloorCheck.IsChecked == true;
            s.NoFloorType = NoFloorTypeCombo.SelectedIndex == 1 ? 91 : 92;
            s.OptimizeWalls = OptimizeWallsCheck.IsChecked == true;
            if (!TryPositive(WallMergeBox.Text, out s.WallMergeDistance) || s.WallMergeDistance > 5) { error = "합칠 간격은 0보다 크고 5 m 이하인 숫자여야 합니다"; return null; }
            foreach (var kv in _catRows)
            {
                s.Enabled[kv.Key] = !_hiddenCats.Contains(kv.Key); // 메인 화면에서 켜진 요소 (일부 숨긴 물체는 따로 제외)
                s.Types[kv.Key] = LayoutTypes.Parse(kv.Value.type.SelectedItem as string, s.DefaultType);
            }
            if (!TryParseModels(ModelListBox.Text, out var models, out error)) return null;
            s.Models = models;
            // 이 도면의 트리 줄만 갱신 (다른 도면용 지정은 그대로 둠)
            foreach (var n in _nodes)
            {
                var m = n.Model.Text.Trim();
                if (m.Length > 0) s.NodeModels[n.Path] = m; else s.NodeModels.Remove(n.Path);
            }
            return s;
        }

        // ------------------------------------------------------------
        // 버튼
        // ------------------------------------------------------------
        void Export_Click(object sender, RoutedEventArgs e)
        {
            MessageText.Text = "";
            var s = ReadSettings(out var err);
            if (s == null) { MessageText.Text = err; return; }
            var floors = _floorChecks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
            if (floors.Count == 0) { MessageText.Text = "층을 1개 이상 선택하세요"; return; }

            var now = DateTime.Now;
            // 물체별 모델: 깊은 줄 (작은 묶음) 의 지정이 우선
            var modelOf = new Dictionary<SceneObject, string>();
            foreach (var n in _nodes.OrderBy(n => n.Depth))
            {
                var m = n.Model.Text.Trim();
                if (m.Length > 0) foreach (var o in n.Objs) modelOf[o] = m;
            }
            var doc = LayoutExporter.Build(_model, Path.GetFileName(_drawingPath), s, now, floors, _hiddenObjs, o => modelOf.TryGetValue(o, out var mm) ? mm : null);
            if (!doc.HasFloor()) { MessageText.Text = "FLOOR 가 없습니다. 바닥 등 FLOOR 종류의 요소를 체크하세요"; return; }

            // 설정은 다음 번을 위해 저장
            _settings = s;
            try { ExportSettingsStore.Save(s, _rules); } catch { /* 설정 저장 실패는 무시 */ }

            var dlg = new SaveFileDialog
            {
                Filter = "Layout JSON (*.json)|*.json",
                FileName = LayoutJson.DefaultFileName(_drawingPath, now),
                InitialDirectory = Path.GetDirectoryName(_drawingPath),
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                File.WriteAllText(dlg.FileName, LayoutJson.Serialize(doc, s.OneLineElements), new UTF8Encoding(false));
            }
            catch (Exception ex) { MessageText.Text = "저장 실패: " + ex.Message; return; }

            Exported?.Invoke($"저장: {Path.GetFileName(dlg.FileName)}  ({doc.Summary()})");
            Close();
        }

        void Reset_Click(object sender, RoutedEventArgs e)
        {
            _settings = LayoutExportSettings.FromRules(_rules);
            ShowSettings();
            foreach (var kv in _floorChecks) kv.Value.IsChecked = !_hiddenFloors.Contains(kv.Key);
            MessageText.Text = "";
        }

        void Cancel_Click(object sender, RoutedEventArgs e) => Close();

        /// <summary>메인 화면에서 층 체크가 바뀜 → 이 창의 체크에 반영 (같은 값이면 이벤트 없음)</summary>
        public void SyncFloor(int floor, bool on)
        {
            if (_floorChecks.TryGetValue(floor, out var cb)) cb.IsChecked = on;
        }

        /// <summary>메인 화면에서 요소 체크가 바뀜 → 이 창의 체크에 반영</summary>
        public void SyncCategory(string id, bool on) => RefreshChecks();

        void CheckAll_Click(object sender, RoutedEventArgs e) { foreach (var id in _catRows.Keys.ToList()) _onCategory?.Invoke(id, true); RefreshChecks(); }
        void UncheckAll_Click(object sender, RoutedEventArgs e) { foreach (var id in _catRows.Keys.ToList()) _onCategory?.Invoke(id, false); RefreshChecks(); }

        // FLOOR 를 나눠 출력할 때만 "바닥 없는 층" Type 선택
        void SplitFloor_Changed(object sender, RoutedEventArgs e)
        {
            if (NoFloorTypeCombo == null) return;
            NoFloorTypeCombo.IsEnabled = SplitFloorCheck.IsChecked == true;
        }

        // 표시 색 사용 시 고정 색 입력은 비활성
        void DisplayColor_Changed(object sender, RoutedEventArgs e)
        {
            if (FloorColorBox == null || WallColorBox == null) return;
            bool fixedColor = DisplayColorCheck.IsChecked != true;
            FloorColorBox.IsEnabled = fixedColor;
            WallColorBox.IsEnabled = fixedColor;
        }

        // 색 견본 갱신
        void Color_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (FloorSwatch == null || WallSwatch == null) return;
            FloorSwatch.Background = TryColor(FloorColorBox.Text, out var f) ? Brush(f) : Brushes.Transparent;
            WallSwatch.Background = TryColor(WallColorBox.Text, out var w) ? Brush(w) : Brushes.Transparent;
        }

        // ------------------------------------------------------------
        // 보조 함수
        // ------------------------------------------------------------
        static Brush Brush(LayoutColor c) =>
            new SolidColorBrush(Color.FromRgb((byte)Math.Round(c.R * 255), (byte)Math.Round(c.G * 255), (byte)Math.Round(c.B * 255)));

        static string Num(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        static string ColorText(LayoutColor c) => $"{Num(c.R)}, {Num(c.G)}, {Num(c.B)}";

        static bool TryPositive(string s, out double v) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0;

        static bool TryColor(string s, out LayoutColor c)
        {
            c = default;
            var parts = (s ?? "").Split(new[] { ',', ' ', '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3) return false;
            var v = new double[3];
            for (int i = 0; i < 3; i++)
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || v[i] < 0 || v[i] > 1) return false;
            c = new LayoutColor(v[0], v[1], v[2]);
            return true;
        }

        static string FloorName(int f) => f < 0 ? $"B{-f}" : $"{f}F";
    }

    /// <summary>내보내기 설정 저장 위치: %AppData%\DxfViewer\LayoutExportSettings.json</summary>
    public static class ExportSettingsStore
    {
        static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DxfViewer", "LayoutExportSettings.json");

        /// <summary>규칙 파일 기본값 + 사용자 저장값</summary>
        public static LayoutExportSettings Load(RuleSet rules)
        {
            var s = LayoutExportSettings.FromRules(rules);
            try
            {
                if (File.Exists(FilePath)) s = LayoutExportSettings.FromJson(s, File.ReadAllText(FilePath));
            }
            catch { /* 깨진 설정 파일은 무시하고 기본값 사용 */ }
            return s;
        }

        /// <summary>규칙 파일 기본값과 다른 종류/체크만 저장</summary>
        public static void Save(LayoutExportSettings s, RuleSet rules)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, s.ToJson(LayoutExportSettings.FromRules(rules)), new UTF8Encoding(false));
        }
    }
}
