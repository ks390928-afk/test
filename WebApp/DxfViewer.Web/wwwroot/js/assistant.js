// 분석 도우미 (오른쪽 패널): 분석 단계마다 실제 개수를 한 줄씩 타자 치듯 보이고,
// 3D 생성 뒤에는 판단이 애매한 블록·레이어를 하나씩 물어봄 (답은 이 도면에 기억해 다시 열 때 먼저 적용). WPF 판 AssistantPanel 과 같은 동작
export class Assistant {
  constructor(host) {
    this.host = host;
    host.innerHTML = `
      <div class="as-open">
        <div class="as-head"><b>분석 도우미</b><span class="as-busy"></span><button class="as-fold" title="접기">▸</button></div>
        <div class="as-list"></div>
        <div class="as-foot">
          <div class="as-pending" hidden><div class="as-ptext"></div><button class="btn big bold as-apply">답을 반영해서 다시 만들기</button></div>
          <div class="as-learned"><span class="as-ltext"></span><a href="#" class="as-manage" title="이 도면에 기억한 답을 보거나 지움">기억한 답 관리…</a></div>
        </div>
      </div>
      <div class="as-strip" title="분석 도우미 펼치기" hidden><span>분석 도우미 ◂</span></div>`;
    this.q = s => host.querySelector(s);
    this.list = this.q('.as-list');
    this.onQuestion = null;   // (q) => 질문 강조 (null = 끔)
    this.onAnswer = null;     // (q, value) => 답 저장
    this.onLater = null;      // (q) => [나중에] (이 도면을 여는 동안 다시 묻지 않음)
    this.onQuiet = null;      // () => [그만 묻기] (이 도면을 여는 동안 묻지 않음)
    this.onApply = null;      // () => 답 반영
    this.onRegion = null;     // (index) => 개요도에 영역 틀
    this.onStoryEnd = null;   // () => 쌓인 기록을 다 보임
    this.onManage = null;     // () => 기억한 답 관리
    this.onFold = null;       // (collapsed) => 화면 크기 바뀜
    this.queue = []; this.typing = null; this.timer = null; this.pause = 0;
    this.progressEl = null;
    this.questions = []; this.qi = -1; this.card = null; this.cats = []; this.names = new Map();
    this.q('.as-fold').onclick = () => this.setCollapsed(true);
    this.q('.as-strip').onclick = () => this.setCollapsed(false);
    this.q('.as-apply').onclick = () => this.onApply?.();
    this.q('.as-manage').onclick = e => { e.preventDefault(); this.onManage?.(); };
    this.list.addEventListener('dblclick', () => { if (this.typing) this.flush(); });
    this.setLearnedCount(0);
  }

  setCollapsed(on) {
    this.host.classList.toggle('collapsed', on);
    this.q('.as-open').hidden = on; this.q('.as-strip').hidden = !on;
    this.onFold?.(on);
  }

  // ---------------- 기록 ----------------
  clear() {
    this.queue = []; this.stopTimer(); this.typing = null; this.progressEl = null; this.card = null;
    this.questions = []; this.qi = -1;
    this.list.textContent = '';
    this.onQuestion?.(null);
  }

  /** 분석 중 표시 (머리의 점 움직임). null = 끝 */
  setBusy(label) {
    const el = this.q('.as-busy');
    clearInterval(this.dots); this.dots = null;
    if (!label) { el.textContent = ''; return; }
    let n = 0;
    el.textContent = label;
    this.dots = setInterval(() => { n = (n + 1) % 4; el.textContent = label + '.'.repeat(n); }, 400);
  }

  /** 회색 진행 줄 (바로 앞 줄도 진행 줄이면 바꿔 씀) */
  progress(text) {
    if (!text) return;
    if (!this.progressEl || this.list.lastElementChild !== this.progressEl) {
      this.progressEl = document.createElement('div');
      this.progressEl.className = 'as-progress';
      this.add(this.progressEl);
    }
    this.progressEl.textContent = '⋯ ' + text;
  }
  endProgress() { this.progressEl = null; }

  say(line) { if (typeof line === 'string') line = { text: line, kind: 'say', region: -1 }; this.enqueue(() => this.startTyping(line)); }
  sayAll(lines) { for (const l of lines || []) this.say(l); this.enqueue(() => { this.onStoryEnd?.(); this.next(); }); }

  /** 남은 기록을 모두 보인 뒤 이 줄을 바로 (타자 없이) 보임 */
  sayNow(text, kind = 'say') { this.flush(); this.progressEl = null; this.add(this.bubble(text, kind)); }

