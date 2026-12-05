// 물체 → three.js 메시 (WPF 판 WpfMeshBuilder 와 같은 모양)
// 좌표: X = 도면 X, Y = 도면 Y, Z = 높이 (m)
import * as THREE from 'three';

export const Kind = { Prism: 0, Box: 1, Flat: 2, Stair: 3, Cylinder: 4, Tree: 5, Label: 6 };

// ---------------- 면 그림 (텍스처). 규칙은 SurfaceLook.cs 와 같음 ----------------
// 그림 textures/{look}.png (2048×512) = 칸 4개: 정면 | 옆면 | 뒷면 | 윗면 (윗면 그림의 위쪽 = 물체 뒤쪽)
const Tile = { Front: 0, Side: 1, Back: 2, Top: 3 };
const EpsU = 2 / 2048, EpsV = 2 / 512;      // 칸 가장자리에서 옆 칸 색이 번지지 않게 조금 안쪽만 씀
const tileUV = (t, u, v) => [t / 4 + EpsU + u * (0.25 - 2 * EpsU), EpsV + v * (1 - 2 * EpsV)];
const topUV = (u, v) => tileUV(Tile.Top, u, v);
const DefaultUV = tileUV(Tile.Side, 0.5, 0.5); // 그림 규칙이 없는 형태 (옆면 판 가운데 색)
const count = v => Number.isNaN(v) ? 1 : Math.max(1, Math.min(64, Math.round(v)));
/** 옆면 칸 수: 설비 = 높이의 1.2배 (최소 1m) 마다, 랙 = 2.4m 마다, 차량 = 1칸 */
const sideCount = (look, len, h) => count(len / (look === 'rack' ? 2.4 : look === 'machine' ? Math.max(h * 1.2, 1) : Infinity));
/** 윗면 칸 수 (긴 변 L, 짧은 변 S): 설비 = 짧은 변 (최소 1m) 마다, 랙 = 2.4m 마다, 차량 = 1칸 */
const topCount = (look, L, S) => count(L / (look === 'rack' ? 2.4 : look === 'machine' ? Math.max(S, 1) : Infinity));

/** 정점/삼각형을 모아 BufferGeometry 로. textured = 텍스처 좌표도 만듦 */
class MeshBuilder {
  constructor(textured = false) { this.p = []; this.n = []; this.t = []; this.uv = textured ? [] : null; }
  get count() { return this.p.length / 3; }

  /** 사각형 면 (반시계 = 앞면). uvs = 꼭짓점별 텍스처 좌표 (없으면 기본) */
  quad(a, b, c, d, uvs) {
    const ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2];
    const vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
    let nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
    const l = Math.hypot(nx, ny, nz) || 1; nx /= l; ny /= l; nz /= l;
    const i = this.count;
    [a, b, c, d].forEach((q, k) => {
      this.p.push(q[0], q[1], q[2]); this.n.push(nx, ny, nz);
      if (this.uv) this.uv.push(...(uvs ? uvs[k] : DefaultUV));
    });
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

  /** 위를 향한 수평면. uvf = 점 → 텍스처 좌표 (없으면 기본) */
  cap(poly, z, uvf) {
    const p = ccw(poly);
    const tris = THREE.ShapeUtils.triangulateShape(p.map(q => new THREE.Vector2(q[0], q[1])), []);
    const i0 = this.count;
    for (const q of p) {
      this.p.push(q[0], q[1], z); this.n.push(0, 0, 1);
      if (this.uv) this.uv.push(...(uvf ? uvf(q) : DefaultUV));
    }
    for (const t of tris) this.t.push(i0 + t[0], i0 + t[1], i0 + t[2]);
  }

  box(r, z0, h) { this.prism(corners(r), z0, h); }

