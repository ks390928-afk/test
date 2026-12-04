using UnityEngine;

namespace DxfScene.Runtime
{
    /// <summary>
    /// 마우스 카메라 조작
    /// 오른쪽 드래그: 회전 / 가운데 드래그(또는 Shift+오른쪽): 이동 / 휠: 확대·축소 / WASDQE: 이동 / F: 전체 보기
    /// </summary>
    public class CameraController : MonoBehaviour
    {
        public Vector3 Target;
        public float Distance = 100f;
        public float Yaw = 30f, Pitch = 45f;
        public bool InputEnabled = true;   // UI 위에서는 끔
        Bounds _home;

        public void Frame(Bounds b)
        {
            _home = b;
            Target = b.center;
            Distance = Mathf.Max(10f, b.extents.magnitude * 1.6f);
            Yaw = 30f; Pitch = 50f;
            var cam = GetComponent<Camera>();
            cam.farClipPlane = Mathf.Max(5000f, Distance * 10f);
            cam.nearClipPlane = Mathf.Max(0.1f, Distance * 0.0005f);
            Apply();
        }

        void LateUpdate()
        {
            if (InputEnabled)
            {
                bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                float dx = Input.GetAxis("Mouse X"), dy = Input.GetAxis("Mouse Y");
                if (Input.GetMouseButton(1) && !shift)
                {
                    Yaw += dx * 4f;
                    Pitch = Mathf.Clamp(Pitch - dy * 4f, 2f, 89.5f);
                }
                if (Input.GetMouseButton(2) || (Input.GetMouseButton(1) && shift))
                {
                    float s = Distance * 0.0025f * 10f;
                    Target -= (transform.right * dx + Flat(transform.up) * dy) * s;
                }
                float wheel = Input.mouseScrollDelta.y;
                if (Mathf.Abs(wheel) > 0.01f) Distance = Mathf.Clamp(Distance * Mathf.Pow(0.88f, wheel), 1f, 20000f);

                // 키보드 이동
                var move = Vector3.zero;
                if (Input.GetKey(KeyCode.W)) move += Flat(transform.forward);
                if (Input.GetKey(KeyCode.S)) move -= Flat(transform.forward);
                if (Input.GetKey(KeyCode.D)) move += transform.right;
                if (Input.GetKey(KeyCode.A)) move -= transform.right;
                if (Input.GetKey(KeyCode.E)) move += Vector3.up;
                if (Input.GetKey(KeyCode.Q)) move -= Vector3.up;
                Target += move * Distance * 0.8f * Time.deltaTime;

                if (Input.GetKeyDown(KeyCode.F) && _home.size != Vector3.zero) Frame(_home);
            }
            Apply();
        }

        static Vector3 Flat(Vector3 v) { v.y = 0; return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward; }

        void Apply()
        {
            var rot = Quaternion.Euler(Pitch, Yaw, 0);
            transform.position = Target - rot * Vector3.forward * Distance;
            transform.rotation = rot;
        }
    }
}
