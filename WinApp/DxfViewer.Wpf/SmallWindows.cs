using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace DxfViewer.Wpf
{
    /// <summary>한 줄 입력 창 (이름 입력 등). 취소하면 null</summary>
    public static class InputDialog
    {
        public static string Ask(Window owner, string title, string prompt, string initial)
        {
            var box = new TextBox { Text = initial ?? "", Margin = new Thickness(0, 6, 0, 10), MinWidth = 300 };
            var ok = new Button { Content = "확인", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
            var cancel = new Button { Content = "취소", Width = 80, IsCancel = true };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            var panel = new StackPanel { Margin = new Thickness(14) };
            panel.Children.Add(new TextBlock { Text = prompt });
            panel.Children.Add(box);
            panel.Children.Add(buttons);
            var w = new Window
            {
                Title = title, Content = panel, Owner = owner, SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            };
            ok.Click += (s, e) => w.DialogResult = true;
            w.Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
            return w.ShowDialog() == true ? box.Text : null;
        }
    }

    /// <summary>사용 설명서 창: 사용 방법 (MANUAL.md), 사용 조건 (LICENSE.txt), 제3자 소프트웨어 고지 (THIRD-PARTY-NOTICES.txt), 버전</summary>
    public sealed class ManualWindow : Window
    {
        public const string ProductName = "Layout Converter";

        public ManualWindow()
        {
            Title = "사용 설명서";
            Width = 860; Height = 760;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(new TextBlock { Text = ProductName, FontSize = 20, FontWeight = FontWeights.Bold });
            head.Children.Add(new TextBlock { Text = $"버전 {ver}", Foreground = Brushes.DimGray, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 3) });

            // 탭: 사용 방법 / 사용 조건 / 제3자 고지 (파일은 모두 exe 옆에 함께 배포됨)
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem
            {
                Header = "사용 방법",
                Content = new FlowDocumentScrollViewer { Document = Markdown(ReadText("MANUAL.md")), VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            });
            tabs.Items.Add(new TabItem { Header = "사용 조건", Content = TextPane("무료 배포 프로그램 (프리웨어) 입니다. 사용 조건 (LICENSE.txt) 전문:", ReadText("LICENSE.txt")) });
            tabs.Items.Add(new TabItem { Header = "제3자 소프트웨어 고지", Content = TextPane("이 프로그램이 사용하는 제3자 소프트웨어의 저작권 표시와 라이선스 (THIRD-PARTY-NOTICES.txt) 전문:", ReadText("THIRD-PARTY-NOTICES.txt")) });

            var close = new Button { Content = "닫기", Width = 80, IsCancel = true, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            close.Click += (s, e) => Close();

            var dock = new DockPanel { Margin = new Thickness(12) };
            DockPanel.SetDock(head, Dock.Top);
            DockPanel.SetDock(close, Dock.Bottom);
            dock.Children.Add(head);
            dock.Children.Add(close);
            dock.Children.Add(tabs);
            Content = dock;
        }

        /// <summary>설명 한 줄 + 읽기 전용 텍스트 (파일 전문)</summary>
        static UIElement TextPane(string caption, string text)
        {
            var dock = new DockPanel { Margin = new Thickness(6) };
            var cap = new TextBlock { Text = caption, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
            DockPanel.SetDock(cap, Dock.Top);
            dock.Children.Add(cap);
            dock.Children.Add(new TextBox
            {
                Text = text, IsReadOnly = true, FontFamily = new FontFamily("Consolas, Malgun Gothic"), FontSize = 12,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.NoWrap,
            });
            return dock;
        }

        /// <summary>MANUAL.md 의 간단한 마크다운 (#, ##, -, 1., 들여쓰기 2칸, **굵게**, `코드`) 을 FlowDocument 로</summary>
        static FlowDocument Markdown(string md)
        {
            var doc = new FlowDocument { FontFamily = new FontFamily("Malgun Gothic, Segoe UI"), FontSize = 14, PagePadding = new Thickness(16, 8, 16, 16), LineHeight = 22 };
            var stack = new List<(List list, int indent)>(); // 열린 목록
            foreach (var raw in md.Replace("\r", "").Split('\n'))
            {
                var m = Regex.Match(raw, @"^(\s*)(- |\d+\. )?(.*)$");
                int indent = m.Groups[1].Length;
                string item = m.Groups[2].Value, text = m.Groups[3].Value;
                if (item.Length == 0)
                {
                    stack.Clear();
                    if (text.Trim().Length == 0) continue;
                    var h = Regex.Match(text, @"^(#{1,2}) (.*)$");
                    var para = ToParagraph(h.Success ? h.Groups[2].Value : text);
                    if (h.Success)
                    {
                        bool h1 = h.Groups[1].Length == 1;
                        para.FontSize = h1 ? 20 : 16; para.FontWeight = FontWeights.Bold;
                        para.Margin = new Thickness(0, h1 ? 4 : 16, 0, 4);
                    }
                    else para.Margin = new Thickness(0, 2, 0, 6);
                    doc.Blocks.Add(para);
                    continue;
                }
                var marker = item == "- " ? TextMarkerStyle.Disc : TextMarkerStyle.Decimal;
                while (stack.Count > 0 && (stack[stack.Count - 1].indent > indent || (stack[stack.Count - 1].indent == indent && stack[stack.Count - 1].list.MarkerStyle != marker)))
                    stack.RemoveAt(stack.Count - 1);
                List list;
                if (stack.Count > 0 && stack[stack.Count - 1].indent == indent) list = stack[stack.Count - 1].list;
                else
                {
                    list = new List { MarkerStyle = marker, Margin = new Thickness(0, 2, 0, 4), Padding = new Thickness(22, 0, 0, 0) };
                    if (stack.Count > 0) stack[stack.Count - 1].list.ListItems.LastListItem.Blocks.Add(list); // 위 항목 안에 들여쓰기
                    else doc.Blocks.Add(list);
                    stack.Add((list, indent));
                }
                var p = ToParagraph(text); p.Margin = new Thickness(0);
                list.ListItems.Add(new ListItem(p));
            }
            return doc;
        }

        /// <summary>한 줄의 **굵게**·`코드` 를 Run 으로</summary>
        static Paragraph ToParagraph(string s)
        {
            var p = new Paragraph();
            foreach (Match t in Regex.Matches(s, @"\*\*(.+?)\*\*|`([^`]+)`|[^*`]+|[*`]"))
            {
                if (t.Groups[1].Success) p.Inlines.Add(new Bold(new Run(t.Groups[1].Value)));
                else if (t.Groups[2].Success) p.Inlines.Add(new Run(t.Groups[2].Value) { FontFamily = new FontFamily("Consolas"), Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF1, 0xF3)) });
                else p.Inlines.Add(new Run(t.Value));
            }
            return p;
        }

        /// <summary>exe 옆의 텍스트 파일을 읽음. 없으면 안내 문구</summary>
        static string ReadText(string name)
        {
            try { return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name)); }
            catch { return name + " 를 찾을 수 없습니다 (프로그램 폴더에 함께 배포해야 합니다)."; }
        }
    }
}
