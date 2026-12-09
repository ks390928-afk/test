// 3D 뷰 (three.js). 마우스 조작은 WPF 판과 같음
//  - 왼쪽 드래그: 회전 (Z 축 기준 턴테이블)       - 왼쪽+오른쪽 드래그 / 가운데 드래그: 이동
//  - 휠: 확대·축소 (마우스 위치 기준, Shift + 휠 = 5배 폭)             - 더블클릭: 주시점
//  - Ctrl + 왼쪽 클릭 (움직이지 않음): onMenuClick  - Shift + 왼쪽 드래그: onBoxSelect (사각형 범위)
//  - setSelection: 메뉴 대상 물체를 하늘색 반투명 + 테두리로 표시
import * as THREE from 'three';
import { findObject, outline, buildHighlight } from './meshes.js';

const RotateDegPerPixel = 0.4;   // 회전 감도 (도/픽셀)
const ClickTolerance = 4;        // 이 픽셀 이상 움직이면 클릭이 아니라 드래그

export class Viewer {
  constructor(host, labelHost, selectBox) {
    this.host = host; this.labelHost = labelHost; this.selectBox = selectBox;
    this.renderer = new THREE.WebGLRenderer({ antialias: true, logarithmicDepthBuffer: true });
    this.renderer.setPixelRatio(window.devicePixelRatio || 1);
    this.renderer.setClearColor(0xDDE3EA);
    host.appendChild(this.renderer.domElement);

    this.scene = new THREE.Scene();
    this.camera = new THREE.PerspectiveCamera(45, 1, 0.1, 100000);
    this.camera.up.set(0, 0, 1);
    this.target = new THREE.Vector3();
    this.camera.position.set(-30, -60, 50);
    this.camera.lookAt(this.target);

    // 조명 (Helix DefaultLights 와 비슷하게)
    this.scene.add(new THREE.AmbientLight(0xffffff, 0.45));
    const d1 = new THREE.DirectionalLight(0xffffff, 0.75); d1.position.set(-1, -2, 3); this.scene.add(d1);
    const d2 = new THREE.DirectionalLight(0xffffff, 0.35); d2.position.set(2, 1, 1.5); this.scene.add(d2);
    const d3 = new THREE.DirectionalLight(0xffffff, 0.2); d3.position.set(0, 1, -1); this.scene.add(d3);

    this.root = new THREE.Group(); this.scene.add(this.root);
    this.hlGroup = new THREE.Group(); this.scene.add(this.hlGroup);
    this.selGroup = new THREE.Group(); this.scene.add(this.selGroup);   // 선택 표시 (메뉴 대상)
    this.markGroup = new THREE.Group(); this.scene.add(this.markGroup); // 분석 도우미 질문의 빨간 선 (물체에 가려지지 않게)
    this.markMaterial = new THREE.LineBasicMaterial({ color: 0xE53935, depthTest: false, transparent: true });
    this.labels = [];             // { el, pos: Vector3 }
    this.onMenuClick = null; this.onBoxSelect = null;
    this.skipPick = null; // (id) => 고르기에서 건너뛸 물체인지
    this.hlMaterial = new THREE.MeshLambertMaterial({ color: 0xFFEB3B, emissive: 0xFFA000, side: THREE.DoubleSide });
    this.selMaterial = new THREE.MeshBasicMaterial({ color: 0x00B8FF, transparent: true, opacity: 0.35, depthWrite: false, side: THREE.DoubleSide });
    this.selEdgeMaterial = new THREE.LineBasicMaterial({ color: 0x0077FF, depthTest: false, transparent: true });
    this.blink = null; this.blinkOn = true;

    this._needRender = true;
    new ResizeObserver(() => this.resize()).observe(host);
    this.resize();
    this.installMouse();
    const loop = () => {
      if (this._needRender) { this._needRender = false; this.renderer.render(this.scene, this.camera); this.updateLabels(); }
      requestAnimationFrame(loop);
    };
    loop();
  }

  render() { this._needRender = true; }

