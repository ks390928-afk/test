// Layout JSON 내보내기 창 (WPF 판 LayoutExportDialog 와 같은 내용)
//  - 층·요소 체크는 메인 화면과 연동 (같은 숨김 상태)
//  - 요소 트리 각 줄: 종류 (요소 줄만) + 모델 (비우면 위 줄의 지정 → 종류의 기본 모델)
//  - 설정은 브라우저 (localStorage) 에 저장
const $ = id => document.getElementById(id);
const Sep = ' > ';
const StoreKey = 'dxfviewer.layoutExport';
const UsesModel = t => t === 'MACHINE' || t === 'BOX' || t === 'DOOR';
const ScalarKeys = ['floorHeight', 'wallHeight', 'wallThickness', 'floorColor', 'wallColor', 'machineModel', 'machineModelSize',
  'doorModel', 'boxModel', 'boxModelSize', 'useDisplayColor', 'oneLineElements', 'optimizeWalls', 'wallMergeDistance',
  'splitFloor', 'noFloorType', 'overallPerFloor'];
const LabelCol = 330;   // 요소 칸 폭 (머리글과 맞춤)
const Indent = 16;

const num = v => String(Math.round(v * 1000) / 1000);
/** 숫자만 (빈 칸·문자 섞임은 NaN) */
const toNum = s => /^\s*[-+]?(\d+\.?\d*|\.\d+)([eE][-+]?\d+)?\s*$/.test(s ?? '') ? parseFloat(s) : NaN;
const positive = s => { const v = toNum(s); return v > 0 ? v : NaN; };
function parseColor(s) {
  const p = (s || '').split(/[,\s/]+/).filter(x => x);
  if (p.length !== 3) return null;
  const v = p.map(toNum);
  return v.every(x => x >= 0 && x <= 1) ? v : null;
}
const css = c => `rgb(${c.map(x => Math.round(x * 255)).join(',')})`;
const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);

/** 모델 목록 ("이름, X, Y, 높이" 한 줄에 1개) → { list } 또는 { error } */
function parseModels(text) {
  const list = [];
  const lines = (text || '').split('\n');
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i].trim();
    if (!line) continue;
    const p = line.split(/[,\t]/).map(x => x.trim()).filter(x => x);
    const v = p.slice(1).map(positive);
    if (p.length !== 4 || v.some(x => isNaN(x)))
      return { error: `모델 목록 ${i + 1}번째 줄: "이름, X, Y, 높이" (크기는 0보다 큰 숫자) 로 입력하세요` };
    list.push({ name: p[0], size: v });
  }
  return { list };
}

export class ExportDialog {
  /** host: { S, nodeState, toggleNode, setFloorVisible, highlight, change, setStatus, floorName } */
  constructor(host) {
    this.host = host;
    this.el = $('exportDlg');
    this.builtFor = null;      // 이 창을 만든 장면 (물체 배열)
    this.nodes = [];           // 그려진 트리 줄
    this.roots = [];
    this.models = new Map();   // 경로 → 모델 입력값
    this.catType = new Map();  // 요소 Id → 종류
    this.floorChecks = new Map();
    this.hlRow = null;

    $('exportClose').addEventListener('click', () => this.close());
    $('exCancel').addEventListener('click', () => this.close());
    $('exExport').addEventListener('click', () => this.doExport());
    $('exReset').addEventListener('click', () => this.reset());
    $('exCheckAll').addEventListener('click', () => this.setAll(true));
    $('exUncheckAll').addEventListener('click', () => this.setAll(false));
    $('exDisplayColor').addEventListener('change', () => this.updateColorInputs());
    $('exSplitFloor').addEventListener('change', () => this.updateColorInputs());
    for (const id of ['exFloorColor', 'exWallColor']) $(id).addEventListener('input', () => this.updateColorInputs());
    for (const id of ['exBoxModel', 'exMachineModel', 'exDoorModel', 'exModelList']) $(id).addEventListener('change', () => this.updateModelRows());
    this.installDrag();
  }

