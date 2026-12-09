// 메인 화면: 파일 열기 → 층/안 확인 → 3D 생성 → 보기 (WPF 판 MainWindow 와 같은 흐름)
import { Viewer } from './viewer.js';
import { Kind, buildPart, makeMaterial, lookFor, workerFacing, facingRect } from './meshes.js';
import { ExportPanel } from './export.js';
import { showMenu, hideMenu } from './menu.js';
import { Overview } from './overview.js';
import { Assistant } from './assistant.js';

const $ = id => document.getElementById(id);
const MaxUndo = 30;

// ---------------- 상태 ----------------
const S = {
  id: null,              // 서버의 도면 번호
  token: 0,              // 파일을 새로 열면 증가 (이전 처리 중단용)
  info: null,            // 층/안 영역 정보
  setup: null,           // 층/안 입력 상태
  objects: [], cats: [], catById: new Map(), catIndex: new Map(), strings: [],
  floors: [], bounds: null, storyHeight: 4.5, exportDefaults: null,
  parts: new Map(),      // "층|요소|그림" → { floor, catId, look, ids, mesh, starts, vids }
  materials: new Map(),
  catObjs: new Map(),    // 요소 Id → 물체 번호 목록
  tree: [],              // 요소 트리 (요소 → 출처 → 크기)
  allNodes: [],
  leafPath: new Map(),   // 물체 번호 → 가장 깊은 트리 줄의 경로 (모델 지정용)
  hiddenFloors: new Set(), hiddenCats: new Set(), hiddenObjs: new Set(),
  undo: [],
  hl: null,              // 강조 중: { catId } 또는 { ids }
  reveal: null,          // 분석 도우미: 개요도에 그린 영역 (기록에 맞춰 하나씩. null = 모두)
  revealLatest: -1,
  pending: 0,            // 반영하지 않은 답 수
  lastBuild: null,       // 마지막 3D 생성 요청 (답 반영 뒤 이어받기)
};

const viewer = new Viewer($('viewport'), $('labels'), $('selectBox'));

// 사용설명서: 제목 옆 버튼 → 앱 안의 창 (manual.html). 바깥 (어두운 곳) 클릭·Esc·× 로 닫음
{
  const dlg = $('manualDialog'), frame = dlg.querySelector('iframe');
  $('manualButton').onclick = () => { if (!frame.src) frame.src = 'manual.html'; dlg.showModal(); };
  dlg.addEventListener('click', e => { if (e.target === dlg) dlg.close(); });
}
let treeSel = null;   // 트리에서 고른 줄 (null = 없음) → 그 물체를 3D 에서 하늘색으로
let menuSel = null;   // 메뉴가 열려 있는 동안의 대상 id (null = 메뉴 없음)
viewer.onMenuClick = onViewMenuClick;
// Ctrl+클릭으로 고를 때 반투명한 바닥 면 (구역 등) 은 건너뜀
viewer.skipPick = id => { const o = S.objects[id]; return !!o && o.k === Kind.Flat && !!o.cat && o.cat.alpha < 0.99; };
viewer.onBoxSelect = onBoxSelected;
const overview = new Overview($('overview'), $('overviewCanvas'));
overview.drawExtra = drawFrames;
overview.onPick = onOverviewPick;
const assistant = new Assistant($('assistant'));
assistant.say('도면 파일을 열면 읽는 과정과 찾은 것을 여기에 차례로 보여 드립니다. 3D 를 만든 뒤에는 판단이 애매한 것을 여쭤보고, 답은 도면별로 기억해 같은 도면을 다시 열 때 먼저 적용합니다.');

// ---------------- 공통 ----------------
function setStatus(s) { $('statusText').textContent = s || ''; $('busyText').textContent = s || '처리 중…'; }
function setError(s) { $('errorText').textContent = s || ''; }
const sleep = ms => new Promise(r => setTimeout(r, ms));
export const floorName = f => f < 0 ? `B${-f}` : `${f}F`;
const short = s => { s = (s || '').replace(/\n/g, ' '); return s.length > 24 ? s.slice(0, 24) + '…' : s; };

/** "1", "1F", "2층", "B1", "-1" → 층 번호 (없으면 null) */
function parseFloor(s) {
  if (!s || !s.trim()) return null;
  s = s.trim().toUpperCase().replace(/F/g, '').replace(/층/g, '').replace(/階/g, '').trim();
  const neg = s.startsWith('B');
  if (neg) s = s.slice(1);
  if (!/^[+-]?\d+$/.test(s)) return null;
  const n = parseInt(s, 10);
  if (!n) return null;
  return neg ? -Math.abs(n) : n;
}

async function api(path, opts) {
  const r = await fetch(path, opts);
  let j = {};
  try { j = await r.json(); } catch { /* 본문 없음 */ }
  if (!r.ok) throw new Error(j.error || `${r.status} ${r.statusText}`);
  return j;
}
const post = (path, body) => api(path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body || {}) });

/** 서버 처리가 states 중 하나가 될 때까지 기다림 (진행 문구 표시) */
async function waitFor(states, token) {
  for (;;) {
    if (token !== S.token) throw new Error('취소됨');
    const s = await api(`/api/files/${S.id}/status`);
    if (s.message) { setStatus(s.message); if (!states.includes(s.state)) assistant.progress(s.message); }
    if (s.state === 'error') throw new Error(s.error || '오류');
    if (states.includes(s.state)) return s;
    await sleep(400);
  }
}

function showMode(mode) {
  $('setupPanel').hidden = mode !== 'setup';
  $('viewPanel').hidden = mode !== 'view';
  $('zoomAllButton').hidden = mode !== 'view';
  $('overview').hidden = mode !== 'setup';
  if (mode !== 'setup') endPick();
  else overview.redraw();
  $('hint').hidden = mode !== 'start';
  $('busy').hidden = mode !== 'busy';
}

// ---------------- 파일 열기 ----------------
$('fileInput').addEventListener('change', e => { const f = e.target.files[0]; e.target.value = ''; if (f) startLoad(f); });
const isCad = f => /\.(dxf|dwg)$/i.test(f.name);
window.addEventListener('dragover', e => { e.preventDefault(); document.body.classList.add('dragover'); });
window.addEventListener('dragleave', e => { if (!e.relatedTarget) document.body.classList.remove('dragover'); });
window.addEventListener('drop', e => {
  e.preventDefault(); document.body.classList.remove('dragover');
  const f = [...(e.dataTransfer?.files || [])].find(isCad);
  if (f) startLoad(f);
});

function upload(file, token) {
  return new Promise((res, rej) => {
    const x = new XMLHttpRequest();
    x.open('POST', '/api/files?name=' + encodeURIComponent(file.name));
    x.upload.onprogress = e => { if (token === S.token && e.total) { setStatus(`업로드 중… ${Math.round(e.loaded / e.total * 100)}%`); assistant.progress(`업로드 중… ${Math.round(e.loaded / e.total * 100)}%`); } };
    x.onload = () => {
      let j = {}; try { j = JSON.parse(x.responseText); } catch { /* */ }
      x.status < 300 ? res(j) : rej(new Error(j.error || x.statusText));
    };
    x.onerror = () => rej(new Error('업로드 실패 (서버에 연결할 수 없음)'));
    x.send(file);
  });
}

async function startLoad(file) {
  const token = ++S.token;
  setError('');
  $('fileText').textContent = file.name;
  clearScene();
  showMode('busy');
  assistant.clear();
  S.pending = 0; assistant.setPending(0); S.lastBuild = null;
  assistant.progress(`“${file.name}” 를 엽니다`); assistant.endProgress();
  assistant.setBusy('도면 분석 중');
  try {
    const r = await upload(file, token);
    if (token !== S.token) return;
    S.id = r.id;
    await afterAnalyze(token);
  } catch (ex) {
    if (token !== S.token) return;
    setError(ex.message); assistant.setBusy(null); assistant.error(ex.message); showMode('start');
  }
}

/** 분석 끝 → 항상 층/안 화면 (축척·층 확인 후 [3D 생성]) */
async function afterAnalyze(token) {
  assistant.setBusy('도면 분석 중');
  await waitFor(['ready'], token);
  S.info = await api(`/api/files/${S.id}/regions`);
  assistant.setBusy(null); assistant.endProgress();
  assistant.setLearnedCount(S.info.learnedCount ?? 0);
  $('unitMm').value = S.info.unitMm ?? 1;
  overview.unitMm = S.info.unitMm ?? 1;
  // 개요도의 영역 틀은 분석 기록에 맞춰 하나씩 그림
  S.reveal = new Set(); S.revealLatest = -1;
  assistant.sayAll(S.info.story);
  buildSetupUi();
  await overview.load(S.id, S.info.overview);
  showMode('setup');
}

