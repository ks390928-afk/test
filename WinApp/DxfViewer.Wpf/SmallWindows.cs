using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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

    /// <summary>정보·라이선스 창: 프로그램 이름·버전, 사용 조건 (LICENSE.txt), 제3자 소프트웨어 고지 (THIRD-PARTY-NOTICES.txt)</summary>
    public sealed class AboutWindow : Window
    {
        public const string ProductName = "Layout Converter";

        public AboutWindow()
        {
            Title = "정보·라이선스";
            Width = 720; Height = 640;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(new TextBlock { Text = ProductName, FontSize = 20, FontWeight = FontWeights.Bold });
            head.Children.Add(new TextBlock { Text = $"버전 {ver}", Foreground = Brushes.DimGray });
            head.Children.Add(new TextBlock
            {
                Text = "공장·건물 레이아웃 도면을 읽어 요소를 인식하고 Layout JSON 으로 변환합니다 (DXF·DWG 읽기 지원).\n"
                     + "무료 배포 프로그램 (프리웨어) 입니다. 사용 조건은 아래를 보십시오.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            });

            // 사용 조건 → 제3자 고지 순서로 한 칸에 표시 (두 파일 모두 exe 옆에 함께 배포됨)
            string text = ReadText("LICENSE.txt") + "\n\n" + ReadText("THIRD-PARTY-NOTICES.txt");
            var notices = new TextBox
            {
                Text = text, IsReadOnly = true, FontFamily = new FontFamily("Consolas, Malgun Gothic"), FontSize = 12,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.NoWrap,
            };
            var close = new Button { Content = "닫기", Width = 80, IsCancel = true, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            close.Click += (s, e) => Close();

            var dock = new DockPanel { Margin = new Thickness(12) };
            DockPanel.SetDock(head, Dock.Top);
            DockPanel.SetDock(close, Dock.Bottom);
            dock.Children.Add(head);
            dock.Children.Add(close);
            dock.Children.Add(notices);
            Content = dock;
        }

        /// <summary>exe 옆의 텍스트 파일을 읽음. 없으면 안내 문구</summary>
        static string ReadText(string name)
        {
            try { return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name)); }
            catch { return name + " 를 찾을 수 없습니다 (프로그램 폴더에 함께 배포해야 합니다)."; }
        }
    }
}
