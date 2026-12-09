// 출력 탭 (WPF 판 ExportPanel 과 같은 내용)
//  - 요소 트리는 메인 화면의 트리를 같이 씀: 출력 탭에서는 줄마다 종류·모델 칸이 더 보임
//    (아래 줄의 종류는 비워 두면 위 줄을 따름. 종류가 바뀌는 줄에서는 위 줄의 모델을 물려받지 않음)
//  - 출력 대상 = 보이는 것 (층·요소·하나씩 숨김) 중 "출력에서 제외" 하지 않은 것
//  - 설정·출력 제외는 브라우저 (localStorage) 에 저장
import { Kind } from './meshes.js';

const $ = id => document.getElementById(id);
const Sep = ' > ';
const StoreKey = 'layoutconverter.layoutExport';
const OldStoreKey = 'dxfviewer.layoutExport';   // 이름 바꾸기 전 저장값 (있으면 읽음)
const UsesModel = t => t === 'MACHINE' || t === 'RACK' || t === 'TRUCK' || t === 'BOX' || t === 'DOOR' || t === 'WORKER' || t === 'PILLAR' || t === 'TREE';
const ScalarKeys = ['floorHeight', 'wallHeight', 'wallThickness', 'floorColor', 'wallColor', 'machineModel', 'machineModelSize',
  'doorModel', 'boxModel', 'boxModelSize', 'rackModel', 'truckModel', 'workerModel', 'pillarModel', 'treeModel', 'useDisplayColor', 'oneLineElements', 'optimizeWalls', 'wallMergeDistance',
  'splitFloor', 'noFloorType', 'overallPerFloor', 'hideContained', 'containRatio', 'roadWidth', 'useDraft', 'draftMinSize'];
const LabelWidth = 200;   // 출력 탭: 이름 칸 폭 (들여쓰기만큼 줄여 종류·모델 열을 맞춤)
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
const exportable = n => n.cat.id !== 'Label';   // 문자 라벨은 형태가 없어 출력 대상이 아님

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

/** 문 모델 지정 ("1.5: 모델A, 3: 모델B, 모델C" 또는 모델 이름 하나) → [{ max, name }] (폭 없는 것은 상한 없음) */
function parseDoorModels(text) {
  const r = [];
  for (const part of (text || '').split(',')) {
    const p = part.trim();
    if (!p) continue;
    const k = p.indexOf(':');
    const w = k > 0 ? Number(p.slice(0, k).trim()) : NaN;
    if (k > 0 && !isNaN(w)) { const name = p.slice(k + 1).trim(); if (name) r.push({ max: w, name }); }
    else r.push({ max: Infinity, name: p });
  }
  return r;
}

/** 문 모델 지정의 오류 문구 (올바르면 null) */
function doorModelError(text) {
  for (const part of (text || '').split(',')) {
    const p = part.trim(), k = p.indexOf(':');
    if (k < 0) continue;
    const w = Number(p.slice(0, k).trim());
    if (!(w > 0)) return `DOOR 모델 '${p}' 의 폭은 0보다 큰 숫자 (m) 여야 합니다`;
    if (!p.slice(k + 1).trim()) return `DOOR 모델 '${p}' 에 모델 이름이 없습니다`;
  }
  return parseDoorModels(text).length ? null : 'DOOR 모델을 입력하세요';
}

export class ExportPanel {
  /** host: { S, highlight, setStatus, exclusionChanged, isShown } */
  constructor(host) {
    this.host = host;
    this.settings = null;
    this.models = new Map();   // 경로 → 모델 입력값
    this.catType = new Map();  // 요소 Id → 종류
    this.nodeType = new Map(); // 아래 줄 경로 → 종류 (없으면 위 줄을 따름)
    this.assign = new Map();   // 줄 경로 → { type, model } (실제로 쓰일 종류와 지정 모델. computeAssign 으로 계산)
    this.hlRow = null;
    this.columns = false;      // 출력 탭 (종류·모델 칸 보임)

    $('exExport').addEventListener('click', () => this.doExport());
    $('exReset').addEventListener('click', () => this.reset());
    $('exDisplayColor').addEventListener('change', () => this.updateColorInputs());
    $('exSplitFloor').addEventListener('change', () => this.updateColorInputs());
    for (const id of ['exFloorColor', 'exWallColor']) $(id).addEventListener('input', () => this.updateColorInputs());
    for (const id of ['exBoxModel', 'exMachineModel', 'exRackModel', 'exTruckModel', 'exDoorModel', 'exWorkerModel', 'exPillarModel', 'exTreeModel', 'exModelList'])
      $(id).addEventListener('change', () => { this.updateModelRows(); this.host.typesChanged?.(); });
  }

