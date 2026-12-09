using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DxfScene.Core;

namespace DxfViewer.Wpf
{
    /// <summary>
    /// 분석 도우미 (오른쪽 패널): 분석 단계마다 실제 개수를 한 줄씩 타자 치듯 보이고,
    /// 3D 생성 뒤에는 판단이 애매한 블록·레이어를 하나씩 물어봄 (답은 기억해 다음부터 먼저 적용)
    /// </summary>
    public sealed class AssistantPanel : Border
    {
        public event Action<Question> QuestionShown;     // 질문을 보임 (null = 질문 끝, 강조 끔)
        public event Action<Question, string> Answered;  // 답: 요소 Id / ignore / skip
        public event Action<Question> Later;             // [나중에] (이 도면을 여는 동안 다시 묻지 않음)
        public event Action Quiet;                       // [그만 묻기] (이 도면을 여는 동안 묻지 않음)
        public event Action ApplyRequested;              // [반영해서 다시 만들기]
        public event Action<int> RegionMentioned;        // 기록 줄의 영역 번호 (개요도에 틀을 그림)
        public event Action StoryFinished;               // 쌓인 기록을 모두 보임
        public event Action ManageRequested;             // 기억한 답 관리
        public event Action<bool> CollapsedChanged;

        static readonly Brush Navy = Frozen(Color.FromRgb(0x11, 0x24, 0x38));
        static readonly Brush BubbleBg = Frozen(Color.FromRgb(0xEE, 0xF3, 0xF8));
        static readonly Brush AskBg = Frozen(Color.FromRgb(0xFF, 0xF4, 0xE0));
        static readonly Brush UserBg = Frozen(Color.FromRgb(0x15, 0x65, 0xC0));
        static readonly Brush Gray = Frozen(Color.FromRgb(0x78, 0x90, 0x9C));
        static readonly Brush Green = Frozen(Color.FromRgb(0x2E, 0x7D, 0x32));
        static readonly Brush Red = Frozen(Color.FromRgb(0xC6, 0x28, 0x28));

        readonly DockPanel _open = new DockPanel();
        readonly Border _strip;                 // 접었을 때의 세로 띠
        readonly StackPanel _list = new StackPanel { Margin = new Thickness(0, 6, 0, 10) };
        readonly ScrollViewer _scroll;
        readonly TextBlock _busyText = new TextBlock { Foreground = Brushes.White, Opacity = 0.8, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        readonly TextBlock _pendingText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Red, Margin = new Thickness(0, 0, 0, 4) };
        readonly Button _applyButton = new Button { Content = "답을 반영해서 다시 만들기", Height = 30, FontWeight = FontWeights.Bold };
        readonly StackPanel _pendingPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };
        readonly TextBlock _learnedText = new TextBlock { Foreground = Brushes.DimGray, FontSize = 11 };

        // 타자 치듯 보일 줄 (차례대로)
        readonly Queue<Action> _queue = new Queue<Action>();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        TextBlock _typing; string _typingText; int _typed; int _pause;
        TextBlock _progress;                     // 회색 진행 줄 (같은 단계는 바꿔 씀)
        readonly DispatcherTimer _dots = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        int _dotN; string _busyLabel;

        // 질문
        RuleSet _rules;
        List<Question> _questions = new List<Question>();
        int _qIndex = -1;
        Border _card;
        bool _collapsed;