  get S() { return this.host.S; }
  get isOpen() { return !this.el.hidden; }

  /** 창 열기. focusPath 가 있으면 그 줄의 모델 칸으로 */
  open(focusPath) {
    if (!this.S.objects.length) return;
    if (this.builtFor !== this.S.objects) {
      this.builtFor = this.S.objects;
      this.loadSettings();
      this.showSettings();
    }
    $('exMessage').textContent = '';
    this.el.hidden = false;
    this.syncFloors();
    this.refreshChecks();
    if (focusPath) this.focusNode(focusPath);
  }

  close() {
    if (this.el.hidden) return;
    this.el.hidden = true;
    this.unhighlight();
  }

  // ---------------- 설정 읽기·저장 ----------------
  /** 규칙 파일 기본값 + 브라우저에 저장한 값 */
  loadSettings() {
    const d = this.S.exportDefaults;
    const s = structuredClone(d);
    let saved = null;
    try { saved = JSON.parse(localStorage.getItem(StoreKey) || 'null'); } catch { /* 저장값 없음·깨짐 → 기본값 */ }
    if (saved && typeof saved === 'object') {
      for (const k of ScalarKeys) if (saved[k] !== undefined && typeof saved[k] === typeof d[k]) s[k] = saved[k];
      if (saved.types) for (const [k, v] of Object.entries(saved.types)) if (k in s.types && d.selectableTypes.includes(v)) s.types[k] = v;
      if (Array.isArray(saved.models)) {
        s.models = saved.models.filter(m => m && m.name && Array.isArray(m.size) && m.size.length === 3);
        // 규칙 파일의 기본 모델 (나무 등) 은 저장된 목록에 없어도 추가
        for (const m of d.models) if (!s.models.some(x => x.name === m.name)) s.models.push(structuredClone(m));
      }
      if (saved.nodeModels && typeof saved.nodeModels === 'object') Object.assign(s.nodeModels, saved.nodeModels);
    }
    this.settings = s;
  }

  /** 규칙 파일 기본값과 다른 것만 저장 (모델 지정은 다른 도면 것도 유지) */
  saveSettings(s) {
    const d = this.S.exportDefaults, out = { version: 1 };
    for (const k of ScalarKeys) if (!same(s[k], d[k])) out[k] = s[k];
    out.types = {};
    for (const [k, v] of Object.entries(s.types)) if (d.types[k] !== v) out.types[k] = v;
    out.models = s.models;
    out.nodeModels = s.nodeModels;
    try { localStorage.setItem(StoreKey, JSON.stringify(out)); } catch { /* 저장 실패는 무시 */ }
  }

  showSettings() {
    const s = this.settings;
    $('exFloorHeight').value = num(s.floorHeight);
    $('exWallHeight').value = num(s.wallHeight);
    $('exWallThickness').value = num(s.wallThickness);
    $('exFloorColor').value = s.floorColor.map(num).join(', ');
    $('exWallColor').value = s.wallColor.map(num).join(', ');
    $('exDoorModel').value = s.doorModel;
    $('exMachineModel').value = s.machineModel;
    $('exMachineSize').value = num(s.machineModelSize);
    $('exBoxModel').value = s.boxModel;
    $('exBoxSize').value = s.boxModelSize.map(num).join(', ');
    $('exDisplayColor').checked = s.useDisplayColor;
    $('exOneLine').checked = s.oneLineElements;
    $('exSplitFloor').checked = s.splitFloor;
    $('exNoFloorType').value = String(s.noFloorType === 91 ? 91 : 92);
    $('exOptimizeWalls').checked = s.optimizeWalls;
    $('exMergeDist').value = num(s.wallMergeDistance);
    $('exModelList').value = s.models.map(m => `${m.name}, ${m.size.map(num).join(', ')}`).join('\n');
    this.updateColorInputs();
    this.buildFloors();
    this.buildTree();
  }

