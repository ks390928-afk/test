using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DxfScene.Core;
using UnityEngine;

namespace DxfScene.Runtime
{
    /// <summary>
    /// 단독 실행 앱 본체: 파일 열기 → 층/안 선택 → 3D 생성 → 보기
    /// 빈 씬에서도 자동으로 생성된다 (RuntimeInitializeOnLoadMethod)
    /// </summary>
    public class DxfViewerApp : MonoBehaviour
    {
        enum State { Start, Loading, Setup, Building, View }

        State _state = State.Start;
        string _path = "";
        string _status = "";
        string _error;
        RuleSet _rules;
        DxfSceneBuilder _builder;
        SceneModel _model;
        readonly SceneRenderer _renderer = new SceneRenderer();
        CameraController _cam;
        Task _task;
        Texture2D _overview;
        Color32[] _overviewPixels;
        int _ovW, _ovH;
        Bounds2 _ovBounds;

        // 층/안 선택 UI 상태
        readonly Dictionary<Region, string> _floorText = new Dictionary<Region, string>();
        readonly Dictionary<Region, string> _offX = new Dictionary<Region, string>(), _offY = new Dictionary<Region, string>();
        readonly Dictionary<int, Region> _chosen = new Dictionary<int, Region>();
        Vector2 _scroll, _scroll2;
        readonly Dictionary<string, bool> _catOn = new Dictionary<string, bool>();
        readonly Dictionary<int, bool> _floorOn = new Dictionary<int, bool>();
        Rect _panel;
        float _ui = 1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (FindObjectOfType<DxfViewerApp>() != null) return;
            new GameObject("DxfViewerApp").AddComponent<DxfViewerApp>();
        }