  get S() { return this.host.S; }

  /** 새 장면: 설정 읽기 */
  load() {
    this.loadSettings();
    this.fromSettings();
    $('exMessage').textContent = '';
    this.showSettings();
  }

  /** 설정 → 이 도면의 줄별 종류·모델 */
  fromSettings() {
    const s = this.settings;
    this.models.clear(); this.catType.clear(); this.nodeType.clear();
    for (const n of this.S.allNodes) {
      if (s.nodeModels[n.path]) this.models.set(n.path, s.nodeModels[n.path]);
      if (!n.isCategory && s.nodeTypes[n.path]) this.nodeType.set(n.path, s.nodeTypes[n.path]);
    }
    for (const r of this.S.tree) { const ty = s.types[r.cat.id]; this.catType.set(r.cat.id, ty && ty !== 'NONE' ? ty : s.defaultType); }
    this.computeAssign();
  }

  // ---------------- 설정 읽기·저장 ----------------
  /** 규칙 파일 기본값 + 브라우저에 저장한 값 */
  loadSettings() {
    const d = this.S.exportDefaults;
    const s = structuredClone(d);
    let saved = null;
    try { saved = JSON.parse(localStorage.getItem(StoreKey) || localStorage.getItem(OldStoreKey) || 'null'); } catch { /* 저장값 없음·깨짐 → 기본값 */ }
    if (saved && typeof saved === 'object') {
      for (const k of ScalarKeys) if (saved[k] !== undefined && typeof saved[k] === typeof d[k]) s[k] = saved[k];
      // MACHINE 모델 크기: 예전 형식 (숫자 하나)·예전 기본값 (2.79, 3.09, 3.3 / 2.9, 3.21, 3.3)·잘못된 값이면 기본값
      if (!Array.isArray(s.machineModelSize) || s.machineModelSize.length !== 3 || s.machineModelSize.some(v => !(v > 0))
          || ['2.79,3.09,3.3', '2.9,3.21,3.3'].includes(s.machineModelSize.join(','))) s.machineModelSize = structuredClone(d.machineModelSize);
      if (saved.types) for (const [k, v] of Object.entries(saved.types)) if (k in s.types && d.selectableTypes.includes(v)) s.types[k] = v;
      if (Array.isArray(saved.models)) {
        s.models = saved.models.filter(m => m && m.name && Array.isArray(m.size) && m.size.length === 3);
        // 규칙 파일의 기본 모델 (나무 등) 은 저장된 목록에 없어도 추가
        for (const m of d.models) if (!s.models.some(x => x.name === m.name)) s.models.push(structuredClone(m));
      }
      if (saved.nodeModels && typeof saved.nodeModels === 'object') Object.assign(s.nodeModels, saved.nodeModels);
      // 예전 작업자 모델 이름 (D/worker015_0) → A/07/worker015_0
      const oldWorker = 'D/worker015_0', newWorker = 'A/07/worker015_0';
      if (s.workerModel === oldWorker) s.workerModel = newWorker;
      for (const [k, v] of Object.entries(s.nodeModels)) if (v === oldWorker) s.nodeModels[k] = newWorker;
      if (saved.nodeTypes && typeof saved.nodeTypes === 'object')
        for (const [k, v] of Object.entries(saved.nodeTypes)) if (d.selectableTypes.includes(v)) s.nodeTypes[k] = v;
      // 출력 제외 (version 2 부터)
      if (saved.version >= 2) {
        if (saved.enabled && typeof saved.enabled === 'object')
          for (const [k, v] of Object.entries(saved.enabled)) if (typeof v === 'boolean') s.enabled[k] = v;
        if (Array.isArray(saved.excludedNodes)) s.excludedNodes = saved.excludedNodes.filter(x => typeof x === 'string');
      }
    }
    this.settings = s;
  }