  /** 화면 값 → 설정. 잘못된 값이면 null (오류 문구 표시) */
  readSettings() {
    const s = structuredClone(this.settings);
    const fail = m => { $('exMessage').textContent = m; return null; };
    if (isNaN(s.floorHeight = positive($('exFloorHeight').value))) return fail('FLOOR 높이는 0보다 큰 숫자여야 합니다');
    s.wallHeight = positive($('exWallHeight').value);
    if (!(s.wallHeight >= 0.001)) return fail('WALL 높이는 0.001 m 이상이어야 합니다');
    s.wallThickness = positive($('exWallThickness').value);
    if (!(s.wallThickness >= 0.001)) return fail('WALL 두께는 0.001 m 이상이어야 합니다');
    if (!(s.floorColor = parseColor($('exFloorColor').value))) return fail('FLOOR 색은 0~1 사이 숫자 3개 (R,G,B) 로 입력하세요');
    if (!(s.wallColor = parseColor($('exWallColor').value))) return fail('WALL 색은 0~1 사이 숫자 3개 (R,G,B) 로 입력하세요');
    if (!(s.doorModel = $('exDoorModel').value.trim())) return fail('DOOR 모델을 입력하세요');
    if (!(s.machineModel = $('exMachineModel').value.trim())) return fail('MACHINE 모델을 입력하세요');
    if (isNaN(s.machineModelSize = positive($('exMachineSize').value))) return fail('MACHINE 모델 크기는 0보다 큰 숫자여야 합니다');
    if (!(s.boxModel = $('exBoxModel').value.trim())) return fail('BOX 모델을 입력하세요');
    const bs = $('exBoxSize').value.split(/[,\s/]+/).filter(x => x).map(positive);
    if (bs.length !== 3 || bs.some(x => isNaN(x))) return fail('BOX 모델 크기는 0보다 큰 숫자 3개 (X,Y,Z) 로 입력하세요');
    s.boxModelSize = bs;
    s.useDisplayColor = $('exDisplayColor').checked;
    s.oneLineElements = $('exOneLine').checked;
    s.splitFloor = $('exSplitFloor').checked;
    s.noFloorType = parseInt($('exNoFloorType').value, 10);
    s.optimizeWalls = $('exOptimizeWalls').checked;
    s.wallMergeDistance = positive($('exMergeDist').value);
    if (!(s.wallMergeDistance <= 5)) return fail('합칠 간격은 0보다 크고 5 m 이하인 숫자여야 합니다');
    for (const [id, t] of this.catType) s.types[id] = t;
    const m = parseModels($('exModelList').value);
    if (m.error) return fail(m.error);
    s.models = m.list;
    // 이 도면의 트리 줄만 갱신 (다른 도면용 지정은 그대로)
    for (const [p, v] of this.models) { if (v.trim()) s.nodeModels[p] = v.trim(); else delete s.nodeModels[p]; }
    return s;
  }

  // 표시 색 사용 시 고정 색 입력은 비활성, 색 견본 갱신, FLOOR 를 나눌 때만 "바닥 없는 층" 선택
  updateColorInputs() {
    const fixed = !$('exDisplayColor').checked;
    $('exNoFloorType').disabled = !$('exSplitFloor').checked;
    $('exFloorColor').disabled = !fixed;
    $('exWallColor').disabled = !fixed;
    const f = parseColor($('exFloorColor').value), w = parseColor($('exWallColor').value);
    $('exFloorSwatch').style.background = f ? css(f) : 'transparent';
    $('exWallSwatch').style.background = w ? css(w) : 'transparent';
  }

  // ---------------- 층 (메인 화면과 연동) ----------------
  buildFloors() {
    const host = $('exFloors');
    host.textContent = '';
    this.floorChecks.clear();
    for (const f of [...this.S.floors].sort((a, b) => a.floor - b.floor)) {
      const l = document.createElement('label');
      const cb = document.createElement('input'); cb.type = 'checkbox';
      cb.addEventListener('change', () => this.host.setFloorVisible(f.floor, cb.checked));
      l.append(cb, ` ${this.host.floorName(f.floor)} (영역 #${f.region})`);
      this.floorChecks.set(f.floor, cb);
      host.appendChild(l);
    }
  }