        void Start()
        {
            Application.targetFrameRate = 60;
            SetupSceneBasics();
            // 명령줄 인수로 파일 지정 가능: <실행 파일>.exe "C:\a.dxf"
            var args = Environment.GetCommandLineArgs();
            var arg = args.Skip(1).FirstOrDefault(a => a.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase) || a.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase));
            if (arg != null && File.Exists(arg)) { _path = arg; StartLoad(); }
        }

        // 카메라, 조명 등 기본 환경
        void SetupSceneBasics()
        {
            var cam = Camera.main;
            if (cam == null)
            {
                var go = new GameObject("Main Camera") { tag = "MainCamera" };
                cam = go.AddComponent<Camera>();
            }
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.86f, 0.89f, 0.92f);
            _cam = cam.GetComponent<CameraController>();
            if (_cam == null) _cam = cam.gameObject.AddComponent<CameraController>();
            _cam.Frame(new Bounds(Vector3.zero, Vector3.one * 50));

            if (FindObjectOfType<Light>() == null)
            {
                var l = new GameObject("Sun").AddComponent<Light>();
                l.type = LightType.Directional;
                l.intensity = 1.0f;
                l.shadows = LightShadows.Soft;
                l.transform.rotation = Quaternion.Euler(55, -35, 0);
            }
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.55f, 0.57f, 0.6f);
            QualitySettings.shadowDistance = 400;
        }

        // ------------------------------------------------------------
        // 읽기 / 생성 (백그라운드)
        // ------------------------------------------------------------
        void StartLoad()
        {
            _error = null;
            try
            {
                _rules = RuleSet.LoadFile(Path.Combine(Application.streamingAssetsPath, "DxfRules.json"));
            }
            catch (Exception e) { _error = "규칙 파일 읽기 실패: " + e.Message; return; }

            _renderer.Clear();
            _state = State.Loading;
            _status = "읽기 시작…";
            var path = _path;
            var b = new DxfSceneBuilder(_rules);
            _task = Task.Run(() =>
            {
                b.Analyze(path, s => _status = s);
                _status = "개요도 작성 중…";
                MakeOverviewPixels(b);
            });
            _builder = b;
        }

        void StartBuild()
        {
            var sel = new Dictionary<int, Region>(_chosen);
            foreach (var r in _builder.Regions)
            {
                r.Offset = new Vec2(ParseF(_offX.TryGetValue(r, out var x) ? x : "0"), ParseF(_offY.TryGetValue(r, out var y) ? y : "0"));
            }
            _state = State.Building;
            _status = "3D 생성 중…";
            _task = Task.Run(() => { _model = _builder.Build(sel, s => _status = s); });
        }

        void Update()
        {
            if (_task == null || !_task.IsCompleted) return;
            var t = _task; _task = null;
            if (t.IsFaulted)
            {
                var ex = t.Exception?.GetBaseException();
                _error = "오류: " + ex?.Message;
                Debug.LogException(ex);
                _state = State.Start;
                return;
            }
            if (_state == State.Loading) OnAnalyzed();
            else if (_state == State.Building) OnBuilt();
        }

        void OnAnalyzed()
        {
            if (_overviewPixels != null)
            {
                if (_overview != null) Destroy(_overview);
                _overview = new Texture2D(_ovW, _ovH, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
                _overview.SetPixels32(_overviewPixels);
                _overview.Apply();
            }
            _floorText.Clear(); _offX.Clear(); _offY.Clear(); _chosen.Clear();
            foreach (var r in _builder.Regions)
            {
                _floorText[r] = r.Floor.HasValue ? SceneRenderer.FloorName(r.Floor.Value) : "";
                _offX[r] = "0"; _offY[r] = "0";
            }
            RefreshChoices();
            if (_builder.Regions.Count == 0) { _error = "도형을 찾을 수 없습니다"; _state = State.Start; return; }

            // 고를 것이 없으면 (층을 모두 알고 안도 없음) 바로 생성
            bool simple = _builder.NeedFloorInput().Count == 0 && _builder.CandidatesByFloor().All(kv => kv.Value.Count == 1);
            if (simple && _builder.Regions.Count == 1) StartBuild();
            else _state = State.Setup;
        }

        void OnBuilt()
        {
            _renderer.Build(_model);
            _catOn.Clear(); _floorOn.Clear();
            foreach (var c in _rules.Categories) _catOn[c.Id] = c.Visible;
            foreach (var f in _model.Floors) _floorOn[f.Floor] = true;
            var b = _model.Bounds;
            if (b.Valid)
            {
                float top = (float)(_model.Floors.Count > 0 ? _model.Floors.Max(f => f.Elevation) + _rules.StoryHeight : 5);
                _cam.Frame(new Bounds(new Vector3((float)b.Center.X, top * 0.3f, (float)b.Center.Y), new Vector3((float)b.Width, top, (float)b.Height)));
            }
            _state = State.View;
        }

        // 층 입력 → 층별 후보 갱신, 각 층에서 아직 고르지 않았으면 첫 번째 후보
        void RefreshChoices()
        {
            foreach (var r in _builder.Regions) r.UserFloor = ParseFloor(_floorText.TryGetValue(r, out var s) ? s : "");
            var cands = _builder.CandidatesByFloor();
            foreach (var k in _chosen.Keys.ToList())
                if (!cands.ContainsKey(k) || !cands[k].Contains(_chosen[k])) _chosen.Remove(k);
            foreach (var kv in cands)
                if (!_chosen.ContainsKey(kv.Key)) _chosen[kv.Key] = kv.Value[0];
        }

        // ------------------------------------------------------------
        // 개요도 (2D 축소 그림) 생성 - 백그라운드에서 픽셀만 계산
        // ------------------------------------------------------------
        void MakeOverviewPixels(DxfSceneBuilder b)
        {
            var bb = Bounds2.Empty;
            foreach (var r in b.Regions) bb.Add(r.Bounds);
            if (!bb.Valid) { _overviewPixels = null; return; }
            bb = bb.Expand(Math.Max(bb.Width, bb.Height) * 0.02);
            int maxSide = 1024;
            double scale = maxSide / Math.Max(bb.Width, bb.Height);
            int w = Math.Max(16, (int)(bb.Width * scale)), h = Math.Max(16, (int)(bb.Height * scale));
            var px = new Color32[w * h];
            var bg = new Color32(250, 250, 250, 255);
            for (int i = 0; i < px.Length; i++) px[i] = bg;
            var ink = new Color32(60, 60, 70, 255);
            foreach (var m in b.Drawing.Marks)
            {
                if (!m.IsSegment) continue;
                Line(px, w, h, (m.A.X - bb.MinX) * scale, (m.A.Y - bb.MinY) * scale, (m.B.X - bb.MinX) * scale, (m.B.Y - bb.MinY) * scale, ink);
            }
            _overviewPixels = px; _ovW = w; _ovH = h; _ovBounds = bb;
        }

        static void Line(Color32[] px, int w, int h, double x0, double y0, double x1, double y1, Color32 c)
        {
            int n = (int)Math.Ceiling(Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)));
            if (n > 4000) n = 4000;
            for (int i = 0; i <= n; i++)
            {
                double t = n == 0 ? 0 : (double)i / n;
                int x = (int)(x0 + (x1 - x0) * t), y = (int)(y0 + (y1 - y0) * t);
                if (x >= 0 && y >= 0 && x < w && y < h) px[y * w + x] = c;
            }
        }

        // ------------------------------------------------------------
        // UI (IMGUI)
        // ------------------------------------------------------------
        void OnGUI()
        {
            _ui = Mathf.Max(1f, Screen.height / 1080f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(_ui, _ui, 1));
            float sw = Screen.width / _ui, sh = Screen.height / _ui;
            GUI.skin.label.fontSize = GUI.skin.button.fontSize = GUI.skin.toggle.fontSize = GUI.skin.textField.fontSize = 14;

            switch (_state)
            {
                case State.Start: DrawStart(sw, sh); break;
                case State.Loading:
                case State.Building: DrawBusy(sw, sh); break;
                case State.Setup: DrawSetup(sw, sh); break;
                case State.View: DrawView(sw, sh); break;
            }
            // 패널 위에서는 카메라 조작 끔
            var mp = Event.current.mousePosition;
            _cam.InputEnabled = _state == State.View && !_panel.Contains(mp);
        }

        void DrawStart(float sw, float sh)
        {
            _panel = new Rect(sw / 2 - 320, sh / 2 - 110, 640, 220);
            GUILayout.BeginArea(_panel, GUI.skin.box);
            GUILayout.Label("Layout Converter (Unity 판)", Bold(20));
            GUILayout.Space(8);
            if (GUILayout.Button("파일 열기…", GUILayout.Height(36)))
            {
                var p = NativeFileDialog.OpenCadFile();
                if (!string.IsNullOrEmpty(p)) { _path = p; StartLoad(); }
            }
            GUILayout.Space(6);
            GUILayout.Label("또는 경로 입력:");
            GUILayout.BeginHorizontal();
            _path = GUILayout.TextField(_path, GUILayout.Width(520));
            if (GUILayout.Button("읽기")) { if (File.Exists(_path)) StartLoad(); else _error = "파일을 찾을 수 없습니다"; }
            GUILayout.EndHorizontal();
            if (_error != null) GUILayout.Label(_error, Colored(Color.red));
            GUILayout.EndArea();
        }

        void DrawBusy(float sw, float sh)
        {
            _panel = new Rect(sw / 2 - 260, sh / 2 - 40, 520, 80);
            GUILayout.BeginArea(_panel, GUI.skin.box);
            GUILayout.Label(Path.GetFileName(_path), Bold(15));
            GUILayout.Label(_status + new string('.', (int)(Time.time * 2) % 4));
            GUILayout.EndArea();
        }

        // 층/안 선택 화면
        void DrawSetup(float sw, float sh)
        {
            float lw = 520;
            _panel = new Rect(10, 10, lw, sh - 20);
            GUILayout.BeginArea(_panel, GUI.skin.box);
            GUILayout.Label("층·안 확인", Bold(18));
            GUILayout.Label("도면 안의 영역을 검출했습니다. 오른쪽 그림의 번호와 대응합니다.\n" +
                            "· 층이 비어 있는 영역은 층을 입력하세요 (예: 1, 2, B1)\n" +
                            "· 같은 층에 영역이 여러 개 있으면 사용할 안을 선택하세요\n" +
                            "· 필요 없는 영역은 체크를 해제하세요", Wrap());
            _scroll = GUILayout.BeginScrollView(_scroll);
            bool changed = false;
            foreach (var r in _builder.Regions)
            {
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.BeginHorizontal();
                bool inc = GUILayout.Toggle(r.Include, $" #{r.Index}", GUILayout.Width(60));
                if (inc != r.Include) { r.Include = inc; changed = true; }
                string det = r.Floor.HasValue && r.FloorLabel != null ? $"층: “{Short(r.FloorLabel)}”" : r.AltLabel != null ? "" : "층: 자동 인식 실패";
                if (r.AltLabel != null) det += $"  안: “{Short(r.AltLabel)}”";
                GUILayout.Label(det, Wrap());
                GUILayout.EndHorizontal();
                if (r.Include)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("층", GUILayout.Width(24));
                    var old = _floorText[r];
                    bool missing = !ParseFloor(old).HasValue;
                    var prev = GUI.backgroundColor;
                    if (missing) GUI.backgroundColor = new Color(1f, 0.6f, 0.6f);
                    _floorText[r] = GUILayout.TextField(old, GUILayout.Width(50));
                    GUI.backgroundColor = prev;
                    if (_floorText[r] != old) changed = true;
                    GUILayout.Label("위치 보정 X", GUILayout.Width(70));
                    _offX[r] = GUILayout.TextField(_offX[r], GUILayout.Width(50));
                    GUILayout.Label("Y", GUILayout.Width(14));
                    _offY[r] = GUILayout.TextField(_offY[r], GUILayout.Width(50));
                    GUILayout.Label("m");
                    GUILayout.EndHorizontal();
                }
                GUILayout.EndVertical();
            }
            if (changed) RefreshChoices();

            // 같은 층에 후보가 여럿 → 안 선택
            var cands = _builder.CandidatesByFloor();
            foreach (var kv in cands.Where(k => k.Value.Count > 1))
            {
                GUILayout.Space(6);
                GUILayout.Label($"{SceneRenderer.FloorName(kv.Key)} 안 선택", Bold(15));
                foreach (var r in kv.Value)
                {
                    bool on = _chosen.TryGetValue(kv.Key, out var cur) && cur == r;
                    string name = r.AltLabel != null ? $"#{r.Index} “{Short(r.AltLabel)}”" : $"#{r.Index}";
                    if (GUILayout.Toggle(on, " " + name) && !on) _chosen[kv.Key] = r;
                }
            }
            GUILayout.EndScrollView();

            var need = _builder.NeedFloorInput();
            if (need.Count > 0) GUILayout.Label($"층이 입력되지 않은 영역이 있습니다: {string.Join(", ", need.Select(r => "#" + r.Index))}", Colored(new Color(0.8f, 0.1f, 0.1f)));
            GUILayout.BeginHorizontal();
            GUI.enabled = need.Count == 0 && _chosen.Count > 0;
            if (GUILayout.Button("3D 생성", GUILayout.Height(36))) StartBuild();
            GUI.enabled = true;
            if (GUILayout.Button("뒤로", GUILayout.Height(36), GUILayout.Width(80))) _state = State.Start;
            GUILayout.EndHorizontal();
            GUILayout.EndArea();

            DrawOverview(new Rect(lw + 20, 10, sw - lw - 30, sh - 20));
        }

        // 개요도 + 영역 사각형/번호
        void DrawOverview(Rect area)
        {
            GUI.Box(area, GUIContent.none);
            if (_overview == null) return;
            float s = Mathf.Min(area.width / _ovW, area.height / _ovH);
            var img = new Rect(area.x + (area.width - _ovW * s) / 2, area.y + (area.height - _ovH * s) / 2, _ovW * s, _ovH * s);
            GUI.DrawTexture(img, _overview);
            double k = _ovW / _ovBounds.Width;
            foreach (var r in _builder.Regions)
            {
                // 도면 Y 는 위쪽이 + → 화면 Y 로 뒤집기
                float x0 = img.x + (float)((r.Bounds.MinX - _ovBounds.MinX) * k) * s;
                float x1 = img.x + (float)((r.Bounds.MaxX - _ovBounds.MinX) * k) * s;
                float y0 = img.yMax - (float)((r.Bounds.MaxY - _ovBounds.MinY) * k) * s;
                float y1 = img.yMax - (float)((r.Bounds.MinY - _ovBounds.MinY) * k) * s;
                bool chosen = _chosen.ContainsValue(r);
                var col = !r.Include ? new Color(0.6f, 0.6f, 0.6f) : chosen ? new Color(0.1f, 0.55f, 0.2f) : new Color(0.9f, 0.5f, 0.1f);
                DrawFrame(new Rect(x0, y0, x1 - x0, y1 - y0), col, chosen ? 3 : 2);
                var st = Bold(18); st.normal.textColor = col;
                string f = r.EffectiveFloor.HasValue ? SceneRenderer.FloorName(r.EffectiveFloor.Value) : "?";
                GUI.Label(new Rect(x0 + 4, y0 + 2, 200, 26), $"#{r.Index} ({f})", st);
            }
        }

        // 3D 보기 화면
        void DrawView(float sw, float sh)
        {
            _panel = new Rect(10, 10, 300, sh - 20);
            GUILayout.BeginArea(_panel, GUI.skin.box);
            GUILayout.Label(Path.GetFileName(_path), Bold(14));
            _scroll2 = GUILayout.BeginScrollView(_scroll2);
            GUILayout.Label("층", Bold(14));
            foreach (var f in _model.Floors)
            {
                bool on = _floorOn[f.Floor];
                bool n = GUILayout.Toggle(on, $" {SceneRenderer.FloorName(f.Floor)}  (영역 #{f.Region.Index})");
                if (n != on) { _floorOn[f.Floor] = n; _renderer.SetFloorVisible(f.Floor, n); }
            }
            GUILayout.Space(6);
            GUILayout.Label("요소", Bold(14));
            var counts = _model.CountByCategory();
            foreach (var c in _rules.Categories)
            {
                if (!counts.TryGetValue(c.Id, out int cnt)) continue;
                bool on = _catOn[c.Id];
                GUILayout.BeginHorizontal();
                ColorUtility.TryParseHtmlString(c.Color, out var col);
                var prev = GUI.color; GUI.color = col;
                GUILayout.Label("■", GUILayout.Width(16));
                GUI.color = prev;
                bool n = GUILayout.Toggle(on, $" {c.Name} ({cnt})");
                GUILayout.EndHorizontal();
                if (n != on) { _catOn[c.Id] = n; _renderer.SetCategoryVisible(c.Id, n); }
            }
            GUILayout.EndScrollView();
            GUILayout.Label("오른쪽 드래그: 회전 / 가운데 드래그·Shift+오른쪽: 이동\n휠: 확대·축소 / WASD QE: 이동 / F: 전체 보기", Wrap(12));
            if (GUILayout.Button("층·안 다시 선택")) { _renderer.Clear(); _state = State.Setup; }
            if (GUILayout.Button("규칙 다시 읽고 재분석")) StartLoad();
            if (GUILayout.Button("다른 파일 열기")) { _renderer.Clear(); _state = State.Start; }
            GUILayout.EndArea();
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

        static double ParseF(string s) => double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
        static string Short(string s) => s.Length > 24 ? s.Substring(0, 24) + "…" : s;

        static GUIStyle Bold(int size) => new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = FontStyle.Bold };
        static GUIStyle Wrap(int size = 13) => new GUIStyle(GUI.skin.label) { wordWrap = true, fontSize = size };
        static GUIStyle Colored(Color c) { var s = new GUIStyle(GUI.skin.label) { wordWrap = true }; s.normal.textColor = c; return s; }

        static void DrawFrame(Rect r, Color c, float t)
        {
            var prev = GUI.color; GUI.color = c;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, t), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x, r.yMax - t, r.width, t), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x, r.y, t, r.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.xMax - t, r.y, t, r.height), Texture2D.whiteTexture);
            GUI.color = prev;
        }
    }
}