  /** 규칙 파일 기본값과 다른 것만 저장 (모델 지정은 다른 도면 것도 유지) */
  saveSettings(s) {
    const d = this.S.exportDefaults, out = { version: 2 };
    for (const k of ScalarKeys) if (!same(s[k], d[k])) out[k] = s[k];
    out.types = {};
    for (const [k, v] of Object.entries(s.types)) if (d.types[k] !== v) out.types[k] = v;
    out.enabled = {};
    for (const [k, v] of Object.entries(s.enabled)) if ((d.enabled[k] ?? true) !== v) out.enabled[k] = v;
    out.excludedNodes = s.excludedNodes;
    out.models = s.models;
    out.nodeModels = s.nodeModels;
    out.nodeTypes = s.nodeTypes;
    try { localStorage.setItem(StoreKey, JSON.stringify(out)); } catch { /* 저장 실패는 무시 */ }
  }

  showSettings() {
    const s = this.settings;
    $('exFloorHeight').value = num(s.floorHeight);
    $('exWallHeight').value = num(s.wallHeight);
    $('exRoadWidth').value = num(s.roadWidth);
    $('exWallThickness').value = num(s.wallThickness);
    $('exFloorColor').value = s.floorColor.map(num).join(', ');
    $('exWallColor').value = s.wallColor.map(num).join(', ');
    $('exDoorModel').value = s.doorModel;
    $('exMachineModel').value = s.machineModel;
    $('exMachineSize').value = s.machineModelSize.map(num).join(', ');
    $('exBoxModel').value = s.boxModel;
    $('exRackModel').value = s.rackModel;
    $('exTruckModel').value = s.truckModel;
    $('exBoxSize').value = s.boxModelSize.map(num).join(', ');
    $('exWorkerModel').value = s.workerModel;
    $('exPillarModel').value = s.pillarModel;
    $('exTreeModel').value = s.treeModel;
    $('exDisplayColor').checked = s.useDisplayColor;
    $('exOneLine').checked = s.oneLineElements;
    $('exDraft').checked = s.useDraft;
    $('exDraftMin').value = num(s.draftMinSize);
    $('exSplitFloor').checked = s.splitFloor;
    $('exNoFloorType').value = String(s.noFloorType === 91 ? 91 : 92);
    $('exOptimizeWalls').checked = s.optimizeWalls;
    $('exMergeDist').value = num(s.wallMergeDistance);
    $('exModelList').value = s.models.map(m => `${m.name}, ${m.size.map(num).join(', ')}`).join('\n');
    this.updateColorInputs();
    // 이미 만든 종류·모델 칸도 설정 값으로
    for (const n of this.S.allNodes) {
      if (n.ui?.typeSel) n.ui.typeSel.value = n.isCategory ? this.catType.get(n.cat.id) : this.nodeType.get(n.path) || '';
      if (n.ui?.model) n.ui.model.value = this.models.get(n.path) || '';
    }
    this.updateModelRows();
  }

