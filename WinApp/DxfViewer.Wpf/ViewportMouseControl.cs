using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using HelixToolkit.Wpf;

namespace DxfViewer.Wpf
{
    /// <summary>
    /// 3D 뷰 마우스 조작 변경
    ///  - 왼쪽 드래그: 회전 (Z 축 기준 턴테이블)
    ///  - 왼쪽 + 오른쪽 버튼 드래그: 이동
    ///  - Ctrl + 왼쪽 클릭 (움직이지 않음): MenuClicked 이벤트 (숨기기 메뉴)
    ///  - Shift + 왼쪽 드래그: 사각형 범위 선택 → BoxSelected 이벤트
    /// 휠 확대·축소, 가운데 드래그 이동, 더블클릭, 그 밖의 수정 키 조합은 HelixToolkit 기본 동작 그대로.
    /// </summary>
    public sealed class ViewportMouseControl
    {
        const double RotateDegPerPixel = 0.4;   // 회전 감도 (도/픽셀)
        const double ClickTolerance = 4;        // 이 픽셀 이상 움직이면 클릭이 아니라 드래그

        readonly HelixViewport3D _vp;
        readonly Canvas _overlay;               // 범위 선택 사각형을 그릴 곳
        bool _dragging;
        Point _last;
        Point _down;                            // 누른 위치
        bool _ctrl;                             // Ctrl + 왼쪽만 눌렀다 뗐는지 (메뉴 클릭 판정)
        bool _moved;
        Rectangle _box;                         // 범위 선택 중인 사각형 (null = 선택 중 아님)

        /// <summary>Ctrl + 왼쪽 클릭 위치 (뷰포트 기준)</summary>
        public event Action<Point> MenuClicked;
        /// <summary>Shift + 드래그로 고른 사각형 (뷰포트 기준)</summary>
        public event Action<Rect> BoxSelected;

        public ViewportMouseControl(HelixViewport3D vp, Canvas overlay)
        {
            _vp = vp;
            _overlay = overlay;
            // Preview 이벤트에서 먼저 처리해 Helix 의 오른쪽 드래그 회전 등을 막는다
            vp.PreviewMouseDown += OnDown;
            vp.PreviewMouseMove += OnMove;
            vp.PreviewMouseUp += OnUp;
            vp.PreviewMouseWheel += OnWheel;
            vp.LostMouseCapture += (s, e) =>
            {
                _dragging = false;
                if (_box != null) { _overlay.Children.Remove(_box); _box = null; }
            };
        }

        const double ShiftZoomFactor = 5;       // Shift + 휠: 한 칸에 보통의 5배 확대·축소

