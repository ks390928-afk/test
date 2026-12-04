using System.Collections.Generic;
using System.Linq;
using DxfScene.Core;
using UnityEngine;

namespace DxfScene.Runtime
{
    /// <summary>
    /// SceneModel → GameObject 계층 생성.
    /// Root / Floor_n / 카테고리별 메시 1개 (+ 라벨)
    /// </summary>
    public class SceneRenderer
    {
        public GameObject Root { get; private set; }
        // (층, 카테고리Id) → 오브젝트
        readonly Dictionary<(int, string), GameObject> _parts = new Dictionary<(int, string), GameObject>();
        readonly Dictionary<int, GameObject> _floors = new Dictionary<int, GameObject>();
        readonly Dictionary<string, Material> _mats = new Dictionary<string, Material>();
        Material _opaque, _transparent;
        Font _font;

        public IEnumerable<int> Floors => _floors.Keys.OrderBy(k => k);

        public void Clear()
        {
            if (Root != null) Object.Destroy(Root);
            Root = null;
            _parts.Clear(); _floors.Clear();
            foreach (var m in _mats.Values) Object.Destroy(m);
            _mats.Clear();
        }

        public void Build(SceneModel model)
        {
            Clear();
            _opaque = Resources.Load<Material>("DxfOpaque");
            _transparent = Resources.Load<Material>("DxfTransparent");
            _font = LoadFont();
            Root = new GameObject("DxfScene");

            foreach (var fg in model.Objects.GroupBy(o => o.Floor))
            {
                var floorGo = new GameObject($"Floor_{FloorName(fg.Key)}");
                floorGo.transform.SetParent(Root.transform, false);
                _floors[fg.Key] = floorGo;

                foreach (var cg in fg.GroupBy(o => o.Cat))
                {
                    var cat = cg.Key;
                    if (cat == null) continue;
                    var go = new GameObject(cat.Id);
                    go.transform.SetParent(floorGo.transform, false);
                    _parts[(fg.Key, cat.Id)] = go;

                    if (cat.Id == "Label") { BuildLabels(go, cg); }
                    else BuildMeshes(go, cat, cg);
                    go.SetActive(cat.Visible);
                }
            }
        }

        // 카테고리별 메시 (정점이 너무 많으면 여러 개로 나눔)
        void BuildMeshes(GameObject parent, Category cat, IEnumerable<SceneObject> objs)
        {
            var mat = MaterialFor(cat);
            var mb = new MeshBuilder();
            int part = 0;
            foreach (var o in objs)
            {
                switch (o.Kind)
                {
                    case ObjKind.Prism: mb.Prism(o.Poly, o.Base, o.Height); break;
                    case ObjKind.Box: mb.Box(o.Rect, o.Base, o.Height); break;
                    case ObjKind.Flat: mb.Cap(o.Poly, o.Base, true); break;
                    case ObjKind.Stair: mb.Stair(o.Rect, o.Base, o.Height, o.Steps); break;
                    case ObjKind.Cylinder: mb.Frustum(o.Rect.Center, o.Rect.Width * 0.5, o.Rect.Width * 0.5, o.Base, o.Height); break;
                    case ObjKind.Tree:
                        double r = o.Rect.Width * 0.5;
                        mb.Frustum(o.Rect.Center, r * 0.08, r * 0.08, o.Base, o.Height * 0.3, 6);       // 줄기
                        mb.Frustum(o.Rect.Center, r, 0.0, o.Base + o.Height * 0.25, o.Height * 0.75, 10); // 수관 (원뿔)
                        break;
                }
                if (mb.VertexCount > 2_000_000) { Emit(parent, mb, mat, part++); mb = new MeshBuilder(); }
            }
            if (mb.VertexCount > 0) Emit(parent, mb, mat, part);
        }

        static void Emit(GameObject parent, MeshBuilder mb, Material mat, int part)
        {
            var go = new GameObject("mesh" + part);
            go.transform.SetParent(parent.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mb.ToMesh(parent.name + part);
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = mat.renderQueue >= 3000 ? UnityEngine.Rendering.ShadowCastingMode.Off : UnityEngine.Rendering.ShadowCastingMode.On;
        }

        // 떠 있는 문자 (카메라를 향함)
        void BuildLabels(GameObject parent, IEnumerable<SceneObject> objs)
        {
            foreach (var o in objs)
            {
                var go = new GameObject("L");
                go.transform.SetParent(parent.transform, false);
                go.transform.localPosition = new Vector3((float)o.Rect.Center.X, (float)o.Base, (float)o.Rect.Center.Y);
                var tm = go.AddComponent<TextMesh>();
                tm.text = o.Text;
                tm.font = _font;
                tm.fontSize = 48;
                tm.characterSize = (float)o.TextSize * 0.2f; // 글자 높이 ≈ fontSize × characterSize / 10
                tm.anchor = TextAnchor.LowerCenter;
                tm.color = Color.black;
                go.GetComponent<MeshRenderer>().sharedMaterial = _font.material;
                go.AddComponent<LabelBillboard>();
            }
        }

        static Font LoadFont()
        {
            // 한글/일본어 표시를 위해 OS 글꼴로 동적 폰트 생성 (앞에서부터 있는 글꼴 사용)
            var f = Font.CreateDynamicFontFromOSFont(new[] { "Malgun Gothic", "Yu Gothic UI", "Meiryo", "MS Gothic", "Noto Sans CJK KR", "Arial" }, 48);
            if (f == null) f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            return f;
        }

        Material MaterialFor(Category cat)
        {
            if (_mats.TryGetValue(cat.Id, out var m)) return m;
            bool trans = cat.Alpha < 0.99;
            var src = trans ? _transparent : _opaque;
            m = src != null ? new Material(src) : new Material(Shader.Find("Standard"));
            ColorUtility.TryParseHtmlString(cat.Color, out var col);
            col.a = (float)cat.Alpha;
            m.color = col;
            m.name = cat.Id;
            _mats[cat.Id] = m;
            return m;
        }

        // ---- 표시 전환 ----
        public void SetCategoryVisible(string catId, bool on)
        {
            foreach (var kv in _parts) if (kv.Key.Item2 == catId) kv.Value.SetActive(on);
        }

        public void SetFloorVisible(int floor, bool on)
        {
            if (_floors.TryGetValue(floor, out var go)) go.SetActive(on);
        }

        public static string FloorName(int f) => f < 0 ? $"B{-f}" : $"{f}F";
    }
}