  /** 그림을 붙인 옆면: 변마다 정면·옆면·뒷면 그림을 골라, 길이에 맞춰 칸으로 나누어 반복 (p 는 반시계) */
  sidesLook(p, z0, h, look) {
    const z1 = z0 + h, tiles = edgeTiles(look, p);
    for (let i = 0; i < p.length; i++) {
      const a = p[i], b = p[(i + 1) % p.length], t = tiles[i];
      const uvs = [tileUV(t, 0, 0), tileUV(t, 1, 0), tileUV(t, 1, 1), tileUV(t, 0, 1)];
      const n = sideCount(look, Math.hypot(b[0] - a[0], b[1] - a[1]), h);
      for (let k = 0; k < n; k++) {
        const t0 = k / n, t1 = (k + 1) / n;
        const x0 = a[0] + (b[0] - a[0]) * t0, y0 = a[1] + (b[1] - a[1]) * t0;
        const x1 = a[0] + (b[0] - a[0]) * t1, y1 = a[1] + (b[1] - a[1]) * t1;
        this.quad([x0, y0, z0], [x1, y1, z0], [x1, y1, z1], [x0, y0, z1], uvs);
      }
    }
  }

  /** 그림을 붙인 다각형 돌출 (윗면은 가장 긴 변 방향에 맞춰 윗면 그림 1장) */
  prismLook(poly, z0, h, look) {
    if (poly.length < 3) return;
    const p = ccw(poly);
    this.sidesLook(p, z0, h, look);
    const { t0, n0 } = frame(p);
    const U = q => q[0] * t0[0] + q[1] * t0[1], V = q => -(q[0] * n0[0] + q[1] * n0[1]); // V 가 클수록 뒤
    let u0 = Infinity, v0 = Infinity, u1 = -Infinity, v1 = -Infinity;
    for (const q of p) { u0 = Math.min(u0, U(q)); u1 = Math.max(u1, U(q)); v0 = Math.min(v0, V(q)); v1 = Math.max(v1, V(q)); }
    const w = u1 - u0 || 1, d = v1 - v0 || 1;
    this.cap(p, z0 + h, q => topUV((U(q) - u0) / w, (V(q) - v0) / d));
  }

  /** 그림을 붙인 상자 (윗면은 긴 변 방향으로 칸을 나누어 윗면 그림을 반복) */
  boxLook(r, z0, h, look) {
    this.sidesLook(corners(r), z0, h, look);
    const [cx, cy, w, d, rot] = r, c = Math.cos(rot), s = Math.sin(rot);
    // 긴 변 = 그림의 가로. ux × uy 가 위를 향하도록
    let ux = [c, s], uy = [-s, c], L = w, S = d;
    if (d > w) { ux = [-s, c]; uy = [-c, -s]; L = d; S = w; }
    const n = topCount(look, L, S), z1 = z0 + h;
    const P = (al, ac) => [cx + ux[0] * al + uy[0] * ac, cy + ux[1] * al + uy[1] * ac, z1];
    const uvs = [topUV(0, 0), topUV(1, 0), topUV(1, 1), topUV(0, 1)];
    for (let k = 0; k < n; k++) {
      const a0 = -L / 2 + L * k / n, a1 = -L / 2 + L * (k + 1) / n;
      this.quad(P(a0, -S / 2), P(a1, -S / 2), P(a1, S / 2), P(a0, S / 2), uvs);
    }
  }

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