// ---------------- 분석 도우미 ----------------
assistant.onRegion = i => { if (!S.reveal) return; S.reveal.add(i); S.revealLatest = i; overview.redraw(); };
assistant.onStoryEnd = () => { if (!S.reveal) return; S.reveal = null; S.revealLatest = -1; overview.redraw(); };
assistant.onQuestion = q => {
  if (!q) { viewer.setMarks(null); if (S.hl?.question) highlight(null); return; }
  viewer.setMarks(q.marks.filter(m => !S.hiddenFloors.has(m.floor)).map(m => ({ z: m.z + 0.04, xy: m.xy })));
  highlight(q.objects.length ? { ids: q.objects, question: true } : null);
  // 그 위치로 (보는 방향은 그대로). 너무 작으면 주변 10m 까지
  const b = q.bounds;
  if (b) {
    const pad = Math.max(0, 10 - Math.max(b[2] - b[0], b[3] - b[1])) / 2;
    viewer.zoomAll([b[0] - pad, b[1] - pad, b[2] + pad, b[3] + pad], Math.max(q.maxZ, q.minZ + 1), q.minZ);
  }
};
assistant.onAnswer = async (q, value) => {
  try {
    const r = await post(`/api/files/${S.id}/answer`, { kind: q.kind, names: q.names, value });
    assistant.setLearnedCount(r.learnedCount);
    S.pending++; assistant.setPending(S.pending);
  } catch (ex) { assistant.error('답을 저장하지 못했습니다: ' + ex.message); }
};
assistant.onLater = q => post(`/api/files/${S.id}/later`, { kind: q.kind, names: q.names }).catch(() => {});
assistant.onQuiet = () => post(`/api/files/${S.id}/later`, { quiet: true }).catch(() => {});
assistant.onApply = () => applyLearned();
assistant.onManage = () => openLearned();

/** 답 반영: 도면을 다시 읽고 (기억한 답 적용), 층·안 선택을 이어받아 3D 를 다시 만듦 */
async function applyLearned() {
  if (!S.id || !S.setup || S.applying) return;
  S.applying = true; assistant.setApplyEnabled(false);
  const old = [...S.setup.rows.values()].map(x => ({ b: x.r.bounds, index: x.r.index, inc: x.inc.checked, fl: x.fl.value, ox: x.ox.value, oy: x.oy.value, rot: x.rot.value, pins: x.pins }));
  const oldChosen = S.lastBuild ? new Map(Object.entries(S.lastBuild.chosen).map(([k, v]) => [+k, v])) : new Map(S.setup.chosen);
  const token = ++S.token;
  assistant.sayNow('답을 반영해서 도면을 다시 읽겠습니다. 층·안 선택은 그대로 이어받습니다.', 'ask');
  setError(''); clearScene(); showMode('busy');
  try {
    await post(`/api/files/${S.id}/reanalyze?unit=${S.info.unitMm ?? 1}`);
    await afterAnalyze(token);
    S.pending = 0; assistant.setPending(0);
    // 범위가 90% 이상 겹치는 영역끼리 이어받음
    const iou = (a, b) => {
      const ix = Math.min(a[2], b[2]) - Math.max(a[0], b[0]), iy = Math.min(a[3], b[3]) - Math.max(a[1], b[1]);
      if (ix <= 0 || iy <= 0) return 0;
      const i = ix * iy;
      return i / ((a[2] - a[0]) * (a[3] - a[1]) + (b[2] - b[0]) * (b[3] - b[1]) - i);
    };
    const map = new Map(), used = new Set();
    for (const o of old) {
      let best = null, bi = 0;
      for (const x of S.setup.rows.values()) { const v = iou(o.b, x.r.bounds); if (v > bi) { bi = v; best = x; } }
      if (best && bi >= 0.9 && !used.has(best)) { map.set(o.index, best); used.add(best); }
    }
    for (const o of old) {
      const x = map.get(o.index);
      if (!x) continue;
      x.inc.checked = o.inc; x.inc.dispatchEvent(new Event('change'));
      x.fl.value = o.fl; x.ox.value = o.ox; x.oy.value = o.oy; x.rot.value = o.rot;
      x.pins = o.pins.filter(p => map.has(p.ref)).map(p => ({ here: p.here, ref: map.get(p.ref).r.index, there: p.there }));
      updatePinUi(x);
    }
    const chosen = new Map();
    for (const [fl, idx] of oldChosen) { const x = map.get(idx); if (!x) { chosen.clear(); break; } chosen.set(fl, x.r.index); }
    if (oldChosen.size === 0 || chosen.size !== oldChosen.size) {
      refreshChoices();
      assistant.say({ text: '영역이 달라져 층·안 선택을 이어받지 못했습니다. 층·안을 확인하고 [3D 생성] 을 눌러 주세요.', kind: 'ask', region: -1 });
      return;
    }
    S.setup.chosen = chosen;
    refreshChoices();
    if (!$('buildButton').disabled) await doBuild();
  } catch (ex) {
    if (token !== S.token) return;
    setError(ex.message); assistant.error(ex.message); showMode('start');
  } finally {
    S.applying = false; assistant.setApplyEnabled(true);
  }
}

/** 기억한 답 관리 (이 도면): 목록 + 하나씩 / 모두 지우기 */
async function openLearned() {
  if (!S.id || !S.info) { assistant.sayNow('도면을 연 뒤에 이 도면에 기억한 답을 볼 수 있습니다.'); return; }
  const dlg = $('learnedDialog'), rows = dlg.querySelector('.rows');
  let changed = false;
  const fill = async () => {
    const r = await api(`/api/files/${S.id}/learned`);
    dlg.querySelector('.file').textContent = '— ' + r.file;
    rows.textContent = '';
    if (!r.items.length) rows.textContent = '기억한 답이 없습니다.';
    for (const it of r.items) {
      const d = document.createElement('div');
      const k = document.createElement('span'); k.className = 'k'; k.textContent = it.kind === 'layer' ? '레이어' : '블록';
      const n = document.createElement('span'); n.className = 'n'; n.textContent = it.name; n.title = it.name;
      const v = document.createElement('span'); v.textContent = '→ ' + it.label;
      const del = document.createElement('button'); del.className = 'btn small'; del.textContent = '지우기';
      del.onclick = async () => { const x = await post(`/api/files/${S.id}/answer`, { kind: it.kind, name: it.name, value: null }); assistant.setLearnedCount(x.learnedCount); changed = true; fill(); };
      d.append(k, n, v, del);
      rows.appendChild(d);
    }
  };
  dlg.querySelector('.clear').onclick = async () => {
    if (!confirm('이 도면의 답을 모두 지울까요?')) return;
    await post(`/api/files/${S.id}/learned/clear`); assistant.setLearnedCount(0); changed = true; fill();
  };
  dlg.querySelector('.close').onclick = () => dlg.close();
  dlg.onclose = () => { if (changed) { S.pending++; assistant.setPending(S.pending); } };
  try { await fill(); dlg.showModal(); } catch (ex) { assistant.error(ex.message); }
}


// 도면 축척: 도면 1 단위 = ? mm 를 바꾸면 서버에서 다시 읽음 (영역·층 입력은 처음부터)
$('unitApply').addEventListener('click', async () => {
  const v = parseFloat($('unitMm').value);
  if (!(v > 0)) { setError('도면 1 단위는 0 보다 큰 수 (mm) 로 입력하세요'); return; }
  if (S.info && v === (S.info.unitMm ?? 1)) return;
  const token = ++S.token;
  setError('');
  clearScene();
  showMode('busy');
  try {
    await post(`/api/files/${S.id}/reanalyze?unit=${v}`);
    await afterAnalyze(token);
  } catch (ex) {
    if (token !== S.token) return;
    setError(ex.message); showMode('start');
  }
});