  resize() {
    const w = this.host.clientWidth || 1, h = this.host.clientHeight || 1;
    this.renderer.setSize(w, h);
    this.camera.aspect = w / h;
    this.camera.updateProjectionMatrix();
    this.render();
  }

  /** 표시할 메시 목록 교체 (그리는 순서: 불투명 먼저) */
  setMeshes(meshes) {
    this.root.clear();
    meshes.forEach((m, i) => { m.renderOrder = i; this.root.add(m); });
    this.render();
  }

  /** 떠 있는 문자: [{ text, x, y, z }] */
  setLabels(items) {
    this.labelHost.textContent = '';
    this.labels = items.map(it => {
      const el = document.createElement('div');
      el.textContent = it.text;
      this.labelHost.appendChild(el);
      return { el, pos: new THREE.Vector3(it.x, it.y, it.z) };
    });
    this.render();
  }

  updateLabels() {
    if (this.labels.length === 0) return;
    const w = this.host.clientWidth, h = this.host.clientHeight, v = new THREE.Vector3();
    for (const l of this.labels) {
      v.copy(l.pos).project(this.camera);
      if (v.z > 1 || v.z < -1 || v.x < -1.2 || v.x > 1.2 || v.y < -1.2 || v.y > 1.2) { l.el.style.display = 'none'; continue; }
      l.el.style.display = '';
      l.el.style.left = ((v.x + 1) * 0.5 * w).toFixed(1) + 'px';
      l.el.style.top = ((1 - v.y) * 0.5 * h).toFixed(1) + 'px';
    }
  }

  /** 처음 보기: 도면 아래쪽 (−Y) 에서 정면으로, 좌우 기울기 없이 pitch 도 위에서 전체를 봄 */
  frontView(b, top, pitch = 45) {
    const a = THREE.MathUtils.degToRad(pitch);
    this.camera.position.copy(this.target).add(new THREE.Vector3(0, -Math.cos(a), Math.sin(a)));
    this.zoomAll(b, top);
  }

  /** 범위 (장면 m) 전체가 보이게 (지금 보는 방향 그대로). 높이는 bottom ~ top */
  zoomAll(b, top, bottom = 0) {
    if (!b) return;
    const cx = (b[0] + b[2]) / 2, cy = (b[1] + b[3]) / 2, cz = (top + bottom) / 2;
    const r = Math.max(1, Math.hypot(b[2] - b[0], b[3] - b[1], top - bottom) / 2);
    // 세로·가로 시야 중 좁은 쪽에 맞춤 (fov 는 세로 시야. 3D 화면이 세로로 길면 가로 시야가 더 좁음)
    const half = THREE.MathUtils.degToRad(this.camera.fov / 2);
    const aspect = Math.max(0.05, this.host.clientWidth / Math.max(1, this.host.clientHeight));
    const dist = r / Math.sin(Math.min(half, Math.atan(Math.tan(half) * aspect))) * 1.05;
    let dir = this.camera.position.clone().sub(this.target);
    if (dir.lengthSq() < 1e-9) dir.set(-0.4, -1, 0.9);
    dir.normalize();
    this.target.set(cx, cy, cz);
    this.camera.position.copy(this.target).addScaledVector(dir, dist);
    this.camera.near = Math.max(0.05, dist / 5000);
    this.camera.far = Math.max(5000, dist * 20);
    this.camera.updateProjectionMatrix();
    this.camera.lookAt(this.target);
    this.render();
  }

