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
    /// <summary>출력 탭이 메인 화면에서 쓰는 것 (장면·트리·표시 상태·강조)</summary>
    public interface IExportHost
    {
        SceneModel Model { get; }
        FlatDrawing Drawing { get; }
        RuleSet Rules { get; }
        string DrawingPath { get; }
        IReadOnlyList<ElementNode> Nodes { get; }
        ICollection<int> HiddenFloors { get; }
        ICollection<string> HiddenCats { get; }
        ICollection<SceneObject> HiddenObjs { get; }
        /// <summary>카테고리 점멸 (null = 해제)</summary>
        void HighlightCategory(string id);
        /// <summary>묶음 점멸 (null = 해제)</summary>
        void HighlightObjects(List<SceneObject> objs);
        void SetStatus(string s);
        /// <summary>출력 제외가 바뀜 → 트리 줄 모양 갱신</summary>
        void ExclusionChanged();
        /// <summary>출력 종류·모델이 바뀜 → 면 그림 갱신</summary>
        void TypesChanged();
        /// <summary>물체가 든 가장 깊은 트리 줄의 경로 (없으면 null)</summary>
        string LeafPath(SceneObject o);
        /// <summary>설정의 겹친 요소 숨기기가 바뀜 (기본값으로 되돌림)</summary>
        void ContainSettingsChanged();
    }

    /// <summary>
    /// 출력 탭: 요소 트리 줄에 종류·모델 칸을 붙이고, 출력 설정과 Layout JSON 내보내기를 맡는다.
    /// 출력 대상 = 화면에 보이는 것 (층·요소·하나씩 숨김) 중 "출력에서 제외" 하지 않은 것
    /// </summary>
    public partial class ExportPanel : UserControl
    {
        const double LabelWidth = 200, Indent = 19; // 출력 탭: 들여쓰기만큼 이름 칸을 줄여 종류·모델 열을 맞춤
        IExportHost _host;
        LayoutExportSettings _settings;
        const string Inherit = "(위 줄)";  // 아래 줄 종류 칸: 위 줄의 종류를 따름
        // 줄 경로 → 실제로 쓰일 종류·지정 모델 (null = 종류의 기본 모델). ComputeAssign 으로 계산
        readonly Dictionary<string, (LayoutType Type, string Model)> _assign = new Dictionary<string, (LayoutType, string)>();
        LayoutExportSettings _lookSettings; // 면 그림용 (지금 입력된 기본 모델 이름)
        bool _loading;                      // 설정을 칸에 넣는 중 (칸 변경 이벤트 무시)
        LayoutExportSettings _base;         // 규칙 파일 기본값 (종류를 바꿀 때 모델 기본값)

        public ExportPanel()
        {
            InitializeComponent();
        }

        /// <summary>요소의 출력 종류 (출력 탭의 종류 칸, 아직 설정을 읽지 않았으면 저장된 설정)</summary>
        public LayoutType TypeOf(Category c, RuleSet rules)
        {
            if (_settings == null) _settings = ExportSettingsStore.Load(rules);
            return CatType(c);
        }

        /// <summary>새 장면: 설정 읽기 (규칙 파일 기본값 + 사용자 저장값)</summary>
        public void Load(IExportHost host)
        {
            _host = host;
            _settings = ExportSettingsStore.Load(host.Rules);
            _base = LayoutExportSettings.FromRules(host.Rules);
            MessageText.Text = "";
            ShowSettings();
        }

        void ShowSettings()
        {
            var s = _settings;
            FloorHeightBox.Text = Num(s.FloorHeight);
            WallHeightBox.Text = Num(s.WallHeight);
            RoadWidthBox.Text = Num(s.RoadWidth);
            WallThicknessBox.Text = Num(s.WallThickness);
            FloorColorBox.Text = ColorText(s.FloorColor);
            WallColorBox.Text = ColorText(s.WallColor);
            DoorModelBox.Text = s.DoorModel;
            MachineModelBox.Text = s.MachineModel;
            MachineSizeBox.Text = string.Join(", ", s.MachineModelSize.Select(Num));
            BoxModelBox.Text = s.BoxModel;
            RackModelBox.Text = s.RackModel;
            TruckModelBox.Text = s.TruckModel;
            WorkerModelBox.Text = s.WorkerModel;
            PillarModelBox.Text = s.PillarModel;
            TreeModelBox.Text = s.TreeModel;
            BoxSizeBox.Text = string.Join(", ", s.BoxModelSize.Select(Num));
            DisplayColorCheck.IsChecked = s.UseDisplayColor;
            OneLineCheck.IsChecked = s.OneLineElements;
            DraftCheck.IsChecked = s.UseDraft;
            DraftMinBox.Text = s.DraftMinSize.ToString(CultureInfo.InvariantCulture);
            SplitFloorCheck.IsChecked = s.SplitFloor;
            NoFloorTypeCombo.SelectedIndex = s.NoFloorType == 91 ? 1 : 0;
            SplitFloor_Changed(null, null);
            OptimizeWallsCheck.IsChecked = s.OptimizeWalls;
            WallMergeBox.Text = Num(s.WallMergeDistance);
            DisplayColor_Changed(null, null);
            ModelListBox.Text = string.Join(Environment.NewLine, s.Models.Select(m => $"{m.Name}, {Num(m.X)}, {Num(m.Y)}, {Num(m.Z)}"));
            Color_TextChanged(null, null);
            // 이미 만든 종류·모델 칸도 설정 값으로
            _loading = true;
            if (_host != null)
                foreach (var n in _host.Nodes.Where(n => n.OutCols != null))
                {
                    if (n.TypeBox != null) n.TypeBox.SelectedItem = TypeItemOfSetting(n);
                    n.ModelBox.Text = s.NodeModels.TryGetValue(n.Path, out var m) ? m : "";
                }
            _loading = false;
            UpdateModelRows();
        }

        /// <summary>설정의 종류 → 종류 칸 항목 (카테고리 줄 = 카테고리 종류, 아래 줄 = 줄별 종류 또는 "(위 줄)")</summary>
        string TypeItemOfSetting(ElementNode n) =>
            n.IsCategory ? LayoutTypes.ToName(TypeOfSetting(n.Cat)) :
            _settings.NodeTypes.TryGetValue(n.Path, out var t) ? LayoutTypes.ToName(t) : Inherit;

        LayoutType TypeOfSetting(Category c)
        {
            var t = _settings.TypeOf(c);
            return t == LayoutType.None ? _settings.DefaultType : t;
        }

        // ------------------------------------------------------------
        // 트리 줄의 종류·모델 칸
        // ------------------------------------------------------------

        /// <summary>아직 칸이 없는 줄에 종류·모델 칸을 만든다 (출력 탭을 처음 열 때 / 트리를 펼칠 때)</summary>
        public void EnsureColumns()
        {
            if (_host == null || _settings == null) return;
            bool made = false;
            foreach (var n in _host.Nodes)
            {
                if (n.OutCols != null) continue;
                made = true;
                n.OutCols = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
                if (n.Exportable)
                {
                    // 카테고리 줄 = 요소 전체, 아래 줄 = 그 묶음만 ("(위 줄)" = 위 줄의 종류를 따름)
                    n.TypeBox = new ComboBox { Width = 100 };
                    if (!n.IsCategory) n.TypeBox.Items.Add(Inherit);
                    foreach (var t in LayoutTypes.Selectable) n.TypeBox.Items.Add(LayoutTypes.ToName(t));
                    _loading = true;
                    n.TypeBox.SelectedItem = TypeItemOfSetting(n);
                    _loading = false;
                    var node = n;
                    n.TypeBox.SelectionChanged += (s, e) => TypeChanged(node);
                    HighlightWhileOpen(n.TypeBox, n);
                    n.OutCols.Children.Add(n.TypeBox);
                }
                else n.OutCols.Children.Add(new Border { Width = 100 });
                n.ModelBox = new ComboBox { Width = 170, Margin = new Thickness(6, 0, 0, 0), IsEditable = true, IsEnabled = n.Exportable,
                                            Visibility = _modelsShown ? Visibility.Visible : Visibility.Collapsed };
                n.ModelBox.Text = _settings.NodeModels.TryGetValue(n.Path, out var m) ? m : "";
                n.ModelBox.DropDownOpened += (s, e) => FillModelItems(n.ModelBox);
                n.ModelBox.LostKeyboardFocus += (s, e) => TypesEdited();
                n.ModelBox.SelectionChanged += (s, e) => Dispatcher.BeginInvoke(new Action(TypesEdited), DispatcherPriority.Background);
                HighlightWhileOpen(n.ModelBox, n);
                n.OutCols.Children.Add(n.ModelBox);
                n.Row.Children.Add(n.OutCols);
            }
            if (made) UpdateModelRows();
        }

        bool _modelsShown;

        /// <summary>모델 칸을 보일지 (기본 숨김. 오른쪽 클릭 "모델 지정…" 으로 열고, 표시 탭으로 바꾸면 닫음)</summary>
        public bool ModelsShown
        {
            get => _modelsShown;
            set
            {
                _modelsShown = value;
                if (_host == null) return;
                foreach (var n in _host.Nodes)
                    if (n.ModelBox != null) n.ModelBox.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        /// <summary>출력 탭이면 종류·모델 칸을 보이고 이름 칸 폭을 맞춤. 표시 탭이면 숨김</summary>
        public void ShowColumns(bool on)
        {
            if (on) EnsureColumns();
            if (_host == null) return;
            foreach (var n in _host.Nodes)
            {
                if (n.OutCols != null) n.OutCols.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                n.Text.Width = on ? Math.Max(80, LabelWidth - Indent * n.Depth) : double.NaN;
            }
            if (!on) { _host.HighlightCategory(null); _host.HighlightObjects(null); }
        }

        /// <summary>콤보를 연 동안: 이 줄을 노란 배경으로, 3D 화면에서는 해당 요소·묶음을 점멸</summary>
        void HighlightWhileOpen(ComboBox combo, ElementNode n)
        {
            Brush normalBg = null;
            combo.DropDownOpened += (s, e) =>
            {
                normalBg = n.Row.Background;
                n.Row.Background = new SolidColorBrush(Color.FromRgb(255, 241, 118));
                if (n.IsCategory) _host.HighlightCategory(n.Cat.Id); else _host.HighlightObjects(n.Objs);
            };
            combo.DropDownClosed += (s, e) =>
            {
                n.Row.Background = normalBg ?? Brushes.Transparent;
                if (n.IsCategory) _host.HighlightCategory(null); else _host.HighlightObjects(null);
            };
        }

        /// <summary>모델 콤보의 선택지: 종류별 기본 모델 + 모델 목록</summary>
        void FillModelItems(ComboBox combo)
        {
            string text = combo.Text;
            combo.Items.Clear();
            var names = new List<string> { "" };
            names.AddRange(new[] { BoxModelBox, MachineModelBox, RackModelBox, TruckModelBox, WorkerModelBox, PillarModelBox, TreeModelBox }.Select(b => b.Text.Trim()));
            names.AddRange(LayoutExportSettings.ParseDoorModels(DoorModelBox.Text).Select(x => x.Name)); // 문은 폭별 모델 각각
            if (TryParseModels(ModelListBox.Text, out var list, out _)) names.AddRange(list.Select(x => x.Name));
            foreach (var nm in names.Where(x => x != null).Distinct()) combo.Items.Add(nm);
            combo.Text = text;
        }

        /// <summary>종류가 모델을 쓰지 않으면 (WALL·FLOOR·CONVEYOR) 모델 칸 비활성, 도움말에 실제로 쓰일 모델 표시</summary>
        void UpdateModelRows()
        {
            if (_host == null) return;
            ComputeAssign();
            foreach (var n in _host.Nodes)
            {
                if (n.ModelBox == null || !n.Exportable) continue;
                var type = _assign[n.Path].Type;
                bool uses = LayoutTypes.UsesModel(type);
                n.ModelBox.IsEnabled = uses;
                n.ModelBox.ToolTip = uses ? $"출력 모델: {EffectiveModel(n, type)}  (비우면 위 줄의 지정 → {LayoutTypes.ToName(type)} 기본 모델)" : $"{LayoutTypes.ToName(type)} 는 모델을 쓰지 않음";
                if (n.TypeBox != null && !n.IsCategory)
                {
                    // 위 줄을 따르면 흐리게, 도움말에 위 줄의 종류
                    bool inherit = n.TypeBox.SelectedItem as string == Inherit;
                    n.TypeBox.Foreground = inherit ? Brushes.Gray : SystemColors.ControlTextBrush;
                    n.TypeBox.ToolTip = inherit ? $"위 줄의 종류 ({LayoutTypes.ToName(_assign[n.Parent.Path].Type)}) 를 따름" : $"이 묶음만 {n.TypeBox.SelectedItem}";
                }
            }
        }

        /// <summary>
        /// 종류 칸이 바뀜: 종류가 바뀐 줄 (아래 줄 포함) 은 모델도 그 종류의 것으로
        /// (규칙 파일의 기본 지정이 있으면 그것, 없으면 비움 = 종류의 기본 모델)
        /// </summary>
        void TypeChanged(ElementNode n)
        {
            if (_loading || _host == null) return;
            string prefix = n.Path + LayoutExportSettings.PathSep;
            var sub = _host.Nodes.Where(x => x == n || x.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            var before = sub.ToDictionary(x => x.Path, x => _assign.TryGetValue(x.Path, out var a) ? a.Type : (LayoutType?)null);
            ComputeAssign();
            if (_base == null) _base = LayoutExportSettings.FromRules(_host.Rules);
            _loading = true;
            foreach (var x in sub)
            {
                var t = _assign[x.Path].Type;
                if (before[x.Path] == t || x.ModelBox == null) continue;
                x.ModelBox.Text = BaseModel(x, t);
            }
            _loading = false;
            TypesEdited();
        }

        /// <summary>규칙 파일 기본값에서 이 줄이 종류 type 일 때 지정된 모델 (차량 → 차량 모델 등). 없으면 ""</summary>
        string BaseModel(ElementNode x, LayoutType type)
        {
            if (!_base.NodeModels.TryGetValue(x.Path, out var m)) return "";
            LayoutType? t = null;
            for (var y = x; y != null && t == null; y = y.Parent)
                t = y.IsCategory ? _base.TypeOf(y.Cat) : _base.NodeTypes.TryGetValue(y.Path, out var nt) ? nt : (LayoutType?)null;
            return t == type ? m : "";
        }

        /// <summary>종류·모델 칸이 바뀜 → 칸·요약 갱신, 3D 면 그림도 다시</summary>
        void TypesEdited()
        {
            if (_loading) return;
            UpdateModelRows();
            UpdateSummary();
            _host?.TypesChanged();
        }

        /// <summary>
        /// 줄마다 실제로 쓰일 종류와 지정 모델 (LayoutExporter.NodeAssignments 와 같은 규칙):
        /// 종류 = 이 줄의 지정 → 위 줄, 모델 = 이 줄의 지정 → 위 줄 (종류가 바뀌는 줄에서는 물려받지 않음)
        /// </summary>
        void ComputeAssign()
        {
            _assign.Clear();
            if (_host == null || _settings == null) return;
            foreach (var n in _host.Nodes) // 트리 순서 = 위 줄이 먼저
            {
                bool hasUp = n.Parent != null && _assign.ContainsKey(n.Parent.Path);
                var up = hasUp ? _assign[n.Parent.Path] : default;
                var type = n.IsCategory || !hasUp ? CatType(n.Cat) : NodeType(n) ?? up.Type;
                string model = hasUp && up.Type == type ? up.Model : null;
                var m = n.ModelBox != null ? n.ModelBox.Text.Trim() : _settings.NodeModels.TryGetValue(n.Path, out var sm) ? sm.Trim() : "";
                if (m.Length > 0) model = m;
                _assign[n.Path] = (type, model);
            }
            _lookSettings = _settings.Clone();
            _lookSettings.WorkerModel = WorkerModelBox.Text.Trim();
            _lookSettings.MachineModel = MachineModelBox.Text.Trim();
            _lookSettings.BoxModel = BoxModelBox.Text.Trim();
        }

        /// <summary>아래 줄의 종류 지정 (없으면 null = 위 줄을 따름)</summary>
        LayoutType? NodeType(ElementNode n)
        {
            if (n.TypeBox != null) return n.TypeBox.SelectedItem is string t && t != Inherit ? LayoutTypes.Parse(t, _settings.DefaultType) : (LayoutType?)null;
            return _settings.NodeTypes.TryGetValue(n.Path, out var st) ? st : (LayoutType?)null;
        }

        /// <summary>트리를 새로 만든 뒤 줄별 종류·모델 다시 계산</summary>
        public void RefreshAssign() => ComputeAssign();

        /// <summary>물체의 면 그림 (줄별 종류·지정 모델 반영). leafPath = 물체가 든 가장 깊은 줄</summary>
        public string LookOf(SceneObject o, string leafPath)
        {
            if (_assign.Count == 0) ComputeAssign();
            var a = leafPath != null && _assign.TryGetValue(leafPath, out var x) ? x : (CatType(o.Cat), null);
            return SurfaceLook.For(a.Type, o.Cat.Look, a.Model, _lookSettings ?? _settings);
        }

        /// <summary>물체의 출력 종류 (줄별 종류 반영). leafPath = 물체가 든 가장 깊은 줄</summary>
        public LayoutType TypeOf(SceneObject o, string leafPath)
        {
            if (_assign.Count == 0) ComputeAssign();
            return leafPath != null && _assign.TryGetValue(leafPath, out var x) ? x.Type : CatType(o.Cat);
        }

        /// <summary>카테고리의 종류 (출력 탭의 콤보가 있으면 그 값)</summary>
        LayoutType CatType(Category c)
        {
            var n = _host?.Nodes.FirstOrDefault(x => x.IsCategory && x.Cat == c);
            return n?.TypeBox?.SelectedItem is string t ? LayoutTypes.Parse(t, _settings.DefaultType) : _settings.TypeOf(c);
        }

        /// <summary>이 줄을 비웠을 때 쓰일 모델 (같은 종류인 위 줄의 지정 → 종류의 기본 모델)</summary>
        string EffectiveModel(ElementNode n, LayoutType type)
        {
            var own = n.ModelBox?.Text.Trim();
            if (!string.IsNullOrEmpty(own)) return own;
            if (n.Parent != null && _assign.TryGetValue(n.Parent.Path, out var up) && up.Type == type && up.Model != null) return up.Model;
            return TypeModel(type);
        }

        /// <summary>종류의 기본 모델 (출력 설정 칸의 값)</summary>
        string TypeModel(LayoutType type)
        {
            var box = type == LayoutType.Machine ? MachineModelBox : type == LayoutType.Rack ? RackModelBox : type == LayoutType.Truck ? TruckModelBox : type == LayoutType.Box ? BoxModelBox : type == LayoutType.Worker ? WorkerModelBox :
                      type == LayoutType.Pillar ? PillarModelBox : type == LayoutType.Tree ? TreeModelBox : type == LayoutType.Door ? DoorModelBox : null;
            return box?.Text.Trim() ?? "";
        }

        void ModelSetting_LostFocus(object sender, RoutedEventArgs e) => TypesEdited();

        // ------------------------------------------------------------
        // 출력에서 제외 (표시와 별도. 설정 파일에 저장되어 다음에도 유지)
        // ------------------------------------------------------------

        /// <summary>이 줄이 출력에서 빠지는지 (문자 / 카테고리 제외 / 위쪽 묶음 제외 포함)</summary>
        public bool IsExcluded(ElementNode n) => _settings != null && (!n.Exportable || _settings.IsPathExcluded(n.Path));

        /// <summary>이 줄 자체에 제외가 걸려 있는지 (위쪽 줄에서 물려받은 것이 아님)</summary>
        public bool IsExcludedHere(ElementNode n) =>
            _settings != null && (n.IsCategory ? _settings.Enabled.TryGetValue(n.Cat.Id, out var e) && !e : _settings.ExcludedNodes.Contains(n.Path));

        /// <summary>출력에서 제외 / 다시 포함</summary>
        public void SetExcluded(ElementNode n, bool excluded)
        {
            if (_settings == null || !n.Exportable) return;
            if (n.IsCategory) _settings.Enabled[n.Cat.Id] = !excluded;
            else if (excluded) _settings.ExcludedNodes.Add(n.Path);
            else _settings.ExcludedNodes.Remove(n.Path);
            // 아래쪽 줄의 지정은 정리 (위에서 정함)
            var prefix = n.Path + LayoutExportSettings.PathSep;
            _settings.ExcludedNodes.RemoveWhere(p => p.StartsWith(prefix, StringComparison.Ordinal));
            SaveQuietly();
            _host.ExclusionChanged();
        }

        /// <summary>제외 상태를 통째로 바꿈 (저장한 체크 상태 불러오기)</summary>
        public void SetExclusions(IDictionary<string, bool> enabled, IEnumerable<string> nodes)
        {
            if (_settings == null) return;
            if (enabled != null) foreach (var kv in enabled) _settings.Enabled[kv.Key] = kv.Value;
            if (nodes != null) { _settings.ExcludedNodes.Clear(); _settings.ExcludedNodes.UnionWith(nodes); }
            SaveQuietly();
            _host.ExclusionChanged();
        }

        /// <summary>지금의 제외 상태 (체크 상태 저장용): 카테고리 → 출력 여부, 제외한 묶음 경로</summary>
        public (Dictionary<string, bool> enabled, List<string> nodes) GetExclusions(IEnumerable<string> catIds)
        {
            var en = new Dictionary<string, bool>();
            foreach (var id in catIds) en[id] = !(_settings.Enabled.TryGetValue(id, out var e) && !e);
            return (en, _settings.ExcludedNodes.OrderBy(x => x, StringComparer.Ordinal).ToList());
        }

        /// <summary>지금 설정 (겹친 요소 숨기기 등 화면에서 쓰는 값)</summary>
        public LayoutExportSettings Settings => _settings;

        /// <summary>겹친 요소 숨기기 체크·기준을 설정에 저장</summary>
        public void SaveContain(bool on, double ratio)
        {
            if (_settings == null) return;
            _settings.HideContained = on;
            _settings.ContainRatio = ratio;
            SaveQuietly();
        }

        void SaveQuietly()
        {
            try { ExportSettingsStore.Save(_settings, _host.Rules); } catch { /* 설정 저장 실패는 무시 */ }
        }

        // ------------------------------------------------------------
        // 요약: 출력될 물체 수 (종류별)
        // ------------------------------------------------------------
        public void UpdateSummary()
        {
            if (_host?.Model == null || _settings == null) { SummaryText.Text = ""; return; }
            var excluded = ExcludedObjects();
            if (_assign.Count == 0) ComputeAssign();
            var typeOf = new Dictionary<Category, LayoutType>();
            var byType = new Dictionary<LayoutType, int>();
            int total = 0;
            foreach (var o in _host.Model.Objects)
            {
                if (o.Cat == null || o.Kind == ObjKind.Label || !Shown(o) || excluded.Contains(o)) continue;
                var lp = _host.LeafPath(o);
                LayoutType t;
                if (lp != null && _assign.TryGetValue(lp, out var a)) t = a.Type; // 줄별 종류
                else if (!typeOf.TryGetValue(o.Cat, out t)) typeOf[o.Cat] = t = CatType(o.Cat);
                if (t == LayoutType.None) continue;
                byType.TryGetValue(t, out int c);
                byType[t] = c + 1;
                total++;
            }
            int floors = _host.Model.Floors.Count(f => !_host.HiddenFloors.Contains(f.Floor));
            SummaryText.Text = $"출력 대상: {floors}개 층, 물체 {total:N0}개" +
                (byType.Count > 0 ? "  (" + string.Join(" · ", byType.OrderByDescending(kv => kv.Value).Select(kv => $"{LayoutTypes.ToName(kv.Key)} {kv.Value:N0}")) + ")" : "");
        }

        bool Shown(SceneObject o) =>
            !_host.HiddenFloors.Contains(o.Floor) && !_host.HiddenCats.Contains(o.Cat.Id) && !_host.HiddenObjs.Contains(o);

        /// <summary>제외한 카테고리·묶음의 물체</summary>
        HashSet<SceneObject> ExcludedObjects()
        {
            var set = new HashSet<SceneObject>();
            foreach (var n in _host.Nodes)
                if (IsExcludedHere(n)) set.UnionWith(n.Objs);
            return set;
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
            if (!TryPositive(RoadWidthBox.Text, out s.RoadWidth)) { error = "ROAD 폭은 0보다 큰 숫자여야 합니다"; return null; }
            if (!TryPositive(WallThicknessBox.Text, out s.WallThickness) || s.WallThickness < 0.001) { error = "WALL 두께는 0.001 m 이상이어야 합니다"; return null; }
            if (!TryColor(FloorColorBox.Text, out s.FloorColor)) { error = "FLOOR 색은 0~1 사이 숫자 3개 (R,G,B) 로 입력하세요"; return null; }
            if (!TryColor(WallColorBox.Text, out s.WallColor)) { error = "WALL 색은 0~1 사이 숫자 3개 (R,G,B) 로 입력하세요"; return null; }
            s.DoorModel = DoorModelBox.Text.Trim();
            if (!LayoutExportSettings.ValidDoorModels(s.DoorModel, out error)) return null;
            s.MachineModel = MachineModelBox.Text.Trim();
            if (s.MachineModel.Length == 0) { error = "MACHINE 모델을 입력하세요"; return null; }
            var msz = MachineSizeBox.Text.Split(new[] { ',', ' ', '/' }, StringSplitOptions.RemoveEmptyEntries);
            var mv = new double[3];
            if (msz.Length != 3 || !Enumerable.Range(0, 3).All(i => TryPositive(msz[i], out mv[i]))) { error = "MACHINE 모델 크기는 0보다 큰 숫자 3개 (X,Y,높이) 로 입력하세요"; return null; }
            s.MachineModelSize = mv;
            s.BoxModel = BoxModelBox.Text.Trim();
            if (s.BoxModel.Length == 0) { error = "BOX 모델을 입력하세요"; return null; }
            s.RackModel = RackModelBox.Text.Trim();
            if (s.RackModel.Length == 0) { error = "RACK 모델을 입력하세요"; return null; }
            s.TruckModel = TruckModelBox.Text.Trim();
            if (s.TruckModel.Length == 0) { error = "TRUCK 모델을 입력하세요"; return null; }
            s.WorkerModel = WorkerModelBox.Text.Trim();
            if (s.WorkerModel.Length == 0) { error = "WORKER 모델을 입력하세요"; return null; }
            s.PillarModel = PillarModelBox.Text.Trim();
            if (s.PillarModel.Length == 0) { error = "PILLAR 모델을 입력하세요"; return null; }
            s.TreeModel = TreeModelBox.Text.Trim();
            if (s.TreeModel.Length == 0) { error = "TREE 모델을 입력하세요"; return null; }
            var bs = BoxSizeBox.Text.Split(new[] { ',', ' ', '/' }, StringSplitOptions.RemoveEmptyEntries);
            var bv = new double[3];
            if (bs.Length != 3 || !Enumerable.Range(0, 3).All(i => TryPositive(bs[i], out bv[i]))) { error = "BOX 모델 크기는 0보다 큰 숫자 3개 (X,Y,Z) 로 입력하세요"; return null; }
            s.BoxModelSize = bv;
            s.UseDisplayColor = DisplayColorCheck.IsChecked == true;
            s.OneLineElements = OneLineCheck.IsChecked == true;
            s.UseDraft = DraftCheck.IsChecked == true;
            if (double.TryParse(DraftMinBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var dm) && dm >= 0.01 && dm <= 1) s.DraftMinSize = dm;
            s.SplitFloor = SplitFloorCheck.IsChecked == true;
            s.NoFloorType = NoFloorTypeCombo.SelectedIndex == 1 ? 91 : 92;
            s.OptimizeWalls = OptimizeWallsCheck.IsChecked == true;
            if (!TryPositive(WallMergeBox.Text, out s.WallMergeDistance) || s.WallMergeDistance > 5) { error = "합칠 간격은 0보다 크고 5 m 이하인 숫자여야 합니다"; return null; }
            if (!TryParseModels(ModelListBox.Text, out var models, out error)) return null;
            s.Models = models;
            // 종류·모델: 출력 탭의 칸 (이 도면의 줄만 갱신, 다른 도면용 지정은 그대로 둠)
            foreach (var n in _host.Nodes)
            {
                if (n.TypeBox?.SelectedItem is string t)
                {
                    if (n.IsCategory) s.Types[n.Cat.Id] = LayoutTypes.Parse(t, s.DefaultType);
                    else if (t == Inherit) s.NodeTypes.Remove(n.Path);
                    else s.NodeTypes[n.Path] = LayoutTypes.Parse(t, s.DefaultType);
                }
                if (n.ModelBox == null || !n.Exportable) continue;
                var m = n.ModelBox.Text.Trim();
                if (m.Length > 0) s.NodeModels[n.Path] = m; else s.NodeModels.Remove(n.Path);
            }
            return s;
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
        // 버튼
        // ------------------------------------------------------------
        void Export_Click(object sender, RoutedEventArgs e)
        {
            MessageText.Text = "";
            if (_host?.Model == null) return;
            var s = ReadSettings(out var err);
            if (s == null) { MessageText.Text = err; SettingsExpander.IsExpanded = true; return; }
            var floors = _host.Model.Floors.Select(f => f.Floor).Where(f => !_host.HiddenFloors.Contains(f)).ToList();
            if (floors.Count == 0) { MessageText.Text = "보이는 층이 없습니다. 층을 1개 이상 체크하세요"; return; }

            // 출력 = 보이는 것 중 제외하지 않은 것: 숨긴 카테고리는 이번 출력에서만 끔 (저장하는 설정에는 넣지 않음)
            var es = s.Clone();
            foreach (var id in _host.HiddenCats) es.Enabled[id] = false;
            var now = DateTime.Now;
            var doc = LayoutExporter.Build(_host.Model, Path.GetFileName(_host.DrawingPath), es, now, floors, _host.HiddenObjs);
            if (!doc.HasFloor()) { MessageText.Text = "FLOOR 가 없습니다. 바닥 등 FLOOR 종류의 요소를 보이게 하거나 출력에 포함하세요"; return; }

            // 설정은 다음 번을 위해 저장
            _settings = s;
            SaveQuietly();

            var dlg = new SaveFileDialog
            {
                Filter = "Layout Json (*.json)|*.json",
                FileName = LayoutJson.DefaultFileName(_host.DrawingPath, now),
                InitialDirectory = Path.GetDirectoryName(_host.DrawingPath),
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
            MessageText.Text = "";
            try
            {
                File.WriteAllText(dlg.FileName, LayoutJson.Serialize(doc, s.OneLineElements), new UTF8Encoding(false));
            }
            catch (Exception ex) { MessageText.Text = "저장 실패: " + ex.Message; return; }
            string drafts = "";
            if (s.UseDraft)
            {
                // 같은 폴더에 층마다 Draft1.json, Draft2.json … (같은 이름이 있으면 덮어씀)
                try
                {
                    var dir = Path.GetDirectoryName(dlg.FileName);
                    var names = new List<string>();
                    foreach (var f in doc.FloorOrigins)
                    {
                        var dp = Path.Combine(dir, DraftExporter.FileName(f.Number));
                        using (var w = new StreamWriter(dp, false, new UTF8Encoding(false)))
                            DraftExporter.Write(w, doc, _host.Drawing, _host.Model, f, s.DraftMinSize);
                        names.Add(Path.GetFileName(dp));
                    }
                    drafts = " + " + string.Join(", ", names);
                }
                catch (Exception ex) { MessageText.Text = "Draft 저장 실패: " + ex.Message; }
            }
            _host.SetStatus($"저장: {Path.GetFileName(dlg.FileName)}{drafts}  ({doc.Summary()})");
        }

        void Reset_Click(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;
            _settings = LayoutExportSettings.FromRules(_host.Rules);
            ShowSettings();
            SaveQuietly();
            MessageText.Text = "";
            _host.ExclusionChanged();
            _host.TypesChanged();
            _host.ContainSettingsChanged();
        }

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
    }

    /// <summary>내보내기 설정 저장 위치: %AppData%\LayoutConverter\LayoutExportSettings.json</summary>
    public static class ExportSettingsStore
    {
        static string FilePath => Path.Combine(AppPaths.DataDir, "LayoutExportSettings.json");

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

        /// <summary>규칙 파일 기본값과 다른 값만 저장</summary>
        public static void Save(LayoutExportSettings s, RuleSet rules)
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(FilePath, s.ToJson(LayoutExportSettings.FromRules(rules)), new UTF8Encoding(false));
        }
    }

    /// <summary>사용자 데이터 폴더: %AppData%\LayoutConverter</summary>
    public static class AppPaths
    {
        static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        static string _dir;

        public static string DataDir
        {
            get
            {
                if (_dir == null)
                {
                    _dir = Path.Combine(AppData, "LayoutConverter");
                    MigrateOld(_dir);
                }
                return _dir;
            }
        }

        /// <summary>이름 바꾸기 전 폴더 (%AppData%\DxfViewer) 의 설정을 처음 한 번 복사 (원본은 그대로 둠)</summary>
        static void MigrateOld(string dir)
        {
            try
            {
                string old = Path.Combine(AppData, "DxfViewer");
                if (Directory.Exists(dir) || !Directory.Exists(old)) return;
                Directory.CreateDirectory(dir);
                foreach (var f in Directory.GetFiles(old, "*.json"))
                    File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), false);
            }
            catch { /* 복사 실패는 무시 (기본값으로 시작) */ }
        }
    }
}