        public AssistantPanel()
        {
            Background = new SolidColorBrush(Color.FromRgb(0xFA, 0xFB, 0xFC));
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xCF, 0xD8, 0xDC));
            BorderThickness = new Thickness(1, 0, 0, 0);
            Width = 340;

            // 머리: 제목 + 진행 표시 + 접기
            var head = new DockPanel { Background = Navy, Height = 36 };
            var fold = new Button { Content = "▸", Width = 30, Background = Brushes.Transparent, Foreground = Brushes.White, BorderThickness = new Thickness(0), FontSize = 14, ToolTip = "접기" };
            fold.Click += (s, e) => SetCollapsed(true);
            DockPanel.SetDock(fold, Dock.Right);
            head.Children.Add(fold);
            var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
            title.Children.Add(new TextBlock { Text = "분석 도우미", Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            title.Children.Add(_busyText);
            head.Children.Add(title);
            DockPanel.SetDock(head, Dock.Top);
            _open.Children.Add(head);

            // 바닥: 반영 버튼 + 기억한 답
            var foot = new StackPanel { Margin = new Thickness(10, 6, 10, 8) };
            _pendingPanel.Children.Add(_pendingText);
            _pendingPanel.Children.Add(_applyButton);
            _applyButton.Click += (s, e) => ApplyRequested?.Invoke();
            foot.Children.Add(_pendingPanel);
            var manage = new Hyperlink(new Run("기억한 답 관리…")) { ToolTip = "질문에 답해 도면별로 기억한 답을 보거나 지움" };
            manage.Click += (s, e) => ManageRequested?.Invoke();
            var row = new DockPanel();
            var mt = new TextBlock(manage) { FontSize = 11 };
            DockPanel.SetDock(mt, Dock.Right);
            row.Children.Add(mt);
            row.Children.Add(_learnedText);
            foot.Children.Add(row);
            DockPanel.SetDock(foot, Dock.Bottom);
            _open.Children.Add(foot);

            _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list };
            _scroll.PreviewMouseDown += (s, e) => { if (_typing != null && e.ChangedButton == MouseButton.Left && e.ClickCount == 2) Flush(); };
            _open.Children.Add(_scroll);

            // 접었을 때: 세로 띠 (누르면 펼침)
            var stripText = new TextBlock { Text = "분석 도우미 ◂", Foreground = Brushes.White, FontWeight = FontWeights.Bold, LayoutTransform = new RotateTransform(-90), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
            _strip = new Border { Background = Navy, Child = stripText, Cursor = Cursors.Hand, Visibility = Visibility.Collapsed, ToolTip = "분석 도우미 펼치기" };
            _strip.MouseLeftButtonUp += (s, e) => SetCollapsed(false);

            var host = new Grid();
            host.Children.Add(_open);
            host.Children.Add(_strip);
            Child = host;

            _timer.Tick += (s, e) => Tick();
            _dots.Tick += (s, e) => { _dotN = (_dotN + 1) % 4; _busyText.Text = _busyLabel + new string('.', _dotN); };
            SetLearnedCount(0);
        }

        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        public bool IsCollapsed => _collapsed;

        public void SetCollapsed(bool on)
        {
            _collapsed = on;
            _open.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            _strip.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            Width = on ? 26 : 340;
            CollapsedChanged?.Invoke(on);
        }

        // ------------------------------------------------------------
        // 기록
        // ------------------------------------------------------------

        /// <summary>새 도면: 모두 지움</summary>
        public void Clear()
        {
            _queue.Clear(); _timer.Stop(); _typing = null; _progress = null; _card = null;
            _questions = new List<Question>(); _qIndex = -1;
            _list.Children.Clear();
            QuestionShown?.Invoke(null);
        }

        /// <summary>분석 중 표시 (머리의 점 움직임). null = 끝</summary>
        public void SetBusy(string label)
        {
            _busyLabel = label;
            if (label == null) { _dots.Stop(); _busyText.Text = ""; }
            else { _busyText.Text = label; _dots.Start(); }
        }

        /// <summary>회색 진행 줄 (바로 앞 줄도 진행 줄이면 바꿔 씀)</summary>
        public void Progress(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (_progress == null || _list.Children.Count == 0 || _list.Children[_list.Children.Count - 1] != _progress)
            {
                _progress = new TextBlock { Foreground = Gray, FontSize = 11, Margin = new Thickness(14, 2, 10, 2), TextWrapping = TextWrapping.Wrap };
                Add(_progress);
            }
            _progress.Text = "⋯ " + text;
        }

        /// <summary>진행 줄을 끝냄 (다음 진행은 새 줄)</summary>
        public void EndProgress() => _progress = null;

        public void Say(StoryLine l) => Enqueue(() => StartTyping(l));

        public void SayAll(IEnumerable<StoryLine> lines) { foreach (var l in lines) Say(l); Enqueue(() => { StoryFinished?.Invoke(); Next(); }); }

        public void Say(string text, string kind = "say") => Say(new StoryLine(text, kind));

        /// <summary>남은 기록을 모두 보인 뒤 이 줄을 바로 (타자 없이) 보임</summary>
        public void SayNow(string text, string kind = "say")
        {
            Flush();
            _progress = null;
            Add(Bubble(text, kind == "ask" ? AskBg : BubbleBg, Brushes.Black, false));
        }

        /// <summary>오류 (빨간 글자, 바로 보임)</summary>
        public void Error(string text)
        {
            Flush();
            Add(Bubble(text, Frozen(Color.FromRgb(0xFF, 0xEB, 0xEE)), Red, false));
        }

        void Enqueue(Action a)
        {
            _queue.Enqueue(a);
            if (_typing == null && !_timer.IsEnabled) _timer.Start();
        }

        /// <summary>남은 기록을 바로 모두 보임 (더블클릭)</summary>
        public void Flush()
        {
            if (_typing != null) { _typing.Text = _typingText; _typing = null; }
            while (_queue.Count > 0)
            {
                var a = _queue.Dequeue();
                a();
                if (_typing != null) { _typing.Text = _typingText; _typing = null; }
            }
            _timer.Stop();
            ScrollEnd();
        }

        void Tick()
        {
            if (_pause > 0) { _pause--; return; }
            if (_typing != null)
            {
                int step = Math.Max(1, (int)Math.Ceiling(_typingText.Length / 30.0)); // 한 줄 약 0.5초
                _typed = Math.Min(_typingText.Length, _typed + step);
                _typing.Text = _typingText.Substring(0, _typed) + (_typed < _typingText.Length ? "▍" : "");
                if (_typed >= _typingText.Length) { _typing = null; _pause = 8; }
                ScrollEnd();
                return;
            }
            Next();
        }

        void Next()
        {
            if (_typing != null) return;
            if (_queue.Count == 0) { _timer.Stop(); return; }
            _queue.Dequeue()();
            if (!_timer.IsEnabled && (_typing != null || _queue.Count > 0)) _timer.Start();
        }

        void StartTyping(StoryLine l)
        {
            _progress = null;
            var bg = l.Kind == "ask" ? AskBg : BubbleBg;
            var b = Bubble("", bg, Brushes.Black, false);
            Add(b);
            _typing = (TextBlock)b.Child; _typingText = l.Text; _typed = 0;
            if (l.Region >= 0) RegionMentioned?.Invoke(l.Region);
        }

        static Border Bubble(string text, Brush bg, Brush fg, bool right) => new Border
        {
            Background = bg, CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 6, 9, 6),
            Margin = right ? new Thickness(60, 3, 10, 3) : new Thickness(10, 3, 24, 3),
            HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            Child = new TextBlock { Text = text, Foreground = fg, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 18 },
        };

        void Add(UIElement e) { _list.Children.Add(e); ScrollEnd(); }

        void ScrollEnd() => Dispatcher.BeginInvoke(new Action(() => _scroll.ScrollToEnd()), DispatcherPriority.Background);

        // ------------------------------------------------------------
        // 질문
        // ------------------------------------------------------------

        /// <summary>답하지 않은 질문 카드를 닫음 (3D 를 다시 만들 때)</summary>
        public void EndQuestions()
        {
            var q = Current;
            if (_card != null && q != null) CloseCard($"질문 {_qIndex + 1}: {q.Text} (3D 를 다시 만들어 닫음)");
            _card = null; _questions = new List<Question>(); _qIndex = -1;
        }

        /// <summary>3D 생성 뒤의 질문 (앞의 기록을 다 보인 뒤 첫 질문)</summary>
        public void SetQuestions(List<Question> qs, RuleSet rules)
        {
            _rules = rules;
            _questions = qs ?? new List<Question>();
            _qIndex = -1;
            if (_questions.Count > 0) Enqueue(() => { ShowQuestion(0); Next(); });
        }

        public Question Current => _qIndex >= 0 && _qIndex < _questions.Count ? _questions[_qIndex] : null;

        void ShowQuestion(int i)
        {
            _qIndex = i;
            if (i >= _questions.Count)
            {
                _card = null;
                QuestionShown?.Invoke(null);
                Say("질문은 여기까지입니다. 3D 화면에서 결과를 확인해 주세요.");
                return;
            }
            var q = _questions[i];
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = $"질문 {i + 1} / {_questions.Count}", Foreground = Gray, FontSize = 11 });
            sp.Children.Add(new TextBlock { Text = q.Text, FontWeight = FontWeights.Bold, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) });
            sp.Children.Add(new TextBlock { Text = q.Detail, Foreground = Brushes.DimGray, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = "3D 화면에서 빨간 선 = 해당 선, 노란색 깜빡임 = 지금 만든 물체", Foreground = Gray, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            if (q.Suggest != null)
                sp.Children.Add(new TextBlock { Text = $"추천: {Insight.AnswerName(_rules, q.Suggest)} — {q.SuggestWhy}", Foreground = Green, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var o in q.Options)
            {
                bool sug = o == q.Suggest;
                var b = new Button { Content = (sug ? "★ " : "") + Insight.AnswerName(_rules, o), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 6) };
                if (sug) { b.FontWeight = FontWeights.Bold; b.Background = Frozen(Color.FromRgb(0xE8, 0xF5, 0xE9)); b.BorderBrush = Green; }
                string ans = o;
                b.Click += (s, e) => Answer(q, ans);
                wrap.Children.Add(b);
            }
            sp.Children.Add(wrap);
            // 다른 요소 (목록에 없는 것)
            var other = new ComboBox { MinWidth = 150, ToolTip = "버튼에 없는 요소로 답하기" };
            other.Items.Add(new ComboBoxItem { Content = "다른 요소…", IsEnabled = false });
            foreach (var c in _rules.Categories.Where(c => !q.Options.Contains(c.Id) && c.Id != "Unknown" && c.Id != "Label" && c.Id != "Slab" && c.Id != "WallAuto" && c.Id != "EquipmentAuto"))
                other.Items.Add(new ComboBoxItem { Content = c.Name, Tag = c.Id });
            other.SelectedIndex = 0;
            other.SelectionChanged += (s, e) => { if (other.SelectedItem is ComboBoxItem it && it.Tag is string id) Answer(q, id); };
            var bottom = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            var later = new Button { Content = "나중에", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0), ToolTip = "이번에는 답하지 않고 다음 질문으로 (이 도면을 여는 동안 다시 묻지 않음, 기억하지 않음)" };
            later.Click += (s, e) => Skip(q);
            var look = new Button { Content = "위치 보기", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0), ToolTip = "3D 화면을 이 위치로" };
            look.Click += (s, e) => QuestionShown?.Invoke(q);
            DockPanel.SetDock(later, Dock.Right); DockPanel.SetDock(look, Dock.Right);
            bottom.Children.Add(later); bottom.Children.Add(look); bottom.Children.Add(other);
            sp.Children.Add(bottom);
            // 둘째 줄: [하나씩 묻기] (묶은 질문) … [그만 묻기]
            if (q.Parts != null)
                sp.Children.Add(new TextBlock { Text = string.Join(", ", q.Names), Foreground = Gray, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            var row2 = new DockPanel { Margin = new Thickness(0, 4, 0, 0), LastChildFill = false };
            var quiet = new Button { Content = "그만 묻기", Padding = new Thickness(8, 2, 8, 2), ToolTip = "남은 질문을 모두 닫고 이 도면을 여는 동안 더 묻지 않음" };
            quiet.Click += (s, e) => StopAsking(q);
            DockPanel.SetDock(quiet, Dock.Right);
            row2.Children.Add(quiet);
            if (q.Parts != null)
            {
                var split = new Button { Content = $"하나씩 묻기 ({q.Parts.Count}개)", Padding = new Thickness(8, 2, 8, 2), ToolTip = "레이어·블록마다 따로 답하기" };
                split.Click += (s, e) => Split(q);
                DockPanel.SetDock(split, Dock.Left);
                row2.Children.Add(split);
            }
            sp.Children.Add(row2);
            _card = new Border
            {
                Background = Brushes.White, BorderBrush = Frozen(Color.FromRgb(0x90, 0xA4, 0xAE)), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(10, 6, 10, 6), Child = sp,
            };
            Add(_card);
            QuestionShown?.Invoke(q);
        }

        void CloseCard(string summary)
        {
            if (_card == null) return;
            int i = _list.Children.IndexOf(_card);
            if (i >= 0) _list.Children[i] = new TextBlock { Text = summary, Foreground = Gray, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 2, 10, 2) };
            _card = null;
        }

        void Answer(Question q, string value)
        {
            if (Current != q) return;
            CloseCard($"질문 {_qIndex + 1}: {q.Text}");
            Add(Bubble(Insight.AnswerName(_rules, value), UserBg, Brushes.White, true));
            Answered?.Invoke(q, value);
            string what = Insight.Subject(q);
            string msg = value == LearnedRules.Ignore ? $"기억했습니다. 다음부터 {what} 은 3D 로 만들지 않습니다."
                       : value == LearnedRules.Skip ? $"기억했습니다. {what} 은 지금처럼 판단하고 다시 묻지 않겠습니다."
                       : $"기억했습니다. 다음부터 {what} 은 ‘{Insight.AnswerName(_rules, value)}’ 로 만듭니다.";
            Say(msg);
            Enqueue(() => { ShowQuestion(_qIndex + 1); Next(); });
        }

        void Skip(Question q)
        {
            if (Current != q) return;
            CloseCard($"질문 {_qIndex + 1}: {q.Text} (나중에)");
            Later?.Invoke(q);
            ShowQuestion(_qIndex + 1);
        }

        /// <summary>남은 질문을 모두 닫음 (이 도면을 여는 동안 더 묻지 않음)</summary>
        void StopAsking(Question q)
        {
            if (Current != q) return;
            CloseCard($"질문 {_qIndex + 1}: {q.Text} (그만 묻기)");
            _questions.RemoveRange(_qIndex, _questions.Count - _qIndex);
            Quiet?.Invoke();
            QuestionShown?.Invoke(null);
            Say("알겠습니다. 이 도면을 여는 동안에는 더 묻지 않겠습니다.");
        }

        /// <summary>묶은 질문을 원래 질문으로 나눠 하나씩 물음</summary>
        void Split(Question q)
        {
            if (Current != q || q.Parts == null) return;
            CloseCard($"질문 {_qIndex + 1}: {q.Text} (하나씩 묻기)");
            _questions.RemoveAt(_qIndex);
            _questions.InsertRange(_qIndex, q.Parts);
            ShowQuestion(_qIndex);
        }

        // ------------------------------------------------------------
        // 바닥
        // ------------------------------------------------------------

        /// <summary>아직 반영하지 않은 답 수 (0 = 반영 버튼 숨김)</summary>
        public void SetPending(int n)
        {
            _pendingPanel.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
            _pendingText.Text = $"반영하지 않은 답 {n}개 — 도면을 다시 읽어 3D 를 다시 만듭니다 (층·안 선택은 그대로).";
        }

        public void SetApplyEnabled(bool on) => _applyButton.IsEnabled = on;

        public void SetLearnedCount(int n) => _learnedText.Text = $"이 도면에 기억한 답 {n}개";
    }

    /// <summary>기억한 답 저장 위치: %AppData%\LayoutConverter\LearnedRules.json (도면별)</summary>
    public static class LearnedStore
    {
        public static string FilePath => Path.Combine(AppPaths.DataDir, "LearnedRules.json");
        public static LearnedBook Load() => LearnedBook.Load(FilePath);
        public static void Save(LearnedBook b) => b.Save(FilePath);
    }

    /// <summary>기억한 답 관리 창: 도면별 목록을 보고 하나씩 / 도면별로 지움 (지금 도면이 맨 위)</summary>
    public static class LearnedDialog
    {
        public static void Show(Window owner, RuleSet rules, string hash, string fileName)
        {
            var book = LearnedStore.Load();
            var list = new StackPanel();
            var w = new Window
            {
                Title = "기억한 답", Owner = owner, Width = 600, Height = 520, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            };
            void Fill()
            {
                list.Children.Clear();
                var cur = fileName != null ? book.Find(hash, fileName) : null;
                var entries = book.Drawings.OrderByDescending(e => e == cur).ThenByDescending(e => e.Updated, StringComparer.Ordinal).ToList();
                if (entries.Count == 0) list.Children.Add(new TextBlock { Text = "기억한 답이 없습니다.", Foreground = Brushes.Gray, Margin = new Thickness(4) });
                foreach (var e in entries)
                {
                    var head = new DockPanel { Margin = new Thickness(0, 10, 0, 2) };
                    var delAll = new Button { Content = "이 도면의 답 모두 지우기", Padding = new Thickness(8, 0, 8, 0) };
                    var entry = e;
                    delAll.Click += (s, ev) =>
                    {
                        if (MessageBox.Show(w, $"“{entry.File}” 의 답을 모두 지울까요?", "기억한 답", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                        book.Drawings.Remove(entry); LearnedStore.Save(book); Fill();
                    };
                    DockPanel.SetDock(delAll, Dock.Right);
                    head.Children.Add(delAll);
                    head.Children.Add(new TextBlock { Text = entry.File + (entry == cur ? "  (지금 도면)" : ""), FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = $"{entry.File}\n마지막으로 답한 때: {entry.Updated}" });
                    list.Children.Add(head);
                    var rows = entry.Rules.Blocks.Select(kv => ("block", kv.Key, kv.Value)).Concat(entry.Rules.Layers.Select(kv => ("layer", kv.Key, kv.Value))).ToList();
                    foreach (var (kind, name, value) in rows)
                    {
                        var row = new DockPanel { Margin = new Thickness(12, 1, 0, 1) };
                        var del = new Button { Content = "지우기", Padding = new Thickness(8, 0, 8, 0) };
                        del.Click += (s, ev) =>
                        {
                            entry.Rules.Set(kind, name, null);
                            if (entry.Rules.Count == 0) book.Drawings.Remove(entry);
                            LearnedStore.Save(book); Fill();
                        };
                        DockPanel.SetDock(del, Dock.Right);
                        row.Children.Add(del);
                        row.Children.Add(new TextBlock { Text = kind == "layer" ? "레이어" : "블록", Width = 50, Foreground = Brushes.DimGray });
                        row.Children.Add(new TextBlock { Text = name, Width = 240, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name });
                        row.Children.Add(new TextBlock { Text = "→ " + Insight.AnswerName(rules, value) });
                        list.Children.Add(row);
                    }
                }
            }
            Fill();
            var close = new Button { Content = "닫기", Padding = new Thickness(14, 3, 14, 3), IsCancel = true };
            close.Click += (s, e) => w.Close();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            buttons.Children.Add(close);
            var root = new DockPanel { Margin = new Thickness(12) };
            var note = new TextBlock { Text = "질문에 답한 내용입니다 (도면별). 같은 도면 (내용이 같거나 파일 이름이 같은 것) 을 열면 규칙 파일보다 먼저 적용됩니다. 지운 답은 다음에 도면을 읽을 때부터 적용되지 않습니다.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(note, Dock.Top); DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(note); root.Children.Add(buttons);
            root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            w.Content = root;
            w.ShowDialog();
        }
    }
}
