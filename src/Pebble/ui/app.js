// Pebble interface: draws the snapshot the app sends and reports what you chose. Modes, like Perch's notch:
// "tab" (small, at rest), "peek" (one session that finished or asks for you), "list" (all sessions),
// "compose" (a message for Claude), "usage" (what was used) and "settings". Moving between them morphs one panel instead of swapping it.
"use strict";
(() => {
  const host = window.chrome && window.chrome.webview;
  const send = (m) => host && host.postMessage(m);
  const root = document.getElementById("root");
  // The opaque window (PCs where a clear one fails) draws the panel edge to edge; the character stays inside it.
  const opaque = location.search.includes("opaque");
  const reduced = () => matchMedia("(prefers-reduced-motion: reduce)").matches;
  // The opaque window is cut to shape by Windows, so its size jumps; the content still fades and hops in.
  const still = () => opaque || reduced();

  const st = {
    sessions: [], today: null, now: Date.now(),
    prefs: { hooks: true, chatty: true, usageOnPill: true, limit: 0, unit: "usd" }, share: null, alerts: [], told: new Set(),
    days: 7, report: null, reportFor: "",
    mode: "tab", peekId: null, pinned: false, sel: 0, filter: "",
    hover: false, leaveTimer: 0, peekTimer: 0, failed: {},
    composeId: null, draft: "", composeNote: "", via: (() => { try { return localStorage.getItem("via") || "desktop"; } catch { return "desktop"; } })(),
    say: null, sayNew: false, sayTimer: 0, nextSay: 0,
    qa: { askId: null, picks: {}, other: {} },
  };

  const STATUS = { working: "工作中", asking: "需要你", finished: "完成", stopped: "已停止", failed: "出錯了" };
  const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const ago = (ms) => {
    const m = Math.max(0, Math.round((st.now - ms) / 60000));
    if (m < 1) return "剛剛";
    if (m < 60) return `${m} 分鐘`;
    const h = Math.round(m / 60);
    return h < 24 ? `${h} 小時` : `${Math.round(h / 24)} 天`;
  };
  // 1234567 → "1.23M": three digits are enough to compare by.
  const count = (n) => {
    for (const [size, unit] of [[1e9, "B"], [1e6, "M"], [1e3, "K"]])
      if (n >= size * 0.9995) { const v = n / size; return v.toFixed(v < 9.995 ? 2 : v < 99.95 ? 1 : 0) + unit; }
    return String(n);
  };
  // What it would cost at API prices; "at least" when a model has no price.
  const worth = (u) => `估計${u.priced ? "" : "至少"} $${u.cost < 99.995 ? u.cost.toFixed(2) : Math.round(u.cost).toLocaleString("en-US")}`;
  const used = (s) => {
    const parts = [];
    if (s.usage) parts.push(`${count(s.usage.tokens)} tokens`, worth(s.usage));
    if (s.context) {
      const full = Math.round(s.context.tokens / s.context.window * 100);
      parts.push(`<span class="${full >= 80 ? "full" : ""}" title="上下文：${count(s.context.tokens)}／${count(s.context.window)} tokens">上下文 ${full}%</span>`);
    }
    return parts.length ? `<div class="u">${parts.join(" · ")}</div>` : "";
  };
  const byId = (id) => st.sessions.find((s) => s.id === id);
  const needsYou = () => st.sessions.filter((s) => s.status === "asking");
  const busy = (s) => s.status === "working" || s.status === "asking";
  const visible = () => {
    const f = st.filter.trim().toLowerCase();
    return f ? st.sessions.filter((s) => `${s.title} ${s.project}`.toLowerCase().includes(f)) : st.sessions;
  };

  function setMode(mode, opts = {}) {
    clearTimeout(st.peekTimer);
    st.mode = mode;
    st.pinned = !!opts.pinned;
    if (mode !== "peek") st.peekId = null;
    if (mode !== "compose") { st.composeId = null; st.composeNote = ""; }
    if (mode === "list") { st.sel = 0; st.filter = ""; }
    if (mode !== "tab") hush();
    render();
  }

  function show(page, pinned) {
    if (page === "usage") askReport();
    setMode(page, { pinned });
  }

  function peek(id) {
    const s = byId(id);
    hush();
    st.mode = "peek"; st.peekId = id; st.composeId = null;
    clearTimeout(st.peekTimer);
    // A finish folds away on its own; a request waits until you answer.
    if (!s || s.status !== "asking") st.peekTimer = setTimeout(() => {
      if (st.mode === "peek" && !st.hover) { setMode("tab"); if (s && s.status === "finished") maybeCheer(); }
    }, 7000);
    render();
  }

  function compose(id) {
    const s = byId(id);
    if (!s || busy(s)) return;
    hush();
    clearTimeout(st.peekTimer);
    if (st.composeId !== id) st.draft = "";
    st.mode = "compose"; st.composeId = id; st.peekId = null; st.composeNote = "";
    render();
  }

  function answer(s, choice) {
    if (!s || !s.ask || !s.ask.answerable) return;
    send({ type: "answer", askId: s.ask.id, choice });
  }

  // ---------- rendering ----------
  let lastKey = "", morphRun = 0, win = { w: 0, h: 0 };

  function render() {
    const key = `${st.mode}:${st.peekId || ""}:${st.composeId || ""}:${st.say ? 1 : 0}`;
    const changed = key !== lastKey;
    lastKey = key;
    const old = root.querySelector(".panel");
    const from = old ? { r: old.getBoundingClientRect(), radius: radiusOf(old) } : null;

    let html;
    if (st.mode === "peek" && byId(st.peekId)) html = peekView(byId(st.peekId));
    else if (st.mode === "compose" && byId(st.composeId)) html = composeView(byId(st.composeId));
    else if (st.mode === "list") html = listView();
    else if (st.mode === "usage") html = usageView();
    else if (st.mode === "settings") html = settingsView();
    else { st.mode = "tab"; html = tabView(); }
    root.innerHTML = html;
    root.className = changed && !reduced() ? `enter enter-${st.mode}` : "";
    if (st.sayNew) { root.classList.add("say-new"); st.sayNew = false; }
    document.body.className = `s-${mood()}${opaque ? " opaque" : ""}`;

    if (st.mode === "list") {
      const input = root.querySelector("input");
      if (input) { input.value = st.filter; input.focus(); input.setSelectionRange(st.filter.length, st.filter.length); }
      const sel = root.querySelector(".item.sel");
      if (sel) sel.scrollIntoView({ block: "nearest" });
    }
    if (st.mode === "compose") {
      const box = root.querySelector("textarea");
      if (box) { box.value = st.draft; box.focus(); box.setSelectionRange(st.draft.length, st.draft.length); }
    }
    send({ type: "askKeys", on: st.mode === "peek" });
    morph(from, changed);
  }

  // A pill's 999px corner, in pixels it really draws, so corners ease instead of ballooning.
  const radiusOf = (el) => `${Math.min(parseFloat(getComputedStyle(el).borderTopLeftRadius) || 0, el.getBoundingClientRect().height / 2)}px`;

  function sendSize(w, h) {
    win = { w, h };
    send({ type: "size", w, h });
  }

  // The window is as big as what is drawn, character included. On a change the window first grows to fit both the
  // old and the new shape, the panel glides from one to the other, and only then does the window shrink to fit.
  function morph(from, changed) {
    const run = ++morphRun;
    const stage = root.querySelector(".stage"), panel = root.querySelector(".panel");
    if (!stage || !panel) return;
    const s = stage.getBoundingClientRect(), to = panel.getBoundingClientRect();
    const need = { w: Math.ceil(s.width), h: Math.min(640, Math.ceil(s.height)) };
    const same = !from || (Math.abs(from.r.width - to.width) < 1 && Math.abs(from.r.height - to.height) < 1);
    if (still() || same) return sendSize(need.w, need.h);

    const dw = to.width - from.r.width, dh = to.height - from.r.height;
    sendSize(Math.max(need.w, need.w - dw, win.w), Math.max(need.h, need.h - dh, win.h));
    const anim = panel.animate([
      { width: `${from.r.width}px`, height: `${from.r.height}px`, borderRadius: from.radius },
      { width: `${to.width}px`, height: `${to.height}px`, borderRadius: radiusOf(panel) },
    ], { duration: changed ? 380 : 200, easing: "cubic-bezier(.2,.9,.3,1.06)" });
    anim.onfinish = () => { if (run === morphRun) sendSize(need.w, need.h); };
  }

  // The character: one or two stacked frames, animated in CSS by state.
  const FRAMES = {
    idle: '<img src="mascot/idle.webp" alt=""><img class="blink" src="mascot/blink.webp" alt="">',
    working: '<img class="a" src="mascot/look-left.webp" alt=""><img class="b" src="mascot/look-right.webp" alt="">',
    asking: '<img src="mascot/asking.webp" alt="">',
    finished: '<img src="mascot/done.webp" alt="">',
    failed: '<img src="mascot/error.webp" alt="">',
    stopped: '<img src="mascot/sleep.webp" alt="">',
    wave: '<img src="mascot/wave.webp" alt="">',
    sit: '<img src="mascot/sit.webp" alt="">',
  };
  const mascot = (status, size, extra = "") => {
    const k = FRAMES[status] ? status : "idle";
    const glow = ["working", "asking", "finished", "failed"].includes(k) ? " glow" : "";
    return `<span class="m s${size} ${k}${glow}${extra ? " " + extra : ""}" aria-hidden="true">${FRAMES[k]}</span>`;
  };

  // The state the whole window glows with: the card's session, else whatever needs you most.
  function mood() {
    if (st.mode === "peek" && byId(st.peekId)) return byId(st.peekId).status;
    if (needsYou().length) return "asking";
    if (st.sessions.some((s) => s.status === "working")) return "working";
    return "idle";
  }

  function tabView() {
    const n = needsYou().length;
    const working = st.sessions.filter((s) => s.status === "working").length;
    const state = n ? "asking" : working ? "working" : "idle";
    const today = st.today && st.prefs.usageOnPill ? `<span class="today${st.share >= 80 ? " near" : ""}" title="今日用量，${worth(st.today)}${limitNote()}">今日 ${count(st.today.tokens)}</span>` : "";
    const label = (n ? `<span class="count">${n} 個需要你</span>` : working ? `<span>${working} 個工作中</span>` : "") + today;
    // The opaque window has no room beside the tab: a reminder takes the tab's own place there.
    const text = opaque && st.say && st.say.alert ? `<span class="count">${esc(st.say.text)}</span>` : label;
    const tab = `<div class="panel tab-panel"><div class="tab${text ? "" : " only"}" data-act="${text === label ? "tab" : "say"}">${mascot(state, 26)}${text}</div></div>`;
    if (!st.say) return `<div class="stage">${tab}</div>`;
    return `<div class="stage say-stage">${tab}<div class="say" data-act="say" title="${st.say.alert ? "點我查看" : "點我傳訊息給 Claude"}">
      ${mascot(st.say.pose, 56)}<div class="bubble">${esc(st.say.text)}</div></div></div>`;
  }

  const goIcon = '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true"><path d="M7 17L17 7M9 7h8v8"/></svg>';
  const replyIcon = '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M21 12a8 8 0 0 1-11.6 7.1L4 20l1-4.6A8 8 0 1 1 21 12z"/></svg>';

  function card(s, status, body) {
    return `<div class="stage peek-stage"><span class="perch">${mascot(status, 84)}</span><div class="panel peek"><div class="in"><div class="head">
      <div class="names"><span class="title">${esc(s.title || "未命名的工作階段")}</span>
      <span class="proj">${esc(s.project)}${s.project ? " · " : ""}${ago(s.updated)}</span></div></div>${body}</div></div></div>`;
  }

  function peekView(s) {
    const a = s.ask;
    let body = "";
    if (s.status === "asking" && a) {
      body += `<div class="what asking">${esc(a.title)}</div>`;
      if (a.subject && a.kind !== "question") body += `<div class="subject">${esc(a.subject)}</div>`;
      if (!a.answerable) {
        body += `<div class="note">這個請求要在終端機裡回答。</div>
          <div class="row-buttons"><button class="primary" data-act="open">前往<kbd>Ctrl+Alt+Enter</kbd></button>
          <button data-act="away">稍後<kbd>Ctrl+Alt+.</kbd></button></div>`;
      } else if (a.kind === "question" && a.questions && a.questions.length) {
        body += questionForm(a);
      } else {
        body += `<div class="row-buttons">
          <button class="primary" data-act="allow">允許<kbd>Ctrl+Alt+Y</kbd></button>
          <button class="danger" data-act="deny">拒絕<kbd>Ctrl+Alt+N</kbd></button>
          <button class="icon" data-act="open" aria-label="前往工作階段" title="前往工作階段">${goIcon}</button></div>`;
      }
      if (st.failed[a.id]) body += `<div class="note">已經在別處回答了，沒有送出。</div>`;
    } else {
      const label = s.status === "failed" ? "結束時出錯了" : s.status === "finished" ? "完成了" : STATUS[s.status];
      body += `<div class="what ${s.status === "failed" ? "failed" : "finished"}">${esc(label)}</div>`;
      if (s.lastAssistant) body += `<div class="msg">${esc(s.lastAssistant)}</div>`;
      const reply = busy(s) ? "" : `<button data-act="reply">回覆<kbd>Tab</kbd></button>`;
      body += `<div class="row-buttons"><button class="primary" data-act="open">前往<kbd>Ctrl+Alt+Enter</kbd></button>
        ${reply}<button data-act="away">收起<kbd>Ctrl+Alt+.</kbd></button></div>`;
    }
    return card(s, s.status, body);
  }

  // Claude's questions with their options. One question with one answer: a tap answers. Otherwise pick, then send.
  function questionForm(a) {
    if (st.qa.askId !== a.id) st.qa = { askId: a.id, picks: {}, other: {} };
    const quick = a.questions.length === 1 && !a.questions[0].multiSelect;
    let html = `<div class="qs">`;
    a.questions.forEach((q, qi) => {
      const picked = st.qa.picks[qi] || [];
      html += `<div class="q">${q.header ? `<div class="qh">${esc(q.header)}${q.multiSelect ? " · 可複選" : ""}</div>` : ""}
        <div class="qt">${esc(q.text)}</div><div class="opts">`;
      q.options.forEach((o, oi) => {
        const note = (q.notes || [])[oi] || "";
        html += `<button class="opt${picked.includes(oi) ? " on" : ""}" data-act="pick" data-q="${qi}" data-o="${oi}">
          <span class="ol">${quick && oi < 9 ? `<kbd>${oi + 1}</kbd>` : ""}${esc(o)}</span>${note ? `<span class="on-note">${esc(note)}</span>` : ""}</button>`;
      });
      html += `</div><input class="other" data-q="${qi}" maxlength="2000" placeholder="其他，自己輸入…" value="${esc(st.qa.other[qi] || "")}"></div>`;
    });
    html += `</div>`;
    const ready = a.questions.every((q, qi) => (st.qa.picks[qi] || []).length || (st.qa.other[qi] || "").trim());
    html += `<div class="row-buttons">${quick ? "" : `<button class="primary" data-act="answers"${ready ? "" : " disabled"}>送出回答</button>`}
      <button data-act="pass" title="把問題交回 Claude，在它的視窗裡回答">在 Claude 裡回答</button>
      <button class="icon" data-act="open" aria-label="前往工作階段" title="前往工作階段">${goIcon}</button></div>`;
    return html;
  }

  function answersOf(a) {
    const out = {};
    a.questions.forEach((q, qi) => {
      const labels = (st.qa.picks[qi] || []).map((oi) => q.options[oi]);
      const typed = (st.qa.other[qi] || "").trim();
      if (typed) q.multiSelect ? labels.push(typed) : labels.splice(0, labels.length, typed);
      out[q.text] = labels.join(", ");
    });
    return out;
  }

  function pick(s, qi, oi) {
    const a = s && s.ask;
    if (!a || !a.questions || !a.questions[qi]) return;
    const q = a.questions[qi];
    if (a.questions.length === 1 && !q.multiSelect) return answer(s, q.options[oi]);
    const cur = st.qa.picks[qi] || [];
    st.qa.picks[qi] = q.multiSelect ? (cur.includes(oi) ? cur.filter((x) => x !== oi) : [...cur, oi]) : [oi];
    if (!q.multiSelect) st.qa.other[qi] = "";
    render();
  }

  function composeView(s) {
    const body = `<div class="what talk">傳訊息給 Claude</div>
      <textarea rows="3" maxlength="8000" placeholder="想請 Claude 接著做什麼？"></textarea>
      <div class="via" role="radiogroup" aria-label="用什麼送出">
        <button class="${st.via === "desktop" ? "on" : ""}" data-act="via" data-v="desktop" role="radio" aria-checked="${st.via === "desktop"}">Claude 桌面版</button>
        <button class="${st.via === "terminal" ? "on" : ""}" data-act="via" data-v="terminal" role="radio" aria-checked="${st.via === "terminal"}">終端機</button></div>
      <div class="note">${esc(st.composeNote || (s.desktop ? "會複製訊息並打開這個對話，貼上就能送出。"
        : st.via === "desktop" ? "會在 Claude 桌面版、同一個資料夾開新對話並填好訊息，你按 Enter 送出。"
        : "會在終端機接續這個工作階段直接送出；它還開著的話，會複製訊息讓你貼上。"))}</div>
      <div class="row-buttons"><button class="primary" data-act="send">送出<kbd>Ctrl+Enter</kbd></button>
      <button data-act="away">取消<kbd>Esc</kbd></button></div>`;
    return card(s, "sit", body);
  }

  function listView() {
    const rows = visible();
    if (st.sel >= rows.length) st.sel = Math.max(0, rows.length - 1);
    const groups = [["需要你", (s) => s.status === "asking"],
      ["今天", (s) => s.status !== "asking" && st.now - s.updated < 864e5],
      ["更早", (s) => s.status !== "asking" && st.now - s.updated >= 864e5]];
    let items = "";
    for (const [name, test] of groups) {
      const part = rows.filter(test);
      if (!part.length) continue;
      items += `<div class="group">${name}</div>`;
      for (const s of part) {
        const idx = rows.indexOf(s);
        const sub = s.status === "asking" && s.ask ? s.ask.title
          : s.status === "working" ? (s.step || "工作中") : (s.lastAssistant || s.lastUser || STATUS[s.status]);
        const reply = busy(s) ? "" : `<button class="icon reply" data-act="reply" data-i="${idx}" aria-label="傳訊息給 Claude" title="傳訊息給 Claude（Tab）">${replyIcon}</button>`;
        items += `<div class="item ${idx === st.sel ? "sel" : ""}" data-act="row" data-i="${idx}">
          <span class="dot ${s.status}" aria-hidden="true"></span>
          <div class="body"><div class="t">${esc(s.title || "未命名的工作階段")}</div>
          <div class="s">${esc(s.project ? s.project + " · " : "")}${esc(sub)}</div>${used(s)}</div>
          <span class="age">${ago(s.updated)}</span>${reply}</div>`;
      }
    }
    const banner = st.prefs.hooks ? "" : `<div class="banner"><span>開啟即時狀態後，Claude Code 一完成或需要你同意就會通知，也能直接在這裡允許。</span>
      <button class="primary" data-act="hooks">開啟</button></div>`;
    return `<div class="stage"><div class="panel list"><div class="in"><header><input placeholder="輸入文字篩選…  ↑↓ 選擇 · Enter 開啟 · Tab 傳訊息">
      <button class="icon" data-act="show" data-v="usage" aria-label="用量" title="用量">${chartIcon}</button>
      <button class="icon" data-act="show" data-v="settings" aria-label="設定" title="設定">${gearIcon}</button></header>
      ${st.today ? `<div class="spent" data-act="show" data-v="usage"><span>今日用量</span><b>${count(st.today.tokens)}</b> tokens<span class="cost" title="照 API 定價換算的參考值，訂閱方案不是這樣收費">${worth(st.today)}</span></div>` : ""}
      ${banner}<div class="scroll">${items || `<div class="empty">最近兩週沒有 Claude Code 工作階段。</div>`}</div></div></div></div>`;
  }

  // ---------- usage page ----------
  const chartIcon = '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M5 20v-7M12 20V4M19 20v-11"/></svg>';
  const gearIcon = '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M4 7h9M19 7h1M4 17h1M11 17h9"/><circle cx="16" cy="7" r="2.5"/><circle cx="8" cy="17" r="2.5"/></svg>';
  const backIcon = '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M15 5l-7 7 7 7"/></svg>';
  const pageHead = (title, more = "") => `<header><button class="icon" data-act="back" aria-label="回到清單" title="回到清單">${backIcon}</button><h1>${title}</h1>${more}</header>`;
  const limitText = () => st.prefs.unit === "tokens" ? `${count(st.prefs.limit)} tokens` : `$${st.prefs.limit}`;
  const limitNote = () => st.share === null ? "" : `，每日上限 ${limitText()} 的 ${st.share}%`;
  // "claude-opus-5-6" → "Opus 5.6"; anything else stays as it is.
  const modelName = (id) => {
    const m = /^claude-([a-z]+)-(\d+)(?:-(\d{1,2}))?(?:-\d{8})?(\[1m\])?$/.exec(id);
    return m ? `${m[1][0].toUpperCase()}${m[1].slice(1)} ${m[2]}${m[3] ? "." + m[3] : ""}${m[4] ? " 1M" : ""}` : id;
  };
  const askReport = () => { st.reportFor = st.today ? `${st.days}:${st.today.tokens}` : ""; send({ type: "usage", days: st.days }); };

  const bucketName = (at) => {
    const d = new Date(at);
    return st.report.days === 1 ? `${d.getHours()}:00–${d.getHours() + 1}:00` : `${d.getMonth() + 1}/${d.getDate()}（${"日一二三四五六"[d.getDay()]}）`;
  };
  const figures = (u) => `<b>${count(u.tokens)}</b> tokens · ${worth(u)}`;
  function readout(i) {
    const t = st.report.times;
    if (i !== undefined) return `${bucketName(t[i].at)} ${figures(t[i])}`;
    if (st.report.days === 1) return st.share === null ? "每小時用量" : `每日上限 ${limitText()}，已用 <b class="${st.share >= 80 ? "near" : ""}">${st.share}%</b>`;
    return `平均每天 <b>${count(Math.round(st.report.total.tokens / t.length))}</b> tokens`;
  }

  // One column per hour or day. SVG attributes, because the page allows no inline styles.
  function columns(t) {
    const W = 380, H = 96, top = 16, most = Math.max(...t.map((x) => x.tokens));
    if (!most) return "";
    const band = W / t.length, w = Math.min(24, band - 2);
    const every = st.report.days === 1 ? 6 : t.length > 10 ? 7 : 1;
    let marks = "", names = "";
    t.forEach((x, i) => {
      const h = x.tokens ? Math.max(2, x.tokens / most * H) : 0, left = i * band + (band - w) / 2, y = top + H - h, r = Math.min(4, h, w / 2);
      marks += `<g class="col" data-b="${i}"><rect class="hit" x="${i * band}" y="0" width="${band}" height="${top + H}"/>
        ${h ? `<path d="M${left} ${top + H}V${y + r}q0 ${-r} ${r} ${-r}h${w - 2 * r}q${r} 0 ${r} ${r}V${top + H}z"/>` : ""}</g>`;
      // Count from today backwards, so today always has its name.
      if ((st.report.days === 1 ? i : t.length - 1 - i) % every === 0) {
        const d = new Date(x.at), edge = t.length < 10 ? 0 : i === 0 ? -1 : i === t.length - 1 ? 1 : 0;
        names += `<text x="${edge < 0 ? 0 : edge > 0 ? W : (i + 0.5) * band}" y="${top + H + 14}" text-anchor="${["start", "middle", "end"][edge + 1]}">${st.report.days === 1 ? `${d.getHours()} 時` : `${d.getMonth() + 1}/${d.getDate()}`}</text>`;
      }
    });
    return `<svg class="chart" width="100%" viewBox="0 0 ${W} ${top + H + 18}" role="img" aria-label="用量長條圖，最高 ${count(most)} tokens">
      <path class="grid" d="M0 ${top - 0.5}H${W}M0 ${top + H + 0.5}H${W}"/><text x="0" y="${top - 5}">${count(most)}</text>${marks}${names}</svg>`;
  }

  function ranking(title, parts, name) {
    if (!parts.length) return "";
    const shown = parts.length > 6 ? parts.slice(0, 5) : parts, rest = parts.slice(shown.length), most = parts[0].tokens;
    const row = (label, p, hint) => `<div class="rank" title="${esc(hint)}"><span class="n">${esc(label)}</span><span class="v">${count(p.tokens)}</span><span class="c">${p.priced ? "" : "至少 "}$${p.cost < 99.995 ? p.cost.toFixed(2) : Math.round(p.cost).toLocaleString("en-US")}</span>
      <svg class="bar" width="100%" height="4" aria-hidden="true"><rect width="${Math.min(100, p.tokens / most * 100)}%" height="4" rx="2"/></svg></div>`;
    let html = shown.map((p) => row(name(p.name), p, p.name)).join("");
    if (rest.length) html += row(`其他 ${rest.length} 個`, { tokens: rest.reduce((n, p) => n + p.tokens, 0), cost: rest.reduce((n, p) => n + p.cost, 0), priced: rest.every((p) => p.priced) }, rest.map((p) => name(p.name)).join("、"));
    return `<div class="group">${title}</div>${html}`;
  }

  function usageView() {
    const tabs = `<div class="via" role="radiogroup" aria-label="期間">${[[1, "今日"], [7, "7 天"], [30, "30 天"]].map(([d, n]) =>
      `<button class="${st.days === d ? "on" : ""}" data-act="days" data-v="${d}" role="radio" aria-checked="${st.days === d}">${n}</button>`).join("")}</div>`;
    const r = st.report;
    let body;
    if (!r || !r.total) body = `<div class="empty">${r && r.failed ? "用量統計出錯了，詳細內容在 %APPDATA%\\Pebble\\error.log。重新啟動 Pebble 會再試一次。" : "正在統計過去的對話紀錄，第一次需要幾秒…"}</div>`;
    else if (!r.total.tokens) body = `<div class="empty">這段期間沒有用量。</div>`;
    else body = `<div class="sum"><b>${count(r.total.tokens)}</b> tokens<span class="cost" title="照 API 定價換算的參考值，訂閱方案不是這樣收費">${worth(r.total)}</span></div>
      <div class="readout">${readout()}</div>${columns(r.times)}
      ${ranking("專案", r.projects, (n) => n || "未知的資料夾")}${ranking("模型", r.models, modelName)}`;
    return `<div class="stage"><div class="panel list"><div class="in">${pageHead("用量", tabs)}<div class="scroll page">${body}</div></div></div></div>`;
  }

  // ---------- settings page ----------
  const SWITCHES = [
    ["hooks", "即時狀態", "用 Claude Code hooks 通知，並能直接在這裡允許或回答"],
    ["contextAlert", "上下文快滿時提醒", "正在用的對話到 80% 時，每天提醒一次"],
    ["usageOnPill", "在膠囊顯示今日用量", ""],
    ["background", "顯示背景工作階段", "其他程式自動開的對話"],
    ["chatty", "讓 Pebble 偶爾說話", ""],
    ["autostart", "開機時啟動", ""],
  ];
  function settingsView() {
    const p = st.prefs, tokens = p.unit === "tokens";
    const rows = SWITCHES.map(([k, name, note]) => `<button class="set" data-act="set" data-v="${k}" role="switch" aria-checked="${!!p[k]}">
      <span class="names"><span>${name}</span>${note ? `<span class="hint">${note}</span>` : ""}</span><span class="switch${p[k] ? " on" : ""}" aria-hidden="true"></span></button>`);
    const limit = `<div class="set"><span class="names"><span>每日用量上限</span><span class="hint">到 80% 和 100% 各提醒一次，空白就是不設</span></span>
      <input class="limit" type="number" min="0" step="any" aria-label="每日用量上限" placeholder="不設" value="${p.limit ? (tokens ? p.limit / 1e6 : p.limit) : ""}">
      <div class="via" role="radiogroup" aria-label="上限單位">
        <button class="${tokens ? "" : "on"}" data-act="unit" data-v="usd" role="radio" aria-checked="${!tokens}" title="照 API 定價估計的美元">美元</button>
        <button class="${tokens ? "on" : ""}" data-act="unit" data-v="tokens" role="radio" aria-checked="${tokens}">百萬 tokens</button></div></div>`;
    rows.splice(1, 0, limit);
    return `<div class="stage"><div class="panel list"><div class="in">${pageHead("設定")}<div class="scroll page">${rows.join("")}</div></div></div></div>`;
  }
  function setLimit(unit) {
    const n = parseFloat(root.querySelector("input.limit")?.value);
    st.prefs.unit = unit;
    st.prefs.limit = n > 0 ? (unit === "tokens" ? n * 1e6 : n) : 0;
    send({ type: "limit", value: st.prefs.limit, unit });
  }

  // ---------- reminders: said by the character, once each, and never while something waits for your answer ----------
  function remind() {
    const a = st.alerts.find((x) => !st.told.has(x.key));
    if (!a || st.mode !== "tab" || needsYou().length || (st.say && st.say.alert)) return;
    const title = (a.title || "這個對話").replace(/\s+/g, " ");
    const text = a.sessionId ? `「${title.length > 16 ? title.slice(0, 15) + "…" : title}」的上下文用了 ${a.percent}%，快滿了。`
      : a.percent >= 100 ? `今天的用量到上限了，已用 ${a.percent}%。` : `今天已經用了上限的 ${a.percent}%，留意一下喔。`;
    say(text, "asking", 15000, a);
    st.told.add(a.key);
    send({ type: "told", key: a.key });
  }

  // ---------- Pebble says something now and then ----------
  const LINES = [
    "你今天已經很努力了，記得喝口水。", "卡住的時候，起來走走也是一種前進。", "一步一步來，Claude 跟我都在。",
    "小進度也是進度，給自己拍拍手！", "眼睛累了嗎？看看遠方二十秒吧。", "我幫你盯著，安心專心做事。",
    "今天的你也很棒喔。", "深呼吸一下，肩膀放鬆。", "有想法就丟給我，我幫你轉給 Claude。",
  ];
  function line() {
    const h = new Date().getHours();
    const doneToday = st.sessions.filter((s) => s.status === "finished" && st.now - s.updated < 864e5).length;
    const working = st.sessions.filter((s) => s.status === "working").length;
    const pool = [...LINES];
    if (h >= 23 || h < 5) pool.push("很晚了，記得早點休息喔。", "夜深了，剩下的明天再一起做吧。");
    if (h >= 6 && h < 10) pool.push("早安！今天也一起加油。");
    if (h >= 12 && h < 14) pool.push("午餐吃了嗎？吃飽才有力氣。");
    if (doneToday >= 3) pool.push(`今天已經完成 ${doneToday} 個工作階段了，好厲害！`);
    if (working) pool.push("Claude 正在努力，你可以先伸個懶腰。");
    return pool[Math.floor(Math.random() * pool.length)];
  }

  function say(text, pose = "wave", ms = 7000, alert = null) {
    if (!alert && (!st.prefs.chatty || (st.say && st.say.alert))) return;
    if (st.mode !== "tab" || needsYou().length) return;
    clearTimeout(st.sayTimer);
    st.say = { text, pose, alert }; st.sayNew = true;
    render();
    st.sayTimer = setTimeout(hushSoon, ms);
  }
  function hushSoon() {
    if (st.hover) { st.sayTimer = setTimeout(hushSoon, 1500); return; }
    const el = root.querySelector(".say");
    if (!el || still()) return hush(true);
    el.classList.add("leaving");
    st.sayTimer = setTimeout(() => hush(true), 260);
  }
  function hush(draw) {
    clearTimeout(st.sayTimer);
    if (!st.say) return;
    st.say = null;
    if (draw) render();
  }
  function maybeCheer() {
    if (Math.random() < 0.35) setTimeout(() => say(["做得好！又完成一個了。", "完成！休息一下再繼續吧。", "辛苦了，Claude 也辛苦了。"][Math.floor(Math.random() * 3)], "wave", 5000), 600);
  }
  // Every 25 to 45 minutes, first one a few minutes after start.
  const planSay = (first) => { st.nextSay = Date.now() + (first ? 4 : 25 + Math.random() * 20) * 60000; };
  planSay(true);
  setInterval(() => {
    if (Date.now() < st.nextSay) return;
    planSay(false);
    if (!document.hidden) say(line(), Math.random() < 0.5 ? "wave" : "sit");
  }, 30000);

  // ---------- sending a message to Claude ----------
  function submit() {
    const s = byId(st.composeId);
    const text = st.draft.trim();
    if (!s || !text) return;
    if (busy(s)) { st.composeNote = "Claude 正在忙這個工作階段，等它停下來再傳。"; return render(); }
    send({ type: "prompt", sessionId: s.id, text, via: st.via });
  }

  // ---------- input ----------
  root.addEventListener("click", (e) => {
    const el = e.target.closest("[data-act]");
    if (!el) return;
    const act = el.dataset.act;
    const s = st.mode === "peek" ? byId(st.peekId) : null;
    if (act === "tab") return setMode("list");
    if (act === "back") return setMode("list", { pinned: st.pinned });
    if (act === "show") return show(el.dataset.v, st.pinned);
    if (act === "days") { st.days = +el.dataset.v; askReport(); return render(); }
    if (act === "set") {
      const k = el.dataset.v;
      st.prefs[k] = !st.prefs[k];
      send({ type: "set", name: k, on: st.prefs[k] });
      return render();
    }
    if (act === "unit") { setLimit(el.dataset.v); return render(); }
    if (act === "say" && st.say && st.say.alert) {
      const id = st.say.alert.sessionId;
      if (!id) return show("usage", false);
      send({ type: "open", sessionId: id });
      return hush(true);
    }
    if (act === "say") {
      const target = st.sessions.find((x) => !busy(x));
      return target ? compose(target.id) : hushSoon();
    }
    if (act === "allow" || act === "deny") return answer(s, act);
    if (act === "choose") return answer(s, el.dataset.choice);
    if (act === "pick") return pick(s, +el.dataset.q, +el.dataset.o);
    if (act === "pass") return s && s.ask && send({ type: "answer", askId: s.ask.id, choice: "pass" });
    if (act === "answers") {
      if (!s || !s.ask || !s.ask.answerable) return;
      return send({ type: "answer", askId: s.ask.id, answers: answersOf(s.ask) });
    }
    if (act === "open" && s) { send({ type: "open", sessionId: s.id }); return setMode("tab"); }
    if (act === "away") return setMode("tab");
    if (act === "hooks") return send({ type: "hooks", on: true });
    if (act === "send") return submit();
    if (act === "via") {
      st.via = el.dataset.v === "terminal" ? "terminal" : "desktop";
      try { localStorage.setItem("via", st.via); } catch { /* private mode */ }
      return render();
    }
    if (act === "reply") {
      e.stopPropagation();
      const row = el.dataset.i !== undefined ? visible()[+el.dataset.i] : s;
      return row && compose(row.id);
    }
    if (act === "row") {
      const row = visible()[+el.dataset.i];
      if (!row) return;
      if (row.status === "asking" && row.ask) return peek(row.id);
      send({ type: "open", sessionId: row.id });
      setMode("tab");
    }
  });

  root.addEventListener("input", (e) => {
    if (e.target.classList.contains("limit")) return setLimit(st.prefs.unit);
    if (e.target.tagName === "INPUT" && st.mode === "list") { st.filter = e.target.value; st.sel = 0; render(); }
    if (e.target.tagName === "TEXTAREA") st.draft = e.target.value;
    if (e.target.classList.contains("other")) {
      const qi = +e.target.dataset.q;
      st.qa.other[qi] = e.target.value;
      const s = byId(st.peekId), q = s && s.ask && s.ask.questions[qi];
      if (q && !q.multiSelect && e.target.value.trim() && (st.qa.picks[qi] || []).length) st.qa.picks[qi] = [];
      // Refresh the buttons without rebuilding the box you are typing in.
      root.querySelectorAll(`.opt[data-q="${qi}"]`).forEach((b) => { if (q && !q.multiSelect) b.classList.remove("on"); });
      const btn = root.querySelector('[data-act="answers"]');
      if (btn && s) btn.disabled = !s.ask.questions.every((x, i) => (st.qa.picks[i] || []).length || (st.qa.other[i] || "").trim());
    }
  });

  // The line above the chart tells about the column you point at.
  root.addEventListener("pointerover", (e) => {
    const line = root.querySelector(".readout");
    if (!line || !st.report || !st.report.times) return;
    const col = e.target.closest("[data-b]");
    line.innerHTML = readout(col ? +col.dataset.b : undefined);
  });

  document.addEventListener("keydown", (e) => {
    if (e.key === "Escape") { e.preventDefault(); return setMode("tab"); }
    if (st.mode === "compose") {
      if (e.key === "Enter" && e.ctrlKey) { e.preventDefault(); submit(); }
      return;
    }
    if (st.mode === "list") {
      const rows = visible();
      if (e.key === "ArrowDown") { st.sel = Math.min(rows.length - 1, st.sel + 1); e.preventDefault(); return render(); }
      if (e.key === "ArrowUp") { st.sel = Math.max(0, st.sel - 1); e.preventDefault(); return render(); }
      const s = rows[st.sel];
      if (e.key === "Tab" && s) { e.preventDefault(); return compose(s.id); }
      if (e.key === "Enter" && s) {
        // A request opens its card, where you allow or deny on purpose; anything else opens the session.
        if (s.status === "asking" && s.ask) return peek(s.id);
        send({ type: "open", sessionId: s.id }); return setMode("tab");
      }
    }
    if (st.mode === "peek") {
      const s = byId(st.peekId);
      const typing = e.target.tagName === "INPUT";
      if (typing) {
        if (e.key === "Enter" && s && s.ask && s.ask.questions) {
          e.preventDefault();
          const a = s.ask;
          if (a.questions.length === 1 && !a.questions[0].multiSelect) { const t = e.target.value.trim(); if (t) answer(s, t); }
          else root.querySelector('[data-act="answers"]:not([disabled])')?.click();
        }
        return;
      }
      if (s && s.ask && s.ask.options && /^[1-9]$/.test(e.key) && s.ask.options[+e.key - 1]) answer(s, s.ask.options[+e.key - 1]);
      if (e.key === "Tab" && s && !busy(s)) { e.preventDefault(); return compose(s.id); }
      if (e.key === "Enter" && s) { send({ type: "open", sessionId: s.id }); setMode("tab"); }
    }
  });

  document.documentElement.addEventListener("mouseenter", () => {
    st.hover = true; clearTimeout(st.leaveTimer);
    if (st.mode === "tab" && !st.say) setMode("list");
  });
  document.documentElement.addEventListener("mouseleave", () => {
    st.hover = false; clearTimeout(st.leaveTimer);
    st.leaveTimer = setTimeout(() => {
      if ((st.mode === "list" || st.mode === "usage") && !st.pinned) setMode("tab");
      else if (st.mode === "peek" && byId(st.peekId)?.status !== "asking") setMode("tab");
    }, 700);
  });

  // ---------- messages from the app ----------
  host && host.addEventListener("message", (e) => {
    const m = e.data;
    switch (m.type) {
      case "snapshot": {
        const before = st.mode === "peek" ? byId(st.peekId) : null;
        st.sessions = m.sessions; st.now = m.now; st.today = m.today; st.share = m.share; st.alerts = m.alerts;
        // Told today, or no longer true: the app doesn't list it, so it may come back another day.
        for (const k of st.told) if (!m.alerts.some((a) => a.key === k)) st.told.delete(k);
        // Don't redraw under your typing.
        if (st.mode === "settings" && document.activeElement?.classList.contains("limit")) return;
        st.prefs = m.prefs;
        if (before && before.status === "asking") {
          const now = byId(before.id);
          // Answered (here or elsewhere): show the next thing that needs you, or fold away.
          if (!now || now.status !== "asking") {
            const next = needsYou()[0];
            return next ? peek(next.id) : setMode("tab");
          }
        }
        if (st.mode === "compose") return;   // don't redraw under your typing
        if (st.mode === "peek" && before && before.ask && before.ask.kind === "question" && byId(before.id)?.status === "asking") return;
        if (st.mode === "usage") {   // redrawn when the new numbers are here
          if (!st.report?.total || st.reportFor !== `${st.days}:${st.today?.tokens}`) askReport();
          return;
        }
        render();
        return remind();
      }
      case "usage":
        if (m.days !== st.days) return;
        st.report = { days: m.days, failed: m.failed, ...m.report };
        if (st.mode === "usage") render();
        return;
      case "show":
        return show(m.page, true);
      case "news":
        if (st.mode === "compose" || st.mode === "settings" || (st.mode === "list" && st.pinned)) return render();
        return peek(m.sessionId);
      case "toggle":
        return st.mode === "list" ? setMode("tab") : setMode("list", { pinned: true });
      case "blur":
        if (["list", "usage", "settings"].includes(st.mode) || (st.mode === "compose" && !st.draft.trim())) setMode("tab");
        return;
      case "answered":
        if (!m.ok) { st.failed[m.askId] = true; render(); }
        return;
      case "sent":
        if (!m.ok) { st.composeNote = m.note || "沒有送出，請再試一次。"; return render(); }
        st.draft = "";
        setMode("tab");
        return setTimeout(() => say(m.note || "交給 Claude 了！", "wave", 6000), 450);
      case "key": {
        const s = byId(st.peekId);
        if (st.mode !== "peek" || !s) return;
        if (m.action === "allow" && s.ask && s.ask.kind === "question") return;
        if (m.action === "allow" || m.action === "deny") return answer(s, m.action);
        if (m.action === "open") { send({ type: "open", sessionId: s.id }); return setMode("tab"); }
        if (m.action === "away") return setMode("tab");
      }
    }
  });

  setInterval(() => { st.now = Date.now(); if (st.mode === "list" || (st.mode === "peek" && !root.contains(document.activeElement))) render(); }, 30000);
  render();
  send({ type: "ready" });
})();