// ---------------- 층/안 확인 ----------------
function buildSetupUi() {
  const list = $('regionList');
  list.textContent = '';
  S.setup = { rows: new Map(), chosen: new Map() };
  for (const r of S.info.regions) {
    const box = document.createElement('div'); box.className = 'region';
    let det = r.floor != null && r.floorLabel ? `층: “${short(r.floorLabel)}”` : r.altLabel ? '' : '층: 자동 인식 실패';
    if (r.altLabel) det += `  안: “${short(r.altLabel)}”`;
    box.innerHTML = `<label><input type="checkbox" class="inc"> <b>#${r.index}</b></label><span class="det"></span>
      <div class="row">층 <input type="text" class="fl"> &nbsp;위치 보정 X <input type="text" class="ox" value="0"> Y <input type="text" class="oy" value="0"> m</div>
      <div class="row">회전 <select class="rot"><option value="auto">자동</option><option value="0">0°</option><option value="90">90°</option><option value="180">180°</option><option value="270">270°</option></select><span class="note"></span></div>
      <div class="row"><button class="btn pinbtn" title="이 영역의 점 (건물 모서리 등) 과 아래층 영역의 같은 점을 차례로 클릭해 위치를 맞춤. 2쌍을 고르면 회전도 맞춤">점 맞춤</button><span class="pininfo"></span><a href="#" class="pinclear" hidden>지우기</a></div>`;
    box.querySelector('.det').textContent = det;
    const inc = box.querySelector('.inc'), fl = box.querySelector('.fl');
    inc.checked = r.include;
    fl.value = r.floor != null ? floorName(r.floor) : '';
    const row = { r, inc, fl, ox: box.querySelector('.ox'), oy: box.querySelector('.oy'), rot: box.querySelector('.rot'), note: box.querySelector('.note'),
                  pins: [], pinBtn: box.querySelector('.pinbtn'), pinInfo: box.querySelector('.pininfo'), pinClear: box.querySelector('.pinclear') };
    row.pinBtn.addEventListener('click', () => S.pick?.row === row ? endPick() : startPick(row));
    row.pinClear.addEventListener('click', e => { e.preventDefault(); row.pins = []; if (S.pick?.row === row) endPick(); updatePinUi(row); overview.redraw(); });
    S.setup.rows.set(r.index, row);
    inc.addEventListener('change', () => { box.querySelectorAll('.row input, .row select, .row button').forEach(i => i.disabled = !inc.checked); refreshChoices(); });
    fl.addEventListener('input', refreshChoices);
    list.appendChild(box);
  }
  refreshChoices();
}

/** 층 입력 → 층별 후보 갱신 → 안 선택 라디오 버튼 */
function refreshChoices() {
  const rows = [...S.setup.rows.values()];
  for (const x of rows) {
    x.userFloor = parseFloor(x.fl.value);
    x.eff = x.userFloor ?? x.r.floor;
    x.fl.classList.toggle('bad', x.inc.checked && x.userFloor == null);
  }
  const cands = new Map();
  for (const x of rows.filter(x => x.inc.checked && x.eff != null).sort((a, b) => a.eff - b.eff)) {
    if (!cands.has(x.eff)) cands.set(x.eff, []);
    cands.get(x.eff).push(x.r.index);
  }
  const chosen = S.setup.chosen;
  for (const [k, v] of [...chosen]) if (!cands.has(k) || !cands.get(k).includes(v)) chosen.delete(k);
  for (const [k, v] of cands) if (!chosen.has(k)) chosen.set(k, v[0]);

  const alt = $('altList');
  alt.textContent = '';
  for (const [fl, idxs] of [...cands].sort((a, b) => a[0] - b[0])) {
    if (idxs.length < 2) continue;
    const g = document.createElement('div'); g.className = 'altgroup';
    g.innerHTML = `<b>${floorName(fl)} 안 선택</b>`;
    for (const i of idxs) {
      const r = S.setup.rows.get(i).r;
      const l = document.createElement('label');
      const rb = document.createElement('input');
      rb.type = 'radio'; rb.name = 'alt' + fl; rb.checked = chosen.get(fl) === i;
      rb.addEventListener('change', () => { chosen.set(fl, i); overview.redraw(); });
      l.append(rb, ' ' + (r.altLabel ? `#${i} “${short(r.altLabel)}”` : `#${i}`));
      g.appendChild(l);
    }
    alt.appendChild(g);
  }
  const need = rows.filter(x => x.inc.checked && x.eff == null);
  $('setupWarning').textContent = need.length ? `층이 입력되지 않은 영역이 있습니다: ${need.map(x => '#' + x.r.index).join(', ')}` : '';
  $('buildButton').disabled = need.length > 0 || chosen.size === 0;
  overview.redraw();
}

// 개요도 (도면 축소 그림 + 영역 번호 + 점 맞춤의 점). 확대·이동은 overview.js
function drawFrames(g, toPx) {
  if (!S.setup) return;
  const chosen = new Set(S.setup.chosen.values());
  for (const x of S.setup.rows.values()) {
    const r = x.r, b = r.bounds;
    if (S.reveal && !S.reveal.has(r.index)) continue; // 분석 기록이 아직 이 영역까지 오지 않음
    const isChosen = chosen.has(r.index), latest = S.reveal && r.index === S.revealLatest;
    const col = latest ? 'rgb(30,136,229)' : !x.inc.checked ? 'gray' : isChosen ? 'rgb(30,140,50)' : 'rgb(230,120,20)';
    const [px, py] = toPx(b[0], b[3]), [qx, qy] = toPx(b[2], b[1]);
    if (latest) { g.fillStyle = 'rgba(30,136,229,.12)'; g.fillRect(px, py, qx - px, qy - py); }
    g.strokeStyle = col; g.lineWidth = latest ? 5 : isChosen ? 3 : 2; g.setLineDash([]);
    g.strokeRect(px, py, qx - px, qy - py);
    const f = x.eff != null ? floorName(x.eff) : '?';
    const t = `#${r.index} (${f})`;
    g.font = 'bold 18px sans-serif';
    const w = g.measureText(t).width;
    const lx = Math.max(px, 0) + 4, ly = Math.max(py, 0) + 3;
    g.fillStyle = 'rgba(255,255,255,.85)'; g.fillRect(lx, ly, w + 6, 24);
    g.fillStyle = col; g.fillText(t, lx + 3, ly + 19);
  }
  // 점 맞춤: 이 영역의 점 (빨강) ↔ 기준 영역의 같은 점 (파랑), 번호 = 영역#·순서
  for (const x of S.setup.rows.values()) {
    x.pins.forEach((p, i) => {
      const a = toPx(p.here.x, p.here.y), c = toPx(p.there.x, p.there.y);
      g.strokeStyle = 'rgba(120,120,120,.7)'; g.lineWidth = 1; g.setLineDash([5, 4]);
      g.beginPath(); g.moveTo(a[0], a[1]); g.lineTo(c[0], c[1]); g.stroke(); g.setLineDash([]);
      pinMark(g, a, 'rgb(220,40,40)', `#${x.r.index}-${i + 1}`);
      pinMark(g, c, 'rgb(25,100,220)', `#${p.ref}-${i + 1}`);
    });
  }
  const pk = S.pick;
  if (pk?.here) pinMark(g, toPx(pk.here.x, pk.here.y), 'rgb(220,40,40)', `#${pk.row.r.index}-${pk.row.pins.length + 1}`);
}

function pinMark(g, [x, y], col, label) {
  g.strokeStyle = col; g.lineWidth = 2;
  g.beginPath(); g.arc(x, y, 7, 0, Math.PI * 2); g.stroke();
  g.beginPath(); g.moveTo(x - 11, y); g.lineTo(x + 11, y); g.moveTo(x, y - 11); g.lineTo(x, y + 11); g.stroke();
  g.font = 'bold 13px sans-serif';
  const w = g.measureText(label).width;
  g.fillStyle = 'rgba(255,255,255,.85)'; g.fillRect(x + 9, y - 22, w + 4, 16);
  g.fillStyle = col; g.fillText(label, x + 11, y - 9);
}

// ---------------- 점 맞춤 ----------------
//  [점 맞춤] → 이 영역에서 점 클릭 → 아래층 영역에서 같은 점 클릭 (= 1쌍, 위치) → 한 쌍 더 고르면 회전도 → 끝
//  클릭한 점은 가까운 선 끝점 (건물 모서리 등) 에 붙음. 휠로 확대, 드래그로 이동
function startPick(row) {
  endPick();
  S.pick = { row, here: null };
  row.pinBtn.classList.add('on'); row.pinBtn.textContent = '점 맞춤 끝';
  $('overview').classList.add('picking');
  pickHint();
  overview.redraw();
}

function endPick() {
  const pk = S.pick;
  if (!pk) return;
  S.pick = null;
  pk.row.pinBtn.classList.remove('on'); pk.row.pinBtn.textContent = '점 맞춤';
  $('overview').classList.remove('picking');
  $('ovHint').hidden = true;
  overview.redraw();
}

function pickHint(err) {
  const pk = S.pick;
  if (!pk) return;
  const n = pk.row.pins.length;
  const msg = pk.here ? `아래층 영역에서 같은 점을 클릭하세요 (${n + 1}번째 쌍)`
    : n === 0 ? `#${pk.row.r.index} 안에서 맞출 점 (건물 모서리·기둥 등) 을 클릭하세요`
    : `회전도 맞추려면 #${pk.row.r.index} 에서 떨어진 다른 점을 클릭하세요 (끝내려면 Esc)`;
  const h = $('ovHint');
  h.hidden = false;
  h.innerHTML = '';
  if (err) { const e = document.createElement('div'); e.className = 'err'; e.textContent = err; h.appendChild(e); }
  const m = document.createElement('div'); m.textContent = msg; h.appendChild(m);
  const t = document.createElement('div'); t.className = 'small'; t.textContent = '휠: 확대·축소 / 드래그: 이동 / 클릭한 점은 가까운 선 끝점에 붙음'; h.appendChild(t);
}

