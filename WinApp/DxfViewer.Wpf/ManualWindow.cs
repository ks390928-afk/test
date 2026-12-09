using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace DxfViewer.Wpf
{
    /// <summary>
    /// 사용설명서 창 (Web 판 manual.html 과 같은 모양): 머리 띠 + 왼쪽 목차 (## 제목) + 본문.
    /// 본문 = MANUAL.md → 사용 조건 (LICENSE.txt 전문) → 제3자 소프트웨어 고지 (THIRD-PARTY-NOTICES.txt 전문). 파일은 모두 exe 옆에 함께 배포됨
    /// </summary>
    public sealed class ManualWindow : Window
    {
        public const string ProductName = "Layout Converter";

        // 색 (Web 판과 같음)
        static readonly Brush Ink = Hex("#172C3D"), Muted = Hex("#526678"), Line = Hex("#D8E4EC"), Accent = Hex("#065876"),
                              Tint = Hex("#EDF7FC"), CellInk = Hex("#264B61");
        static readonly FontFamily Sans = new FontFamily("Malgun Gothic, Segoe UI"), Mono = new FontFamily("Consolas, Malgun Gothic");

        readonly StackPanel _doc = new StackPanel();
        readonly ScrollViewer _scroll;
        readonly StackPanel _toc = new StackPanel();
        int _forced = -1; // 목차에서 클릭한 장 (-1 = 스크롤 위치로 판단)
        readonly List<(FrameworkElement head, Border item, TextBlock text)> _sections = new List<(FrameworkElement, Border, TextBlock)>();

        /// <summary>표시용 버전 (예: 1.0.1). Directory.Build.props 의 Version</summary>
        public static string VersionText => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";

        public ManualWindow()
        {
            Title = "사용설명서";
            Width = 1064; Height = 810;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = Sans;

            // 머리 띠: 제목 + 버전 + 닫기
            var bar = new DockPanel { Background = Hex("#112438"), MinHeight = 54 };
            var close = new Button
            {
                Content = "×", Width = 38, Height = 38, FontSize = 20, IsCancel = true, Margin = new Thickness(0, 0, 12, 0),
                Foreground = Hex("#F3F9FE"), Background = Brushes.Transparent, BorderBrush = Hex("#4D647A"), Cursor = Cursors.Hand,
            };
            close.Click += (s, e) => Close();
            DockPanel.SetDock(close, Dock.Right);
            bar.Children.Add(close);
            var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0) };
            title.Children.Add(new TextBlock { Text = "사용설명서", FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Hex("#F3F9FE") });
            title.Children.Add(new TextBlock { Text = $"{ProductName} {VersionText}", FontSize = 13, Foreground = Hex("#A9BCCC"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom });
            bar.Children.Add(title);
            var barBox = new Border { Child = bar, BorderBrush = Hex("#4FD1FF"), BorderThickness = new Thickness(0, 0, 0, 2) };

            // 왼쪽 목차
            _toc.Children.Add(new TextBlock { Text = "목차", FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Muted, Margin = new Thickness(18, 0, 18, 8) });
            var tocBox = new Border
            {
                Width = 224, Background = Hex("#F3F8FC"), BorderBrush = Line, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(0, 18, 0, 18),
                Child = new ScrollViewer { Content = _toc, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            };

            // 본문
            _doc.Margin = new Thickness(51, 35, 51, 45);
            _doc.MaxWidth = 900;
            _doc.HorizontalAlignment = HorizontalAlignment.Left;
            _scroll = new ScrollViewer { Content = _doc, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.White };
            _scroll.ScrollChanged += (s, e) => MarkCurrent();
            // 목차를 클릭한 장은 사용자가 직접 스크롤할 때까지 표시 (짧은 마지막 장은 끝까지 올라오지 못함)
            _scroll.PreviewMouseWheel += (s, e) => _forced = -1;
            _scroll.PreviewMouseDown += (s, e) => _forced = -1;
            _scroll.PreviewKeyDown += (s, e) => _forced = -1;

            BuildDocument();

            var body = new DockPanel();
            DockPanel.SetDock(tocBox, Dock.Left);
            body.Children.Add(tocBox);
            body.Children.Add(_scroll);
            var root = new DockPanel();
            DockPanel.SetDock(barBox, Dock.Top);
            root.Children.Add(barBox);
            root.Children.Add(body);
            Content = root;
            Loaded += (s, e) => MarkCurrent();
        }

        void BuildDocument()
        {
            Markdown(ReadText("MANUAL.md"));
            AddHeading(2, "사용 조건");
            AddParagraph("무료 배포 프로그램 (프리웨어) 입니다. 사용 조건 (`LICENSE.txt`) 전문:");
            AddCode(ReadText("LICENSE.txt"), 12);
            AddHeading(2, "제3자 소프트웨어 고지");
            AddParagraph("이 프로그램이 사용하는 제3자 소프트웨어의 저작권 표시와 라이선스 (`THIRD-PARTY-NOTICES.txt`) 전문:");
            AddCode(ReadText("THIRD-PARTY-NOTICES.txt"), 12);
        }

        // ------------------------------------------------------------
        // 목차: ## 제목마다 1줄. 클릭 = 그 장으로, 스크롤하면 지금 장을 표시
        // ------------------------------------------------------------
        void AddTocItem(FrameworkElement head, string text)
        {
            var tb = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Muted, TextWrapping = TextWrapping.Wrap };
            var item = new Border { Child = tb, BorderThickness = new Thickness(3, 0, 0, 0), BorderBrush = Brushes.Transparent, Padding = new Thickness(15, 7, 15, 7), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            int index = _sections.Count;
            item.MouseLeftButtonUp += (s, e) => { _forced = index; _scroll.ScrollToVerticalOffset(Math.Max(0, TopOf(head) - 12)); MarkCurrent(); };
            _toc.Children.Add(item);
            _sections.Add((head, item, tb));
        }

        double TopOf(FrameworkElement e) => e.TranslatePoint(new Point(0, 0), _doc).Y + _doc.Margin.Top;

        void MarkCurrent()
        {
            if (_sections.Count == 0) return;
            int cur = 0;
            for (int i = 0; i < _sections.Count; i++) if (TopOf(_sections[i].head) - 40 <= _scroll.VerticalOffset) cur = i;
            if (_scroll.ScrollableHeight > 0 && _scroll.VerticalOffset >= _scroll.ScrollableHeight - 2) cur = _sections.Count - 1;
            if (_forced >= 0) cur = _forced;
            for (int i = 0; i < _sections.Count; i++)
            {
                bool on = i == cur;
                var (_, item, tb) = _sections[i];
                item.BorderBrush = on ? Hex("#1683B0") : Brushes.Transparent;
                item.Background = on ? Hex("#DEEFF9") : Brushes.Transparent;
                tb.Foreground = on ? Accent : Muted;
                tb.FontWeight = on ? FontWeights.Bold : FontWeights.SemiBold;
            }
        }

        // ------------------------------------------------------------
        // 마크다운 (제목 #~####, 목록 -·1. (들여쓰기 2칸), 표, ``` 코드, > 인용, ---, **굵게**, `코드`) → WPF 요소
        // ------------------------------------------------------------
        bool _afterH1; // 제목 (#) 바로 다음 문단 = 날짜 줄 (작고 흐리게)

        void Markdown(string md)
        {
            var lines = md.Replace("\r", "").Split('\n');
            bool IsList(string l) => Regex.IsMatch(l, @"^\s*(- |\d+\. )");
            bool Special(string l) => Regex.IsMatch(l, @"^(```|#{1,4} |\||>|---+\s*$)") || IsList(l) || l.Trim().Length == 0;
            for (int i = 0; i < lines.Length;)
            {
                string l = lines[i];
                if (l.Trim().Length == 0) { i++; continue; }
                if (l.StartsWith("```"))
                {
                    var buf = new List<string>(); i++;
                    while (i < lines.Length && !lines[i].StartsWith("```")) buf.Add(lines[i++]);
                    i++; AddCode(string.Join("\n", buf), 13); continue;
                }
                if (Regex.IsMatch(l, @"^---+\s*$")) { i++; continue; } // 구분선: ## 제목의 윗줄로 대신
                var h = Regex.Match(l, @"^(#{1,4}) (.*)$");
                if (h.Success) { AddHeading(h.Groups[1].Length, h.Groups[2].Value); i++; continue; }
                if (l.StartsWith("|"))
                {
                    var rows = new List<string>();
                    while (i < lines.Length && lines[i].StartsWith("|")) rows.Add(lines[i++]);
                    AddTable(rows.Where((r, k) => !(k == 1 && Regex.IsMatch(r, @"^[\s|:-]+$"))).Select(Cells).ToList());
                    continue;
                }
                if (l.StartsWith(">"))
                {
                    var ps = new List<string>();
                    while (i < lines.Length && lines[i].StartsWith(">")) ps.Add(Regex.Replace(lines[i++], @"^> ?", ""));
                    AddQuote(ps); continue;
                }
                if (IsList(l))
                {
                    var items = new List<string>();
                    while (i < lines.Length && IsList(lines[i])) items.Add(lines[i++]);
                    AddList(items); continue;
                }
                var para = new List<string>();
                while (i < lines.Length && !Special(lines[i])) para.Add(lines[i++]);
                if (para.Count == 0) para.Add(lines[i++]);
                AddParagraph(string.Join(" ", para));
            }
        }

        static List<string> Cells(string row)
        {
            var t = row.Trim();
            if (t.StartsWith("|")) t = t.Substring(1);
            if (t.EndsWith("|")) t = t.Substring(0, t.Length - 1);
            return t.Split('|').Select(c => c.Trim()).ToList();
        }

        void AddHeading(int level, string text)
        {
            var tb = Text(text, level == 1 ? 34 : level == 2 ? 23 : 17, FontWeights.Bold);
            if (level == 1) { tb.Margin = new Thickness(0, 0, 0, 4); _doc.Children.Add(tb); _afterH1 = true; return; }
            _afterH1 = false;
            if (level == 2)
            {
                var box = new Border { Child = tb, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 21, 0, 0), Margin = new Thickness(0, 32, 0, 13) };
                _doc.Children.Add(box);
                AddTocItem(box, text.Replace("**", "").Replace("`", ""));
                return;
            }
            tb.Margin = new Thickness(0, 22, 0, 8);
            _doc.Children.Add(tb);
        }

        void AddParagraph(string text)
        {
            var tb = Text(text, _afterH1 ? 13 : 15, FontWeights.Normal);
            if (_afterH1) tb.Foreground = Muted;
            tb.Margin = new Thickness(0, 0, 0, 12);
            _afterH1 = false;
            _doc.Children.Add(tb);
        }

        void AddCode(string text, double size)
        {
            _afterH1 = false;
            var tb = new TextBlock { Text = text.TrimEnd(), FontFamily = Mono, FontSize = size, Foreground = Ink, LineHeight = size * 1.5, TextWrapping = TextWrapping.Wrap };
            _doc.Children.Add(new Border
            {
                Background = Hex("#F3F8FC"), BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 11, 14, 11), Margin = new Thickness(0, 2, 0, 12),
                Child = tb,
            });
        }

        void AddQuote(List<string> paras)
        {
            _afterH1 = false;
            var sp = new StackPanel();
            // 한 줄 전체가 **굵게** 인 인용 = 강조 상자 (기본 흐름 등): 조금 크게
            bool flow = paras.Count == 1 && Regex.IsMatch(paras[0], @"^\*\*[^*]+\*\*$");
            foreach (var p in paras) { var tb = Text(p, flow ? 18 : 15, FontWeights.Normal); tb.Margin = new Thickness(0, sp.Children.Count > 0 ? 4 : 0, 0, 0); sp.Children.Add(tb); }
            _doc.Children.Add(new Border
            {
                Background = Tint, BorderBrush = Hex("#2987AE"), BorderThickness = new Thickness(3, 0, 0, 0), CornerRadius = new CornerRadius(0, 6, 6, 0),
                Padding = flow ? new Thickness(20, 16, 20, 16) : new Thickness(14, 11, 14, 11), Margin = new Thickness(0, 4, 0, 14), Child = sp,
            });
        }

        /// <summary>목록: 들여쓰기 2칸 = 한 단계. 번호 목록은 단계마다 1 부터</summary>
        void AddList(List<string> lines)
        {
            _afterH1 = false;
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            var counters = new Dictionary<int, int>();
            foreach (var l in lines)
            {
                var m = Regex.Match(l, @"^(\s*)(- |\d+\. )(.*)$");
                int level = m.Groups[1].Length / 2;
                bool numbered = m.Groups[2].Value != "- ";
                foreach (var k in counters.Keys.Where(k => k > level).ToList()) counters.Remove(k); // 더 깊은 단계는 새로
                counters[level] = numbered ? (counters.TryGetValue(level, out var n) ? n : 0) + 1 : 0;
                var row = new Grid { Margin = new Thickness(level * 24 + 4, 1, 0, 1) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var mark = Text(numbered ? counters[level] + "." : level == 0 ? "•" : "◦", 15, FontWeights.Normal);
                var text = Text(m.Groups[3].Value, 15, FontWeights.Normal);
                Grid.SetColumn(text, 1);
                row.Children.Add(mark); row.Children.Add(text);
                sp.Children.Add(row);
            }
            _doc.Children.Add(sp);
        }

        /// <summary>표: 첫 줄 = 머리, 첫 칸 30% (진하게), 짝수 줄 바탕색</summary>
        void AddTable(List<List<string>> rows)
        {
            _afterH1 = false;
            if (rows.Count == 0) return;
            int cols = rows.Max(r => r.Count);
            var g = new Grid();
            for (int c = 0; c < cols; c++)
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c == 0 ? 3 * Math.Max(1, cols - 1) : 7, GridUnitType.Star) });
            for (int r = 0; r < rows.Count; r++)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var bg = r == 0 ? Hex("#EAF2F8") : r % 2 == 0 ? Hex("#F8FBFD") : Brushes.White;
                for (int c = 0; c < cols; c++)
                {
                    string s = c < rows[r].Count ? rows[r][c] : "";
                    var tb = Text(s, 14, r == 0 || c == 0 ? FontWeights.SemiBold : FontWeights.Normal);
                    if (r == 0 || c == 0) tb.Foreground = CellInk;
                    tb.LineHeight = 21.7;
                    var cell = new Border { Child = tb, Background = bg, Padding = new Thickness(12, 7, 12, 7), BorderBrush = Line, BorderThickness = new Thickness(0, r == 0 ? 0 : 1, 0, 0) };
                    Grid.SetRow(cell, r); Grid.SetColumn(cell, c);
                    g.Children.Add(cell);
                }
            }
            _doc.Children.Add(new Border
            {
                BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 4, 0, 14),
                Child = g, ClipToBounds = true,
            });
        }

        /// <summary>**굵게**·`코드` 가 든 한 줄 → 줄바꿈 되는 TextBlock</summary>
        static TextBlock Text(string s, double size, FontWeight weight)
        {
            var tb = new TextBlock { FontSize = size, FontWeight = weight, Foreground = Ink, TextWrapping = TextWrapping.Wrap, LineHeight = Math.Round(size * 1.7) };
            foreach (Match t in Regex.Matches(s, @"\*\*(.+?)\*\*|`([^`]+)`|[^*`]+|[*`]"))
            {
                if (t.Groups[1].Success) tb.Inlines.Add(new Bold(new Run(t.Groups[1].Value)));
                else if (t.Groups[2].Success) tb.Inlines.Add(new Run(t.Groups[2].Value) { FontFamily = Mono, FontSize = size * 0.88, Foreground = CellInk, Background = Hex("#EDF2F6") });
                else tb.Inlines.Add(new Run(t.Value));
            }
            return tb;
        }

        static SolidColorBrush Hex(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        /// <summary>exe 옆의 텍스트 파일을 읽음. 없으면 안내 문구</summary>
        static string ReadText(string name)
        {
            try { return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name)); }
            catch { return name + " 를 찾을 수 없습니다 (프로그램 폴더에 함께 배포해야 합니다)."; }
        }
    }
}