        /// <summary>Shift + 휠: Helix 기본 휠 확대·축소와 같은 방법으로 5배 폭 (Shift 없으면 Helix 에 맡김)</summary>
        void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0 || !_vp.IsZoomEnabled) return;
            var cc = _vp.CameraController;
            if (cc == null) return;
            double delta = -e.Delta * 0.001 * ShiftZoomFactor;
            if (_vp.ZoomAroundMouseDownPoint && _vp.Viewport.FindNearest(e.GetPosition(_vp.Viewport), out Point3D p, out _, out _))
                cc.AddZoomForce(delta, p);
            else
                cc.AddZoomForce(delta);
            e.Handled = true;
        }

        void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left && e.ChangedButton != MouseButton.Right) return;
            if (_box != null) { e.Handled = true; return; }
            if (!_dragging)
            {
                if (IsOnSubViewport(e.OriginalSource as DependencyObject)) return;
                // Shift + 왼쪽: 범위 선택 시작
                if (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers == ModifierKeys.Shift && e.ClickCount == 1 && _overlay != null)
                {
                    _down = e.GetPosition(_vp);
                    _box = new Rectangle { Stroke = Brushes.DodgerBlue, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 2 }, Fill = new SolidColorBrush(Color.FromArgb(40, 30, 144, 255)) };
                    PlaceBox(_down);
                    _overlay.Children.Add(_box);
                    _vp.CaptureMouse();
                    e.Handled = true;
                    return;
                }
                // Ctrl + 왼쪽: 메뉴 클릭 (움직이면 보통 회전)
                bool ctrlLeft = e.ChangedButton == MouseButton.Left && Keyboard.Modifiers == ModifierKeys.Control && e.ClickCount == 1;
                // 그 밖의 수정 키 / 더블클릭 / 뷰 큐브·좌표축 위 클릭은 Helix 에 맡김
                if ((Keyboard.Modifiers != ModifierKeys.None && !ctrlLeft) || e.ClickCount > 1) return;
                _dragging = true;
                _last = _down = e.GetPosition(_vp);
                _ctrl = ctrlLeft;
                _moved = false;
                _vp.CaptureMouse();
            }
            else _ctrl = false;
            e.Handled = true;
        }

        void OnMove(object sender, MouseEventArgs e)
        {
            if (_box != null) { PlaceBox(e.GetPosition(_vp)); e.Handled = true; return; }
            if (!_dragging) return;
            var p = e.GetPosition(_vp);
            if ((p - _down).Length >= ClickTolerance) _moved = true;
            var d = p - _last;
            _last = p;
            if (d.X == 0 && d.Y == 0) return;
            bool left = e.LeftButton == MouseButtonState.Pressed;
            bool right = e.RightButton == MouseButtonState.Pressed;
            if (left && right) Pan(d);
            else if (left) Rotate(d);
            // 오른쪽만: 아무것도 안 함 (왼쪽을 누르면 이동 시작)
            e.Handled = true;
        }

        void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (_box != null)
            {
                e.Handled = true;
                if (e.ChangedButton != MouseButton.Left) return;
                var r = new Rect(_down, e.GetPosition(_vp));
                _overlay.Children.Remove(_box);
                _box = null;
                _vp.ReleaseMouseCapture();
                if (r.Width >= ClickTolerance && r.Height >= ClickTolerance) BoxSelected?.Invoke(r);
                return;
            }
            if (!_dragging) return;
            e.Handled = true;
            if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released)
            {
                _dragging = false;
                _vp.ReleaseMouseCapture();
                // Ctrl + 왼쪽, 거의 움직이지 않고 뗌 → 메뉴
                if (_ctrl && !_moved && e.ChangedButton == MouseButton.Left) MenuClicked?.Invoke(e.GetPosition(_vp));
            }
        }

        /// <summary>범위 선택 사각형을 누른 위치 ~ p 로</summary>
        void PlaceBox(Point p)
        {
            var r = new Rect(_down, p);
            Canvas.SetLeft(_box, r.X); Canvas.SetTop(_box, r.Y);
            _box.Width = r.Width; _box.Height = r.Height;
        }

        /// <summary>뷰 큐브·좌표축 등 메인 뷰포트가 아닌 Viewport3D 위인지</summary>
        bool IsOnSubViewport(DependencyObject o)
        {
            while (o != null && o != _vp)
            {
                if (o is System.Windows.Controls.Viewport3D v && v != _vp.Viewport) return true;
                o = o is Visual || o is Visual3D ? VisualTreeHelper.GetParent(o) : LogicalTreeHelper.GetParent(o);
            }
            return false;
        }

        /// <summary>주시점 기준 회전 (좌우 = Z 축, 상하 = 카메라 오른쪽 축)</summary>
        void Rotate(Vector d)
        {
            if (!(_vp.Camera is ProjectionCamera cam)) return;
            var look = cam.LookDirection;
            if (look.Length < 1e-9) return;
            var target = cam.Position + look;
            var zUp = new Vector3D(0, 0, 1);
            var right = Vector3D.CrossProduct(look, zUp);
            if (right.Length < 1e-9) right = Vector3D.CrossProduct(look, cam.UpDirection);
            right.Normalize();

            // 잡고 돌리는 느낌: 오른쪽으로 끌면 물체가 오른쪽으로 돈다
            var m = new Matrix3D();
            m.Rotate(new Quaternion(zUp, -d.X * RotateDegPerPixel));
            var pitch = new Matrix3D();
            pitch.Rotate(new Quaternion(right, -d.Y * RotateDegPerPixel));

            var newLook = m.Transform(pitch.Transform(look));
            // 바로 위/아래를 넘어 뒤집히지 않도록 상하 회전 제한
            var nl = newLook; nl.Normalize();
            var ol = look; ol.Normalize();
            double nd = Math.Abs(Vector3D.DotProduct(nl, zUp)), od = Math.Abs(Vector3D.DotProduct(ol, zUp));
            if (nd > 0.998 && nd > od) pitch = Matrix3D.Identity;
            cam.LookDirection = m.Transform(pitch.Transform(look));
            cam.UpDirection = m.Transform(pitch.Transform(cam.UpDirection));
            cam.Position = target - cam.LookDirection;
        }

        /// <summary>화면 평행 이동 (주시점 거리에서 마우스 이동량과 같게)</summary>
        void Pan(Vector d)
        {
            if (!(_vp.Camera is ProjectionCamera cam)) return;
            var look = cam.LookDirection;
            double h = Math.Max(1, _vp.ActualHeight);
            double scale;
            if (cam is PerspectiveCamera pc)
                scale = 2 * look.Length * Math.Tan(pc.FieldOfView * Math.PI / 360) / h;
            else if (cam is OrthographicCamera oc)
                scale = oc.Width / Math.Max(1, _vp.ActualWidth);
            else return;
            if (scale <= 0) return;

            var right = Vector3D.CrossProduct(look, cam.UpDirection);
            if (right.Length < 1e-9) return;
            right.Normalize();
            var up = Vector3D.CrossProduct(right, look);
            up.Normalize();
            // 잡고 끄는 느낌: 장면이 마우스를 따라 움직인다
            cam.Position += right * (-d.X * scale) + up * (d.Y * scale);
        }
    }
}