/** 점이 든 영역의 줄 (포함한 영역만, 작은 영역 우선) */
function rowAt(p) {
  let best = null;
  for (const x of S.setup.rows.values()) {
    const b = x.r.bounds;
    if (!x.inc.checked || p.x < b[0] || p.x > b[2] || p.y < b[1] || p.y > b[3]) continue;
    const a = (b[2] - b[0]) * (b[3] - b[1]);
    if (!best || a < best.a) best = { x, a };
  }
  return best?.x ?? null;
}

async function onOverviewPick(p, mmPerPx) {
  const pk = S.pick;
  if (!pk) return;
  let pt = p;
  try {
    const r = await api(`/api/files/${S.id}/snap?x=${p.x}&y=${p.y}&r=${14 * mmPerPx}`);
    pt = { x: r.x, y: r.y };
  } catch { /* 붙이기 실패 → 클릭한 점 그대로 */ }
  if (S.pick !== pk) return;
  const at = rowAt(pt);
  if (!pk.here) {
    if (at !== pk.row) { pickHint(`#${pk.row.r.index} 영역 안을 클릭하세요`); return; }
    pk.here = pt;
    pickHint(); overview.redraw();
    return;
  }
  const chosen = new Set(S.setup.chosen.values());
  if (!at || at === pk.row || !chosen.has(at.r.index) || at.eff == null || pk.row.eff == null || at.eff >= pk.row.eff) {
    pickHint('기준은 이 층보다 아래층으로 고른 영역 (초록 테두리) 이어야 합니다'); return;
  }
  const row = pk.row;
  if (row.pins.length && row.pins[0].ref !== at.r.index) row.pins = []; // 기준 영역이 바뀌면 새로
  row.pins.push({ here: pk.here, ref: at.r.index, there: pt });
  row.ox.value = '0'; row.oy.value = '0'; // 위치 보정은 점 맞춤 결과에 더해지므로 0 으로
  pk.here = null;
  updatePinUi(row);
  if (row.pins.length >= 2) endPick(); else { pickHint(); overview.redraw(); }
}

function updatePinUi(row) {
  const n = row.pins.length;
  row.pinInfo.textContent = n ? ` ${n}쌍 (#${row.pins[0].ref} 기준${n >= 2 ? ', 회전 포함' : ''})` : '';
  row.pinClear.hidden = n === 0;
}

$('ovFitButton').addEventListener('click', () => overview.fit());

$('buildButton').addEventListener('click', () => doBuild());

async function doBuild() {
  const token = ++S.token;
  const body = { regions: [], chosen: {} };
  for (const x of S.setup.rows.values())
    body.regions.push({ index: x.r.index, include: x.inc.checked, floor: x.userFloor ?? null, offsetX: parseFloat(x.ox.value) || 0, offsetY: parseFloat(x.oy.value) || 0,
                        rotation: x.rot.value === 'auto' ? null : +x.rot.value, // 회전 null = 자동 (아래층에 맞춤)
                        pins: x.pins.map(p => ({ x: p.here.x, y: p.here.y, ref: p.ref, rx: p.there.x, ry: p.there.y })) });
  for (const [k, v] of S.setup.chosen) body.chosen[k] = v;
  setError(''); showMode('busy');
  assistant.flush(); // 층·안 확인의 기록은 바로 모두 보임
  assistant.endQuestions(); // 앞 3D 의 질문은 닫음 (새 3D 에서 다시 고름)
  assistant.setBusy('3D 생성 중');
  try {
    await post(`/api/files/${S.id}/build`, body);
    await waitFor(['built'], token);
    setStatus('3D 데이터 받는 중…');
    const scene = await api(`/api/files/${S.id}/scene`);
    const ins = await api(`/api/files/${S.id}/insight`);
    if (token !== S.token) return;
    setStatus('메시 생성 중…');
    await sleep(10);
    showScene(scene);
    showAlignNotes(scene.floors);
    const st = await api(`/api/files/${S.id}/status`);
    setStatus(st.message);
    showMode('view');
    S.lastBuild = body;
    assistant.setBusy(null); assistant.endProgress();
    const story = ins.story.slice();
    if (S.hiddenObjs.size > 0 && $('hideContained').checked)
      story.splice(story.length - 1, 0, { text: `같은 요소의 큰 물체 안에 든 물체 ${S.hiddenObjs.size.toLocaleString()}개는 큰 물체에 합쳐 숨겼습니다 (겹친 요소 숨기기).`, kind: 'say', region: -1 });
    assistant.sayAll(story);
    assistant.setQuestions(ins.questions, ins.categories);
  } catch (ex) {
    if (token !== S.token) return;
    setError(ex.message); assistant.setBusy(null); assistant.error(ex.message); showMode('setup');
  }
}

/** 층 맞춤 결과를 층·안 확인 화면의 각 영역에 표시 (다시 선택할 때 참고) */
function showAlignNotes(floors) {
  for (const x of S.setup.rows.values()) x.note.textContent = '';
  const lowest = Math.min(...(floors || []).map(f => f.floor));
  for (const f of floors || []) {
    const x = S.setup.rows.get(f.region);
    if (!x) continue;
    const auto = x.rot.value === 'auto';
    x.note.textContent = f.alignedBy === 'Pins' ? `→ 점 맞춤 (#${f.alignRef} 기준, 회전 ${f.rotation}°)`
      : f.floor === lowest ? (auto ? '→ 기준층 (맨 아래)' : '')
      : f.alignedBy === 'Auto' ? `→ 자동: ${f.rotation}° (겹침 ${Math.round(f.alignScore * 100)}%)`
      : f.alignedBy === 'Frame' ? '→ 도면 틀 왼쪽 아래 맞춤'
      : auto ? '→ 왼쪽 아래 맞춤 (자동 결과가 더 낫지 않음)' : '';
  }
}

$('reselectButton').addEventListener('click', () => { clearScene(); showMode('setup'); });
$('zoomAllButton').addEventListener('click', () => zoomAll());

// ---------------- 3D 표시 ----------------
function clearScene() {
  viewer.setMarks(null);
  exportPanel.unhighlight();
  S.hl = null; viewer.clearHighlight();
  for (const p of S.parts.values()) p.mesh?.geometry.dispose();
  S.parts.clear(); S.catObjs.clear(); S.leafPath.clear();
  S.hiddenFloors.clear(); S.hiddenCats.clear(); S.hiddenObjs.clear(); S.undo = [];
  S.tree = []; S.allNodes = [];
  treeSel = null; menuSel = null; viewer.clearSelection(false);
  $('categoryTree').textContent = ''; $('floorToggles').textContent = '';
  viewer.setMeshes([]); viewer.setLabels([]);
}

function showScene(sc) {
  clearScene();
  S.objects = sc.objects; S.cats = sc.categories; S.strings = sc.strings;
  S.floors = sc.floors; S.bounds = sc.bounds; S.storyHeight = sc.storyHeight; S.exportDefaults = sc.exportDefaults;
  S.catById = new Map(S.cats.map(c => [c.id, c]));
  S.catIndex = new Map(S.cats.map((c, i) => [c.id, i]));
  S.lookTextures = sc.lookTextures !== false;
  S.objects.forEach((o, i) => {
    o.cat = o.c >= 0 ? S.cats[o.c] : null;
    if (!o.cat) return;
    if (!S.catObjs.has(o.cat.id)) S.catObjs.set(o.cat.id, []);
    S.catObjs.get(o.cat.id).push(i);
  });
  for (const c of S.cats) if (!c.visible) S.hiddenCats.add(c.id);
  buildTreeData(sc.tree);
  exportPanel.load(); // 출력 설정 (출력 제외 표시에 필요하므로 트리보다 먼저. 면 그림도 출력 종류로 정하므로 메시보다 먼저)
  initContainment();  // 겹친 요소 숨기기 (설정대로. 메시를 만들기 전에 숨김 목록에 넣음)
  S.materials = new Map();
  S.objects.forEach((o, i) => { if (drawable(o)) { o.lk = lookOf(i); addToPart(i); } });
  updateFacing(new Set());
  for (const p of S.parts.values()) rebuildPart(p);
  buildViewToggles();
  if (outputTab) setTab(false); // 도면을 열거나 3D 를 다시 만들면 항상 표시 탭부터
  applyVisibility();
  viewer.frontView(S.bounds, sceneTop()); // 처음 보기 = 정면 45도
}

