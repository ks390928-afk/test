// 물체 → three.js 메시 (WPF 판 WpfMeshBuilder 와 같은 모양)
// 좌표: X = 도면 X, Y = 도면 Y, Z = 높이 (m)
import * as THREE from 'three';

export const Kind = { Prism: 0, Box: 1, Flat: 2, Stair: 3, Cylinder: 4, Tree: 5, Label: 6 };

/** 정점/삼각형을 모아 BufferGeometry 로 */
class MeshBuilder {
  constructor() { this.p = []; this.n = []; this.t = []; }
  get count() { return this.p.length / 3; }

  /** 사각형 면 (반시계 = 앞면) */
  quad(a, b, c, d) {
    const ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2];
    const vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
    let nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
    const l = Math.hypot(nx, ny, nz) || 1; nx /= l; ny /= l; nz /= l;
    const i = this.count;
    for (const q of [a, b, c, d]) { this.p.push(q[0], q[1], q[2]); this.n.push(nx, ny, nz); }
    this.t.push(i, i + 1, i + 2, i, i + 2, i + 3);
  }

  /** 다각형 돌출 (옆면 + 윗면). poly = [[x,y], …] */
  prism(poly, z0, h) {
    if (poly.length < 3) return;
    const p = ccw(poly);
    const z1 = z0 + h;
    for (let i = 0; i < p.length; i++) {
      const a = p[i], b = p[(i + 1) % p.length];
      this.quad([a[0], a[1], z0], [b[0], b[1], z0], [b[0], b[1], z1], [a[0], a[1], z1]);
    }
    this.cap(p, z1);
  }

  /** 위를 향한 수평면 */
  cap(poly, z) {
    const p = ccw(poly);
    const tris = THREE.ShapeUtils.triangulateShape(p.map(q => new THREE.Vector2(q[0], q[1])), []);
    const i0 = this.count;
    for (const q of p) { this.p.push(q[0], q[1], z); this.n.push(0, 0, 1); }
    for (const t of tris) this.t.push(i0 + t[0], i0 + t[1], i0 + t[2]);
  }

  box(r, z0, h) { this.prism(corners(r), z0, h); }

  /** 원기둥/원뿔대 */
  frustum(cx, cy, r0, r1, z0, h, seg = 16) {
    const bot = [], top = [];
    for (let i = 0; i < seg; i++) {
      const t = Math.PI * 2 * i / seg, c = Math.cos(t), s = Math.sin(t);
      bot.push([cx + c * r0, cy + s * r0]); top.push([cx + c * r1, cy + s * r1]);
    }
    for (let i = 0; i < seg; i++) {
      const j = (i + 1) % seg;
      this.quad([bot[i][0], bot[i][1], z0], [bot[j][0], bot[j][1], z0], [top[j][0], top[j][1], z0 + h], [top[i][0], top[i][1], z0 + h]);
    }
    if (r1 > 1e-4) this.cap(top, z0 + h);
  }

  /** 계단 (로컬 X 방향으로 단을 쌓음) */
  stair(r, z0, h, steps) {
    steps = Math.max(1, steps | 0);
    const [cx, cy, w, d, rot] = r;
    const ux = Math.cos(rot), uy = Math.sin(rot), run = w / steps;
    for (let i = 0; i < steps; i++) {
      const k = -w * 0.5 + run * (i + 0.5);
      this.box([cx + ux * k, cy + uy * k, run, d, rot], z0, h * (i + 1) / steps);
    }
  }

  /** 물체 하나 추가 */
  add(o) {
    switch (o.k) {
      case Kind.Prism: if (o.p) this.prism(pts(o.p), o.b, o.h); break;
      case Kind.Box: this.box(o.r, o.b, o.h); break;
      case Kind.Flat: if (o.p) this.cap(pts(o.p), o.b); break;
      case Kind.Stair: this.stair(o.r, o.b, o.h, o.n); break;
      case Kind.Cylinder: this.frustum(o.r[0], o.r[1], o.r[2] * 0.5, o.r[2] * 0.5, o.b, o.h); break;
      case Kind.Tree: {
        const r = o.r[2] * 0.5;
        this.frustum(o.r[0], o.r[1], r * 0.08, r * 0.08, o.b, o.h * 0.3, 6);            // 줄기
        this.frustum(o.r[0], o.r[1], r, 0, o.b + o.h * 0.25, o.h * 0.75, 10);           // 수관
        break;
      }
    }
  }

  toGeometry() {
    const g = new THREE.BufferGeometry();
    g.setAttribute('position', new THREE.Float32BufferAttribute(this.p, 3));
    g.setAttribute('normal', new THREE.Float32BufferAttribute(this.n, 3));
    g.setIndex(this.count > 65535 ? new THREE.Uint32BufferAttribute(this.t, 1) : new THREE.Uint16BufferAttribute(this.t, 1));
    g.computeBoundingSphere();
    g.computeBoundingBox();
    return g;
  }
}