  /** 물체 하나 추가. look = 면 그림 이름 (없으면 단색) */
  add(o, look) {
    switch (o.k) {
      case Kind.Prism: if (o.p) { if (look) this.prismLook(pts(o.p), o.b, o.h, look); else this.prism(pts(o.p), o.b, o.h); } break;
      case Kind.Box: if (look) this.boxLook(o.r, o.b, o.h, look); else this.box(o.r, o.b, o.h); break;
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
    if (this.uv) g.setAttribute('uv', new THREE.Float32BufferAttribute(this.uv, 2));
    g.setIndex(this.count > 65535 ? new THREE.Uint32BufferAttribute(this.t, 1) : new THREE.Uint16BufferAttribute(this.t, 1));
    g.computeBoundingSphere();
    g.computeBoundingBox();
    return g;
  }
}

/** 가장 긴 변의 방향 t0 와 바깥쪽 법선 n0 (다각형은 반시계). 정면 = n0 쪽 */
function frame(p) {
  let i0 = 0, best = -1;
  for (let i = 0; i < p.length; i++) {
    const b = p[(i + 1) % p.length], l = Math.hypot(b[0] - p[i][0], b[1] - p[i][1]);
    if (l > best + 1e-9) { best = l; i0 = i; }
  }
  const b = p[(i0 + 1) % p.length];
  const t0 = best > 0 ? [(b[0] - p[i0][0]) / best, (b[1] - p[i0][1]) / best] : [1, 0];
  return { t0, n0: [t0[1], -t0[0]] };
}

/** 변마다 붙일 그림 칸: 가장 긴 변 = 정면, 그 반대 = 뒷면, 나머지 = 옆면 (랙: 긴 변 모두 정면, 차량: 긴 변 = 옆면) */
function edgeTiles(look, p) {
  const { t0, n0 } = frame(p);
  return p.map((a, i) => {
    const b = p[(i + 1) % p.length], dx = b[0] - a[0], dy = b[1] - a[1], l = Math.hypot(dx, dy);
    if (l < 1e-12) return Tile.Side;
    const nx = dy / l, ny = -dx / l, dn = nx * n0[0] + ny * n0[1];
    const role = dn > 0.7 ? 0 : dn < -0.7 ? 1 : (nx * t0[0] + ny * t0[1] > 0 ? 2 : 3);
    if (look === 'rack') return role < 2 ? Tile.Front : Tile.Side;
    if (look === 'vehicle') return role < 2 ? Tile.Side : role === 2 ? Tile.Front : Tile.Back;
    return role === 0 ? Tile.Front : role === 1 ? Tile.Back : Tile.Side;
  });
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

const textures = new Map();   // 그림 이름 → { tex, ok, waiters }

/**
 * 재질 (요소 색·투명도). 요소에 면 그림 (look) 이 있으면 그림을 읽은 뒤 붙임
 * (그림에 요소 색을 살짝 곱함). 읽기 전·실패하면 단색. onChange = 그림을 붙였을 때 (다시 그리기용)
 */
export function makeMaterial(cat, onChange) {
  const transparent = cat.alpha < 0.99;
  const m = new THREE.MeshLambertMaterial({
    color: new THREE.Color(cat.color), transparent, opacity: Math.max(0, Math.min(1, cat.alpha)),
    side: THREE.DoubleSide, depthWrite: !transparent,
  });
  if (!cat.look) return m;
  m.userData.look = cat.look;
  const apply = tex => {
    m.map = tex;
    m.color = new THREE.Color(0xffffff).lerp(new THREE.Color(cat.color), 0.35);
    m.needsUpdate = true;
    onChange?.();
  };
  let e = textures.get(cat.look);
  if (!e) {
    e = { tex: null, ok: false, waiters: [] };
    textures.set(cat.look, e);
    new THREE.TextureLoader().load(`textures/${cat.look}.png`, tex => {
      tex.colorSpace = THREE.SRGBColorSpace;
      tex.anisotropy = 8;
      e.tex = tex; e.ok = true;
      for (const f of e.waiters) f(tex);
      e.waiters = [];
    }, undefined, () => { e.waiters = []; });   // 그림이 없으면 단색 그대로
  }
  if (e.ok) apply(e.tex); else e.waiters.push(apply);
  return m;
}

/**
 * (층, 요소) 하나의 메시. 숨긴 물체는 뺀다.
 * starts[i] = 보이는 i 번째 물체의 첫 정점 번호 → 클릭한 정점에서 물체를 찾는다
 */
export function buildPart(objects, indices, hidden, material) {
  const look = material.userData.look;
  const mb = new MeshBuilder(!!look);
  const starts = [], ids = [];
  for (const id of indices) {
    if (hidden && hidden.has(id)) continue;
    const v = mb.count;
    mb.add(objects[id], look);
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