  // ---------------- 마우스 ----------------
  installMouse() {
    const el = this.renderer.domElement;
    let drag = null;   // { last, down, ctrl, moved }
    let box = null;    // 범위 선택 시작점
    el.addEventListener('contextmenu', e => e.preventDefault());
    el.addEventListener('pointerdown', e => {
      const p = this.pos(e);
      if (box) return;
      if (e.button === 0 && e.shiftKey) {
        box = p; this.placeBox(p, p); this.selectBox.hidden = false;
        el.setPointerCapture(e.pointerId); return;
      }
      if (e.button === 1) { e.preventDefault(); drag = { last: p, down: p, middle: true, moved: false }; el.setPointerCapture(e.pointerId); return; }
      if (e.button !== 0 && e.button !== 2) return;
      // ctrl = Ctrl (Mac 은 ⌘) + 왼쪽만 눌렀는지 (메뉴 클릭 판정)
      if (!drag) { drag = { last: p, down: p, ctrl: e.button === 0 && (e.ctrlKey || e.metaKey), moved: false }; el.setPointerCapture(e.pointerId); }
      else drag.ctrl = false;
    });
    el.addEventListener('pointermove', e => {
      const p = this.pos(e);
      if (box) { this.placeBox(box, p); return; }
      if (!drag) return;
      if (Math.hypot(p.x - drag.down.x, p.y - drag.down.y) >= ClickTolerance) drag.moved = true;
      const dx = p.x - drag.last.x, dy = p.y - drag.last.y;
      drag.last = p;
      if (dx === 0 && dy === 0) return;
      const left = (e.buttons & 1) !== 0, right = (e.buttons & 2) !== 0, middle = (e.buttons & 4) !== 0;
      if ((left && right) || middle) this.pan(dx, dy);
      else if (left) this.rotate(dx, dy);
      // 오른쪽만: 아무것도 안 함 (왼쪽을 누르면 이동 시작)
    });
    el.addEventListener('pointerup', e => {
      const p = this.pos(e);
      if (box) {
        if (e.button !== 0) return;
        const r = { x0: Math.min(box.x, p.x), y0: Math.min(box.y, p.y), x1: Math.max(box.x, p.x), y1: Math.max(box.y, p.y) };
        box = null; this.selectBox.hidden = true;
        if (r.x1 - r.x0 >= ClickTolerance && r.y1 - r.y0 >= ClickTolerance) this.onBoxSelect?.(r, e);
        return;
      }
      if (!drag) return;
      if (e.buttons === 0) {
        const d = drag; drag = null;
        // Ctrl + 왼쪽, 거의 움직이지 않고 뗌 → 메뉴
        if (d.ctrl && !d.moved && e.button === 0) this.onMenuClick?.(p, e);
      }
    });
    el.addEventListener('pointercancel', () => { drag = null; box = null; this.selectBox.hidden = true; });
    // 휠: 확대·축소. Shift + 휠은 5배 폭 (브라우저에 따라 Shift + 휠이 가로 스크롤 (deltaX) 로 오므로 그것도 씀)
    el.addEventListener('wheel', e => {
      e.preventDefault();
      const d = e.deltaY || (e.shiftKey ? e.deltaX : 0);
      this.zoom(e.shiftKey ? d * 5 : d, this.pos(e));
    }, { passive: false });
    el.addEventListener('dblclick', e => {
      const hit = this.raycast(this.pos(e));
      if (hit) { const off = hit.point.clone().sub(this.target); this.target.add(off); this.camera.position.add(off); this.camera.lookAt(this.target); this.render(); }
    });
  }

  pos(e) { const r = this.renderer.domElement.getBoundingClientRect(); return { x: e.clientX - r.left, y: e.clientY - r.top }; }

  placeBox(a, b) {
    const s = this.selectBox.style;
    s.left = Math.min(a.x, b.x) + 'px'; s.top = Math.min(a.y, b.y) + 'px';
    s.width = Math.abs(a.x - b.x) + 'px'; s.height = Math.abs(a.y - b.y) + 'px';
  }