const drawable = o => o.cat && o.k !== Kind.Label && o.cat.id !== 'Label';
const partKey = o => `${o.f}|${o.cat.id}|${o.lk || ''}`;

/** 물체를 (층, 요소, 그림) 메시 묶음에 넣음 */
function addToPart(i) {
  const o = S.objects[i], key = partKey(o);
  if (!S.parts.has(key)) S.parts.set(key, { floor: o.f, catId: o.cat.id, look: o.lk || null, ids: [] });
  S.parts.get(key).ids.push(i);
}

/**
 * 물체의 면 그림 = 출력 종류 (줄별 종류 포함) 에 맞춘 그림, 트리 줄에서 지정한 모델에 그림이 있으면 그 그림
 * (작업자 모델 → 작업자 등). 규칙 파일 lookTextures = false 면 모두 단색
 */
function lookOf(i) {
  if (!S.lookTextures) return null;
  const a = exportPanel.objAssign(i);
  return lookFor(a.type, S.objects[i].cat.look, exportPanel.modelLook(a.model));
}

/** (요소, 그림) 재질 (같은 것은 같이 씀) */
function materialOf(catId, look) {
  const key = catId + '|' + (look || '');
  let m = S.materials.get(key);
  if (!m) S.materials.set(key, m = makeMaterial(S.catById.get(catId), () => viewer.render(), look));
  return m;
}

/**
 * 작업자 방향 (1 m 안의 MACHINE 쪽. 출력과 같은 WorkerFacing) 을 다시 계산해 o.fr (돌린 사각형) 에 넣고,
 * 방향이 바뀐 작업자의 요소를 cats 에 넣음
 */
function updateFacing(cats) {
  const workers = [], machines = [];
  S.objects.forEach((o, i) => {
    if (!drawable(o)) return;
    const t = exportPanel.objAssign(i).type;
    if (t === 'WORKER') workers.push(i); else if (t === 'MACHINE') machines.push(i);
  });
  const nf = workerFacing(S.objects, workers, machines);
  S.objects.forEach((o, i) => {
    const a = nf.get(i);
    const fr = a === undefined ? null : facingRect(o, a);
    const same = (!fr && !o.fr) || (fr && o.fr && fr.every((v, k) => Math.abs(v - o.fr[k]) < 1e-9));
    if (!same) { o.fr = fr; if (o.cat) cats.add(o.cat.id); }
  });
}

/** 출력 종류·모델이 바뀜 → 면 그림·작업자 방향이 달라진 물체가 든 요소의 메시만 다시 나눠 만듦 */
function refreshLooks() {
  const cats = new Set();
  updateFacing(cats);
  S.objects.forEach((o, i) => {
    if (!drawable(o)) return;
    const lk = lookOf(i);
    if (lk !== o.lk) { o.lk = lk; cats.add(o.cat.id); }
  });
  if (!cats.size) return;
  viewer.clearHighlight();
  for (const [k, p] of S.parts) if (cats.has(p.catId)) { p.mesh?.geometry.dispose(); S.parts.delete(k); }
  for (const id of cats) for (const i of S.catObjs.get(id) || []) if (drawable(S.objects[i])) addToPart(i);
  for (const p of S.parts.values()) if (cats.has(p.catId)) rebuildPart(p);
  applyVisibility();
  refreshHighlight();
}

function rebuildPart(p) {
  p.mesh?.geometry.dispose();
  const r = buildPart(S.objects, p.ids, S.hiddenObjs, materialOf(p.catId, p.look));
  p.mesh = r.mesh;
}

/** 표시 상태 반영 (투명한 것은 나중에 그림) */
function applyVisibility() {
  const order = id => { const c = S.catById.get(id); return (c.alpha < 0.99 ? 1000 : 0) + S.catIndex.get(id); };
  const meshes = [...S.parts.values()]
    .filter(p => p.mesh && !S.hiddenFloors.has(p.floor) && !S.hiddenCats.has(p.catId))
    .sort((a, b) => order(a.catId) - order(b.catId)).map(p => p.mesh);
  viewer.setMeshes(meshes);
  const labels = [];
  if (!S.hiddenCats.has('Label'))
    for (const i of S.catObjs.get('Label') || []) {
      const o = S.objects[i];
      if (S.hiddenFloors.has(o.f) || S.hiddenObjs.has(i)) continue;
      labels.push({ text: o.t, x: o.r[0], y: o.r[1], z: o.b });
    }
  viewer.setLabels(labels);
  refreshHighlight();
  updateSelection();
}

/** 장면 맨 위 높이 (맨 위층 + 층 높이) */
function sceneTop() {
  return S.floors.length ? Math.max(...S.floors.map(f => f.elevation)) + S.storyHeight : 5;
}

function zoomAll() {
  viewer.zoomAll(S.bounds, sceneTop());
}

function buildViewToggles() {
  const ft = $('floorToggles');
  ft.textContent = '';
  for (const f of S.floors) {
    const l = document.createElement('label'); l.style.display = 'block';
    const cb = document.createElement('input'); cb.type = 'checkbox'; cb.checked = true;
    cb.addEventListener('change', () => setFloorVisible(f.floor, cb.checked));
    cb.dataset.floor = f.floor;
    l.append(cb, ` ${floorName(f.floor)}  (영역 #${f.region})`);
    ft.appendChild(l);
  }
  renderTree($('categoryTree'));
  updateHiddenInfo();
}

/** 층 표시 ON/OFF */
function setFloorVisible(fl, on) {
  if (S.hiddenFloors.has(fl) === !on) return;
  if (on) S.hiddenFloors.delete(fl); else S.hiddenFloors.add(fl);
  $('floorToggles').querySelectorAll('input').forEach(cb => { if (+cb.dataset.floor === fl) cb.checked = on; });
  applyVisibility();
  exportPanel.updateSummary();
}

// ---------------- 요소 트리 (요소 → 출처 → 크기) ----------------
function buildTreeData(tree) {
  S.tree = []; S.allNodes = []; S.leafPath.clear();
  const make = (t, parent, depth) => {
    const n = { cat: S.cats[t.c], isCategory: !parent, label: t.l, path: t.p, depth, parent, children: [], objs: null };
    S.allNodes.push(n);
    if (t.ch) { n.children = t.ch.map(c => make(c, n, depth + 1)); n.objs = n.children.flatMap(c => c.objs); }
    else n.objs = t.o;
    return n;
  };
  S.tree = tree.map(t => make(t, null, 0));
  // 물체 → 가장 깊은 줄 (위에서부터 덮어씀)
  const walk = n => { for (const o of n.objs) S.leafPath.set(o, n.path); n.children.forEach(walk); };
  S.tree.forEach(walk);
}

/** 켜짐 true / 꺼짐 false / 일부만 보임 null */
function nodeState(cat, objs) {
  if (S.hiddenCats.has(cat.id)) return false;
  let hid = 0;
  if (S.hiddenObjs.size) for (const o of objs) if (S.hiddenObjs.has(o)) hid++;
  return hid === 0 ? true : hid === objs.length ? false : null;
}
function hiddenCount(objs) {
  let hid = 0;
  if (S.hiddenObjs.size) for (const o of objs) if (S.hiddenObjs.has(o)) hid++;
  return hid;
}

/** 트리 그리기 (메인 화면). 자식 줄은 처음 펼칠 때 만든다 */
function renderTree(host) {
  host.textContent = '';
  for (const n of S.tree) host.appendChild(treeLine(n));
  refreshTree();
}

function treeLine(n) {
  const node = document.createElement('div'); node.className = 'node';
  const line = document.createElement('div'); line.className = 'line';
  const tw = document.createElement('span'); tw.className = 'tw';
  tw.textContent = n.children.length ? '▶' : '';
  line.appendChild(tw);
  // 색 견본 (요소 줄만. 묶음 줄은 같은 폭의 빈칸 → 출력 탭의 열이 맞음)
  const sw = document.createElement('i'); sw.className = n.isCategory ? 'sw' : 'sw blank';
  if (n.isCategory) sw.style.background = n.cat.color;
  line.appendChild(sw);
  // 체크 = 보이기·숨기기, 이름 클릭 = 줄 고르기 (3D 에서 하늘색 표시, 다시 누르면 해제)
  const cb = document.createElement('input'); cb.type = 'checkbox';
  const tx = document.createElement('span'); tx.className = 'tx';
  line.append(cb, tx);
  node.appendChild(line);
  n.ui = { cb, tx, line };
  cb.addEventListener('click', () => toggleNode(n.cat, n.isCategory, n.objs));
  line.addEventListener('click', e => { if (e.target !== cb && e.target !== tw) selectTreeNode(treeSel === n ? null : n); });
  let kids = null;
  const toggle = () => {
    if (!n.children.length) return;
    if (!kids) {
      kids = document.createElement('div'); kids.className = 'children';
      for (const c of n.children) kids.appendChild(treeLine(c));
      node.appendChild(kids);
      refreshTree();
    } else kids.hidden = !kids.hidden;
    tw.textContent = kids.hidden ? '▶' : '▼';
  };
  tw.addEventListener('click', toggle);
  n.ui.expand = () => { if (!kids || kids.hidden) toggle(); }; // 펼치기 (3D → 트리 연동용)
  line.addEventListener('contextmenu', e => {
    e.preventDefault();
    const items = [
      { text: n.isCategory ? '이 요소만 표시' : '이 묶음만 표시', act: () => showOnly(n.objs) },
      { text: '모두 표시', act: showAll },
    ];
    outputItems(items, n, '');
    showMenu(e.clientX, e.clientY, items, endMenuSelection);
    showMenuSelection(n.objs.filter(isShown));
  });
  if (exportPanel.columns) exportPanel.attach(n);
  return node;
}

