using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
        public readonly object Lock = new object();
    }

    /// <summary>
    /// 열린 도면 목록. 메모리를 아끼려고 최근 MaxSessions 개만 남기고, 오래된 것은 임시 파일과 함께 지운다.
    /// </summary>
    public sealed class SessionStore
    {
        const int MaxSessions = 4;
        readonly ConcurrentDictionary<string, DrawingSession> _all = new ConcurrentDictionary<string, DrawingSession>();
        readonly string _dir = Path.Combine(Path.GetTempPath(), "DxfViewerWeb");

        public static string RulesPath => Path.Combine(AppContext.BaseDirectory, "DxfRules.json");

        public SessionStore()
        {
            Directory.CreateDirectory(_dir);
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
        public void StartAnalyze(DrawingSession s)
        {
            lock (s.Lock)
            {
                s.State = "analyzing"; s.Message = "규칙 읽는 중…"; s.Error = null;
                s.Builder = null; s.Model = null; s.SceneJson = null; s.Overview = null;
            }
            Task.Run(() =>
            {
                try
                {
                    var rules = RuleSet.LoadFile(RulesPath);
                    var b = new DxfSceneBuilder(rules);
                    b.Analyze(s.FilePath, m => s.Message = m);
                    if (b.Regions.Count == 0) throw new InvalidDataException("도형을 찾을 수 없습니다");
                    s.Message = "개요도 그리는 중…";
                    var ov = OverviewImage.Render(b);
                    lock (s.Lock) { s.Rules = rules; s.Builder = b; s.Overview = ov; }
                    s.Message = $"영역 {b.Regions.Count}개 검출 (도형 {b.Drawing.EntityCount:N0}개)";
                    s.State = "ready";
                }
                catch (Exception ex) { Fail(s, "읽기 오류: " + ex.Message); }
            });
        }

        /// <summary>선택한 영역으로 3D 생성을 백그라운드에서 시작</summary>
        public void StartBuild(DrawingSession s, System.Collections.Generic.Dictionary<int, Region> sel)
        {
            s.State = "building"; s.Message = "3D 생성 중…"; s.Error = null;
            Task.Run(() =>
            {
                try
                {
                    var model = s.Builder.Build(sel, m => s.Message = m);
                    s.Message = "화면용 데이터 만드는 중…";
                    var json = SceneWriter.Write(model, s.Rules, s.FileName);
                    lock (s.Lock) { s.Model = model; s.SceneJson = json; }
                    s.Message = string.Join("  ", model.Log);
                    s.State = "built";
                }
                catch (Exception ex) { Fail(s, "생성 오류: " + ex.Message); }
            });
        }

        static void Fail(DrawingSession s, string msg)
        {
            s.Error = msg;
            s.State = "error";
        }

        /// <summary>오래된 세션 정리 (임시 파일 삭제)</summary>
        void Trim()
        {
            foreach (var old in _all.Values.OrderByDescending(x => x.LastUsed).Skip(MaxSessions).ToList())
            {
                _all.TryRemove(old.Id, out _);
                try { File.Delete(old.FilePath); } catch { /* 사용 중이면 다음에 */ }
            }
        }
    }
}