  /** 메인 화면의 층 표시 → 이 창의 체크 */
  syncFloors() {
    for (const [fl, cb] of this.floorChecks) cb.checked = !this.S.hiddenFloors.has(fl);
  }

  // ---------------- 요소 트리 ----------------
  buildTree() {
    const host = $('exTree');
    host.textContent = '';
    this.nodes = []; this.models.clear(); this.catType.clear();
    const s = this.settings;
    const make = (t, parent) => {
      const n = { t, cat: t.cat, path: t.path, label: t.label, objs: t.objs, isCategory: !parent, parent, depth: parent ? parent.depth + 1 : 0, ui: null, kids: null };
      n.children = t.children.map(c => make(c, n));
      if (s.nodeModels[n.path]) this.models.set(n.path, s.nodeModels[n.path]);
      return n;
    };
    // 문자 (형태 없음) 는 출력 대상이 아님
    this.roots = this.S.tree.filter(t => t.cat.id !== 'Label').map(t => make(t, null));
    for (const r of this.roots) {
      const ty = s.types[r.cat.id];
      this.catType.set(r.cat.id, ty && ty !== 'NONE' ? ty : s.defaultType);
      host.appendChild(this.row(r));
    }
    this.refreshChecks();
    this.updateModelRows();
  }

  /** 트리 한 줄 (자식 줄은 처음 펼칠 때 만든다) */
  row(n) {
    const node = document.createElement('div'); node.className = 'node';
    const line = document.createElement('div'); line.className = 'line';
    const tw = document.createElement('span'); tw.className = 'tw';
    tw.textContent = n.children.length ? '▶' : '';
    const sw = document.createElement('i'); sw.className = 'sw';
    sw.style.background = n.isCategory ? n.cat.color : 'transparent';
    if (!n.isCategory) sw.style.borderColor = 'transparent';
    const lbl = document.createElement('label'); lbl.className = 'lbl';
    lbl.style.width = Math.max(90, LabelCol - Indent - 17 - Indent * n.depth) + 'px';
    lbl.style.flex = 'none';
    const cb = document.createElement('input'); cb.type = 'checkbox';
    const tx = document.createElement('span'); tx.title = n.label;
    lbl.append(cb, tx);
    line.append(tw, sw, lbl);
    cb.addEventListener('click', () => this.host.toggleNode(n.cat, n.isCategory, n.objs));

    // 종류 (요소 줄만)
    if (n.isCategory) {
      const sel = document.createElement('select');
      for (const t of this.S.exportDefaults.selectableTypes) sel.add(new Option(t, t));
      sel.value = this.catType.get(n.cat.id);
      sel.addEventListener('change', () => { this.catType.set(n.cat.id, sel.value); this.updateModelRows(); });
      this.highlightWhileFocused(sel, line, n);
      line.appendChild(sel);
    } else { const pad = document.createElement('span'); pad.className = 'pad'; line.appendChild(pad); }

    // 모델 (비우면 위 줄의 지정 → 종류의 기본 모델)
    const model = document.createElement('input');
    model.className = 'model'; model.setAttribute('list', 'modelNames');
    model.value = this.models.get(n.path) || '';
    model.addEventListener('focus', () => this.fillModelNames());
    model.addEventListener('input', () => { this.models.set(n.path, model.value); });
    model.addEventListener('change', () => this.updateModelRows());
    this.highlightWhileFocused(model, line, n);
    line.appendChild(model);

    node.appendChild(line);
    n.ui = { node, line, tw, cb, tx, model };
    this.nodes.push(n);
    tw.addEventListener('click', () => this.expand(n, !(n.kids && !n.kids.hidden)));
    return node;
  }

