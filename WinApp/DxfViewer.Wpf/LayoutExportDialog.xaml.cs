using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DxfScene.Core;
using DxfScene.Core.Export;
using Microsoft.Win32;

namespace DxfViewer.Wpf
{
    /// <summary>
    /// Layout JSON 내보내기 대화상자: 층/요소 선택 + 종류 지정 + 출력 설정 → 파일 저장
    /// </summary>
    public partial class LayoutExportDialog : Window
    {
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
        public LayoutExportDialog(SceneModel model, RuleSet rules, string drawingPath, ICollection<int> hiddenFloors, ICollection<string> hiddenCats,
                                  Action<int, bool> onFloor = null, Action<string, bool> onCategory = null, Action<string> onHighlight = null,
                                  ICollection<SceneObject> hiddenObjs = null)
        {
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
            OptimizeWallsCheck.IsChecked = s.OptimizeWalls;
            WallMergeBox.Text = Num(s.WallMergeDistance);
            DisplayColor_Changed(null, null);

            // 장면에 있는 카테고리만 (문자 라벨은 형태가 없어 제외)
            CategoryPanel.Children.Clear();
            _catRows.Clear();
            var counts = _model.Objects.Where(o => o.Cat != null && o.Kind != ObjKind.Label)
                               .GroupBy(o => o.Cat.Id).ToDictionary(g => g.Key, g => g.Count());
            foreach (var c in _rules.Categories)
            {
                if (!counts.TryGetValue(c.Id, out int n)) continue;
                var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
                var combo = new ComboBox { Width = 120, Margin = new Thickness(8, 0, 0, 0) };
                foreach (var t in LayoutTypes.Selectable) combo.Items.Add(LayoutTypes.ToName(t));
                var type = s.TypeOf(c);
                combo.SelectedItem = LayoutTypes.ToName(type == LayoutType.None ? s.DefaultType : type);
                DockPanel.SetDock(combo, Dock.Right);
                row.Children.Add(combo);

                var swatch = new Border
                {
                    Width = 12, Height = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c.Color)),
                };
                DockPanel.SetDock(swatch, Dock.Left);
                row.Children.Add(swatch);
                // 처음 체크 = 메인 화면의 표시 체크 (출력 안 함 종류는 제외)
                var check = new CheckBox { Content = $"{c.Name} ({n})", IsChecked = !_hiddenCats.Contains(c.Id) && s.TypeOf(c) != LayoutType.None, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(check);
                CategoryPanel.Children.Add(row);
                _catRows[c.Id] = (check, combo);
                string id = c.Id;
                check.Checked += (s, e) => _onCategory?.Invoke(id, true);
                check.Unchecked += (s, e) => _onCategory?.Invoke(id, false);
                // 콤보를 연 동안: 이 행을 노란 배경으로, 3D 화면에서는 해당 요소를 점멸
                var normalBg = row.Background;
                combo.DropDownOpened += (s, e) => { row.Background = new SolidColorBrush(Color.FromRgb(255, 241, 118)); _onHighlight?.Invoke(id); };
                combo.DropDownClosed += (s, e) => { row.Background = normalBg; _onHighlight?.Invoke(null); };
            }
            Color_TextChanged(null, null);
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
            s.OptimizeWalls = OptimizeWallsCheck.IsChecked == true;
            if (!TryPositive(WallMergeBox.Text, out s.WallMergeDistance) || s.WallMergeDistance > 5) { error = "합칠 간격은 0보다 크고 5 m 이하인 숫자여야 합니다"; return null; }
            foreach (var kv in _catRows)
            {
                s.Enabled[kv.Key] = kv.Value.check.IsChecked == true;
                s.Types[kv.Key] = LayoutTypes.Parse(kv.Value.type.SelectedItem as string, s.DefaultType);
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
            var doc = LayoutExporter.Build(_model, Path.GetFileName(_drawingPath), s, now, floors, _hiddenObjs);
            var counts = doc.CountByType();
            if (!counts.ContainsKey(91)) { MessageText.Text = "FLOOR 가 없습니다. 바닥 등 FLOOR 종류의 요소를 체크하세요"; return; }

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

            Exported?.Invoke($"저장: {Path.GetFileName(dlg.FileName)}  ({Summary(counts)})");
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
        public void SyncCategory(string id, bool on)
        {
            if (_catRows.TryGetValue(id, out var r)) r.check.IsChecked = on;
        }

        void CheckAll_Click(object sender, RoutedEventArgs e) { foreach (var r in _catRows.Values) r.check.IsChecked = true; }
        void UncheckAll_Click(object sender, RoutedEventArgs e) { foreach (var r in _catRows.Values) r.check.IsChecked = false; }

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
        static string Summary(Dictionary<int, int> c)
        {
            int Get(int t) => c.TryGetValue(t, out int n) ? n : 0;
            return $"FLOOR {Get(91)} / WALL {Get(43)} / Type22 (MACHINE·BOX·DOOR) {Get(22)} / CONVEYOR {Get(12)}";
        }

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