  error(text) { this.flush(); const b = this.bubble(text, 'err'); this.add(b); }

  enqueue(a) { this.queue.push(a); if (!this.typing && !this.timer) this.startTimer(); }
  startTimer() { if (!this.timer) this.timer = setInterval(() => this.tick(), 16); }
  stopTimer() { clearInterval(this.timer); this.timer = null; }

  /** 남은 기록을 바로 모두 보임 (더블클릭) */
  flush() {
    const done = () => { if (this.typing) { this.typing.el.textContent = this.typing.text; this.typing = null; } };
    done();
    while (this.queue.length) { this.queue.shift()(); done(); }
    this.stopTimer();
    this.scrollEnd();
  }

  tick() {
    if (this.pause > 0) { this.pause--; return; }
    const t = this.typing;
    if (t) {
      const step = Math.max(1, Math.ceil(t.text.length / 30)); // 한 줄 약 0.5초
      t.n = Math.min(t.text.length, t.n + step);
      t.el.textContent = t.text.slice(0, t.n) + (t.n < t.text.length ? '▍' : '');
      if (t.n >= t.text.length) { this.typing = null; this.pause = 8; }
      this.scrollEnd();
      return;
    }
    this.next();
  }

  next() {
    if (this.typing) return;
    if (!this.queue.length) { this.stopTimer(); return; }
    this.queue.shift()();
    if (!this.timer && (this.typing || this.queue.length)) this.startTimer();
  }

  startTyping(l) {
    this.progressEl = null;
    const b = this.bubble('', l.kind);
    this.add(b);
    this.typing = { el: b, text: l.text, n: 0 };
    if (l.region >= 0) this.onRegion?.(l.region);
  }

  bubble(text, kind) {
    const b = document.createElement('div');
    b.className = 'as-bubble ' + (kind || 'say');
    b.textContent = text;
    return b;
  }

  add(el) { this.list.appendChild(el); this.scrollEnd(); }
  scrollEnd() { requestAnimationFrame(() => { this.list.scrollTop = this.list.scrollHeight; }); }

  // ---------------- 질문 ----------------
  /** 3D 생성 뒤의 질문 (앞의 기록을 다 보인 뒤 첫 질문). cats = 버튼에 없는 요소 목록 [{ id, name }] */
  /** 답하지 않은 질문 카드를 닫음 (3D 를 다시 만들 때) */
  endQuestions() {
    if (this.card && this.current) this.closeCard(`질문 ${this.qi + 1}: ${this.current.text} (3D 를 다시 만들어 닫음)`);
    this.card = null; this.questions = []; this.qi = -1;
  }

  setQuestions(qs, cats) {
    this.questions = qs || []; this.qi = -1; this.cats = cats || [];
    this.names = new Map(this.cats.map(c => [c.id, c.name]));
    for (const q of this.questions) for (const o of q.options) this.names.set(o.id, o.name);
    if (this.questions.length) this.enqueue(() => { this.showQuestion(0); this.next(); });
  }

  get current() { return this.qi >= 0 && this.qi < this.questions.length ? this.questions[this.qi] : null; }

