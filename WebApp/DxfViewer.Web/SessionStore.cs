using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using DxfScene.Core;

namespace DxfViewer.Web
{
    /// <summary>열린 도면 하나 (업로드한 파일 + 분석 결과 + 3D 생성 결과)</summary>
    public sealed class DrawingSession
    {
        public string Id;
        public string FileName;          // 원래 파일 이름
        public string FilePath;          // 서버 임시 파일
        public DateTime LastUsed = DateTime.UtcNow;

        // 상태: analyzing (읽는 중) / ready (층·안 선택 대기) / building (3D 생성 중) / built / error
        public volatile string State = "analyzing";
        public volatile string Message = "";
        public string Error;

        public RuleSet Rules;
        public DxfSceneBuilder Builder;
        public SceneModel Model;
        public byte[] SceneJson;          // 3D 생성 결과 (브라우저로 보낼 JSON, 캐시)
        public OverviewImage Overview;    // 개요도
        public System.Collections.Generic.List<(int Number, int SceneFloor, DxfScene.Core.Vec2 Origin, DxfScene.Core.Bounds2 Clip)> DraftFloors; // 마지막 Layout 출력의 층·원점 (Draft.json 용)
        public double DraftMinSize = 0.1;
        public DxfScene.Core.Export.LayoutDocument DraftDoc; // 마지막 Layout 출력 (Draft.json 머리를 같게)
        public string FileHash;           // 파일 내용 SHA-256 (기억한 답을 도면별로 찾음)
        public System.Collections.Generic.List<StoryLine> Story;      // 분석 도우미: 읽기·영역 검출 기록
        public System.Collections.Generic.List<StoryLine> BuildStory; // 분석 도우미: 3D 생성 기록
        public System.Collections.Generic.List<Question> Questions;   // 분석 도우미: 판단이 애매한 것
        public readonly System.Collections.Generic.HashSet<string> LaterKeys = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase); // [나중에] 를 누른 질문 (이 도면을 여는 동안 다시 묻지 않음)
        public volatile bool Quiet;       // [그만 묻기] (이 도면을 여는 동안 묻지 않음)
        public readonly object Lock = new object();
    }

    /// <summary>서버 설정 (appsettings.json 의 "LayoutConverter")</summary>
    public sealed class SessionOptions
    {
        public int MaxSessions = 4;            // 메모리에 남겨 둘 도면 수 (오래된 것부터 지움)
        public int SessionIdleMinutes = 120;   // 이 시간 동안 쓰지 않은 도면은 지움
        public int MaxConcurrentJobs = 1;      // 동시에 분석·3D 생성하는 도면 수 (큰 도면은 수 GB 메모리 사용)
        public string TempDir = "";            // 업로드 파일 임시 폴더 (비우면 %TEMP%\LayoutConverterWeb)
        public string LearnedRules = "";       // 기억한 답 파일 (도면별, 모든 사용자 공유). 비우면 %ProgramData%\LayoutConverter\LearnedRules.json (Linux: ~/.local/share/LayoutConverter)

        public static SessionOptions From(IConfiguration c)
        {
            var o = new SessionOptions();
            o.MaxSessions = Math.Max(1, c.GetValue("MaxSessions", o.MaxSessions));
            o.SessionIdleMinutes = Math.Max(1, c.GetValue("SessionIdleMinutes", o.SessionIdleMinutes));
            o.MaxConcurrentJobs = Math.Max(1, c.GetValue("MaxConcurrentJobs", o.MaxConcurrentJobs));
            o.TempDir = c.GetValue("TempDir", "") ?? "";
            o.LearnedRules = c.GetValue("LearnedRules", "") ?? "";
            return o;
        }
    }

    /// <summary>
    /// 열린 도면 목록. 메모리를 아끼려고 최근 MaxSessions 개만 남기고, 오래된 것·오래 쓰지 않은 것은 임시 파일과 함께 지운다.
    /// 분석·3D 생성은 MaxConcurrentJobs 개까지만 동시에 (나머지는 차례를 기다림).
    /// </summary>
    public sealed class SessionStore
    {
        readonly SessionOptions _opt;
        readonly ConcurrentDictionary<string, DrawingSession> _all = new ConcurrentDictionary<string, DrawingSession>();
        readonly string _dir;
        readonly SemaphoreSlim _jobs;
        readonly Timer _timer;

        public static string RulesPath => Path.Combine(AppContext.BaseDirectory, "DxfRules.json");

        /// <summary>기억한 답 파일 (도면별, 모든 사용자 공유)</summary>
        public string LearnedPath { get; }
        readonly object _learnLock = new object();

        public SessionStore(SessionOptions opt)
        {
            _opt = opt ?? new SessionOptions();
            _dir = string.IsNullOrWhiteSpace(_opt.TempDir) ? Path.Combine(Path.GetTempPath(), "LayoutConverterWeb") : _opt.TempDir;
            Directory.CreateDirectory(_dir);
            // 이름 바꾸기 전 임시 폴더 (%TEMP%\DxfViewerWeb) 가 남아 있으면 삭제
            try { string old = Path.Combine(Path.GetTempPath(), "DxfViewerWeb"); if (Directory.Exists(old)) Directory.Delete(old, true); }
            catch { /* 사용 중이면 그대로 */ }
            // 이전 실행에서 남은 임시 파일 정리 (세션은 메모리에만 있으므로 다시 쓸 수 없음)
            foreach (var f in Directory.GetFiles(_dir))
                try { File.Delete(f); } catch { /* 사용 중이면 그대로 */ }
            _jobs = new SemaphoreSlim(_opt.MaxConcurrentJobs);
            LearnedPath = !string.IsNullOrWhiteSpace(_opt.LearnedRules) ? _opt.LearnedRules
                : Path.Combine(Environment.GetFolderPath(OperatingSystem.IsWindows() ? Environment.SpecialFolder.CommonApplicationData : Environment.SpecialFolder.LocalApplicationData),
                               "LayoutConverter", "LearnedRules.json");
            _timer = new Timer(_ => Trim(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        }

        /// <summary>업로드 스트림을 임시 파일로 저장하고 새 세션을 만든다</summary>
        public async Task<DrawingSession> CreateAsync(string fileName, Stream body)
        {
            var s = new DrawingSession { Id = Guid.NewGuid().ToString("N"), FileName = Path.GetFileName(fileName ?? "drawing.dxf") };
            string ext = Path.GetExtension(s.FileName).ToLowerInvariant();
            if (ext != ".dxf" && ext != ".dwg") throw new InvalidDataException("DXF / DWG 파일만 열 수 있습니다");
            s.FilePath = Path.Combine(_dir, s.Id + ext);
            using (var f = File.Create(s.FilePath)) await body.CopyToAsync(f);
            _all[s.Id] = s;
            Trim();
            return s;
        }

        public DrawingSession Get(string id)
        {
            if (id == null || !_all.TryGetValue(id, out var s)) return null;
            s.LastUsed = DateTime.UtcNow;
            return s;
        }

        /// <summary>규칙을 읽고 도면 분석 (층·안 영역 검출) 을 백그라운드에서 시작</summary>
        public void StartAnalyze(DrawingSession s, double unitMm = 1)
        {
            lock (s.Lock)
            {
                s.State = "analyzing"; s.Message = "규칙 읽는 중…"; s.Error = null;
                s.Builder = null; s.Model = null; s.SceneJson = null; s.Overview = null;
            }
            Task.Run(async () =>
            {
                await WaitTurn(s);
                try
                {
                    s.Message = "규칙 읽는 중…";
                    var rules = RuleSet.LoadFile(RulesPath);
                    // 이 도면에 기억한 답 (질문에 답한 것, 규칙 파일보다 먼저). 도면은 파일 내용으로 찾고 없으면 같은 이름으로
                    if (s.FileHash == null) { s.Message = "도면 확인 중…"; s.FileHash = LearnedBook.FileHash(s.FilePath); }
                    rules.Learned = LoadBook().For(s.FileHash, s.FileName);
                    var b = new DxfSceneBuilder(rules);
                    b.Analyze(s.FilePath, m => s.Message = m, unitMm);
                    if (b.Regions.Count == 0) throw new InvalidDataException("도형을 찾을 수 없습니다");
                    var story = Insight.AnalyzeStory(b);
                    s.Message = "개요도 그리는 중…";
                    var ov = OverviewImage.Render(b);
                    lock (s.Lock) { s.Rules = rules; s.Builder = b; s.Overview = ov; s.Story = story; s.BuildStory = null; s.Questions = null; }
                    s.Message = $"영역 {b.Regions.Count}개 검출 (도형 {b.Drawing.EntityCount:N0}개)";
                    s.State = "ready";
                }
                catch (Exception ex) { Fail(s, "읽기 오류: " + ex.Message); }
                finally { _jobs.Release(); }
            });
        }

        /// <summary>선택한 영역으로 3D 생성을 백그라운드에서 시작</summary>
        public void StartBuild(DrawingSession s, System.Collections.Generic.Dictionary<int, Region> sel)
        {
            s.State = "building"; s.Message = "3D 생성 중…"; s.Error = null;
            Task.Run(async () =>
            {
                await WaitTurn(s);
                try
                {
                    s.Message = "3D 생성 중…";
                    var model = s.Builder.Build(sel, m => s.Message = m);
                    s.Message = "판단이 애매한 것 찾는 중…";
                    // 이미 답한 것 (반영 전 포함)·[나중에] 를 누른 것은 다시 묻지 않음
                    var asked = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    lock (s.Lock) asked.UnionWith(s.LaterKeys);
                    try { asked.UnionWith(LearnedFor(s).Keys()); } catch { }
                    var qs = s.Quiet ? new System.Collections.Generic.List<Question>() : Insight.Questions(model, s.Builder, Insight.MaxQuestions, asked);
                    var story = Insight.BuildStory(model, s.Builder, s.Quiet ? -1 : qs.Count);
                    s.Message = "화면용 데이터 만드는 중…";
                    var json = SceneWriter.Write(model, s.Rules, s.FileName);
                    lock (s.Lock) { s.Model = model; s.SceneJson = json; s.Questions = qs; s.BuildStory = story; }
                    s.Message = string.Join("  ", model.Log);
                    s.State = "built";
                }
                catch (Exception ex) { Fail(s, "생성 오류: " + ex.Message); }
                finally { _jobs.Release(); }
            });
        }

        // ---------------- 기억한 답 (도면별) ----------------

        public LearnedBook LoadBook() { lock (_learnLock) return LearnedBook.Load(LearnedPath); }

        /// <summary>이 도면의 기억한 답 (복사본)</summary>
        public LearnedRules LearnedFor(DrawingSession s) => LoadBook().For(s.FileHash, s.FileName);

        /// <summary>답 하나 기억 (value = null 이면 지움). 이 도면에 기억한 답 수를 돌려줌</summary>
        public int SetAnswer(DrawingSession s, string kind, string name, string value)
        {
            lock (_learnLock)
            {
                var book = LearnedBook.Load(LearnedPath);
                book.Set(s.FileHash, s.FileName, kind, name, value);
                book.Save(LearnedPath);
                return book.CountFor(s.FileHash, s.FileName);
            }
        }

        /// <summary>이 도면의 답을 모두 지움</summary>
        public void ClearAnswers(DrawingSession s)
        {
            lock (_learnLock)
            {
                var book = LearnedBook.Load(LearnedPath);
                var e = book.Find(s.FileHash, s.FileName);
                if (e == null) return;
                book.Drawings.Remove(e);
                book.Save(LearnedPath);
            }
        }

        /// <summary>다른 도면을 처리 중이면 차례를 기다림 (그동안 화면에 "대기 중" 표시)</summary>
        async Task WaitTurn(DrawingSession s)
        {
            if (_jobs.Wait(0)) return;
            var msg = s.Message;
            s.Message = "대기 중 (다른 도면 처리 중)…";
            await _jobs.WaitAsync();
            s.Message = msg;
        }

        static void Fail(DrawingSession s, string msg)
        {
            s.Error = msg;
            s.State = "error";
        }

        /// <summary>오래된 세션 정리 (처리 중인 것은 두고, 개수 초과·오래 쓰지 않은 것을 임시 파일과 함께 지움)</summary>
        void Trim()
        {
            var idle = DateTime.UtcNow.AddMinutes(-_opt.SessionIdleMinutes);
            var done = _all.Values.Where(x => x.State != "analyzing" && x.State != "building").OrderByDescending(x => x.LastUsed).ToList();
            var remove = done.Skip(_opt.MaxSessions).Concat(done.Where(x => x.LastUsed < idle)).Distinct().ToList();
            foreach (var old in remove)
            {
                _all.TryRemove(old.Id, out _);
                lock (old.Lock) { old.Builder = null; old.Model = null; old.SceneJson = null; old.Overview = null; }
                try { File.Delete(old.FilePath); } catch { /* 사용 중이면 다음에 */ }
            }
            // 큰 도면의 메모리를 바로 돌려줌
            if (remove.Count > 0)
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect();
            }
        }
    }
}