  /** 줄 펼치기/접기 */
  expand(n, open) {
    if (!n.children.length) return;
    if (open && !n.kids) {
      n.kids = document.createElement('div'); n.kids.className = 'children';
      for (const c of n.children) n.kids.appendChild(this.row(c));
      n.ui.node.appendChild(n.kids);
      this.refreshChecks();
      this.updateModelRows();
    } else if (n.kids) n.kids.hidden = !open;
    n.ui.tw.textContent = open ? '▼' : '▶';
  }

  /** 칸에 초점이 있는 동안: 이 줄을 노란 배경으로, 3D 화면에서는 해당 요소·묶음을 점멸 */
  highlightWhileFocused(input, line, n) {
    input.addEventListener('focus', () => {
      this.unhighlight();
      line.classList.add('hl'); this.hlRow = line;
      this.host.highlight(n.isCategory ? { catId: n.cat.id } : { ids: n.objs });
    });
    input.addEventListener('blur', () => { if (this.hlRow === line) this.unhighlight(); });
  }

  unhighlight() {
    if (this.hlRow) { this.hlRow.classList.remove('hl'); this.hlRow = null; }
    this.host.highlight(null);
  }

  /** 모델 칸의 선택지: 종류별 기본 모델 + 모델 목록 */
  fillModelNames() {
    const names = [$('exBoxModel').value.trim(), $('exMachineModel').value.trim(), $('exDoorModel').value.trim()];
    const m = parseModels($('exModelList').value);
    if (m.list) names.push(...m.list.map(x => x.name));
    const dl = $('modelNames');
    dl.textContent = '';
    for (const nm of [...new Set(names)].filter(x => x)) dl.appendChild(new Option(nm));
  }

  /** 종류가 모델을 쓰지 않으면 (WALL·FLOOR·CONVEYOR) 모델 칸 비활성, 흐린 글자로 실제로 쓰일 모델 표시 */
  updateModelRows() {
    for (const n of this.nodes) {
      const type = this.catType.get(n.cat.id);
      const uses = UsesModel(type);
      const eff = this.effectiveModel(n, type);
      n.ui.model.disabled = !uses;
      n.ui.model.placeholder = uses ? eff : '';
      n.ui.model.title = uses ? `출력 모델: ${(this.models.get(n.path) || '').trim() || eff}  (비우면 위 줄의 지정 → ${type} 기본 모델)` : `${type} 는 모델을 쓰지 않음`;
    }
  }

  /** 이 줄을 비웠을 때 쓰일 모델 (위 줄의 지정 → 종류의 기본 모델) */
  effectiveModel(n, type) {
    for (let x = n.parent; x; x = x.parent) { const m = (this.models.get(x.path) || '').trim(); if (m) return m; }
    return type === 'MACHINE' ? $('exMachineModel').value.trim() : type === 'BOX' ? $('exBoxModel').value.trim() : $('exDoorModel').value.trim();
  }

  /** 메인 화면의 표시 상태 → 트리 체크와 개수 (보이는 수/전체) */
  refreshChecks() {
    if (this.el.hidden || this.builtFor !== this.S.objects) return;
    const hidden = this.S.hiddenObjs;
    for (const n of this.nodes) {
      const st = this.host.nodeState(n.cat, n.objs);
      n.ui.cb.checked = st === true; n.ui.cb.indeterminate = st === null;
      let hid = 0;
      if (hidden.size) for (const o of n.objs) if (hidden.has(o)) hid++;
      n.ui.tx.textContent = hid > 0 && st !== false ? `${n.label} (${n.objs.length - hid}/${n.objs.length})` : `${n.label} (${n.objs.length})`;
    }
  }

  /** 모두 선택 / 모두 해제 (요소 단위, 메인 화면과 같음) */
  setAll(on) {
    const S = this.S;
    this.host.change(() => { for (const r of this.roots) { if (on) S.hiddenCats.delete(r.cat.id); else S.hiddenCats.add(r.cat.id); } });
  }

