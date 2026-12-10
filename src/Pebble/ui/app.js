// Pebble interface: draws the snapshot the app sends and reports what you chose. Modes, like Perch's notch:
// "tab" (small, at rest), "peek" (one session that finished or asks for you), "list" (all sessions).
"use strict";
(() => {
  const host = window.chrome && window.chrome.webview;
  const send = (m) => host && host.postMessage(m);
  const root = document.getElementById("root");
  // The opaque window (PCs where a clear one fails) draws the panel edge to edge; the character stays inside it.
  const opaque = location.search.includes("opaque");

  const st = {
    sessions: [], hooks: true, now: Date.now(),
    mode: "tab", peekId: null, pinned: false, sel: 0, filter: "",
    hover: false, leaveTimer: 0, peekTimer: 0, failed: {},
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
  const byId = (id) => st.sessions.find((s) => s.id === id);
  const needsYou = () => st.sessions.filter((s) => s.status === "asking");
  const visible = () => {
    const f = st.filter.trim().toLowerCase();
    return f ? st.sessions.filter((s) => `${s.title} ${s.project}`.toLowerCase().includes(f)) : st.sessions;
  };

  function setMode(mode, opts = {}) {
    clearTimeout(st.peekTimer);
    st.mode = mode;
    st.pinned = !!opts.pinned;
    if (mode !== "peek") st.peekId = null;
    if (mode === "list") { st.sel = 0; st.filter = ""; }
    render();
  }

  function peek(id) {
    const s = byId(id);
    st.mode = "peek"; st.peekId = id;
    clearTimeout(st.peekTimer);
    // A finish folds away on its own; a request waits until you answer.
    if (!s || s.status !== "asking") st.peekTimer = setTimeout(() => { if (st.mode === "peek" && !st.hover) setMode("tab"); }, 7000);
    render();
  }

  function answer(s, choice) {
    if (!s || !s.ask || !s.ask.answerable) return;
    send({ type: "answer", askId: s.ask.id, choice });
  }

  // ---------- rendering ----------
  function render() {
    let html;
    if (st.mode === "peek" && byId(st.peekId)) html = peekView(byId(st.peekId));
    else if (st.mode === "list") html = listView();
    else { st.mode = "tab"; html = tabView(); }
    root.innerHTML = html;
    document.body.className = `s-${mood()}${opaque ? " opaque" : ""}`;
    if (st.mode === "list") {
      const input = root.querySelector("input");
      if (input) { input.value = st.filter; input.focus(); input.setSelectionRange(st.filter.length, st.filter.length); }
      const sel = root.querySelector(".item.sel");
      if (sel) sel.scrollIntoView({ block: "nearest" });
    }
    send({ type: "askKeys", on: st.mode === "peek" });
    requestAnimationFrame(size);
  }

  // The character: one or two stacked frames, animated in CSS by state.
  const FRAMES = {
    idle: '<img src="mascot/idle.webp" alt=""><img class="blink" src="mascot/blink.webp" alt="">',
    working: '<img class="a" src="mascot/look-left.webp" alt=""><img class="b" src="mascot/look-right.webp" alt="">',
    asking: '<img src="mascot/asking.webp" alt="">',
    finished: '<img src="mascot/done.webp" alt="">',
    failed: '<img src="mascot/error.webp" alt="">',
    stopped: '<img src="mascot/sleep.webp" alt="">',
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

  // The window is as big as what is drawn, character included.
  function size() {
    const stage = root.querySelector(".stage");
    const r = stage ? stage.getBoundingClientRect() : { width: 72, height: 52 };
    send({ type: "size", w: Math.ceil(r.width), h: Math.min(640, Math.ceil(r.height)) });
  }

  function tabView() {
    const n = needsYou().length;
    const working = st.sessions.filter((s) => s.status === "working").length;
    const state = n ? "asking" : working ? "working" : "idle";
    const label = n ? `<span class="count">${n} 個需要你</span>` : working ? `${working} 個工作中` : "";
    return `<div class="stage"><div class="panel tab-panel"><div class="tab${label ? "" : " only"}" data-act="tab">${mascot(state, 26)}${label}</div></div></div>`;
  }

  function peekView(s) {
    const a = s.ask;
    let body = "";
    if (s.status === "asking" && a) {
      body += `<div class="what asking">${esc(a.title)}</div>`;
      if (a.subject) body += `<div class="subject">${esc(a.subject)}</div>`;
      if (!a.answerable) {
        body += `<div class="note">這個請求要在終端機裡回答。</div>
          <div class="row-buttons"><button class="primary" data-act="open">前往<kbd>Ctrl+Alt+Enter</kbd></button>
          <button data-act="away">稍後<kbd>Ctrl+Alt+.</kbd></button></div>`;
      } else if (a.options && a.options.length) {
        body += `<div class="row-buttons">${a.options.slice(0, 4).map((o, i) =>
          `<button data-act="choose" data-choice="${esc(o)}">${i + 1}. ${esc(o)}</button>`).join("")}</div>
          <div class="row-buttons"><button data-act="open">前往</button><button data-act="away">稍後</button></div>`;
      } else {
        body += `<div class="row-buttons">
          <button class="primary" data-act="allow">允許<kbd>Ctrl+Alt+Y</kbd></button>
          <button class="danger" data-act="deny">拒絕<kbd>Ctrl+Alt+N</kbd></button>
          <button class="icon" data-act="open" aria-label="前往工作階段" title="前往工作階段"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true"><path d="M7 17L17 7M9 7h8v8"/></svg></button></div>`;
      }
      if (st.failed[a.id]) body += `<div class="note">已經在別處回答了，沒有送出。</div>`;
    } else {
      const label = s.status === "failed" ? "結束時出錯了" : s.status === "finished" ? "完成了" : STATUS[s.status];
      body += `<div class="what ${s.status === "failed" ? "failed" : "finished"}">${esc(label)}</div>`;
      if (s.lastAssistant) body += `<div class="msg">${esc(s.lastAssistant)}</div>`;
      body += `<div class="row-buttons"><button class="primary" data-act="open">前往<kbd>Ctrl+Alt+Enter</kbd></button>
        <button data-act="away">收起<kbd>Ctrl+Alt+.</kbd></button></div>`;
    }
    return `<div class="stage peek-stage">${mascot(s.status, 84, "perch")}<div class="panel peek"><div class="head">
      <div class="names"><span class="title">${esc(s.title || "未命名的工作階段")}</span>
      <span class="proj">${esc(s.project)}${s.project ? " · " : ""}${ago(s.updated)}</span></div></div>${body}</div></div>`;
  }

  function listView() {
    const rows = visible();
    if (st.sel >= rows.length) st.sel = Math.max(0, rows.length - 1);
    const groups = [["需要你", (s) => s.status === "asking"],
      ["今天", (s) => s.status !== "asking" && st.now - s.updated < 864e5],
      ["更早", (s) => s.status !== "asking" && st.now - s.updated >= 864e5]];
    let i = 0, items = "";
    for (const [name, test] of groups) {
      const part = rows.filter(test);
      if (!part.length) continue;
      items += `<div class="group">${name}</div>`;
      for (const s of part) {
        const idx = rows.indexOf(s);
        const sub = s.status === "asking" && s.ask ? s.ask.title
          : s.status === "working" ? (s.step || "工作中") : (s.lastAssistant || s.lastUser || STATUS[s.status]);
        items += `<div class="item ${idx === st.sel ? "sel" : ""}" data-act="row" data-i="${idx}">
          <span class="dot ${s.status}" aria-hidden="true"></span>
          <div class="body"><div class="t">${esc(s.title || "未命名的工作階段")}</div>
          <div class="s">${esc(s.project ? s.project + " · " : "")}${esc(sub)}</div></div>
          <span class="age">${ago(s.updated)}</span></div>`;
        i++;
      }
    }
    const banner = st.hooks ? "" : `<div class="banner"><span>開啟即時狀態後，Claude Code 一完成或需要你同意就會通知，也能直接在這裡允許。</span>
      <button class="primary" data-act="hooks">開啟</button></div>`;
    return `<div class="stage"><div class="panel list"><header><input placeholder="輸入文字篩選…  ↑↓ 選擇 · Enter 開啟 · Esc 關閉"></header>
      ${banner}<div class="scroll">${items || `<div class="empty">最近兩週沒有 Claude Code 工作階段。</div>`}</div></div></div>`;
  }

  // ---------- input ----------
  root.addEventListener("click", (e) => {
    const el = e.target.closest("[data-act]");
    if (!el) return;
    const act = el.dataset.act;
    const s = st.mode === "peek" ? byId(st.peekId) : null;
    if (act === "tab") return setMode("list");
    if (act === "allow" || act === "deny") return answer(s, act);
    if (act === "choose") return answer(s, el.dataset.choice);
    if (act === "open" && s) { send({ type: "open", sessionId: s.id }); return setMode("tab"); }
    if (act === "away") return setMode("tab");
    if (act === "hooks") return send({ type: "hooks", on: true });
    if (act === "row") {
      const row = visible()[+el.dataset.i];
      if (!row) return;
      if (row.status === "asking" && row.ask) return peek(row.id);
      send({ type: "open", sessionId: row.id });
      setMode("tab");
    }
  });

  root.addEventListener("input", (e) => {
    if (e.target.tagName === "INPUT") { st.filter = e.target.value; st.sel = 0; render(); }
  });

  document.addEventListener("keydown", (e) => {
    if (e.key === "Escape") { e.preventDefault(); return setMode("tab"); }
    if (st.mode === "list") {
      const rows = visible();
      if (e.key === "ArrowDown") { st.sel = Math.min(rows.length - 1, st.sel + 1); e.preventDefault(); return render(); }
      if (e.key === "ArrowUp") { st.sel = Math.max(0, st.sel - 1); e.preventDefault(); return render(); }
      const s = rows[st.sel];
      if (e.key === "Enter" && s) {
        // A request opens its card, where you allow or deny on purpose; anything else opens the session.
        if (s.status === "asking" && s.ask) return peek(s.id);
        send({ type: "open", sessionId: s.id }); return setMode("tab");
      }
    }
    if (st.mode === "peek") {
      const s = byId(st.peekId);
      if (s && s.ask && s.ask.options && /^[1-4]$/.test(e.key)) answer(s, s.ask.options[+e.key - 1]);
      if (e.key === "Enter" && s) { send({ type: "open", sessionId: s.id }); setMode("tab"); }
    }
  });

  document.documentElement.addEventListener("mouseenter", () => {
    st.hover = true; clearTimeout(st.leaveTimer);
    if (st.mode === "tab") setMode("list");
  });
  document.documentElement.addEventListener("mouseleave", () => {
    st.hover = false; clearTimeout(st.leaveTimer);
    st.leaveTimer = setTimeout(() => {
      if (st.mode === "list" && !st.pinned) setMode("tab");
      else if (st.mode === "peek" && byId(st.peekId)?.status !== "asking") setMode("tab");
    }, 700);
  });

  // ---------- messages from the app ----------
  host && host.addEventListener("message", (e) => {
    const m = e.data;
    switch (m.type) {
      case "snapshot": {
        const before = st.mode === "peek" ? byId(st.peekId) : null;
        st.sessions = m.sessions; st.hooks = m.hooks; st.now = m.now;
        if (before && before.status === "asking") {
          const now = byId(before.id);
          // Answered (here or elsewhere): show the next thing that needs you, or fold away.
          if (!now || now.status !== "asking") {
            const next = needsYou()[0];
            return next ? peek(next.id) : setMode("tab");
          }
        }
        return render();
      }
      case "news":
        if (st.mode === "list" && st.pinned) return render();
        return peek(m.sessionId);
      case "toggle":
        return st.mode === "list" ? setMode("tab") : setMode("list", { pinned: true });
      case "blur":
        if (st.mode === "list") setMode("tab");
        return;
      case "answered":
        if (!m.ok) { st.failed[m.askId] = true; render(); }
        return;
      case "key": {
        const s = byId(st.peekId);
        if (st.mode !== "peek" || !s) return;
        if (m.action === "allow" || m.action === "deny") return answer(s, m.action);
        if (m.action === "open") { send({ type: "open", sessionId: s.id }); return setMode("tab"); }
        if (m.action === "away") return setMode("tab");
      }
    }
  });

  setInterval(() => { st.now = Date.now(); if (st.mode !== "tab") render(); }, 30000);
  render();
  send({ type: "ready" });
})();