  /** 주시점 기준 회전 (좌우 = Z 축, 상하 = 카메라 오른쪽 축) */
  rotate(dx, dy) {
    const look = this.target.clone().sub(this.camera.position);
    const z = new THREE.Vector3(0, 0, 1);
    const right = new THREE.Vector3().crossVectors(look, z).normalize();
    // 잡고 돌리는 느낌: 오른쪽으로 끌면 물체가 오른쪽으로 돈다
    const yaw = new THREE.Quaternion().setFromAxisAngle(z, THREE.MathUtils.degToRad(-dx * RotateDegPerPixel));
    const pitch = new THREE.Quaternion().setFromAxisAngle(right, THREE.MathUtils.degToRad(-dy * RotateDegPerPixel));
    let nl = look.clone().applyQuaternion(pitch);
    // 바로 위/아래를 넘어 뒤집히지 않도록 상하 회전 제한
    const nd = Math.abs(nl.clone().normalize().z), od = Math.abs(look.clone().normalize().z);
    if (nd > 0.998 && nd > od) nl = look.clone();
    nl.applyQuaternion(yaw);
    this.camera.position.copy(this.target).sub(nl);
    this.camera.lookAt(this.target);
    this.render();
  }

  /** 화면 평행 이동 (주시점 거리에서 마우스 이동량과 같게) */
  pan(dx, dy) {
    const dist = this.camera.position.distanceTo(this.target);
    const scale = 2 * dist * Math.tan(THREE.MathUtils.degToRad(this.camera.fov / 2)) / Math.max(1, this.host.clientHeight);
    const m = this.camera.matrixWorld.elements;
    const right = new THREE.Vector3(m[0], m[1], m[2]), up = new THREE.Vector3(m[4], m[5], m[6]);
    const off = right.multiplyScalar(-dx * scale).add(up.multiplyScalar(dy * scale));
    this.camera.position.add(off); this.target.add(off);
    this.camera.updateMatrixWorld();
    this.render();
  }

  /** 휠 확대·축소: 마우스가 가리키는 점 쪽으로 */
  zoom(delta, p) {
    const f = Math.pow(1.0015, delta); // 위로 굴리면 확대
    const hit = this.raycast(p);
    let anchor;
    if (hit) anchor = hit.point;
    else {
      // 주시점 높이의 수평면과 만나는 점
      const ray = this.ray(p), plane = new THREE.Plane(new THREE.Vector3(0, 0, 1), -this.target.z);
      anchor = ray.intersectPlane(plane, new THREE.Vector3()) || this.target.clone();
    }
    this.camera.position.sub(anchor).multiplyScalar(f).add(anchor);
    this.target.sub(anchor).multiplyScalar(f).add(anchor);
    this.camera.lookAt(this.target);
    this.render();
  }

  ray(p) {
    const w = this.host.clientWidth, h = this.host.clientHeight;
    const rc = new THREE.Raycaster();
    rc.setFromCamera(new THREE.Vector2(p.x / w * 2 - 1, -(p.y / h) * 2 + 1), this.camera);
    return rc.ray;
  }

  /** 화면 위치의 가장 가까운 면 (불투명 우선) */
  raycast(p) {
    const w = this.host.clientWidth, h = this.host.clientHeight;
    const rc = new THREE.Raycaster();
    rc.setFromCamera(new THREE.Vector2(p.x / w * 2 - 1, -(p.y / h) * 2 + 1), this.camera);
    const hits = rc.intersectObjects(this.root.children, false);
    if (hits.length === 0) return null;
    return hits.find(x => !x.object.material.transparent) || hits[0];
  }

  /**
   * 화면 위치의 물체 번호 (-1 = 없음): 가장 가까운 물체. skipPick(id) 가 true 인 물체 (반투명한 바닥 면 = 구역 등) 는
   * 건너뜀 (그 아래 물체를 고르도록). 반투명한 상자 (창·문·크레인 등) 는 뒤에 불투명한 바닥이 있어도 고름
   */
  pick(p) {
    const w = this.host.clientWidth, h = this.host.clientHeight;
    const rc = new THREE.Raycaster();
    rc.setFromCamera(new THREE.Vector2(p.x / w * 2 - 1, -(p.y / h) * 2 + 1), this.camera);
    const ids = rc.intersectObjects(this.root.children, false)
      .filter(x => x.object.userData.part).map(x => findObject(x.object.userData.part, x.face.a)).filter(id => id >= 0);
    if (ids.length === 0) return -1;
    return ids.find(id => !this.skipPick?.(id)) ?? ids[0];
  }