  /** 이 경로의 줄을 펼쳐 보이고 모델 칸에 초점 (없으면 가장 가까운 위 줄) */
  focusNode(path) {
    let n = null;
    const find = p => {
      for (const r of this.roots) {
        if (r.path === p) return r;
        if (!p.startsWith(r.path + Sep)) continue;
        const walk = x => { if (x.path === p) return x; for (const c of x.children) { if (p === c.path || p.startsWith(c.path + Sep)) { const f = walk(c); if (f) return f; } } return null; };
        return walk(r);
      }
      return null;
    };
    for (let p = path; !n && p; ) {
      n = find(p);
      const k = p.lastIndexOf(Sep);
      if (!n) p = k > 0 ? p.slice(0, k) : '';
    }
    if (!n) return;
    const chain = [];
    for (let x = n.parent; x; x = x.parent) chain.unshift(x);
    for (const x of chain) this.expand(x, true);
    n.ui.line.scrollIntoView({ block: 'center' });
    if (!n.ui.model.disabled) n.ui.model.focus();
    else n.ui.line.classList.add('hl'), setTimeout(() => n.ui.line.classList.remove('hl'), 1500);
  }

  // ---------------- 버튼 ----------------
  reset() {
    this.settings = structuredClone(this.S.exportDefaults);
    this.unhighlight();
    this.showSettings();
    this.syncFloors();
    $('exMessage').textContent = '';
  }

  async doExport() {
    $('exMessage').textContent = '';
    const s = this.readSettings();
    if (!s) return;
    const S = this.S;
    const floors = S.floors.map(f => f.floor).filter(f => !S.hiddenFloors.has(f));
    if (!floors.length) { $('exMessage').textContent = '층을 1개 이상 선택하세요'; return; }
    // 메인 화면에서 켜진 요소만 출력 (하나씩 숨긴 물체는 hidden 으로 따로 제외)
    const enabled = {};
    for (const c of S.cats) enabled[c.id] = !S.hiddenCats.has(c.id);
    const nodeModels = {};
    for (const [p, v] of this.models) if (v.trim()) nodeModels[p] = v.trim();
    const body = { settings: { ...s, enabled, nodeModels }, floors, hidden: [...S.hiddenObjs] };
    delete body.settings.selectableTypes;

    const btn = $('exExport');
    btn.disabled = true; $('exMessage').textContent = '만드는 중…';
    let r;
    try {
      const res = await fetch(`/api/files/${S.id}/export`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
      r = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(r.error || `${res.status} ${res.statusText}`);
    } catch (ex) {
      $('exMessage').textContent = ex.message;
      return;
    } finally { btn.disabled = false; }

    // 설정은 다음 번을 위해 저장
    this.settings = s;
    this.saveSettings(s);
    // 다운로드 (브라우저의 다운로드 폴더 또는 저장 위치 묻기 설정에 따름)
    const url = URL.createObjectURL(new Blob([r.text], { type: 'application/json' }));
    const a = document.createElement('a');
    a.href = url; a.download = r.fileName;
    document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 10000);
    this.host.setStatus(`저장: ${r.fileName}  (${r.summary})`);
    this.close();
  }

  // 제목 줄을 끌어 창 이동
  installDrag() {
    const title = $('exportTitle');
    let start = null;
    title.addEventListener('pointerdown', e => {
      if (e.button !== 0 || e.target.closest('button')) return;
      const r = this.el.getBoundingClientRect();
      start = { x: e.clientX - r.left, y: e.clientY - r.top };
      title.setPointerCapture(e.pointerId);
    });
    title.addEventListener('pointermove', e => {
      if (!start) return;
      const w = this.el.offsetWidth;
      const x = Math.max(-w + 80, Math.min(window.innerWidth - 80, e.clientX - start.x));
      const y = Math.max(0, Math.min(window.innerHeight - 30, e.clientY - start.y));
      Object.assign(this.el.style, { left: x + 'px', top: y + 'px', right: 'auto' });
    });
    title.addEventListener('pointerup', () => { start = null; });
  }
}
