// 층·안 확인 화면의 개요도: 도면 축소 그림 + 확대·이동 + 클릭 (점 맞춤)
//  - 휠: 확대·축소 (커서 위치 기준) / 드래그: 이동 / 클릭: onPick (도면 좌표 mm)
//  - 확대하면 그 범위만 서버에서 다시 그려 받아 선명하게 (멈추고 잠시 뒤)

export class Overview {
  constructor(host, canvas) {
    this.host = host; this.cv = canvas; this.g = canvas.getContext('2d');
    this.id = null; this.ov = null;        // 서버 도면 번호, 개요도 정보 { width, height, minX, maxY, scale }
    this.full = null;                      // 전체 그림
    this.crop = null;                      // 확대 그림 { img, x0, y0, x1, y1 }
    this.view = null;                      // { cx, cy (도면 mm), s (화면 px / mm) }
    this.fitS = 1;
    this.drawExtra = null;                 // (g, toPx, s) => 영역 테두리·점 그리기
    this.onPick = null;                    // (점 {x, y} 도면 mm, 화면 px 당 mm) => 클릭
    this.cropTimer = 0; this.cropSeq = 0;
    this.drag = null;

    canvas.addEventListener('wheel', e => this.wheel(e), { passive: false });
    canvas.addEventListener('mousedown', e => this.down(e));
    window.addEventListener('mousemove', e => this.move(e));
    window.addEventListener('mouseup', e => this.up(e));
    new ResizeObserver(() => this.redraw()).observe(host);
  }

  /** 새 도면: 전체 그림을 받고 전체가 보이게 */
  async load(id, ov) {
    this.id = id; this.ov = ov; this.crop = null; this.view = null;
    const img = new Image();
    img.src = `/api/files/${id}/overview.png?t=${Date.now()}`;
    await img.decode().catch(() => {});
    this.full = img;
    this.fit();
  }

  /** 전체 범위 (도면 mm) */
  fullBounds() {
    const o = this.ov;
    return { x0: o.minX, x1: o.minX + o.width / o.scale, y0: o.maxY - o.height / o.scale, y1: o.maxY };
  }

  size() { return { W: this.host.clientWidth, H: this.host.clientHeight }; }

  fit() {
    if (!this.ov) return;
    const { W, H } = this.size();
    if (!W || !H) { this.view = null; return; } // 숨겨져 있으면 보일 때 맞춤
    const b = this.fullBounds();
    this.fitS = Math.min(W / (b.x1 - b.x0), H / (b.y1 - b.y0)) * 0.97 || 1;
    this.view = { cx: (b.x0 + b.x1) / 2, cy: (b.y0 + b.y1) / 2, s: this.fitS };
    this.crop = null;
    this.redraw();
  }

  toPx(x, y) {
    const { W, H } = this.size(), v = this.view;
    return [(x - v.cx) * v.s + W / 2, (v.cy - y) * v.s + H / 2];
  }

  toDrawing(px, py) {
    const { W, H } = this.size(), v = this.view;
    return { x: v.cx + (px - W / 2) / v.s, y: v.cy - (py - H / 2) / v.s };
  }

  redraw() {
    const { W, H } = this.size();
    if (!W || !H || !this.ov) return;
    if (!this.view) { this.fit(); return; }
    const dpr = window.devicePixelRatio || 1;
    if (this.cv.width !== Math.round(W * dpr) || this.cv.height !== Math.round(H * dpr)) {
      this.cv.width = Math.round(W * dpr); this.cv.height = Math.round(H * dpr);
    }
    const g = this.g;
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.fillStyle = '#fff'; g.fillRect(0, 0, W, H);
    g.imageSmoothingEnabled = true;
    const b = this.fullBounds();
    if (this.full?.complete) {
      const [x, y] = this.toPx(b.x0, b.y1);
      g.drawImage(this.full, x, y, (b.x1 - b.x0) * this.view.s, (b.y1 - b.y0) * this.view.s);
    }
    const c = this.crop;
    if (c?.img.complete) {
      const [x, y] = this.toPx(c.x0, c.y1);
      g.drawImage(c.img, x, y, (c.x1 - c.x0) * this.view.s, (c.y1 - c.y0) * this.view.s);
    }
    this.drawExtra?.(g, (x, y) => this.toPx(x, y), this.view.s);
    this.drawScale(g, H);
  }

