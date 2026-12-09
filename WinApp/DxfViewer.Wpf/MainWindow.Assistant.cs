using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using DxfScene.Core;

namespace DxfViewer.Wpf
{
    /// <summary>메인 화면 중 분석 도우미 (오른쪽 패널) 와 이어지는 부분: 영역 틀 그리기, 질문 강조, 답 저장·반영</summary>
    public partial class MainWindow
    {
        static readonly Material MarkMaterial = MakeMarkMaterial();

        static Material MakeMarkMaterial()
        {
            var mg = new MaterialGroup();
            mg.Children.Add(new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(229, 57, 53))));
            mg.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(200, 30, 30)))); // 그늘에서도 잘 보이게
            mg.Freeze();
            return mg;
        }

        void InitAssistant()
        {
            Assistant.SetLearnedCount(0);
            Assistant.Say("도면 파일을 열면 읽는 과정과 찾은 것을 여기에 차례로 보여 드립니다. 3D 를 만든 뒤에는 판단이 애매한 것을 여쭤보고, 답은 도면별로 기억해 같은 도면을 다시 열 때 먼저 적용합니다.");
            Assistant.RegionMentioned += i =>
            {
                if (_ovReveal == null || _builder == null) return;
                _ovReveal.Add(i); _ovLatest = i;
                DrawOverviewFrames();
            };
            Assistant.StoryFinished += () =>
            {
                if (_ovReveal == null) return;
                _ovReveal = null; _ovLatest = -1;
                if (_builder != null) DrawOverviewFrames();
            };
            Assistant.QuestionShown += ShowQuestionMarks;
            Assistant.Answered += OnAnswered;
            Assistant.Later += q => { foreach (var n in q.Names) _laterKeys.Add(Insight.Key(q.Kind, n)); };
            Assistant.Quiet += () => _quiet = true;
            Assistant.ApplyRequested += async () => await ApplyLearned();
            Assistant.ManageRequested += () =>
            {
                string name = _path != null ? System.IO.Path.GetFileName(_path) : null;
                string before = LearnedStore.Load().For(_drawingHash, name).ToJsonBody();
                var rules = _rules ?? RuleSet.LoadFile(System.IO.Path.Combine(AppContext.BaseDirectory, "DxfRules.json"));
                LearnedDialog.Show(this, rules, _drawingHash, name);
                var after = LearnedStore.Load().For(_drawingHash, name);
                Assistant.SetLearnedCount(after.Count);
                if (after.ToJsonBody() != before && _builder != null) { _pendingAnswers++; Assistant.SetPending(_pendingAnswers); }
            };
        }

        /// <summary>질문 강조: 관련 물체 노란색 점멸 + 해당 선 빨간색 + 그 위치로 카메라 이동. q = null 이면 끔</summary>
        void ShowQuestionMarks(Question q)
        {
            _qMarks = null;
            if (_model == null) { ApplyVisibility(); return; }
            HighlightObjects(q != null && q.Objects.Count > 0 ? q.Objects : null); // ApplyVisibility 포함
            if (q == null) { ApplyVisibility(); return; }
            var b = q.Bounds;
            double diag = b.Valid ? Math.Sqrt(b.Width * b.Width + b.Height * b.Height) : 10;
            double w = Math.Max(0.04, Math.Min(0.5, diag * 0.0025)); // 선 굵기 (m): 범위가 넓으면 굵게
            var mb = new WpfMeshBuilder();
            foreach (var mk in q.Marks)
            {
                if (_hiddenFloors.Contains(mk.Floor)) continue;
                double z = mk.Z + SceneObject.ViewLift + 0.02;
                for (int i = 0; i + 1 < mk.Segs.Count; i += 2)
                {
                    var a = mk.Segs[i]; var c = mk.Segs[i + 1];
                    var d = c - a; double len = d.Length;
                    if (len < 1e-6) continue;
                    var n = new Vec2(-d.Y / len, d.X / len) * (w * 0.5);
                    var t = d * (w * 0.5 / len); // 끝을 조금 늘려 모서리가 이어지게
                    mb.Cap(new[] { a - t - n, c + t - n, c + t + n, a - t + n }, z);
                }
            }
            if (mb.VertexCount > 0)
            {
                var gm = new GeometryModel3D(mb.ToMesh(), MarkMaterial) { BackMaterial = MarkMaterial };
                gm.Freeze();
                _qMarks = new ModelVisual3D { Content = gm };
            }
            ApplyVisibility();
            // 그 위치로 (보는 방향은 그대로). 너무 작으면 주변 10m 까지
            if (b.Valid)
            {
                double pad = Math.Max(0, 10 - Math.Max(b.Width, b.Height)) / 2;
                var rect = new Rect3D(b.MinX - pad, b.MinY - pad, q.MinZ, b.Width + pad * 2, b.Height + pad * 2, Math.Max(1, q.MaxZ - q.MinZ));
                Viewport.ZoomExtents(rect, 500);
            }
        }

        /// <summary>다시 묻지 않을 질문: 이 도면에 답한 것 (반영 전 포함) + [나중에] 를 누른 것</summary>
        HashSet<string> AskedKeys()
        {
            var keys = new HashSet<string>(_laterKeys, StringComparer.OrdinalIgnoreCase);
            try { keys.UnionWith(LearnedStore.Load().For(_drawingHash, System.IO.Path.GetFileName(_path)).Keys()); }
            catch { } // 답 파일을 못 읽으면 [나중에] 만
            return keys;
        }

        /// <summary>답 저장 (이 도면에). 지금 3D 에는 [반영] 을 눌러야 적용</summary>
        void OnAnswered(Question q, string value)
        {
            try
            {
                string name = System.IO.Path.GetFileName(_path);
                var book = LearnedStore.Load();
                foreach (var n in q.Names) book.Set(_drawingHash, name, q.Kind, n, value); // 묶은 질문이면 모든 이름에
                LearnedStore.Save(book);
                Assistant.SetLearnedCount(book.CountFor(_drawingHash, name));
                _pendingAnswers++;
                Assistant.SetPending(_pendingAnswers);
            }
            catch (Exception ex) { Assistant.Error("답을 저장하지 못했습니다: " + ex.Message); }
        }

        /// <summary>답 반영: 도면을 다시 읽고 (기억한 답 적용), 층·안 선택을 이어받아 3D 를 다시 만듦</summary>
        async Task ApplyLearned()
        {
            if (_applying || _path == null || _builder == null) return;
            _applying = true;
            Assistant.SetApplyEnabled(false);
            try
            {
                // 층·안 화면의 입력을 영역에 반영 (3D 생성 때와 같게)
                foreach (var r in _builder.Regions)
                {
                    if (_offX.ContainsKey(r)) r.Offset = new Vec2(ParseD(_offX[r].Text), ParseD(_offY[r].Text));
                    if (_rot.TryGetValue(r, out var rc)) r.Rotation = rc.SelectedIndex <= 0 ? (int?)null : (rc.SelectedIndex - 1) * 90;
                }
                var oldRegions = _builder.Regions;
                var oldSel = _lastSel;
                double unit = _builder.Drawing.UnitMm;
                Assistant.SayNow("답을 반영해서 도면을 다시 읽겠습니다. 층·안 선택은 그대로 이어받습니다.", "ask");
                if (!await LoadAsync(_path, unit, true)) return;
                var sel = oldSel != null ? Insight.CarryOver(oldRegions, oldSel, _builder.Regions) : null;
                if (sel == null)
                {
                    Assistant.Say("영역이 달라져 층·안 선택을 이어받지 못했습니다. 층·안을 확인하고 [3D 생성] 을 눌러 주세요.", "ask");
                    return;
                }
                BuildSetupUi(); // 이어받은 층·위치 보정·회전·점 맞춤을 보임
                _chosen.Clear();
                foreach (var kv in sel) _chosen[kv.Key] = kv.Value;
                RefreshChoices();
                if (!BuildButton.IsEnabled) return;
                await DoBuild();
            }
            finally
            {
                _applying = false;
                Assistant.SetApplyEnabled(true);
            }
        }
    }
}