/** 트리 체크 상태와 개수 (보이는 수/전체) 갱신 */
function refreshTree() {
  for (const n of S.allNodes) {
    if (!n.ui) continue;
    const st = nodeState(n.cat, n.objs);
    n.ui.cb.checked = st === true; n.ui.cb.indeterminate = st === null;
    const hid = hiddenCount(n.objs);
    n.ui.tx.textContent = hid > 0 && st !== false ? `${n.label} (${n.objs.length - hid}/${n.objs.length})` : `${n.label} (${n.objs.length})`;
    // 출력에서 제외: 회색 취소선
    const ex = n.cat.id !== 'Label' && exportPanel.isExcluded(n);
    n.ui.tx.classList.toggle('ex', ex);
    n.ui.tx.title = ex ? `${n.label}\n출력에서 제외 (오른쪽 클릭으로 다시 포함)` : n.label;
  }
  exportPanel.updateSummary();
}

/** 트리 체크를 누름: 켜짐 → 끔, 꺼짐·일부 → 모두 켬 */
function toggleNode(cat, isCategory, objs) {
  const on = nodeState(cat, objs) !== true;
  const id = cat.id;
  change(() => {
    if (isCategory) {
      if (!on) S.hiddenCats.add(id);
      else if (!S.hiddenCats.delete(id)) for (const o of objs) S.hiddenObjs.delete(o); // 일부만 보이던 요소 → 모두 보이게
    } else if (!on) for (const o of objs) S.hiddenObjs.add(o);
    else {
      // 꺼져 있던 요소의 묶음을 켜면 그 묶음만 보이게
      if (S.hiddenCats.delete(id)) {
        const keep = new Set(objs);
        for (const o of S.catObjs.get(id)) if (!keep.has(o)) S.hiddenObjs.add(o);
      }
      for (const o of objs) S.hiddenObjs.delete(o);
    }
  });
}

function updateHiddenInfo() {
  $('hiddenBar').hidden = !(S.hiddenObjs.size > 0 || S.undo.length > 0);
  // 겹친 요소 숨기기로 숨긴 것은 따로 셈
  let ab = 0;
  if ($('hideContained').checked) for (const i of absorbed) if (S.hiddenObjs.has(i)) ab++;
  const own = S.hiddenObjs.size - ab, parts = [];
  if (own > 0) parts.push(`하나씩 숨긴 물체 ${own.toLocaleString()}개`);
  if (ab > 0) parts.push(`겹쳐서 숨긴 물체 ${ab.toLocaleString()}개`);
  $('hiddenText').textContent = parts.length ? parts.join(' · ') + ' (출력에서도 제외)' : '';
}

// ---------------- 겹친 요소 숨기기: 같은 층·같은 요소의 더 큰 물체에 기준 % 이상 든 물체를 숨김 (큰 요소에 흡수) ----------------
//  비율 (o.ct) 은 서버가 계산 (Core Containment). 숨김은 하나씩 숨긴 물체와 같은 목록에 넣으므로 출력·트리 개수·되돌리기에 그대로 반영됨
let containRatio = 0.7;
let absorbed = new Set();   // 지금 기준으로 숨길 물체 번호
const absorbedAt = r => { const s = new Set(); S.objects.forEach((o, i) => { if (o.ct >= r - 1e-9) s.add(i); }); return s; };

/** 새 장면: 저장된 설정대로 체크·숨김 (처음 상태이므로 되돌리기에는 넣지 않음) */
function initContainment() {
  const s = exportPanel.settings;
  containRatio = s.containRatio ?? 0.7;
  absorbed = absorbedAt(containRatio);
  showContainUi(!!s.hideContained);
  if (s.hideContained) for (const i of absorbed) S.hiddenObjs.add(i);
}

function showContainUi(on) {
  $('hideContained').checked = on;
  $('containRatio').value = String(Math.round(containRatio * 100));
}

$('hideContained').addEventListener('change', () => {
  if (!S.objects.length) return;
  const on = $('hideContained').checked;
  change(() => { for (const i of absorbed) { if (on) S.hiddenObjs.add(i); else S.hiddenObjs.delete(i); } });
  exportPanel.saveContain(on, containRatio);
  setStatus(on ? `겹친 요소 숨기기: ${absorbed.size.toLocaleString()}개 숨김 (Ctrl+Z 로 되돌리기)` : '겹친 요소 숨기기 해제');
});

/** 기준 % 변경: 켜져 있으면 숨길 물체를 다시 정함 */
$('containRatio').addEventListener('change', () => {
  if (!S.objects.length) return;
  const on = $('hideContained').checked;
  const pct = parseFloat($('containRatio').value);
  if (!(pct >= 50 && pct <= 100)) { setStatus('겹친 요소 숨기기의 기준은 50~100 (%) 사이 숫자로 입력하세요'); showContainUi(on); return; }
  const r = Math.round(pct) / 100;
  if (Math.abs(r - containRatio) < 1e-9) { showContainUi(on); return; }
  const old = absorbed;
  containRatio = r; absorbed = absorbedAt(r);
  if (on) change(() => { for (const i of old) S.hiddenObjs.delete(i); for (const i of absorbed) S.hiddenObjs.add(i); });
  showContainUi(on);
  exportPanel.saveContain(on, containRatio);
});

/** 되돌리기 후: 숨김 목록에 흡수 대상이 모두 들어 있으면 체크, 아니면 해제 */
function syncContainCheck() {
  if (!absorbed.size) return;
  let on = true;
  for (const i of absorbed) if (!S.hiddenObjs.has(i)) { on = false; break; }
  if (on === $('hideContained').checked) return;
  showContainUi(on);
  exportPanel.saveContain(on, containRatio);
  updateHiddenInfo();
}

/** 출력 설정을 기본값으로 되돌림 → 겹친 요소 숨기기도 설정대로 */
function containSettingsChanged() {
  if (!S.objects.length) return;
  const s = exportPanel.settings, was = $('hideContained').checked, old = absorbed;
  containRatio = s.containRatio ?? 0.7;
  absorbed = absorbedAt(containRatio);
  showContainUi(!!s.hideContained);
  if (was || s.hideContained)
    change(() => { if (was) for (const i of old) S.hiddenObjs.delete(i); if (s.hideContained) for (const i of absorbed) S.hiddenObjs.add(i); });
}

/** 숨김 상태 바꾸기: 바뀌기 전 상태를 되돌리기용으로 쌓고 표시 갱신 */
function change(act) {
  const objs = new Set(S.hiddenObjs), cats = new Set(S.hiddenCats);
  act();
  if (setEq(objs, S.hiddenObjs) && setEq(cats, S.hiddenCats)) { refreshTree(); return; }
  S.undo.push({ objs, cats });
  if (S.undo.length > MaxUndo) S.undo.shift();
  applyChange(objs);
}
const setEq = (a, b) => a.size === b.size && [...a].every(x => b.has(x));

/** 바뀐 (층, 요소) 메시만 다시 만들고 화면·트리·출력 요약 갱신 */
function applyChange(beforeObjs) {
  const keys = new Set();
  for (const o of beforeObjs) if (!S.hiddenObjs.has(o)) keys.add(o);
  for (const o of S.hiddenObjs) if (!beforeObjs.has(o)) keys.add(o);
  const partKeys = new Set([...keys].map(i => S.objects[i]).filter(drawable).map(partKey));
  for (const k of partKeys) { const p = S.parts.get(k); if (p) rebuildPart(p); }
  applyVisibility();
  refreshTree();
  updateHiddenInfo();
}