  /** 왼쪽 아래 축척 막대 (1·2·5 × 10^n m, 약 120px). 도면 좌표는 이미 "도면 1 단위" 를 곱한 mm */
  drawScale(g, H) {
    const s = this.view.s * 1000;                       // 화면 px / m
    const raw = 120 / s, p = Math.pow(10, Math.floor(Math.log10(raw)));
    const m = [1, 2, 5, 10].map(k => k * p).find(v => v >= raw * 0.75) ?? 10 * p;
    const w = m * s, x = 16, y = H - 22;
    const label = (m >= 1 ? +m.toFixed(0) + ' m' : +(m * 1000).toFixed(0) + ' mm')
      + (this.unitMm && this.unitMm !== 1 ? `   (도면 1 단위 = ${this.unitMm} mm)` : '');
    g.font = 'bold 13px sans-serif';
    const tw = g.measureText(label).width;
    g.fillStyle = 'rgba(255,255,255,0.85)';
    g.fillRect(x - 8, y - 26, Math.max(w, tw) + 16, 38);
    g.fillStyle = '#222';
    g.fillRect(x, y, w / 2, 6);                          // 흑백 2칸 막대
    g.strokeStyle = '#222'; g.lineWidth = 1;
    g.strokeRect(x + 0.5, y + 0.5, w, 6);
    g.textBaseline = 'bottom';
    g.fillText(label, x, y - 4);
  }

  /** 확대했을 때 보이는 범위를 서버에서 선명하게 다시 그림 (멈추고 0.25초 뒤) */
  scheduleCrop() {
    clearTimeout(this.cropTimer);
    if (this.view.s <= this.fitS * 1.3) { this.crop = null; return; }
    this.cropTimer = setTimeout(async () => {
      const { W, H } = this.size(), dpr = window.devicePixelRatio || 1;
      const p0 = this.toDrawing(0, H), p1 = this.toDrawing(W, 0);
      const w = Math.min(4096, Math.round(W * dpr)), h = Math.min(4096, Math.round(H * dpr));
      const seq = ++this.cropSeq;
      const img = new Image();
      img.src = `/api/files/${this.id}/overview.png?x0=${p0.x}&y0=${p0.y}&x1=${p1.x}&y1=${p1.y}&w=${w}&h=${h}`;
      try { await img.decode(); } catch { return; }
      if (seq !== this.cropSeq) return;
      this.crop = { img, x0: p0.x, y0: p0.y, x1: p1.x, y1: p1.y };
      this.redraw();
    }, 250);
  }

  wheel(e) {
    if (!this.view) return;
    e.preventDefault();
    const r = this.cv.getBoundingClientRect();
    const px = e.clientX - r.left, py = e.clientY - r.top;
    const before = this.toDrawing(px, py);
    const f = Math.pow(1.0015, -e.deltaY);
    this.view.s = Math.min(this.fitS * 400, Math.max(this.fitS * 0.5, this.view.s * f));
    const after = this.toDrawing(px, py);
    this.view.cx += before.x - after.x; this.view.cy += before.y - after.y;
    this.redraw(); this.scheduleCrop();
  }

  down(e) {
    if (e.button !== 0 || !this.view) return;
    this.drag = { x: e.clientX, y: e.clientY, cx: this.view.cx, cy: this.view.cy, moved: false };
  }

  move(e) {
    const d = this.drag;
    if (!d) return;
    const dx = e.clientX - d.x, dy = e.clientY - d.y;
    if (!d.moved && Math.hypot(dx, dy) < 4) return;
    d.moved = true;
    this.view.cx = d.cx - dx / this.view.s; this.view.cy = d.cy + dy / this.view.s;
    this.redraw();
  }

  up(e) {
    const d = this.drag;
    if (!d) return;
    this.drag = null;
    if (d.moved) { this.scheduleCrop(); return; }
    const r = this.cv.getBoundingClientRect();
    this.onPick?.(this.toDrawing(e.clientX - r.left, e.clientY - r.top), 1 / this.view.s);
  }
}
