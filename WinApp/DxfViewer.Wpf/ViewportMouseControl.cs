using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using HelixToolkit.Wpf;

namespace DxfViewer.Wpf
{
    /// <summary>
    /// 3D 뷰 마우스 조작 변경
    ///  - 왼쪽 드래그: 회전 (Z 축 기준 턴테이블)
    ///  - 왼쪽 + 오른쪽 버튼 드래그: 이동
    /// 휠 확대·축소, 가운데 드래그 이동, 더블클릭, 수정 키 조합은 HelixToolkit 기본 동작 그대로.
    /// </summary>
    public sealed class ViewportMouseControl
    {
        const double RotateDegPerPixel = 0.4;   // 회전 감도 (도/픽셀)

        readonly HelixViewport3D _vp;
        bool _dragging;
        Point _last;

        public ViewportMouseControl(HelixViewport3D vp)
        {
            _vp = vp;
            // Preview 이벤트에서 먼저 처리해 Helix 의 오른쪽 드래그 회전 등을 막는다
            vp.PreviewMouseDown += OnDown;
            vp.PreviewMouseMove += OnMove;
            vp.PreviewMouseUp += OnUp;
            vp.LostMouseCapture += (s, e) => _dragging = false;
        }

        void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left && e.ChangedButton != MouseButton.Right) return;
            if (!_dragging)
            {
                // 수정 키 / 더블클릭 / 뷰 큐브·좌표축 위 클릭은 Helix 에 맡김
                if (Keyboard.Modifiers != ModifierKeys.None || e.ClickCount > 1) return;
                if (IsOnSubViewport(e.OriginalSource as DependencyObject)) return;
                _dragging = true;
                _last = e.GetPosition(_vp);
                _vp.CaptureMouse();
            }
            e.Handled = true;
        }

        void OnMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            var p = e.GetPosition(_vp);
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
            if (!_dragging) return;
            e.Handled = true;
            if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released)
            {
                _dragging = false;
                _vp.ReleaseMouseCapture();
            }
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