function undo() {
  const u = S.undo.pop();
  if (!u) return;
  const before = new Set(S.hiddenObjs);
  S.hiddenObjs = u.objs; S.hiddenCats = u.cats;
  applyChange(before);
  syncContainCheck();
}

/** 하나씩 숨긴 것을 모두 보이고, 요소도 처음 상태로 (문자 등 기본 숨김 요소는 그대로) */
function showAll() {
  change(() => {
    S.hiddenObjs.clear();
    if ($('hideContained').checked) for (const i of absorbed) S.hiddenObjs.add(i); // 겹친 요소 숨기기는 체크로 끔
    for (const c of S.cats) if (c.visible) S.hiddenCats.delete(c.id);
  });
}

/** 주어진 물체만 보이게 (다른 요소는 끄고, 같은 요소 안의 나머지는 숨김) */
function showOnly(ids) {
  const keep = new Set(ids);
  const cats = new Set(ids.map(i => S.objects[i].cat?.id));
  change(() => {
    for (const [id, list] of S.catObjs) {
      if (!cats.has(id)) { S.hiddenCats.add(id); continue; }
      S.hiddenCats.delete(id);
      for (const o of list) if (keep.has(o)) S.hiddenObjs.delete(o); else S.hiddenObjs.add(o);
    }
  });
}

$('undoButton').addEventListener('click', undo);
$('showAllButton').addEventListener('click', showAll);
window.addEventListener('keydown', e => {
  // Ctrl+Z: 숨기기 되돌리기 (입력 칸에서는 원래 동작)
  if (e.key.toLowerCase() === 'z' && (e.ctrlKey || e.metaKey) && !e.shiftKey && !$('viewPanel').hidden && !/INPUT|TEXTAREA|SELECT/.test(e.target.tagName)) {
    e.preventDefault(); undo();
  }
  if (e.key === 'Escape') {
    if (S.pick) endPick();
    else if (!$('ctxMenu').hidden) hideMenu();
    else if (treeSel) selectTreeNode(null); // 트리에서 고른 줄 해제
  }
});

// ---------------- 선택 표시 (하늘색) ----------------
// 메뉴가 열려 있으면 메뉴 대상, 아니면 트리에서 고른 줄의 보이는 물체 (treeSel·menuSel 은 위쪽에 선언)

function selectTreeNode(n) {
  treeSel?.ui?.line.classList.remove('sel');
  treeSel = n;
  n?.ui?.line.classList.add('sel');
  updateSelection();
}
/** 물체가 든 가장 깊은 줄을 펼쳐 보이고 골라 둠 (3D 에서 Ctrl+클릭 → 트리) */
function revealInTree(id) {
  const path = S.leafPath.get(id);
  const n = path && S.allNodes.find(x => x.path === path);
  if (!n) return;
  const chain = [];
  for (let p = n.parent; p; p = p.parent) chain.unshift(p);
  for (const p of chain) p.ui?.expand();
  if (!n.ui) return;
  if (treeSel !== n) selectTreeNode(n);
  n.ui.line.scrollIntoView({ block: 'nearest' });
}
function showMenuSelection(ids) { menuSel = ids && ids.length ? ids : null; updateSelection(); }
function endMenuSelection() { menuSel = null; updateSelection(); }

function updateSelection() {
  const ids = menuSel ?? (treeSel ? treeSel.objs.filter(isShown) : null);
  if (ids && ids.length) viewer.setSelection(S.objects, ids); else viewer.clearSelection();
}

/** 지금 화면에 보이는 물체인지 (층·요소·하나씩 숨김) */
function isShown(i) {
  const o = S.objects[i];
  return !S.hiddenObjs.has(i) && !S.hiddenFloors.has(o.f) && !(o.cat && S.hiddenCats.has(o.cat.id));
}

// ---------------- 3D 화면에서 고르기 ----------------
function undoItems(items) {
  if (!S.undo.length && !S.hiddenObjs.size) return;
  if (items.length) items.push({ sep: true });
  if (S.undo.length) items.push({ text: '되돌리기 (Ctrl+Z)', act: undo });
  items.push({ text: '모두 표시', act: showAll });
}

/** Ctrl + 클릭: 클릭한 물체 메뉴 (메뉴가 열려 있는 동안 그 물체를 하늘색으로 표시) */
function onViewMenuClick(p, e) {
  if (!S.objects.length) return;
  const items = [];
  const id = viewer.pick(p);
  // 물체가 없는 곳 → 아무것도 고르지 않은 상태로 (트리에서 고른 줄도 해제)
  if (id < 0) { selectTreeNode(null); return; }
  {
    const o = S.objects[id];
    const list = S.catObjs.get(o.cat.id);
    const same = list.filter(i => S.objects[i].s === o.s && S.objects[i].z === o.z);
    const src = list.filter(i => S.objects[i].s === o.s);
    const vis = l => l.filter(i => !S.hiddenObjs.has(i)).length;
    const size = o.z >= 0 ? S.strings[o.z] : null;
    items.push({ title: `${o.cat.name} · ${S.strings[o.s] || '기타'}` + (size ? ' · ' + size : '') });
    items.push({ sep: true });
    items.push({ text: '이것 숨기기', act: () => change(() => S.hiddenObjs.add(id)) });
    if (same.length > 1) items.push({ text: `같은 것 모두 숨기기 (${vis(same).toLocaleString()}개)`, act: () => change(() => same.forEach(i => S.hiddenObjs.add(i))) });
    if (src.length > same.length) items.push({ text: `같은 출처 모두 숨기기 (${vis(src).toLocaleString()}개)`, act: () => change(() => src.forEach(i => S.hiddenObjs.add(i))) });
    items.push({ text: `이 요소 (${o.cat.name}) 숨기기`, act: () => change(() => S.hiddenCats.add(o.cat.id)) });
    items.push({ text: same.length > 1 ? `같은 것만 표시 (${same.length.toLocaleString()}개)` : '이것만 표시', act: () => showOnly(same) });
    const path = S.leafPath.get(id);
    const leaf = path && S.allNodes.find(x => x.path === path);
    if (leaf) {
      const sep = ' > ', k = path.indexOf(sep);
      outputItems(items, leaf, ` (묶음: ${k >= 0 ? path.slice(k + sep.length) : o.cat.name})`);
    }
  }
  undoItems(items);
  if (!items.length) return;
  showMenu(e.clientX, e.clientY, items, endMenuSelection);
  if (id >= 0) { showMenuSelection([id]); revealInTree(id); } // 트리에서도 그 물체의 줄을 골라 둠
}

function onBoxSelected(r, e) {
  if (!S.objects.length) return;
  const sel = [];
  for (const p of S.parts.values()) {
    if (S.hiddenFloors.has(p.floor) || S.hiddenCats.has(p.catId)) continue;
    for (const i of p.ids) if (!S.hiddenObjs.has(i) && viewer.insideRect(S.objects[i], r)) sel.push(i);
  }
  const items = [];
  if (!sel.length) items.push({ text: '범위 안에 완전히 들어간 물체가 없습니다', off: true });
  else {
    const counts = new Map();
    for (const i of sel) { const n = S.objects[i].cat.name; counts.set(n, (counts.get(n) || 0) + 1); }
    const summary = [...counts].sort((a, b) => b[1] - a[1]).slice(0, 4).map(([n, c]) => `${n} ${c.toLocaleString()}`).join(' · ');
    items.push({ title: `선택 ${sel.length.toLocaleString()}개: ${summary}` });
    items.push({ sep: true });
    items.push({ text: '선택한 것 숨기기', act: () => change(() => sel.forEach(i => S.hiddenObjs.add(i))) });
    items.push({ text: '선택한 것만 표시', act: () => showOnly(sel) });
  }
  undoItems(items);
  showMenu(e.clientX, e.clientY, items, endMenuSelection);
  showMenuSelection(sel);
}

// ---------------- 강조 (출력 탭에서 종류·모델 칸을 고른 요소·묶음) ----------------
function highlight(h) { S.hl = h; refreshHighlight(); }
function refreshHighlight() {
  const h = S.hl;
  if (!h) { viewer.clearHighlight(); return; }
  if (h.catId) {
    // 요소: 보이는 메시는 재질만 바꾸고, 숨긴 것은 강조 메시로 (숨김 상태여도 표시)
    const vis = [...S.parts.values()].filter(p => p.catId === h.catId && p.mesh && !S.hiddenFloors.has(p.floor) && !S.hiddenCats.has(p.catId));
    const ids = vis.length ? null : (S.catObjs.get(h.catId) || []).filter(i => !S.hiddenFloors.has(S.objects[i].f));
    viewer.setHighlight(vis.map(p => p.mesh), S.objects, ids);
  } else viewer.setHighlight(null, S.objects, h.ids.filter(i => !S.hiddenFloors.has(S.objects[i].f)));
}