  /** 화면 값 → 설정. 잘못된 값이면 null (오류 문구 표시) */
  readSettings() {
    const s = structuredClone(this.settings);
    const fail = m => { $('exMessage').textContent = m; $('exSettings').open = true; return null; };
    if (isNaN(s.floorHeight = positive($('exFloorHeight').value))) return fail('FLOOR 높이는 0보다 큰 숫자여야 합니다');
    s.wallHeight = positive($('exWallHeight').value);
    if (!(s.wallHeight >= 0.001)) return fail('WALL 높이는 0.001 m 이상이어야 합니다');
    if (isNaN(s.roadWidth = positive($('exRoadWidth').value))) return fail('ROAD 폭은 0보다 큰 숫자여야 합니다');
    s.wallThickness = positive($('exWallThickness').value);
    if (!(s.wallThickness >= 0.001)) return fail('WALL 두께는 0.001 m 이상이어야 합니다');
    if (!(s.floorColor = parseColor($('exFloorColor').value))) return fail('FLOOR 색은 0~1 사이 숫자 3개 (R,G,B) 로 입력하세요');
    if (!(s.wallColor = parseColor($('exWallColor').value))) return fail('WALL 색은 0~1 사이 숫자 3개 (R,G,B) 로 입력하세요');
    s.doorModel = $('exDoorModel').value.trim();
    const doorErr = doorModelError(s.doorModel);
    if (doorErr) return fail(doorErr);
    if (!(s.machineModel = $('exMachineModel').value.trim())) return fail('MACHINE 모델을 입력하세요');
    const ms = $('exMachineSize').value.split(/[,\s/]+/).filter(x => x).map(positive);
    if (ms.length !== 3 || ms.some(x => isNaN(x))) return fail('MACHINE 모델 크기는 0보다 큰 숫자 3개 (X,Y,높이) 로 입력하세요');
    s.machineModelSize = ms;
    if (!(s.boxModel = $('exBoxModel').value.trim())) return fail('BOX 모델을 입력하세요');
    if (!(s.rackModel = $('exRackModel').value.trim())) return fail('RACK 모델을 입력하세요');
    if (!(s.truckModel = $('exTruckModel').value.trim())) return fail('TRUCK 모델을 입력하세요');
    const bs = $('exBoxSize').value.split(/[,\s/]+/).filter(x => x).map(positive);
    if (bs.length !== 3 || bs.some(x => isNaN(x))) return fail('BOX 모델 크기는 0보다 큰 숫자 3개 (X,Y,Z) 로 입력하세요');
    s.boxModelSize = bs;
    if (!(s.workerModel = $('exWorkerModel').value.trim())) return fail('WORKER 모델을 입력하세요');
    if (!(s.pillarModel = $('exPillarModel').value.trim())) return fail('PILLAR 모델을 입력하세요');
    if (!(s.treeModel = $('exTreeModel').value.trim())) return fail('TREE 모델을 입력하세요');
    s.useDisplayColor = $('exDisplayColor').checked;
    s.oneLineElements = $('exOneLine').checked;
    s.useDraft = $('exDraft').checked;
    s.draftMinSize = parseFloat($('exDraftMin').value);
    if (!(s.draftMinSize >= 0.01 && s.draftMinSize <= 1)) return fail('Draft 최소 크기는 0.01~1 (m) 로 입력하세요');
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
    for (const n of this.S.allNodes) {
      const v = (this.models.get(n.path) || '').trim();
      if (v) s.nodeModels[n.path] = v; else delete s.nodeModels[n.path];
      if (n.isCategory) continue;
      const t = this.nodeType.get(n.path);
      if (t) s.nodeTypes[n.path] = t; else delete s.nodeTypes[n.path];
    }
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

  // ---------------- 트리 줄의 종류·모델 칸 ----------------
  /** 출력 탭이면 종류·모델 칸을 보이고 이름 칸 폭을 맞춤 */
  showColumns(on) {
    this.columns = on;
    $('categoryTree').classList.toggle('out', on);
    if (on) for (const n of this.S.allNodes) if (n.ui) this.attach(n);
    if (!on) this.unhighlight();
    this.updateModelRows();
  }

  /** 트리 줄에 종류·모델 칸 만들기 (출력 탭에서 줄이 처음 그려질 때) */
  attach(n) {
    if (!this.settings || !n.ui || n.ui.out) return;
    const out = document.createElement('span'); out.className = 'out';
    n.ui.tx.style.width = Math.max(80, LabelWidth - Indent * n.depth) + 'px';
    if (exportable(n)) {
      // 종류: 요소 줄 = 요소 전체, 아래 줄 = 그 묶음만 (첫 항목 "(위 줄)" = 위 줄의 종류를 따름)
      const sel = document.createElement('select');
      if (!n.isCategory) sel.add(new Option('', ''));
      for (const t of this.S.exportDefaults.selectableTypes) sel.add(new Option(t, t));
      sel.value = n.isCategory ? this.catType.get(n.cat.id) : this.nodeType.get(n.path) || '';
      sel.addEventListener('change', () => {
        const sub = [], walk = x => { sub.push(x); x.children.forEach(walk); };
        walk(n);
        const before = new Map(sub.map(x => [x.path, this.typeOf(x)]));
        if (n.isCategory) this.catType.set(n.cat.id, sel.value);
        else if (sel.value) this.nodeType.set(n.path, sel.value); else this.nodeType.delete(n.path);
        // 종류가 바뀐 줄 (아래 줄 포함) 은 모델도 그 종류의 것으로 (규칙 파일의 기본 지정이 있으면 그것, 없으면 종류의 기본 모델)
        this.computeAssign();
        for (const x of sub) {
          const t = this.typeOf(x);
          if (t === before.get(x.path)) continue;
          const m = this.baseModel(x, t);
          if (m) this.models.set(x.path, m); else this.models.delete(x.path);
          if (x.ui?.model) x.ui.model.value = m;
        }
        this.typesEdited();
      });
      this.highlightWhileFocused(sel, n);
      out.appendChild(sel);
      n.ui.typeSel = sel;
    } else { const pad = document.createElement('span'); pad.className = 'pad'; out.appendChild(pad); }
    const model = document.createElement('input');
    model.className = 'model'; model.setAttribute('list', 'modelNames');
    model.value = this.models.get(n.path) || '';
    model.disabled = !exportable(n);
    model.addEventListener('focus', () => this.fillModelNames());
    model.addEventListener('input', () => { this.models.set(n.path, model.value); });
    model.addEventListener('change', () => this.typesEdited());
    this.highlightWhileFocused(model, n);
    out.appendChild(model);
    // 칸을 눌러도 줄 고르기·메뉴가 되지 않게
    out.addEventListener('click', e => e.stopPropagation());
    n.ui.line.appendChild(out);
    n.ui.out = out;
    n.ui.model = model;
    this.updateModelRows([n]);
  }

  /** 칸에 초점이 있는 동안: 이 줄을 노란 배경으로, 3D 화면에서는 해당 요소·묶음을 점멸 */
  highlightWhileFocused(input, n) {
    const line = n.ui.line;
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
    const names = ['exBoxModel', 'exMachineModel', 'exRackModel', 'exTruckModel', 'exWorkerModel', 'exPillarModel', 'exTreeModel'].map(id => $(id).value.trim());
    names.push(...parseDoorModels($('exDoorModel').value).map(x => x.name)); // 문은 폭별 모델 각각
    const m = parseModels($('exModelList').value);
    if (m.list) names.push(...m.list.map(x => x.name));
    const dl = $('modelNames');
    dl.textContent = '';
    for (const nm of [...new Set(names)].filter(x => x)) dl.appendChild(new Option(nm));
  }

  /** 종류가 모델을 쓰지 않으면 (WALL·FLOOR·CONVEYOR) 모델 칸 비활성, 흐린 글자로 실제로 쓰일 모델 표시 */
  updateModelRows(nodes) {
    if (!nodes) this.computeAssign();
    for (const n of nodes || this.S.allNodes) {
      if (!n.ui?.model || !exportable(n)) continue;
      const type = this.typeOf(n);
      const uses = UsesModel(type);
      const eff = this.effectiveModel(n, type);
      n.ui.model.disabled = !uses;
      n.ui.model.placeholder = uses ? eff : '';
      n.ui.model.title = uses ? `출력 모델: ${(this.models.get(n.path) || '').trim() || eff}  (비우면 위 줄의 지정 → ${type} 기본 모델)` : `${type} 는 모델을 쓰지 않음`;
      const sel = n.ui.typeSel;
      if (sel && !n.isCategory) {
        // 비어 있으면 위 줄의 종류를 흐리게 표시
        sel.options[0].text = `(${this.typeOf(n.parent)})`;
        sel.classList.toggle('inherit', !sel.value);
        sel.title = sel.value ? `이 묶음만 ${sel.value}` : `위 줄의 종류 (${this.typeOf(n.parent)}) 를 따름`;
      }
    }
  }

  /** 종류·모델 칸이 바뀜 → 칸·요약 갱신, 3D 면 그림도 다시 */
  typesEdited() {
    this.updateModelRows();
    this.updateSummary();
    this.host.typesChanged?.();
  }

  /**
   * 줄마다 실제로 쓰일 종류와 지정 모델 (LayoutExporter.NodeAssignments 와 같은 규칙):
   * 종류 = 이 줄의 지정 → 위 줄, 모델 = 이 줄의 지정 → 위 줄 (종류가 바뀌는 줄에서는 물려받지 않음). 모델 null = 종류의 기본 모델
   */
  computeAssign() {
    this.assign.clear();
    const walk = (n, up) => {
      let type = n.isCategory ? this.catType.get(n.cat.id) : this.nodeType.get(n.path) || up.type;
      let model = up && type === up.type ? up.model : null;
      const m = (this.models.get(n.path) || '').trim();
      if (m) model = m;
      const a = { type, model };
      this.assign.set(n.path, a);
      for (const c of n.children) walk(c, a);
    };
    for (const r of this.S.tree) walk(r, null);
  }

  typeOf(n) { return this.assign.get(n.path)?.type ?? this.catType.get(n.cat.id); }

  /** 규칙 파일 기본값에서 이 줄이 종류 type 일 때 지정된 모델 (차량 → 차량 모델 등). 없으면 '' */
  baseModel(n, type) {
    const d = this.S.exportDefaults, m = d.nodeModels[n.path];
    if (!m) return '';
    let t = null;
    for (let x = n; x && !t; x = x.parent) t = x.isCategory ? d.types[x.cat.id] : d.nodeTypes[x.path];
    return t === type ? m : '';
  }

  /** 물체 번호 → { type, model } (가장 깊은 줄 기준) */
  objAssign(i) {
    const o = this.S.objects[i];
    return this.assign.get(this.S.leafPath.get(i)) || { type: this.catType.get(o.cat.id), model: null };
  }

  /** 모델 이름 → 3D 면 그림 (SurfaceLook.ForModel 과 같음). 모르는 모델은 null */
  modelLook(model) {
    if (!model) return null;
    if (model === $('exWorkerModel').value.trim()) return 'worker';
    if (model === $('exMachineModel').value.trim()) return 'machine';
    if (model === $('exRackModel').value.trim()) return 'rack';
    if (model === $('exTruckModel').value.trim()) return 'vehicle';
    if (model === $('exBoxModel').value.trim()) return 'box';
    return this.S.exportDefaults.modelLooks?.[model] ?? null;
  }

  /** 이 줄을 비웠을 때 쓰일 모델 (같은 종류인 위 줄의 지정 → 종류의 기본 모델) */
  effectiveModel(n, type) {
    const up = n.parent && this.assign.get(n.parent.path);
    if (up && up.type === type && up.model) return up.model;
    return this.typeModel(type);
  }

  /** 종류의 기본 모델 (출력 설정 칸의 값) */
  typeModel(type) {
    const id = { MACHINE: 'exMachineModel', RACK: 'exRackModel', TRUCK: 'exTruckModel', BOX: 'exBoxModel', WORKER: 'exWorkerModel', PILLAR: 'exPillarModel', TREE: 'exTreeModel', DOOR: 'exDoorModel' }[type];
    return id ? $(id).value.trim() : '';
  }

  /** 이 줄의 모델 칸으로 (출력 탭으로 바꾼 뒤 호출) */
  focusModel(n) {
    if (!n.ui) return;
    n.ui.line.scrollIntoView({ block: 'center' });
    if (n.ui.model && !n.ui.model.disabled) n.ui.model.focus();
    else { n.ui.line.classList.add('hl'); setTimeout(() => n.ui.line.classList.remove('hl'), 1500); }
  }

  // ---------------- 출력에서 제외 (표시와 별도. 브라우저에 저장되어 다음에도 유지) ----------------
  isPathExcluded(path) {
    const s = this.settings;
    if (!s) return false;
    const k = path.indexOf(Sep);
    if (s.enabled[k < 0 ? path : path.slice(0, k)] === false) return true;
    for (let p = path; ;) {
      if (s.excludedNodes.includes(p)) return true;
      const j = p.lastIndexOf(Sep);
      if (j < 0) return false;
      p = p.slice(0, j);
    }
  }
  /** 이 줄이 출력에서 빠지는지 (문자 / 카테고리 제외 / 위쪽 묶음 제외 포함) */
  isExcluded(n) { return !!this.settings && (!exportable(n) || this.isPathExcluded(n.path)); }
  /** 이 줄 자체에 제외가 걸려 있는지 */
  isExcludedHere(n) {
    const s = this.settings;
    return !!s && (n.isCategory ? s.enabled[n.cat.id] === false : s.excludedNodes.includes(n.path));
  }

  setExcluded(n, excluded) {
    const s = this.settings;
    if (!s || !exportable(n)) return;
    if (n.isCategory) s.enabled[n.cat.id] = !excluded;
    else if (excluded) { if (!s.excludedNodes.includes(n.path)) s.excludedNodes.push(n.path); }
    else s.excludedNodes = s.excludedNodes.filter(p => p !== n.path);
    // 아래쪽 줄의 지정은 정리 (위에서 정함)
    s.excludedNodes = s.excludedNodes.filter(p => !p.startsWith(n.path + Sep));
    this.saveSettings(s);
    this.host.exclusionChanged();
  }

  /** 지금의 제외 상태 (체크 상태 저장용) */
  getExclusions() {
    const s = this.settings, output = {};
    for (const r of this.S.tree) output[r.cat.id] = s.enabled[r.cat.id] !== false;
    return { output, excludedPaths: [...s.excludedNodes].sort() };
  }

  /** 제외 상태를 통째로 바꿈 (저장한 체크 상태 불러오기) */
  setExclusions(output, excludedPaths) {
    const s = this.settings;
    if (!s) return;
    if (output) for (const [k, v] of Object.entries(output)) if (typeof v === 'boolean') s.enabled[k] = v;
    if (Array.isArray(excludedPaths)) s.excludedNodes = excludedPaths.filter(x => typeof x === 'string');
    this.saveSettings(s);
    this.host.exclusionChanged();
  }

  // ---------------- 요약: 출력될 물체 수 (종류별) ----------------
  updateSummary() {
    const S = this.S;
    if (!this.settings || !S.objects.length) { $('exSummary').textContent = ''; return; }
    const excluded = new Set();
    for (const n of S.allNodes) if (this.isExcludedHere(n)) for (const o of n.objs) excluded.add(o);
    const byType = new Map();
    let total = 0;
    S.objects.forEach((o, i) => {
      if (!o.cat || o.k === Kind.Label || o.cat.id === 'Label' || excluded.has(i) || !this.host.isShown(i)) return;
      const t = this.objAssign(i).type;
      if (!t || t === 'NONE') return;
      byType.set(t, (byType.get(t) || 0) + 1);
      total++;
    });
    const floors = S.floors.filter(f => !S.hiddenFloors.has(f.floor)).length;
    const parts = [...byType].sort((a, b) => b[1] - a[1]).map(([t, c]) => `${t} ${c.toLocaleString()}`);
    $('exSummary').textContent = `출력 대상: ${floors}개 층, 물체 ${total.toLocaleString()}개` + (parts.length ? `  (${parts.join(' · ')})` : '');
  }

  // ---------------- 버튼 ----------------
  reset() {
    this.settings = structuredClone(this.S.exportDefaults);
    const s = this.settings;
    this.fromSettings();
    this.unhighlight();
    this.showSettings();
    this.saveSettings(s);
    $('exMessage').textContent = '';
    this.host.exclusionChanged();
    this.host.typesChanged?.();
    this.host.containChanged?.();
  }

  /** 겹친 요소 숨기기 체크·기준을 설정에 저장 */
  saveContain(on, ratio) {
    if (!this.settings) return;
    this.settings.hideContained = on;
    this.settings.containRatio = ratio;
    this.saveSettings(this.settings);
  }

  async doExport() {
    $('exMessage').textContent = '';
    const s = this.readSettings();
    if (!s) return;
    const S = this.S;
    const floors = S.floors.map(f => f.floor).filter(f => !S.hiddenFloors.has(f));
    if (!floors.length) { $('exMessage').textContent = '보이는 층이 없습니다. 층을 1개 이상 체크하세요'; return; }
    // 출력 = 보이는 것 중 제외하지 않은 것: 숨긴 요소는 이번 출력에서만 끔 (저장하는 설정에는 넣지 않음)
    const enabled = { ...s.enabled };
    for (const c of S.cats) if (S.hiddenCats.has(c.id)) enabled[c.id] = false;
    const nodeModels = { ...s.nodeModels };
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
    $('exMessage').textContent = '';
    // 다운로드 (브라우저의 다운로드 폴더 또는 저장 위치 묻기 설정에 따름)
    const url = URL.createObjectURL(new Blob([r.text], { type: 'application/json' }));
    const a = document.createElement('a');
    a.href = url; a.download = r.fileName;
    document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 10000);
    // Draft.json: 층마다 서버에서 받아 내려받기 (브라우저가 여러 파일 내려받기를 물으면 허용)
    const names = [];
    for (const d of r.drafts || []) {
      try {
        const res = await fetch(d.url);
        if (!res.ok) throw new Error((await res.json().catch(() => ({}))).error || res.statusText);
        const du = URL.createObjectURL(await res.blob());
        const da = document.createElement('a');
        da.href = du; da.download = d.fileName;
        document.body.appendChild(da); da.click(); da.remove();
        setTimeout(() => URL.revokeObjectURL(du), 10000);
        names.push(d.fileName);
      } catch (ex) { $('exMessage').textContent = `${d.fileName} 실패: ${ex.message}`; }
    }
    this.host.setStatus(`저장: ${r.fileName}${names.length ? ' + ' + names.join(', ') : ''}  (${r.summary})`);
  }
}
