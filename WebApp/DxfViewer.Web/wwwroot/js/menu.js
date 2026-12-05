// 팝업 메뉴 (3D 화면 Ctrl+클릭, 트리 오른쪽 클릭)
// items: { text, act } 실행 줄 / { title } 굵은 제목 / { sep: true } 구분선 / { text, off: true } 회색 (실행 안 함)
// onClose: 메뉴가 닫힐 때 (선택 표시 지우기용)
const el = document.getElementById('ctxMenu');
let closeHandler = null;

export function showMenu(x, y, items, onClose) {
  hideMenu();
  closeHandler = onClose || null;
  el.textContent = '';
  for (const it of items) {
    if (it.sep) { el.appendChild(document.createElement('hr')); continue; }
    const d = document.createElement('div');
    d.textContent = it.title ?? it.text;
    if (it.title) d.className = 'title';
    else if (it.off) d.className = 'off';
    else d.addEventListener('click', () => { hideMenu(); it.act(); });
    el.appendChild(d);
  }
  el.hidden = false;
  // 화면 밖으로 나가지 않게
  const w = el.offsetWidth, h = el.offsetHeight;
  el.style.left = Math.max(0, Math.min(x, window.innerWidth - w - 2)) + 'px';
  el.style.top = Math.max(0, Math.min(y, window.innerHeight - h - 2)) + 'px';
}

export function hideMenu() {
  el.hidden = true;
  const f = closeHandler; closeHandler = null;
  f?.();
}

// 메뉴 밖을 누르거나 창 크기가 바뀌면 닫음
window.addEventListener('pointerdown', e => { if (!el.hidden && !el.contains(e.target)) hideMenu(); }, true);
window.addEventListener('resize', hideMenu);
window.addEventListener('blur', hideMenu);