/** [x,y,x,y,…] → [[x,y], …] */
export function pts(flat) {
  const r = [];
  for (let i = 0; i + 1 < flat.length; i += 2) r.push([flat[i], flat[i + 1]]);
  return r;
}

/** 방향 있는 사각형 [cx, cy, w, d, rot] → 꼭짓점 4개 */
export function corners(r) {
  const [cx, cy, w, d, rot] = r;
  const c = Math.cos(rot), s = Math.sin(rot);
  const ux = [c * w * 0.5, s * w * 0.5], uy = [-s * d * 0.5, c * d * 0.5];
  return [
    [cx - ux[0] - uy[0], cy - ux[1] - uy[1]], [cx + ux[0] - uy[0], cy + ux[1] - uy[1]],
    [cx + ux[0] + uy[0], cy + ux[1] + uy[1]], [cx - ux[0] + uy[0], cy - ux[1] + uy[1]],
  ];
}

/** 물체의 평면 외곽 (선택·강조용) */
export function outline(o) {
  return (o.k === Kind.Prism || o.k === Kind.Flat) && o.p ? pts(o.p) : corners(o.r);
}

function signedArea(p) {
  let a = 0;
  for (let i = 0; i < p.length; i++) { const q = p[i], r = p[(i + 1) % p.length]; a += q[0] * r[1] - r[0] * q[1]; }
  return a * 0.5;
}
function ccw(p) { return signedArea(p) < 0 ? p.slice().reverse() : p; }

/** 재질 (요소 색·투명도) */
export function makeMaterial(cat) {
  const transparent = cat.alpha < 0.99;
  return new THREE.MeshLambertMaterial({
    color: new THREE.Color(cat.color), transparent, opacity: Math.max(0, Math.min(1, cat.alpha)),
    side: THREE.DoubleSide, depthWrite: !transparent,
  });
}

/**
 * (층, 요소) 하나의 메시. 숨긴 물체는 뺀다.
 * starts[i] = 보이는 i 번째 물체의 첫 정점 번호 → 클릭한 정점에서 물체를 찾는다
 */
export function buildPart(objects, indices, hidden, material) {
  const mb = new MeshBuilder();
  const starts = [], ids = [];
  for (const id of indices) {
    if (hidden && hidden.has(id)) continue;
    const v = mb.count;
    mb.add(objects[id]);
    if (mb.count > v) { starts.push(v); ids.push(id); }
  }
  if (mb.count === 0) return { mesh: null, starts, ids };
  const mesh = new THREE.Mesh(mb.toGeometry(), material);
  mesh.userData.part = { starts, ids };
  return { mesh, starts, ids };
}

/** 정점 번호 → 물체 번호 */
export function findObject(part, vertex) {
  const s = part.starts;
  let lo = 0, hi = s.length - 1, r = -1;
  while (lo <= hi) { const m = (lo + hi) >> 1; if (s[m] <= vertex) { r = m; lo = m + 1; } else hi = m - 1; }
  return r >= 0 ? part.ids[r] : -1;
}

/** 강조용 메시: 물체를 조금 크게 (겹친 면이 깜빡이지 않게) */
export function buildHighlight(objects, ids, material) {
  const Grow = 0.05;
  const mb = new MeshBuilder();
  for (const id of ids) {
    const o = objects[id];
    if (o.k === Kind.Label) continue;
    const z0 = o.b - Grow, h = Math.max(o.h, 0.02) + Grow * 2;
    if ((o.k === Kind.Prism || o.k === Kind.Flat) && o.p) {
      const p = pts(o.p);
      const cx = p.reduce((a, q) => a + q[0], 0) / p.length, cy = p.reduce((a, q) => a + q[1], 0) / p.length;
      mb.prism(p.map(q => { const dx = q[0] - cx, dy = q[1] - cy, l = Math.hypot(dx, dy); return l < 1e-9 ? q : [q[0] + dx * Grow / l, q[1] + dy * Grow / l]; }), z0, h);
    } else {
      const [cx, cy, w, d, rot] = o.r;
      mb.box([cx, cy, Math.max(w, 0.05) + Grow * 2, Math.max(d, 0.05) + Grow * 2, rot], z0, h);
    }
  }
  return mb.count ? new THREE.Mesh(mb.toGeometry(), material) : null;
}