  /** 물체의 바닥·윗면 꼭짓점이 모두 화면 사각형 안에 있는지 */
  insideRect(o, r) {
    const w = this.host.clientWidth, h = this.host.clientHeight, v = new THREE.Vector3();
    for (const z of [o.b, o.b + o.h])
      for (const q of outline(o)) {
        v.set(q[0], q[1], z).project(this.camera);
        if (v.z > 1) return false;
        const sx = (v.x + 1) * 0.5 * w, sy = (1 - v.y) * 0.5 * h;
        if (sx < r.x0 || sx > r.x1 || sy < r.y0 || sy > r.y1) return false;
      }
    return true;
  }

  // ---------------- 분석 도우미 질문의 빨간 선 ----------------
  /** marks = [{ z, xy: [x0, y0, x1, y1, …] }] (장면 m, 2점씩 선 하나). 없으면 지움 */
  setMarks(marks) {
    for (const c of this.markGroup.children) c.geometry?.dispose();
    this.markGroup.clear();
    for (const m of marks || []) {
      const n = Math.floor(m.xy.length / 2);
      if (n < 2) continue;
      const pos = new Float32Array(n * 3);
      for (let i = 0; i < n; i++) { pos[i * 3] = m.xy[i * 2]; pos[i * 3 + 1] = m.xy[i * 2 + 1]; pos[i * 3 + 2] = m.z; }
      const g = new THREE.BufferGeometry();
      g.setAttribute('position', new THREE.BufferAttribute(pos, 3));
      const l = new THREE.LineSegments(g, this.markMaterial);
      l.renderOrder = 2e6;
      this.markGroup.add(l);
    }
    this.render();
  }

  // ---------------- 강조 (노란색 점멸) ----------------
  /** meshes = 요소 강조 대상 메시 (재질 교체), objects+ids = 묶음 강조 (조금 크게 만든 메시). 둘 다 없으면 끔 */
  setHighlight(meshes, objects, ids) {
    this.clearHighlight();
    const extra = ids && ids.length ? buildHighlight(objects, ids, this.hlMaterial) : null;
    if ((!meshes || meshes.length === 0) && !extra) { this.render(); return; }
    const orig = (meshes || []).map(m => [m, m.material]);
    if (extra) this.hlGroup.add(extra);
    this.blinkOn = true;
    const apply = () => {
      for (const [m, mat] of orig) m.material = this.blinkOn ? this.hlMaterial : mat;
      this.hlGroup.visible = this.blinkOn;
      this.render();
    };
    apply();
    this.blink = { orig, timer: setInterval(() => { this.blinkOn = !this.blinkOn; apply(); }, 400) };
  }

  // ---------------- 선택 표시 (메뉴 대상, 하늘색 반투명 + 테두리) ----------------
  setSelection(objects, ids) {
    this.clearSelection(false);
    const m = ids && ids.length ? buildHighlight(objects, ids, this.selMaterial) : null;
    if (m) {
      m.renderOrder = 1e6;
      this.selGroup.add(m);
      // 테두리 (물체가 아주 많으면 무거우므로 생략)
      if (ids.length <= 3000) {
        const edges = new THREE.LineSegments(new THREE.EdgesGeometry(m.geometry, 20), this.selEdgeMaterial);
        edges.renderOrder = 1e6 + 1;
        this.selGroup.add(edges);
      }
    }
    this.render();
  }

  clearSelection(render = true) {
    if (!this.selGroup.children.length) return;
    for (const c of this.selGroup.children) c.geometry?.dispose();
    this.selGroup.clear();
    if (render) this.render();
  }

  clearHighlight() {
    if (this.blink) {
      clearInterval(this.blink.timer);
      for (const [m, mat] of this.blink.orig) m.material = mat;
      this.blink = null;
    }
    for (const c of this.hlGroup.children) c.geometry?.dispose();
    this.hlGroup.clear();
    this.render();
  }
}