// ---------------- 탭: 표시 / 출력 (Layout JSON) ----------------
// 트리는 같이 쓰고, 출력 탭에서는 종류·모델 칸과 출력 설정이 보임
let outputTab = false;
const exportPanel = new ExportPanel({
  get S() { return S; },
  highlight, setStatus, isShown,
  exclusionChanged: () => refreshTree(),
  typesChanged: () => refreshLooks(),
  containChanged: () => containSettingsChanged(),
});

function setTab(output) {
  outputTab = output;
  $('tabView').classList.toggle('on', !output);
  $('tabOutput').classList.toggle('on', output);
  $('side').classList.toggle('wide', output);
  $('viewFooter').hidden = output;
  $('outputFooter').hidden = !output;
  $('columnHeader').hidden = !output;
  if (!output && modelsShown) showModels(false); // 표시 탭으로 바꾸면 모델 칸 닫음
  $('treeHelp').textContent = output
    ? '보이는 요소 중 취소선이 없는 것을 출력합니다. 체크 = 보이기·숨기기 (출력에도 반영) / 오른쪽 클릭: 출력에서 제외·다시 포함 (표시는 그대로). 모델 칸은 오른쪽 클릭 → 모델 지정… 으로 열기 (비워 두면 위 줄의 지정 → 종류의 기본 모델. 표시 탭으로 바꾸면 닫힘)'
    : '▶ 를 펼치면 출처 (레이어·블록·형상·문자) 와 크기별로 묶어 보이기·숨기기. 이름 클릭: 3D 에서 하늘색 표시 (다시 클릭·Esc: 해제) / 오른쪽 클릭: 이것만 표시·출력에서 제외. 취소선 = 출력에서 제외';
  if (S.objects.length) exportPanel.showColumns(output);
  if (output) exportPanel.updateSummary();
  viewer.resize?.();
}
$('tabView').addEventListener('click', () => setTab(false));
$('tabOutput').addEventListener('click', () => setTab(true));

/** 모델 칸 보이기·숨기기 (기본 숨김. 저장하지 않음) */
let modelsShown = false;
function showModels(on) {
  modelsShown = on;
  $('categoryTree').classList.toggle('models', on);
  $('side').classList.toggle('models', on);
  $('modelHeader').hidden = !on;
  viewer.resize?.();
}

/** 출력 탭으로 바꾸고 이 줄의 모델 칸으로 이동 */
function goToModel(n) {
  setTab(true);
  showModels(true);
  const chain = [];
  for (let p = n.parent; p; p = p.parent) chain.unshift(p);
  for (const p of chain) p.ui?.expand();
  exportPanel.focusModel(n);
}

/** 메뉴에 출력 관련 항목 (출력에서 제외·다시 포함, 모델 지정) */
function outputItems(items, n, suffix) {
  if (n.cat.id === 'Label') return;
  if (items.length) items.push({ sep: true });
  if (exportPanel.isExcludedHere(n)) items.push({ text: '출력에 다시 포함' + suffix, act: () => exportPanel.setExcluded(n, false) });
  else if (exportPanel.isExcluded(n)) items.push({ text: '출력에서 제외됨 (위 줄에서 제외)' + suffix, off: true });
  else items.push({ text: '출력에서 제외 (표시는 그대로)' + suffix, act: () => exportPanel.setExcluded(n, true) });
  items.push({ text: '모델 지정…' + suffix, act: () => goToModel(n) });
}

// ---------------- 저장한 체크 상태 (표시 + 출력 제외). 고르면 바로 적용, Ctrl+Z 로 되돌리기 ----------------
const PresetKey = 'layoutconverter.presets';
function loadPresets() {
  try { const l = JSON.parse(localStorage.getItem(PresetKey) || '[]'); return Array.isArray(l) ? l.filter(p => p && p.name) : []; }
  catch { return []; }
}
function savePresets(list) {
  try { localStorage.setItem(PresetKey, JSON.stringify(list)); return true; }
  catch { setError('체크 상태 저장 실패 (브라우저 저장 공간)'); return false; }
}
function fillPresets(select) {
  const sel = $('presetSelect');
  sel.textContent = '';
  sel.add(new Option('(고르기)', ''));
  for (const p of loadPresets()) sel.add(new Option(p.name, p.name));
  sel.value = select || '';
}

/** 지금의 체크 상태 */
function capturePreset(name) {
  const p = { name, drawing: $('fileText').textContent, hiddenFloors: [...S.hiddenFloors].sort((a, b) => a - b), cats: {}, hiddenPaths: [], objs: [] };
  for (const r of S.tree) p.cats[r.cat.id] = !S.hiddenCats.has(r.cat.id);
  // 통째로 숨긴 묶음 (위 줄이 통째로 숨겨져 있으면 위 줄만). allNodes 는 위 줄 → 아래 줄 순서
  const covered = new Set();
  for (const n of S.allNodes) {
    if (n.isCategory || !n.objs.length || n.objs.every(o => covered.has(o)) || !n.objs.every(o => S.hiddenObjs.has(o))) continue;
    p.hiddenPaths.push(n.path);
    for (const o of n.objs) covered.add(o);
  }
  // 나머지 하나씩 숨긴 물체: 가장 깊은 줄 경로 + 그 줄 안의 순번 (같은 도면에서만 적용)
  const byPath = new Map(S.allNodes.map(n => [n.path, n]));
  const index = new Map();
  for (const o of S.hiddenObjs) {
    if (covered.has(o)) continue;
    const lp = S.leafPath.get(o), leaf = lp && byPath.get(lp);
    if (!leaf) continue;
    if (!index.has(lp)) index.set(lp, new Map(leaf.objs.map((x, i) => [x, i])));
    const k = index.get(lp).get(o);
    if (k !== undefined) p.objs.push({ path: lp, index: k });
  }
  Object.assign(p, exportPanel.getExclusions());
  return p;
}

/** 저장한 체크 상태 적용 (이 도면에 없는 층·요소·묶음은 건너뜀) */
function applyPreset(p) {
  const byPath = new Map(S.allNodes.map(n => [n.path, n]));
  const sameDrawing = p.drawing === $('fileText').textContent;
  for (const f of S.floors) setFloorVisible(f.floor, !(p.hiddenFloors || []).includes(f.floor));
  let missing = 0;
  change(() => {
    S.hiddenObjs.clear();
    for (const r of S.tree) {
      const v = p.cats && typeof p.cats[r.cat.id] === 'boolean' ? p.cats[r.cat.id] : r.cat.visible;
      if (v) S.hiddenCats.delete(r.cat.id); else S.hiddenCats.add(r.cat.id);
    }
    for (const path of p.hiddenPaths || []) { const n = byPath.get(path); if (n) for (const o of n.objs) S.hiddenObjs.add(o); else missing++; }
    if (sameDrawing) for (const x of p.objs || []) { const n = byPath.get(x.path); if (n && x.index >= 0 && x.index < n.objs.length) S.hiddenObjs.add(n.objs[x.index]); }
    if ($('hideContained').checked) for (const i of absorbed) S.hiddenObjs.add(i); // 겹친 요소 숨기기는 그대로
  });
  exportPanel.setExclusions(p.output, p.excludedPaths);
  const note = [];
  if (missing) note.push(`이 도면에 없는 묶음 ${missing}개는 건너뜀`);
  if (!sameDrawing && (p.objs || []).length) note.push(`하나씩 숨긴 물체 ${p.objs.length}개는 다른 도면 (${p.drawing}) 것이라 적용 안 함`);
  setStatus(`체크 상태 "${p.name}" 적용` + (note.length ? ` (${note.join(', ')})` : ''));
}

$('presetSelect').addEventListener('change', () => {
  const name = $('presetSelect').value;
  const p = name && loadPresets().find(x => x.name === name);
  if (p && S.objects.length) applyPreset(p);
});
$('presetSave').addEventListener('click', () => {
  if (!S.objects.length) return;
  const list = loadPresets();
  const cur = $('presetSelect').value;
  const name = (prompt('체크 상태 이름 (같은 이름이 있으면 덮어씀)', cur || `체크 상태 ${list.length + 1}`) || '').trim();
  if (!name) return;
  const p = capturePreset(name);
  const i = list.findIndex(x => x.name === name);
  if (i >= 0) list[i] = p; else list.push(p);
  if (savePresets(list)) { fillPresets(name); setStatus(`체크 상태 "${name}" 저장`); }
});
$('presetDelete').addEventListener('click', () => {
  const name = $('presetSelect').value;
  if (!name || !confirm(`체크 상태 "${name}" 를 지울까요?`)) return;
  savePresets(loadPresets().filter(x => x.name !== name));
  fillPresets('');
});
fillPresets('');
setTab(false);

showMode('start');
