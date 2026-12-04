using UnityEngine;

namespace DxfScene.Runtime
{
    /// <summary>문자가 항상 카메라를 향하도록 회전, 멀면 숨김</summary>
    public class LabelBillboard : MonoBehaviour
    {
        public static float MaxDistance = 250f;
        Renderer _r;

        void Awake() { _r = GetComponent<Renderer>(); }

        void LateUpdate()
        {
            var cam = Camera.main;
            if (cam == null) return;
            transform.rotation = cam.transform.rotation;
            _r.enabled = (cam.transform.position - transform.position).sqrMagnitude < MaxDistance * MaxDistance;
        }
    }
}