  showQuestion(i) {
    this.qi = i;
    if (i >= this.questions.length) {
      this.card = null;
      this.onQuestion?.(null);
      this.say('질문은 여기까지입니다. 3D 화면에서 결과를 확인해 주세요.');
      return;
    }
    const q = this.questions[i];
    const c = document.createElement('div');
    c.className = 'as-card';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; c.appendChild(e); return e; };
    el('div', 'as-qn', `질문 ${i + 1} / ${this.questions.length}`);
    el('div', 'as-qt', q.text);
    el('div', 'as-qd', q.detail);
    el('div', 'as-qh', '3D 화면에서 빨간 선 = 해당 선, 노란색 깜빡임 = 지금 만든 물체');
    if (q.suggest) el('div', 'as-qs', `추천: ${this.names.get(q.suggest) ?? q.suggest} — ${q.suggestWhy}`);
    const wrap = el('div', 'as-opts');
    for (const o of q.options) {
      const b = document.createElement('button');
      b.className = 'btn' + (o.id === q.suggest ? ' sug' : '');
      b.textContent = (o.id === q.suggest ? '★ ' : '') + o.name;
      b.onclick = () => this.answer(q, o.id);
      wrap.appendChild(b);
    }
    const bottom = el('div', 'as-qb');
    const sel = document.createElement('select');
    sel.title = '버튼에 없는 요소로 답하기';
    sel.innerHTML = '<option value="" disabled selected>다른 요소…</option>';
    for (const ct of this.cats.filter(ct => !q.options.some(o => o.id === ct.id))) {
      const op = document.createElement('option'); op.value = ct.id; op.textContent = ct.name; sel.appendChild(op);
    }
    sel.onchange = () => { if (sel.value) this.answer(q, sel.value); };
    const look = document.createElement('button'); look.className = 'btn small'; look.textContent = '위치 보기'; look.title = '3D 화면을 이 위치로';
    look.onclick = () => this.onQuestion?.(q);
    const later = document.createElement('button'); later.className = 'btn small'; later.textContent = '나중에'; later.title = '이번에는 답하지 않고 다음 질문으로 (이 도면을 여는 동안 다시 묻지 않음, 기억하지 않음)';
    later.onclick = () => this.skip(q);
    const quiet = document.createElement('button'); quiet.className = 'btn small'; quiet.textContent = '그만 묻기'; quiet.title = '남은 질문을 모두 닫고 이 도면을 여는 동안 더 묻지 않음';
    quiet.onclick = () => this.quiet(q);
    bottom.append(sel, look, later);
    // 둘째 줄: [하나씩 묻기] (묶은 질문) … [그만 묻기]
    if (q.parts) el('div', 'as-qh', q.names.join(', '));
    const row2 = el('div', 'as-qb');
    if (q.parts) {
      const split = document.createElement('button'); split.className = 'btn small'; split.textContent = `하나씩 묻기 (${q.parts.length}개)`; split.title = '레이어·블록마다 따로 답하기';
      split.onclick = () => this.split(q);
      row2.appendChild(split);
    }
    quiet.style.marginLeft = 'auto';
    row2.appendChild(quiet);
    this.card = c;
    this.add(c);
    this.onQuestion?.(q);
  }

  closeCard(summary) {
    if (!this.card) return;
    const s = document.createElement('div'); s.className = 'as-progress'; s.textContent = summary;
    this.card.replaceWith(s);
    this.card = null;
  }

  answer(q, value) {
    if (this.current !== q) return;
    this.closeCard(`질문 ${this.qi + 1}: ${q.text}`);
    const name = this.names.get(value) ?? value;
    const b = this.bubble(name, 'user'); this.add(b);
    this.onAnswer?.(q, value);
    const what = q.subject;
    this.say(value === 'ignore' ? `기억했습니다. 다음부터 ${what} 은 3D 로 만들지 않습니다.`
      : value === 'skip' ? `기억했습니다. ${what} 은 지금처럼 판단하고 다시 묻지 않겠습니다.`
      : `기억했습니다. 다음부터 ${what} 은 ‘${name}’ 로 만듭니다.`);
    this.enqueue(() => { this.showQuestion(this.qi + 1); this.next(); });
  }

  skip(q) {
    if (this.current !== q) return;
    this.closeCard(`질문 ${this.qi + 1}: ${q.text} (나중에)`);
    this.onLater?.(q);
    this.showQuestion(this.qi + 1);
  }

  /** 남은 질문을 모두 닫음 (이 도면을 여는 동안 더 묻지 않음) */
  quiet(q) {
    if (this.current !== q) return;
    this.closeCard(`질문 ${this.qi + 1}: ${q.text} (그만 묻기)`);
    this.questions = this.questions.slice(0, this.qi);
    this.onQuiet?.();
    this.onQuestion?.(null);
    this.say('알겠습니다. 이 도면을 여는 동안에는 더 묻지 않겠습니다.');
  }

  /** 묶은 질문을 원래 질문으로 나눠 하나씩 물음 */
  split(q) {
    if (this.current !== q || !q.parts) return;
    this.closeCard(`질문 ${this.qi + 1}: ${q.text} (하나씩 묻기)`);
    this.questions.splice(this.qi, 1, ...q.parts);
    this.showQuestion(this.qi);
  }

  // ---------------- 바닥 ----------------
  /** 아직 반영하지 않은 답 수 (0 = 반영 버튼 숨김) */
  setPending(n) {
    this.q('.as-pending').hidden = n <= 0;
    this.q('.as-ptext').textContent = `반영하지 않은 답 ${n}개 — 도면을 다시 읽어 3D 를 다시 만듭니다 (층·안 선택은 그대로).`;
  }
  setApplyEnabled(on) { this.q('.as-apply').disabled = !on; }
  setLearnedCount(n) { this.q('.as-ltext').textContent = `이 도면에 기억한 답 ${n}개`; }
}
