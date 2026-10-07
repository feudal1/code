/* 日奈剧情工坊 —— 前端逻辑（纯原生 JS，无需构建） */
(function () {
  "use strict";

  /* ============================== 基础工具 ============================== */
  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => Array.from(r.querySelectorAll(s));
  const uid = (p = "n") => p + "_" + Date.now().toString(36) + Math.random().toString(36).slice(2, 7);
  const esc = (s) => String(s == null ? "" : s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const clone = (o) => JSON.parse(JSON.stringify(o));
  const fmtTime = (t) => { const d = new Date(t); const p = (n) => String(n).padStart(2, "0"); return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`; };
  const splitChars = (s) => String(s || "").split(/[,，、;；\s]+/).map((x) => x.trim()).filter(Boolean);

  function toast(msg, isErr) {
    const el = document.createElement("div");
    el.className = "toast" + (isErr ? " err" : "");
    el.textContent = msg;
    $("#toasts").appendChild(el);
    setTimeout(() => el.remove(), isErr ? 6000 : 2600);
  }

  /* ============================== 原剧情数据 ============================== */
  const DATA = window.HINA_DATA || { segments: [], hinaProfile: "" };
  const CANON = DATA.segments;
  const canonMap = new Map(CANON.map((s, i) => [s.id, Object.assign({ order: i }, s)]));
  const CATS = ["主线", "活动", "羁绊", "其他"];

  /* ============================== 状态与持久化 ============================== */
  const STORE_KEY = "hinaStory.state.v1";
  const SET_KEY = "hinaStory.settings.v1";
  const DEFAULT_SETTINGS = {
    mode: "local", // local = 本地服务器代理（读取服务器上的配置）；custom = 手动填写的 OpenAI 兼容接口
    baseUrl: "https://api.openai.com/v1",
    apiKey: "",
    model: "",
    stream: true,
    temperature: 0.85,
    maxTokens: 800,
    contextCount: 12,
    userRole: "老师",
  };

  /** prev 可以是旧节点（会保留其参考文本、自定义链接）或旧 ID */
  function canonNode(seg, prev) {
    const n = { id: (prev && prev.id) || (typeof prev === "string" ? prev : uid("n")), type: "canon", canonId: seg.id, title: seg.title, category: seg.category, arc: seg.arc, history: [] };
    if (prev && typeof prev === "object") ["refText", "refUse", "link"].forEach((k) => { if (prev[k] != null) n[k] = prev[k]; });
    return n;
  }
  const safeUrl = (u) => (/^https?:\/\//i.test(String(u || "").trim()) ? String(u).trim() : "");
  function makeMainBranch() {
    return { id: "main", name: "原剧情", parentId: null, createdAt: Date.now(), note: "按原剧情梗概排列的主分支", nodes: CANON.map((s) => canonNode(s)), log: [] };
  }
  function freshState() {
    return { schema: 1, branches: { main: makeMainBranch() }, activeBranchId: "main", selected: {}, chats: {} };
  }

  let state, settings;
  function loadState() {
    try { state = JSON.parse(localStorage.getItem(STORE_KEY) || "null"); } catch (e) { state = null; }
    if (!state || !state.branches || !state.branches.main) state = freshState();
    state.selected = state.selected || {};
    state.chats = state.chats || {};
    // 若主分支未被改动过，则与最新的原剧情数据同步（便于你编辑 segments.js 后自动更新）
    const main = state.branches.main;
    const pristine = main.nodes.every((n) => n.type === "canon" && canonMap.has(n.canonId));
    if (pristine) {
      const sameOrder = main.nodes.length === CANON.length && main.nodes.every((n, i) => n.canonId === CANON[i].id);
      if (!sameOrder) {
        const old = new Map(main.nodes.map((n) => [n.canonId, n]));
        main.nodes = CANON.map((s) => canonNode(s, old.get(s.id)));
      }
    }
    if (!state.branches[state.activeBranchId]) state.activeBranchId = "main";
    try { settings = Object.assign({}, DEFAULT_SETTINGS, JSON.parse(localStorage.getItem(SET_KEY) || "{}")); } catch (e) { settings = Object.assign({}, DEFAULT_SETTINGS); }
  }
  let saveTimer = null;
  function saveState() {
    clearTimeout(saveTimer);
    saveTimer = setTimeout(() => {
      try { localStorage.setItem(STORE_KEY, JSON.stringify(state)); }
      catch (e) { toast("保存失败：浏览器存储空间可能已满。建议导出备份后清理旧的演绎记录。", true); }
    }, 150);
  }
  const LS_QUOTA = 5 * 1024 * 1024; // 多数浏览器对每个站点约 5M 字符（UTF-16）；这里按保守估计
  function storageUsed() { let n = 0; try { for (let i = 0; i < localStorage.length; i++) { const k = localStorage.key(i); n += k.length + (localStorage.getItem(k) || "").length; } } catch (e) { /* ignore */ } return n; }
  function saveNow() {
    clearTimeout(saveTimer);
    try { localStorage.setItem(STORE_KEY, JSON.stringify(state)); return true; } catch (e) { return false; }
  }
  function saveSettings() { localStorage.setItem(SET_KEY, JSON.stringify(settings)); }

  const branch = () => state.branches[state.activeBranchId];
  const findNode = (b, id) => b.nodes.find((n) => n.id === id);
  const nodeIndex = (b, id) => b.nodes.findIndex((n) => n.id === id);
  function logOp(b, action, detail) { b.log = b.log || []; b.log.push({ ts: Date.now(), action, detail }); if (b.log.length > 200) b.log.shift(); }

  /** 把节点解析成可显示的视图（原版节点从数据文件取文字） */
  function view(n) {
    const c = n.canonId ? canonMap.get(n.canonId) : null;
    const base = c || {};
    if (n.type === "canon") {
      return { title: base.title || n.title || "（原版数据缺失）", text: base.canonical || n.text || "", summary: base.summary || "", characters: base.characters || [],
        category: base.category || n.category || "其他", arc: base.arc || n.arc || "", source: base.source || "", uncertain: !!base.uncertain, note: base.note || "", canon: c,
        link: safeUrl(n.link || base.link) };
    }
    return { title: n.title || "（无标题）", text: n.text || "", summary: n.summary || firstSentence(n.text), characters: n.characters || [],
      category: n.category || base.category || "其他", arc: n.arc || base.arc || "", source: n.type === "custom" ? "自定义场景" : (base.source || ""),
      uncertain: false, note: "", canon: c, link: safeUrl(n.link || base.link) };
  }
  function firstSentence(t) { t = String(t || "").replace(/\s+/g, " ").trim(); const m = t.match(/^.{0,60}?[。！？!?]/); return m ? m[0] : t.slice(0, 60) + (t.length > 60 ? "…" : ""); }

  /* ============================== 分支操作 ============================== */
  function forkBranch(fromId, name, note) {
    const src = state.branches[fromId];
    const id = uid("b");
    const nb = { id, name: name || (src.name + " · 分支"), parentId: fromId, createdAt: Date.now(), note: note || "", nodes: clone(src.nodes), log: [] };
    state.branches[id] = nb;
    logOp(nb, "创建分支", `从「${src.name}」分出`);
    // 复制已有的演绎记录，让新分支沿用之前的对话
    Object.keys(state.chats).forEach((k) => { if (k.startsWith(fromId + "|")) state.chats[id + "|" + k.slice(fromId.length + 1)] = clone(state.chats[k]); });
    if (state.selected[fromId]) state.selected[id] = state.selected[fromId];
    return nb;
  }
  /** 根据“是否新建分支”选项返回要修改的分支，并切换过去 */
  function targetBranch(opt) {
    if (opt && opt.newBranch) {
      const nb = forkBranch(state.activeBranchId, opt.branchName, opt.branchNote);
      state.activeBranchId = nb.id;
      return nb;
    }
    return branch();
  }
  function pushHistory(n) {
    n.history = n.history || [];
    const v = view(n);
    n.history.push({ ts: Date.now(), type: n.type, title: v.title, text: v.text, characters: v.characters.slice() });
    if (n.history.length > 30) n.history.shift();
  }
  function insertScene(nodeId, pos, data, opt) {
    const b = targetBranch(opt);
    const i = nodeIndex(b, nodeId);
    const ref = i >= 0 ? view(b.nodes[i]) : { category: "其他", arc: "" };
    const n = { id: uid("n"), type: "custom", canonId: null, title: data.title, text: data.text, characters: data.characters || [],
      category: data.category || ref.category, arc: data.arc || ref.arc, history: [], createdAt: Date.now() };
    if (data.transcript) n.transcript = data.transcript;
    if (data.link) n.link = data.link;
    const at = i < 0 ? b.nodes.length : (pos === "before" ? i : i + 1);
    b.nodes.splice(at, 0, n);
    logOp(b, "插入场景", `「${n.title}」${pos === "before" ? "插在" : "接在"}「${ref.title || "末尾"}」${pos === "before" ? "之前" : "之后"}`);
    state.selected[b.id] = n.id;
    commit();
    return n;
  }
  function rewriteNode(nodeId, data, opt) {
    const b = targetBranch(opt);
    const n = findNode(b, nodeId); if (!n) return;
    pushHistory(n);
    n.title = data.title; n.text = data.text; n.characters = data.characters;
    if (data.category) n.category = data.category;
    if (data.link !== undefined) { const base = n.canonId && canonMap.get(n.canonId); if (data.link && data.link !== (base && base.link)) n.link = data.link; else if (!data.link) delete n.link; }
    if (n.type === "canon") n.type = "modified";
    logOp(b, "改写", `「${n.title}」`);
    state.selected[b.id] = n.id;
    commit();
  }
  function revertNode(nodeId, opt) {
    const b = targetBranch(opt);
    const n = findNode(b, nodeId); if (!n || !n.canonId) return;
    pushHistory(n);
    n.type = "canon"; delete n.text; delete n.characters; delete n.summary;
    const c = canonMap.get(n.canonId); if (c) { n.title = c.title; n.category = c.category; n.arc = c.arc; }
    logOp(b, "回归原剧情", `「${n.title}」恢复为原版梗概`);
    state.selected[b.id] = n.id;
    commit();
  }
  /** 计算“从此处回归原剧情线”会造成的变化 */
  function planRevertFrom(b, nodeId) {
    const i = nodeIndex(b, nodeId);
    const prefix = b.nodes.slice(0, i + 1);
    const removed = b.nodes.slice(i + 1);
    let last = -1;
    prefix.forEach((n) => { if (n.canonId && canonMap.has(n.canonId)) last = Math.max(last, canonMap.get(n.canonId).order); });
    const restSegs = CANON.filter((s) => canonMap.get(s.id).order > last);
    const lost = removed.filter((n) => n.type !== "canon").length;
    return { i, prefix, removed, restSegs, lost, curModified: b.nodes[i] && b.nodes[i].type === "modified" };
  }
  function revertFrom(nodeId, opt) {
    const b = targetBranch(opt);
    const p = planRevertFrom(b, nodeId);
    if (p.i < 0) return;
    const cur = b.nodes[p.i];
    if (cur.type === "modified") { pushHistory(cur); cur.type = "canon"; delete cur.text; delete cur.characters; const c = canonMap.get(cur.canonId); if (c) cur.title = c.title; }
    const reuse = new Map(p.removed.filter((n) => n.canonId).map((n) => [n.canonId, n]));
    b.nodes = p.prefix.concat(p.restSegs.map((s) => canonNode(s, reuse.get(s.id))));
    logOp(b, "回归原剧情线", `自「${view(cur).title}」起，后续恢复为原剧情（${p.restSegs.length} 段）`);
    state.selected[b.id] = cur.id;
    commit();
  }
  function deleteNode(nodeId) {
    const b = branch();
    const i = nodeIndex(b, nodeId); if (i < 0) return;
    const t = view(b.nodes[i]).title;
    b.nodes.splice(i, 1);
    delete state.chats[b.id + "|" + nodeId];
    logOp(b, "删除段落", `「${t}」`);
    state.selected[b.id] = (b.nodes[i] || b.nodes[i - 1] || {}).id;
    commit();
  }
  function restoreVersion(nodeId, idx) {
    const b = branch();
    const n = findNode(b, nodeId); if (!n || !n.history || !n.history[idx]) return;
    const h = n.history[idx];
    pushHistory(n);
    if (h.type === "canon" && n.canonId) { n.type = "canon"; delete n.text; delete n.characters; n.title = h.title; }
    else { n.type = n.canonId ? "modified" : "custom"; n.title = h.title; n.text = h.text; n.characters = h.characters; }
    logOp(b, "恢复历史版本", `「${h.title}」(${fmtTime(h.ts)})`);
    commit();
  }
  function deleteBranch(id) {
    if (id === "main") return;
    const b = state.branches[id];
    Object.values(state.branches).forEach((x) => { if (x.parentId === id) x.parentId = b.parentId || "main"; });
    Object.keys(state.chats).forEach((k) => { if (k.startsWith(id + "|")) delete state.chats[k]; });
    delete state.branches[id]; delete state.selected[id];
    if (state.activeBranchId === id) state.activeBranchId = b.parentId && state.branches[b.parentId] ? b.parentId : "main";
    commit();
  }
  function branchStats(b) {
    let mod = 0, cus = 0;
    b.nodes.forEach((n) => { if (n.type === "modified") mod++; else if (n.type === "custom") cus++; });
    const removed = CANON.filter((s) => !b.nodes.some((n) => n.canonId === s.id)).length;
    return { mod, cus, removed, total: b.nodes.length };
  }

  function commit() { saveState(); renderAll(); }

  /* ============================== 渲染：顶部 & 时间线 ============================== */
  const ui = { cat: "全部", q: "" };

  function renderBranchSelect() {
    const sel = $("#branchSelect");
    const items = [];
    const walk = (pid, depth) => {
      Object.values(state.branches).filter((b) => (b.parentId || null) === pid).sort((a, b) => a.createdAt - b.createdAt)
        .forEach((b) => { items.push({ b, depth }); walk(b.id, depth + 1); });
    };
    walk(null, 0);
    sel.innerHTML = items.map(({ b, depth }) => `<option value="${esc(b.id)}" ${b.id === state.activeBranchId ? "selected" : ""}>${"　".repeat(depth)}${depth ? "└ " : ""}${esc(b.name)}</option>`).join("");
  }

  function renderChips() {
    const counts = {};
    branch().nodes.forEach((n) => { const c = view(n).category; counts[c] = (counts[c] || 0) + 1; });
    const cats = ["全部"].concat(CATS.filter((c) => counts[c])).concat(Object.keys(counts).filter((c) => !CATS.includes(c)));
    $("#catChips").innerHTML = cats.map((c) => `<button class="chip ${ui.cat === c ? "on" : ""}" data-cat="${esc(c)}">${esc(c)}${c === "全部" ? "" : " " + counts[c]}</button>`).join("");
  }

  function renderBanner() {
    const b = branch(); const st = branchStats(b);
    const parent = b.parentId ? state.branches[b.parentId] : null;
    $("#branchBanner").innerHTML = `当前分支：<b>${esc(b.name)}</b>${parent ? `（源自「${esc(parent.name)}」）` : ""} · 共 ${st.total} 段` +
      (st.mod || st.cus || st.removed ? ` · <span class="badge modified">改写 ${st.mod}</span> <span class="badge custom">自定义 ${st.cus}</span>${st.removed ? ` <span class="badge">缺省原段 ${st.removed}</span>` : ""}` : " · 与原剧情一致");
  }

  function renderTimeline() {
    const b = branch();
    const sel = state.selected[b.id];
    const q = ui.q.trim().toLowerCase();
    let lastGroup = null; const html = [];
    b.nodes.forEach((n, idx) => {
      const v = view(n);
      if (ui.cat !== "全部" && v.category !== ui.cat) return;
      if (q && !(v.title + v.text + v.summary + v.characters.join(" ") + v.source).toLowerCase().includes(q)) return;
      const g = v.category + "|" + v.arc;
      if (g !== lastGroup) {
        const firstBond = v.category === "羁绊" && !html.some((x) => x.includes('data-md="1"'));
        lastGroup = g; html.push(`<li class="tl-group"><span class="cat">${esc(v.category)}</span><span>${esc(v.arc)}</span>${firstBond ? `<span class="md-tools"><button class="btn ghost small md-btn" data-md="1" title="把你自己下载的羁绊剧情 .md/.txt 文件批量导入到对应段落">导入 md 文件</button>${ghLinkHtml(true)}</span>` : ""}</li>`);
      }
      const hasChat = (state.chats[b.id + "|" + n.id] || {}).messages?.length;
      html.push(`<li class="tl-item ${n.type} ${sel === n.id ? "active" : ""}" data-id="${esc(n.id)}" tabindex="0">
        <div class="t">${esc(v.title)}</div>
        <div class="s">${esc(v.summary || firstSentence(v.text))}</div>
        <div class="meta">${n.type === "modified" ? '<span class="badge modified">已改写</span>' : ""}${n.type === "custom" ? '<span class="badge custom">自定义</span>' : ""}${v.uncertain ? '<span class="badge warn">待确认</span>' : ""}${hasChat ? `<span class="badge chat">演绎 ${hasChat}</span>` : ""}${n.refText ? '<span class="badge ref">参考文本</span>' : ""}${v.link ? '<span class="badge link">原文链接</span>' : ""}</div>
      </li>`);
    });
    $("#timeline").innerHTML = html.join("") || `<li class="chat-empty">没有匹配的段落</li>`;
  }

  /* ============================== 渲染：详情 ============================== */
  function renderDetail() {
    const b = branch();
    const id = state.selected[b.id];
    const n = id && findNode(b, id);
    if (!n) { $("#detail").hidden = true; $("#emptyState").hidden = false; document.body.classList.remove("show-detail"); return; }
    $("#emptyState").hidden = true;
    const d = $("#detail"); d.hidden = false;
    const v = view(n);
    const idx = nodeIndex(b, n.id);
    const typeBadge = { canon: '<span class="badge canon">原剧情</span>', modified: '<span class="badge modified">已改写</span>', custom: '<span class="badge custom">自定义场景</span>' }[n.type];
    const plan = planRevertFrom(b, n.id);
    const canRevertLine = n.type !== "canon" || plan.removed.length !== plan.restSegs.length || plan.removed.some((x, k) => x.type !== "canon" || x.canonId !== plan.restSegs[k].id);

    d.innerHTML = `
      <button class="btn ghost small d-back" data-act="back">← 返回时间线</button>
      <div class="d-head">
        <div>
          <div class="d-kicker">${esc(v.category)} · ${esc(v.arc)} · 第 ${idx + 1} / ${b.nodes.length} 段</div>
          <h2 class="d-title">${esc(v.title)}</h2>
          <div class="d-badges">${typeBadge}${v.uncertain ? '<span class="badge warn">待确认</span>' : ""}${v.source ? `<span class="badge">${esc(v.source)}</span>` : ""}</div>
        </div>
        <div class="actions" style="margin:0">
          <button class="btn ghost small" data-act="prev" ${idx <= 0 ? "disabled" : ""}>上一段</button>
          <button class="btn ghost small" data-act="next" ${idx >= b.nodes.length - 1 ? "disabled" : ""}>下一段</button>
          ${v.link ? `<a class="btn small" href="${esc(v.link)}" target="_blank" rel="noopener noreferrer" title="${esc(v.link)}">查看原文 ↗</a>` : '<button class="btn ghost small" data-act="set-link" title="这一段暂未找到可确认的原文页面，可以自己填写">＋ 原文链接</button>'}
        </div>
      </div>
      <div class="d-chars">${v.characters.map((c) => `<span class="char ${/日奈/.test(c) ? "hina" : ""}">${esc(c)}</span>`).join("") || '<span class="hint">（未填写出场角色）</span>'}</div>
      <div class="card">
        <h4>${n.type === "canon" ? "原剧情梗概（原创简述）" : n.type === "modified" ? "当前分支中的改写版本" : "自定义场景内容"}</h4>
        <div class="txt">${esc(v.text)}</div>
        ${v.note ? `<p class="note">备注：${esc(v.note)}</p>` : ""}
      </div>
      ${refCardHtml(n, v)}
      ${n.type === "modified" && v.canon ? `<div class="card canon-ref"><h4>原剧情梗概（对照）</h4><div class="txt">${esc(v.canon.canonical)}</div></div>` : ""}
      <div class="actions">
        <button class="btn" data-act="chat">✦ AI 演绎这一段</button>
        <span class="sep"></span>
        <button class="btn ghost" data-act="insert-before">在此前插入场景</button>
        <button class="btn ghost" data-act="insert-after">在此后插入场景</button>
        <button class="btn ghost" data-act="rewrite">${n.type === "canon" ? "改写此段" : "编辑此段"}</button>
        <button class="btn ghost" data-act="paste">粘贴导入文本</button>
        <span class="sep"></span>
        ${n.type === "modified" ? '<button class="btn amber" data-act="revert">回归原剧情（此段）</button>' : ""}
        ${canRevertLine ? '<button class="btn ghost" data-act="revert-from">从此处回归原剧情线</button>' : ""}
        <button class="btn ghost" data-act="fork">从这里分出新分支</button>
        <button class="btn ghost danger" data-act="delete">删除此段</button>
      </div>
      ${n.history && n.history.length ? `<details class="hist"><summary>版本历史（${n.history.length}）</summary>${n.history.map((h, i) => ({ h, i })).reverse().map(({ h, i }) =>
        `<div class="hist-item"><div class="when">${fmtTime(h.ts)} · ${h.type === "canon" ? "原版" : h.type === "modified" ? "改写版" : "自定义"} · 「${esc(h.title)}」 <button class="btn ghost small" data-act="restore" data-idx="${i}">恢复此版本</button></div><div>${esc(firstSentence(h.text))}</div></div>`).join("")}</details>` : ""}
      ${n.transcript && n.transcript.length ? `<details class="hist"><summary>附带的演绎记录（${n.transcript.length} 条）</summary><div class="card"><div class="txt" style="font-size:14px">${esc(transcriptText(n.transcript, "老师"))}</div></div></details>` : ""}
      <div id="chatMount"></div>
    `;
    if (ui.chatOpen === b.id + "|" + n.id) renderChat();
  }

  function refCardHtml(n, v) {
    const t = n.refText || "";
    const use = n.refUse !== false;
    return `<div class="card refbox" id="refBox">
      <div class="ref-head"><h4>📋 我的参考文本 · 粘贴区</h4>
        <span class="hint" style="margin:0">${v.link ? `可以打开 <a href="${esc(v.link)}" target="_blank" rel="noopener noreferrer">原文页面 ↗</a>，自行复制需要的部分粘贴到这里。` : "把你自己复制或写下的文字粘贴到这里。"}</span></div>
      <textarea id="refText" rows="${t ? 7 : 4}" placeholder="在此粘贴这一段的原文片段、你的笔记或设定……保存后，AI 演绎这一段时会把它作为参考上下文（只保存在本浏览器）。">${esc(t)}</textarea>
      <div class="ref-bar">
        <label class="check" style="margin:0"><input type="checkbox" id="refUse" ${use ? "checked" : ""}> AI 演绎时作为参考上下文</label>
        <span class="hint" id="refCount" style="margin:0">${t.length} 字${t.length > REF_LIMIT ? `（超过 ${REF_LIMIT} 字的部分不会发送给 AI）` : ""}</span>
        <span style="flex:1"></span>
        <button class="btn ghost small" data-act="ref-file">载入 .txt</button>
        <button class="btn ghost small" data-act="ref-clear" ${t ? "" : "disabled"}>清空</button>
        <button class="btn small" data-act="ref-save">保存参考文本</button>
        <button class="btn ghost small" data-act="paste" title="用粘贴的文字替换本段内容，或作为新场景插入">用作剧情内容…</button>
      </div>
    </div>`;
  }
  const REF_LIMIT = 8000;
  function saveRef(nodeId, quiet) {
    const b = branch(); const n = findNode(b, nodeId); const ta = $("#refText"); if (!n || !ta) return;
    const t = ta.value.replace(/\s+$/, "");
    const use = $("#refUse").checked;
    if ((n.refText || "") === t && (n.refUse !== false) === use) { if (!quiet) toast("参考文本已保存"); return; }
    if (t) n.refText = t; else delete n.refText;
    n.refUse = use;
    logOp(b, "参考文本", `「${view(n).title}」${t ? "已更新（" + t.length + " 字）" : "已清空"}`);
    saveState(); renderTimeline();
    const cnt = $("#refCount"); if (cnt) cnt.textContent = `${t.length} 字${t.length > REF_LIMIT ? `（超过 ${REF_LIMIT} 字的部分不会发送给 AI）` : ""}` + " · 已保存";
    if (!quiet) toast(t ? "参考文本已保存，AI 演绎这一段时会参考它" : "参考文本已清空");
  }

  function renderArchiveLinks() {
    const el = $("#archiveLinks"); if (!el || !Array.isArray(DATA.archiveLinks)) return;
    el.innerHTML = "原文目录（blue-archive.io）：" + DATA.archiveLinks.filter((l) => safeUrl(l.url)).map((l) => `<a href="${esc(l.url)}" target="_blank" rel="noopener noreferrer">${esc(l.label)}</a>`).join(" · ");
  }
  function renderAll() { renderBranchSelect(); renderChips(); renderBanner(); renderTimeline(); renderDetail(); }

  function selectNode(id, scroll) {
    state.selected[state.activeBranchId] = id;
    ui.chatOpen = null;
    saveState();
    renderTimeline(); renderDetail();
    document.body.classList.add("show-detail");
    $("#detailPane").scrollTop = 0;
    if (scroll) { const el = $(`.tl-item[data-id="${CSS.escape(id)}"]`); if (el) el.scrollIntoView({ block: "nearest" }); }
  }

  /* ============================== 弹窗 ============================== */
  function modal(title, bodyHtml, buttons, onMount) {
    $("#modalTitle").textContent = title;
    $("#modalBody").innerHTML = bodyHtml;
    const foot = $("#modalFoot"); foot.innerHTML = "";
    (buttons || [{ text: "关闭", cls: "ghost" }]).forEach((bt) => {
      const el = document.createElement("button");
      el.className = "btn " + (bt.cls || ""); el.textContent = bt.text;
      el.onclick = async () => { if (bt.onClick) { const r = await bt.onClick(); if (r === false) return; } closeModal(); };
      foot.appendChild(el);
    });
    $("#modalBackdrop").hidden = false;
    if (onMount) onMount($("#modalBody"));
    const f = $("#modalBody input, #modalBody textarea"); if (f) setTimeout(() => f.focus(), 30);
  }
  function closeModal() { $("#modalBackdrop").hidden = true; $("#modalBody").innerHTML = ""; }
  function confirmBox(title, html, okText, onOk, danger) {
    modal(title, html, [{ text: "取消", cls: "ghost" }, { text: okText || "确定", cls: danger ? "danger" : "", onClick: onOk }]);
  }

  function branchOptHtml(defaultOn, defName) {
    return `<label class="check"><input type="checkbox" id="optNewBranch" ${defaultOn ? "checked" : ""}> 在新分支中保存（保留当前分支不变）</label>
      <label class="field" id="optBranchNameWrap" ${defaultOn ? "" : "hidden"}><span>新分支名称</span><input type="text" id="optBranchName" value="${esc(defName)}"></label>`;
  }
  function wireBranchOpt(root) {
    const cb = $("#optNewBranch", root); if (!cb) return;
    cb.onchange = () => { $("#optBranchNameWrap", root).hidden = !cb.checked; };
  }
  function readBranchOpt(root) {
    const cb = $("#optNewBranch", root);
    return cb && cb.checked ? { newBranch: true, branchName: ($("#optBranchName", root).value || "").trim() || "新分支" } : {};
  }
  const onMain = () => state.activeBranchId === "main";
  const nextBranchName = (hint) => `${hint || "我的版本"} ${Object.keys(state.branches).length}`;

  function catSelect(cur) {
    return `<select id="fCat">${CATS.map((c) => `<option ${c === cur ? "selected" : ""}>${c}</option>`).join("")}</select>`;
  }

  function openEditDialog(mode, nodeId, preset) {
    const b = branch(); const n = findNode(b, nodeId); if (!n) return;
    const v = view(n);
    const isInsert = mode === "insert-before" || mode === "insert-after";
    const d = preset || (isInsert ? { title: "", text: "", characters: ["空崎日奈", "老师"], category: v.category } : { title: v.title, text: v.text, characters: v.characters, category: v.category });
    const titleMap = { "insert-before": `在「${v.title}」之前插入新场景`, "insert-after": `在「${v.title}」之后插入新场景`, rewrite: n.type === "canon" ? `改写「${v.title}」` : `编辑「${v.title}」` };
    modal(titleMap[mode], `
      <label class="field"><span>标题</span><input type="text" id="fTitle" value="${esc(d.title)}" placeholder="例如：雨夜的巡逻"></label>
      <label class="field"><span>剧情内容 / 梗概（建议写几句话的梗概，AI 演绎时会作为场景设定）</span><textarea id="fText" rows="8" placeholder="写下这一幕发生了什么……">${esc(d.text)}</textarea></label>
      <div class="row">
        <label class="field"><span>出场角色（逗号或顿号分隔）</span><input type="text" id="fChars" value="${esc((d.characters || []).join("、"))}"></label>
        <label class="field"><span>分类</span>${catSelect(d.category)}</label>
      </div>
      <label class="field"><span>原文链接（可选，http/https）</span><input type="url" id="fLink" value="${esc(isInsert ? "" : (n.link || v.link || ""))}" placeholder="https://blue-archive.io/..."></label>
      ${mode === "rewrite" && n.type === "canon" ? '<p class="hint">改写后此段会标记为“已改写”，随时可以“回归原剧情”恢复原版梗概。</p>' : ""}
      ${branchOptHtml(onMain(), nextBranchName(isInsert ? "插入场景" : "改写版"))}
    `, [
      { text: "取消", cls: "ghost" },
      { text: "保存", onClick: () => {
        const root = $("#modalBody");
        const data = { title: $("#fTitle", root).value.trim(), text: $("#fText", root).value.trim(), characters: splitChars($("#fChars", root).value), category: $("#fCat", root).value, link: safeUrl($("#fLink", root).value) };
        if (preset && preset.transcript) data.transcript = preset.transcript;
        if (!data.title || !data.text) { toast("标题和内容都不能为空", true); return false; }
        const opt = readBranchOpt(root);
        if (isInsert) insertScene(nodeId, mode === "insert-before" ? "before" : "after", data, opt);
        else rewriteNode(nodeId, data, opt);
        toast(opt.newBranch ? `已保存到新分支「${opt.branchName}」` : "已保存");
      } },
    ], wireBranchOpt);
  }

  function openPasteDialog(nodeId, prefill) {
    const b = branch(); const n = findNode(b, nodeId); if (!n) return;
    const v = view(n);
    modal(`导入文本到「${v.title}」`, `
      <p class="hint">把你自己写的文字（或从剪贴板）粘贴到下面，也可以载入本地 .txt 文件。请只导入你有权使用的内容。</p>
      <label class="field"><span>文本</span><textarea id="pText" rows="10" placeholder="在此粘贴……">${esc(prefill || "")}</textarea></label>
      <button class="btn ghost small" id="pFile">从 .txt 文件载入</button>
      <div class="radio-row" style="margin-top:12px">
        <label><input type="radio" name="pMode" value="replace" checked> 替换此段内容（标记为改写）</label>
        <label><input type="radio" name="pMode" value="after"> 作为新场景插入到此段之后</label>
        <label><input type="radio" name="pMode" value="append"> 追加到此段内容末尾</label>
      </div>
      <label class="field"><span>标题（插入新场景时使用）</span><input type="text" id="pTitle" value="${esc(v.title)}（导入）"></label>
      ${branchOptHtml(onMain(), nextBranchName("导入版"))}
    `, [
      { text: "取消", cls: "ghost" },
      { text: "导入", onClick: () => {
        const root = $("#modalBody");
        const text = $("#pText", root).value.trim();
        if (!text) { toast("请先粘贴文本", true); return false; }
        const m = $('input[name="pMode"]:checked', root).value;
        const opt = readBranchOpt(root);
        if (m === "after") insertScene(nodeId, "after", { title: $("#pTitle", root).value.trim() || "导入的场景", text, characters: v.characters.slice(), category: v.category }, opt);
        else rewriteNode(nodeId, { title: v.title, text: m === "append" ? v.text + "\n\n" + text : text, characters: v.characters.slice(), category: v.category }, opt);
        toast("已导入");
      } },
    ], (root) => {
      wireBranchOpt(root);
      $("#pFile", root).onclick = () => {
        const fi = $("#fileText"); fi.value = "";
        fi.onchange = async () => { const f = fi.files[0]; if (!f) return; $("#pText", root).value = await f.text(); };
        fi.click();
      };
    });
  }

  function openRevertFromDialog(nodeId) {
    const b = branch(); const p = planRevertFrom(b, nodeId);
    const v = view(b.nodes[p.i]);
    confirmBox("从此处回归原剧情线", `
      <p>将保留「<b>${esc(v.title)}</b>」及之前的所有内容${p.curModified ? "（此段本身恢复为原版）" : ""}，之后的段落全部替换为原剧情：</p>
      <ul>
        <li>移除后续 ${p.removed.length} 段${p.lost ? `，其中 <b>${p.lost}</b> 段是改写或自定义内容` : ""}</li>
        <li>接上原剧情 ${p.restSegs.length} 段${p.restSegs[0] ? `（从「${esc(p.restSegs[0].title)}」开始）` : ""}</li>
      </ul>
      ${branchOptHtml(p.lost > 0, nextBranchName("回归原剧情"))}
    `, "回归原剧情", () => { const opt = readBranchOpt($("#modalBody")); revertFrom(nodeId, opt); toast("已回归原剧情线"); });
    wireBranchOpt($("#modalBody"));
  }

  function openRevertDialog(nodeId) {
    const n = findNode(branch(), nodeId);
    confirmBox("回归原剧情（此段）", `<p>把「${esc(view(n).title)}」恢复为原剧情梗概。当前的改写内容会保存在“版本历史”里，可随时恢复。</p>${branchOptHtml(false, nextBranchName("回归原剧情"))}`,
      "恢复原版", () => { revertNode(nodeId, readBranchOpt($("#modalBody"))); toast("已恢复为原剧情"); });
    wireBranchOpt($("#modalBody"));
  }

  function openForkDialog(nodeId) {
    const v = nodeId ? view(findNode(branch(), nodeId)) : null;
    modal("新建分支", `
      <p class="hint">新分支会完整复制当前分支「${esc(branch().name)}」（包括演绎记录），之后两边的修改互不影响，可在顶部随时切换。</p>
      <label class="field"><span>分支名称</span><input type="text" id="fbName" value="${esc(v ? `如果「${v.title}」不一样…` : nextBranchName("新分支"))}"></label>
      <label class="field"><span>备注（可选）</span><input type="text" id="fbNote" placeholder="这条线想写什么？"></label>
    `, [{ text: "取消", cls: "ghost" }, { text: "创建并切换", onClick: () => {
      const nb = forkBranch(state.activeBranchId, $("#fbName").value.trim() || "新分支", $("#fbNote").value.trim());
      state.activeBranchId = nb.id; if (nodeId) state.selected[nb.id] = nodeId; commit(); toast(`已切换到「${nb.name}」`);
    } }]);
  }

  /* ---------- 分支树 ---------- */
  function openTreeDialog() {
    const render = () => {
      const walk = (pid) => {
        const kids = Object.values(state.branches).filter((b) => (b.parentId || null) === pid).sort((a, b) => a.createdAt - b.createdAt);
        if (!kids.length) return "";
        return `<ul class="${pid ? "" : "tree"}">${kids.map((b) => {
          const st = branchStats(b);
          const last = (b.log || []).slice(-3).reverse();
          return `<li><div class="tree-node ${b.id === state.activeBranchId ? "cur" : ""}">
            <span class="nm">${esc(b.name)}</span>
            <span class="info">${st.total} 段 · 改写 ${st.mod} · 自定义 ${st.cus}${st.removed ? ` · 缺省原段 ${st.removed}` : ""} · 创建于 ${fmtTime(b.createdAt)}${b.note ? `<br>${esc(b.note)}` : ""}${last.length ? `<br>最近：${last.map((l) => esc(l.action + " " + l.detail)).join("；")}` : ""}</span>
            ${b.id === state.activeBranchId ? '<span class="status-pill">当前</span>' : `<button class="btn small" data-tree="switch" data-id="${esc(b.id)}">切换</button>`}
            <button class="btn ghost small" data-tree="fork" data-id="${esc(b.id)}">分叉</button>
            <button class="btn ghost small" data-tree="rename" data-id="${esc(b.id)}">重命名</button>
            <button class="btn ghost small" data-tree="reset" data-id="${esc(b.id)}">整条回归原剧情</button>
            ${b.id !== "main" ? `<button class="btn ghost small danger" data-tree="del" data-id="${esc(b.id)}">删除</button>` : ""}
          </div>${walk(b.id)}</li>`;
        }).join("")}</ul>`;
      };
      $("#modalBody").innerHTML = `<p class="hint">每条分支都是一份完整的剧情版本。改写、插入、回归原剧情时都可以选择“在新分支中保存”，多个平行版本就会在这里并存。</p>${walk(null)}`;
    };
    modal("分支树", "", [{ text: "关闭", cls: "ghost" }]);
    render();
    $("#modalBody").onclick = (e) => {
      const bt = e.target.closest("[data-tree]"); if (!bt) return;
      const id = bt.dataset.id; const b = state.branches[id];
      const act = bt.dataset.tree;
      if (act === "switch") { state.activeBranchId = id; ui.chatOpen = null; commit(); render(); }
      else if (act === "fork") { const nb = forkBranch(id, b.name + " · 分支"); commit(); render(); toast(`已创建「${nb.name}」`); }
      else if (act === "rename") { const nm = prompt("新的分支名称", b.name); if (nm && nm.trim()) { b.name = nm.trim(); commit(); render(); } }
      else if (act === "reset") {
        if (!confirm(`把分支「${b.name}」整条恢复为原剧情？改写与自定义场景将被移除（建议先分叉备份）。`)) return;
        const reuse = new Map(b.nodes.filter((n) => n.canonId).map((n) => [n.canonId, n]));
        b.nodes = CANON.map((s) => canonNode(s, reuse.get(s.id)));
        logOp(b, "整条回归原剧情", ""); commit(); render();
      }
      else if (act === "del") { if (confirm(`删除分支「${b.name}」及其演绎记录？子分支会挂到上一级。`)) { deleteBranch(id); render(); } }
    };
  }

  /* ---------- 导入导出 ---------- */
  function openDataDialog() {
    const size = new Blob([localStorage.getItem(STORE_KEY) || ""]).size;
    modal("导入 / 导出", `
      <p>所有分支、改写、自定义场景和演绎记录都保存在本浏览器的 localStorage 中（约 ${(size / 1024).toFixed(1)} KB）。换设备或清理浏览器前请先导出备份。</p>
      <p class="hint">导出文件<b>不包含</b> API 密钥等设置。</p>
      ${usageHtml(0)}
      <div class="actions">
        <button class="btn" id="dExport">导出全部为 JSON 文件</button>
        <button class="btn ghost" id="dImport">从 JSON 文件导入…</button>
      </div>
      <div class="radio-row">
        <label><input type="radio" name="dMode" value="merge" checked> 合并（导入的分支作为新分支加入）</label>
        <label><input type="radio" name="dMode" value="replace"> 替换（覆盖当前全部数据）</label>
      </div>
      <hr style="border:0;border-top:1px solid var(--line);margin:16px 0">
      <button class="btn ghost danger small" id="dReset">清空所有本地数据，恢复初始状态</button>
    `, [{ text: "关闭", cls: "ghost" }], (root) => {
      $("#dExport", root).onclick = exportData;
      $("#dImport", root).onclick = () => {
        const fi = $("#fileImport"); fi.value = "";
        fi.onchange = async () => { const f = fi.files[0]; if (!f) return; try { importData(JSON.parse(await f.text()), $('input[name="dMode"]:checked', root).value); closeModal(); } catch (e) { toast("导入失败：" + e.message, true); } };
        fi.click();
      };
      $("#dReset", root).onclick = () => { if (confirm("确定清空所有分支、改写和演绎记录吗？此操作无法撤销（建议先导出）。")) { state = freshState(); ui.chatOpen = null; commit(); closeModal(); toast("已恢复初始状态"); } };
    });
  }
  function exportData() {
    const payload = { app: "hina-story", schema: 1, exportedAt: new Date().toISOString(), state: { branches: state.branches, activeBranchId: state.activeBranchId, selected: state.selected, chats: state.chats } };
    const blob = new Blob([JSON.stringify(payload, null, 2)], { type: "application/json" });
    const a = document.createElement("a");
    const d = new Date(); const p = (n) => String(n).padStart(2, "0");
    a.href = URL.createObjectURL(blob); a.download = `hina-story-${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}-${p(d.getHours())}${p(d.getMinutes())}.json`;
    document.body.appendChild(a); a.click(); setTimeout(() => { URL.revokeObjectURL(a.href); a.remove(); }, 500);
    toast("已导出");
  }
  function importData(obj, mode) {
    const s = obj && obj.app === "hina-story" ? obj.state : obj;
    if (!s || typeof s.branches !== "object" || !s.branches) throw new Error("文件格式不正确（缺少 branches）");
    Object.values(s.branches).forEach((b) => { if (!b || !b.id || !Array.isArray(b.nodes)) throw new Error("分支数据不完整"); });
    if (mode === "replace") {
      state = { schema: 1, branches: s.branches, activeBranchId: s.activeBranchId, selected: s.selected || {}, chats: s.chats || {} };
      if (!state.branches.main) state.branches.main = makeMainBranch();
      if (!state.branches[state.activeBranchId]) state.activeBranchId = "main";
      ui.chatOpen = null; commit(); toast("已替换为导入的数据"); return;
    }
    // 合并：所有导入分支都换新 ID，挂在原父分支（或主分支）之下
    const remap = {};
    Object.keys(s.branches).forEach((id) => { remap[id] = uid("b"); });
    const stamp = new Date().toLocaleDateString("zh-CN");
    Object.values(s.branches).forEach((b) => {
      const nb = clone(b); nb.id = remap[b.id];
      nb.parentId = b.parentId && remap[b.parentId] ? remap[b.parentId] : "main";
      nb.name = (b.name || "分支") + `（导入 ${stamp}）`;
      state.branches[nb.id] = nb;
    });
    Object.keys(s.chats || {}).forEach((k) => { const [bid, nid] = k.split("|"); if (remap[bid]) state.chats[remap[bid] + "|" + nid] = s.chats[k]; });
    commit(); toast(`已合并导入 ${Object.keys(remap).length} 条分支`);
  }

  /* ---------- 设置 ---------- */
  let localStatus = null; // {configured, model, host} | {error}
  async function checkLocal() {
    try {
      const r = await fetch("api/status", { cache: "no-store" });
      if (!r.ok) throw new Error("HTTP " + r.status);
      localStatus = await r.json();
    } catch (e) { localStatus = { configured: false, unreachable: true, reason: "未检测到本地代理（请用 server.py 启动本页面）" }; }
    return localStatus;
  }
  function connLabel() {
    if (settings.mode === "custom") return `自定义接口 · ${settings.model || "未设置模型"}`;
    if (!localStatus) return "本地配置 · 检测中…";
    return localStatus.configured ? `本地配置 · ${localStatus.model || "默认模型"}` : `本地配置不可用：${localStatus.reason || ""}`;
  }
  function openSettingsDialog() {
    const s = settings;
    modal("AI 设置", `
      <div class="radio-row">
        <label><input type="radio" name="sMode" value="local" ${s.mode === "local" ? "checked" : ""}> 使用本地配置（推荐）</label>
        <label><input type="radio" name="sMode" value="custom" ${s.mode === "custom" ? "checked" : ""}> 自定义 OpenAI 兼容接口</label>
      </div>
      <div id="sLocal" class="card">
        <h4>本地配置</h4>
        <p style="margin:0">由本机 <code>server.py</code> 读取服务器上的 <code>~/.config/hina-story/ai.json</code> 并代为请求，密钥不会进入浏览器。</p>
        <p style="margin:6px 0 0">状态：<span id="sLocalStatus" class="status-pill">检测中…</span></p>
      </div>
      <div id="sCustom" class="card">
        <h4>自定义接口（仅保存在本浏览器 localStorage）</h4>
        <label class="field"><span>API Base URL</span><input type="url" id="sBase" value="${esc(s.baseUrl)}" placeholder="https://api.openai.com/v1"></label>
        <div class="actions" style="margin:-4px 0 10px">
          <button class="btn ghost small" data-preset="https://api.openai.com/v1">OpenAI</button>
          <button class="btn ghost small" data-preset="https://api.deepseek.com/v1">DeepSeek</button>
          <button class="btn ghost small" data-preset="https://api.x.ai/v1">xAI</button>
          <button class="btn ghost small" data-preset="https://openrouter.ai/api/v1">OpenRouter</button>
        </div>
        <label class="field"><span>API Key</span><input type="password" id="sKey" value="${esc(s.apiKey)}" placeholder="sk-..." autocomplete="off"></label>
        <label class="field"><span>模型名称</span><input type="text" id="sModel" value="${esc(s.model)}" placeholder="例如 gpt-4o-mini / deepseek-chat"></label>
        <p class="hint">浏览器直连第三方接口时，对方必须允许跨域（CORS）；若报“网络错误”，请改用本地配置模式。</p>
      </div>
      <div class="row">
        <label class="field"><span>温度（0–2）</span><input type="number" id="sTemp" min="0" max="2" step="0.05" value="${s.temperature}"></label>
        <label class="field"><span>单次最大输出 tokens</span><input type="number" id="sMax" min="64" max="8192" step="32" value="${s.maxTokens}"></label>
        <label class="field"><span>附带前文段数</span><input type="number" id="sCtx" min="0" max="60" step="1" value="${s.contextCount}"></label>
      </div>
      <label class="field"><span>默认扮演身份</span><input type="text" id="sRole" value="${esc(s.userRole)}" placeholder="老师"></label>
      <label class="check"><input type="checkbox" id="sStream" ${s.stream ? "checked" : ""}> 流式输出（逐字显示）</label>
      <p id="sTestOut" class="hint"></p>
    `, [
      { text: "测试连接", cls: "ghost", onClick: async () => { readSettingsForm(); await testConnection(); return false; } },
      { text: "取消", cls: "ghost" },
      { text: "保存", onClick: () => { readSettingsForm(); saveSettings(); renderDetail(); toast("设置已保存"); } },
    ], (root) => {
      const sync = () => { const m = $('input[name="sMode"]:checked', root).value; $("#sLocal", root).hidden = m !== "local"; $("#sCustom", root).hidden = m !== "custom"; };
      $$('input[name="sMode"]', root).forEach((r) => (r.onchange = sync)); sync();
      $$("[data-preset]", root).forEach((b) => (b.onclick = () => { $("#sBase", root).value = b.dataset.preset; }));
      checkLocal().then((st) => { const el = $("#sLocalStatus", root); if (!el) return; el.textContent = st.configured ? `可用 · 模型 ${st.model || "（默认）"}${st.host ? " · " + st.host : ""}` : (st.reason || "不可用"); el.className = "status-pill " + (st.configured ? "good" : "bad"); });
    });
  }
  function readSettingsForm() {
    const r = $("#modalBody");
    settings.mode = $('input[name="sMode"]:checked', r).value;
    settings.baseUrl = $("#sBase", r).value.trim() || DEFAULT_SETTINGS.baseUrl;
    settings.apiKey = $("#sKey", r).value.trim();
    settings.model = $("#sModel", r).value.trim();
    settings.temperature = Math.min(2, Math.max(0, parseFloat($("#sTemp", r).value) || 0.85));
    settings.maxTokens = Math.max(64, parseInt($("#sMax", r).value, 10) || 800);
    settings.contextCount = Math.max(0, parseInt($("#sCtx", r).value, 10) || 0);
    settings.userRole = $("#sRole", r).value.trim() || "老师";
    settings.stream = $("#sStream", r).checked;
  }
  async function testConnection() {
    const out = $("#sTestOut"); out.style.color = ""; out.textContent = "正在测试…";
    try {
      const txt = await callAI([{ role: "user", content: "请只回复两个字：收到" }], { stream: false, maxTokens: 20 });
      out.style.color = "var(--ok)"; out.textContent = "连接成功，模型回复：" + txt.slice(0, 60);
    } catch (e) { out.style.color = "var(--danger)"; out.textContent = "连接失败：" + e.message; }
  }

  /* ============================== AI 请求 ============================== */
  async function callAI(messages, opts) {
    opts = opts || {};
    const stream = opts.stream != null ? opts.stream : settings.stream;
    const body = { messages, stream, temperature: settings.temperature };
    const mt = opts.maxTokens || settings.maxTokens; if (mt) body.max_tokens = mt;
    let url; const headers = { "Content-Type": "application/json" };
    if (settings.mode === "custom") {
      if (!settings.baseUrl || !settings.apiKey || !settings.model) throw new Error("自定义接口未填写完整（需要 Base URL、API Key 和模型名称），请打开“设置”。");
      url = settings.baseUrl.replace(/\/+$/, "") + "/chat/completions";
      headers.Authorization = "Bearer " + settings.apiKey;
      body.model = settings.model;
    } else {
      if (location.protocol === "file:") throw new Error("当前以 file:// 方式打开，无法使用本地配置。请运行 server.py 后访问 http://127.0.0.1:8765/ ，或在设置中改用自定义接口。");
      url = "api/chat";
    }
    let res;
    try { res = await fetch(url, { method: "POST", headers, body: JSON.stringify(body), signal: opts.signal }); }
    catch (e) {
      if (e.name === "AbortError") throw e;
      throw new Error(settings.mode === "custom" ? `网络错误：无法连接 ${url}。可能是地址错误、网络不通，或该接口不允许浏览器跨域（CORS）访问。` : "网络错误：无法连接本地代理，请确认 server.py 正在运行。");
    }
    if (!res.ok) {
      let raw = ""; try { raw = await res.text(); } catch (e) { /* ignore */ }
      let msg = raw;
      try { const j = JSON.parse(raw); msg = (j.error && (j.error.message || j.error)) || j.message || j.detail || raw; } catch (e) { /* not json */ }
      if (typeof msg !== "string") msg = JSON.stringify(msg);
      const hint = { 401: "（密钥无效或未授权）", 403: "（无权限访问该模型/接口）", 404: settings.mode === "local" ? "（本地代理不存在：请用 server.py 启动，而不是普通静态服务器）" : "（地址或模型名称可能有误）", 429: "（请求过于频繁或额度不足）", 500: "", 502: "（上游服务不可用）" }[res.status] || "";
      throw new Error(`HTTP ${res.status}${hint}：${String(msg || res.statusText).slice(0, 600)}`);
    }
    const ct = res.headers.get("content-type") || "";
    if (stream && res.body && !ct.includes("application/json")) {
      const reader = res.body.getReader(); const dec = new TextDecoder();
      let buf = "", full = "", done = false;
      while (!done) {
        const r = await reader.read();
        if (r.done) break;
        buf += dec.decode(r.value, { stream: true });
        const lines = buf.split(/\r?\n/); buf = lines.pop();
        for (const line of lines) {
          const l = line.trim();
          if (!l.startsWith("data:")) continue;
          const data = l.slice(5).trim();
          if (data === "[DONE]") { done = true; break; }
          let j; try { j = JSON.parse(data); } catch (e) { continue; }
          if (j.error) throw new Error("模型返回错误：" + (j.error.message || JSON.stringify(j.error)));
          const ch = j.choices && j.choices[0];
          const delta = ch ? ((ch.delta && ch.delta.content) || (ch.message && ch.message.content) || "") : "";
          if (delta) { full += delta; if (opts.onDelta) opts.onDelta(delta, full); }
        }
      }
      try { reader.cancel(); } catch (e) { /* ignore */ }
      if (!full) throw new Error("模型没有返回任何文本（可能是推理模型只输出了思考过程，或 max_tokens 太小）。");
      return full;
    }
    let j; try { j = await res.json(); } catch (e) { throw new Error("无法解析接口返回的数据"); }
    if (j.error) throw new Error("模型返回错误：" + (j.error.message || JSON.stringify(j.error)));
    const content = (j.choices && j.choices[0] && j.choices[0].message && j.choices[0].message.content) || "";
    if (!content) throw new Error("模型没有返回任何文本。");
    if (opts.onDelta) opts.onDelta(content, content);
    return content;
  }

  /* ============================== 角色扮演 ============================== */
  const chatKey = (nodeId) => state.activeBranchId + "|" + nodeId;
  function getChat(nodeId) {
    const k = chatKey(nodeId);
    if (!state.chats[k]) state.chats[k] = { role: settings.userRole || "老师", messages: [] };
    return state.chats[k];
  }

  function buildSystemPrompt(nodeId, userRole) {
    const b = branch(); const i = nodeIndex(b, nodeId); const v = view(b.nodes[i]);
    const before = b.nodes.slice(0, i).map(view);
    const N = settings.contextCount;
    const recent = N > 0 ? before.slice(-N) : [];
    const older = before.slice(0, before.length - recent.length);
    const playsHina = /日奈|ヒナ|hina/i.test(userRole);
    const lines = [];
    lines.push("你是一位擅长中文同人互动小说的角色扮演搭档。以下是基于手游《蔚蓝档案》（Blue Archive）世界观的二次创作角色扮演，舞台为学园都市“基沃托斯”。");
    lines.push("");
    lines.push("【主角人物档案：空崎日奈】");
    lines.push(DATA.hinaProfile || "");
    lines.push("");
    lines.push(`【分工】用户扮演：${userRole}。` + (playsHina
      ? "你负责扮演旁白以及除用户以外的所有角色（包括老师，如有需要）。"
      : "你主要扮演空崎日奈，并在需要时兼任旁白与其他登场角色。"));
    if (older.length) { lines.push(""); lines.push("【更早的剧情（仅标题）】" + older.map((x) => x.title).join(" → ")); }
    if (recent.length) {
      lines.push(""); lines.push("【当前分支中此前的剧情梗概】");
      recent.forEach((x, k) => lines.push(`${older.length + k + 1}. 「${x.title}」${x.text.replace(/\s+/g, " ")}`));
    }
    lines.push("");
    lines.push(`【当前场景】第 ${i + 1} 段「${v.title}」（${b.nodes[i].type === "canon" ? "原剧情" : b.nodes[i].type === "modified" ? "用户改写版，以此为准" : "用户自定义场景，以此为准"}）`);
    lines.push(`出场角色：${v.characters.join("、") || "未指定"}`);
    lines.push(`场景梗概：${v.text}`);
    const nd = b.nodes[i];
    if (nd.refText && nd.refUse !== false) {
      const rt = nd.refText.length > REF_LIMIT ? nd.refText.slice(0, REF_LIMIT) + "\n……（以下省略）" : nd.refText;
      lines.push("");
      lines.push("【用户为本场景提供的参考文本】（用于理解情节、人物关系与语气；请据此演绎，但用你自己的话写，不要大段照抄或逐句复述）");
      lines.push("<<<");
      lines.push(rt);
      lines.push(">>>");
    }
    lines.push("");
    lines.push("【演绎规则】");
    lines.push("1. 全程使用简体中文，沉浸式演绎，不要跳出角色解释自己是 AI，也不要复述这些规则。");
    lines.push("2. 角色台词用「」包裹并在前面标注说话人，例如：日奈：「……」；动作、神态与环境描写放在（）中，或以“旁白：”开头单独成段。");
    lines.push("3. 绝不替用户扮演的角色说话、行动或做决定；每次回复在适合用户接话的地方停下。");
    lines.push("4. 让日奈的言行符合人物档案：认真克制、嘴上嫌麻烦但极其负责、疲惫却不轻易示弱，在老师面前偶尔流露柔软与别扭。");
    lines.push("5. 以场景梗概为起点自然推进，可以即兴发挥细节，但不要与已知前情矛盾；用户若想偏离原剧情，顺着用户的走向发展。");
    lines.push("6. 这是原创演绎：不要背诵或引用游戏原文台词，用你自己的话来写。");
    lines.push("7. 每次回复控制在 120–300 字左右，除非用户要求更长。内容保持全年龄向。");
    return lines.join("\n");
  }

  function formatMsg(text) {
    let h = esc(text);
    h = h.replace(/(^|\n)([^\n：:「」（）()*&;]{1,10})([：:])(?=\s*\S)/g, (m, a, name, colon) => `${a}<b>${name}</b>${colon}`);
    h = h.replace(/(（[^（）\n]{1,200}）|\([^()\n]{1,200}\)|\*[^*\n]{1,200}\*)/g, (m) => `<span class="act">${m.replace(/^\*|\*$/g, "")}</span>`);
    return h;
  }

  function transcriptText(msgs, role) {
    return msgs.filter((m) => !m.hidden && !m.error).map((m) => (m.role === "user" ? `【${role || "老师"}】` : "【AI】") + m.content.trim()).join("\n\n");
  }

  let streaming = null; // {controller, key}

  function renderChat() {
    const mount = $("#chatMount"); if (!mount) return;
    const b = branch(); const nodeId = state.selected[b.id];
    const chat = getChat(nodeId);
    const busy = streaming && streaming.key === chatKey(nodeId);
    mount.innerHTML = `
      <div class="chat">
        <div class="chat-head">
          <div><h3>✦ AI 演绎 · ${esc(view(findNode(b, nodeId)).title)}</h3><div class="conn" id="connLabel">${esc(connLabel())}</div></div>
          <div class="chat-opts">我扮演 <input type="text" id="cRole" value="${esc(chat.role)}" title="你扮演的角色，例如 老师 / 天雨亚子 / 自创角色"><button class="btn ghost small" data-act="settings">设置</button><button class="btn ghost small" data-act="close-chat">收起</button></div>
        </div>
        <div class="msgs" id="msgs">
          ${chat.messages.length ? chat.messages.map((m, i) => msgHtml(m, i, chat.role)).join("") : `<div class="chat-empty">这一段还没有演绎记录。<br>直接输入你的第一句话（例如：<i>（推开风纪委员会办公室的门）日奈，还在加班吗？</i>），或者让 AI 先开场。</div>`}
        </div>
        <div class="chat-input">
          <textarea id="cInput" rows="2" placeholder="以「${esc(chat.role)}」的身份说点什么…（Enter 发送，Shift+Enter 换行；动作可写在（）里）" ${busy ? "disabled" : ""}></textarea>
          ${busy ? '<button class="btn danger" data-act="stop">停止</button>' : '<button class="btn" data-act="send">发送</button>'}
        </div>
        <div class="chat-bar">
          <button class="btn ghost small" data-act="opening" ${busy ? "disabled" : ""}>让 AI 开场</button>
          <button class="btn ghost small" data-act="regen" ${busy || !chat.messages.some((m) => m.role === "assistant") ? "disabled" : ""}>重新生成</button>
          <button class="btn ghost small" data-act="prompt">查看系统提示</button>
          <button class="btn teal small" data-act="save-scene" ${busy || !chat.messages.some((m) => !m.hidden && !m.error) ? "disabled" : ""}>把这段演绎存为新剧情</button>
          <button class="btn ghost small danger" data-act="clear-chat" ${busy || !chat.messages.length ? "disabled" : ""}>清空记录</button>
        </div>
      </div>`;
    const box = $("#msgs"); box.scrollTop = box.scrollHeight;
    const ta = $("#cInput");
    ta.addEventListener("keydown", (e) => { if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); sendUser(); } });
    ta.addEventListener("input", () => { ta.style.height = "auto"; ta.style.height = Math.min(180, ta.scrollHeight) + "px"; });
    $("#cRole").addEventListener("change", (e) => { chat.role = e.target.value.trim() || "老师"; saveState(); renderChat(); });
    if (settings.mode === "local" && !localStatus) checkLocal().then(() => { const el = $("#connLabel"); if (el) el.textContent = connLabel(); });
  }
  function msgHtml(m, i, role) {
    if (m.hidden) return `<div class="msg hidden-prompt">（已请求 AI 开场）</div>`;
    if (m.error) return `<div class="msg error" data-i="${i}"><b>出错了：</b>${esc(m.content)}<div class="tools" style="display:flex;position:static;margin-top:6px"><button data-msg="del" data-i="${i}">移除</button></div></div>`;
    const who = m.role === "user" ? role : "AI · 日奈 / 旁白";
    return `<div class="msg ${m.role}" data-i="${i}"><span class="who">${esc(who)}</span><span class="body">${m.role === "assistant" ? formatMsg(m.content) : esc(m.content)}</span>
      <span class="tools"><button data-msg="copy" data-i="${i}">复制</button><button data-msg="edit" data-i="${i}">编辑</button><button data-msg="del" data-i="${i}">删除</button></span></div>`;
  }

  function apiMessages(nodeId, chat) {
    const sys = buildSystemPrompt(nodeId, chat.role);
    const msgs = [{ role: "system", content: sys }];
    chat.messages.filter((m) => !m.error).forEach((m) => msgs.push({ role: m.role, content: m.content }));
    return msgs;
  }

  async function runCompletion(nodeId) {
    const chat = getChat(nodeId); const key = chatKey(nodeId);
    const controller = new AbortController();
    streaming = { controller, key };
    const msg = { role: "assistant", content: "", ts: Date.now() };
    const payload = apiMessages(nodeId, chat);
    chat.messages.push(msg);
    renderChat();
    const box = $("#msgs"); const el = box && box.lastElementChild; const body = el && $(".body", el);
    if (body) body.classList.add("typing");
    try {
      await callAI(payload, { signal: controller.signal, onDelta: (d, full) => {
        msg.content = full;
        if (ui.chatOpen === key) { const b2 = $("#msgs .msg:last-child .body"); if (b2) { b2.innerHTML = formatMsg(full); const bx = $("#msgs"); bx.scrollTop = bx.scrollHeight; } }
      } });
    } catch (e) {
      if (e.name === "AbortError") { if (!msg.content) chat.messages.splice(chat.messages.indexOf(msg), 1); else msg.content += "……"; }
      else { if (!msg.content) chat.messages.splice(chat.messages.indexOf(msg), 1); chat.messages.push({ role: "assistant", error: true, content: e.message, ts: Date.now() }); }
    } finally {
      streaming = null; saveState();
      if (ui.chatOpen === key) renderChat();
      renderTimeline();
    }
  }

  function sendUser() {
    const ta = $("#cInput"); if (!ta) return;
    const text = ta.value.trim(); if (!text || streaming) return;
    const nodeId = state.selected[state.activeBranchId];
    const chat = getChat(nodeId);
    chat.messages = chat.messages.filter((m) => !m.error);
    chat.messages.push({ role: "user", content: text, ts: Date.now() });
    ta.value = "";
    runCompletion(nodeId);
  }
  function startOpening() {
    if (streaming) return;
    const nodeId = state.selected[state.activeBranchId];
    const chat = getChat(nodeId);
    chat.messages = chat.messages.filter((m) => !m.error);
    chat.messages.push({ role: "user", hidden: true, content: `（请从当前场景开始：先用一小段旁白交代时间、地点和气氛，然后让日奈先开口，并在适合「${chat.role}」接话的地方停下。）`, ts: Date.now() });
    runCompletion(nodeId);
  }
  function regenerate() {
    if (streaming) return;
    const nodeId = state.selected[state.activeBranchId];
    const chat = getChat(nodeId);
    while (chat.messages.length && chat.messages[chat.messages.length - 1].role === "assistant") chat.messages.pop();
    if (!chat.messages.length) { toast("没有可以重新生成的内容"); renderChat(); return; }
    runCompletion(nodeId);
  }

  function openSaveSceneDialog(nodeId) {
    const chat = getChat(nodeId);
    const v = view(findNode(branch(), nodeId));
    const transcript = transcriptText(chat.messages, chat.role);
    modal("把这段演绎存为新剧情", `
      <p class="hint">将在「${esc(v.title)}」之后插入一个自定义场景。可以直接保存演绎全文，也可以让 AI 先概括成几句话的梗概（推荐，便于后续段落作为前情使用）。完整对话会作为附件保留在新场景中。</p>
      <label class="field"><span>标题</span><input type="text" id="sTitle" value="${esc(v.title)} · 演绎"></label>
      <label class="field"><span>内容</span><textarea id="sText" rows="10">${esc(transcript)}</textarea></label>
      <div class="actions" style="margin-top:-4px"><button class="btn ghost small" id="sSum">✦ 让 AI 概括为梗概</button><span id="sSumState" class="hint"></span></div>
      <div class="row">
        <label class="field"><span>出场角色</span><input type="text" id="sChars" value="${esc(Array.from(new Set(["空崎日奈", chat.role].concat(v.characters))).join("、"))}"></label>
        <label class="field"><span>插入位置</span><select id="sPos"><option value="after">此段之后</option><option value="before">此段之前</option></select></label>
      </div>
      ${branchOptHtml(onMain(), nextBranchName("演绎线"))}
    `, [
      { text: "取消", cls: "ghost" },
      { text: "保存为新剧情", cls: "teal", onClick: () => {
        const r = $("#modalBody");
        const data = { title: $("#sTitle", r).value.trim(), text: $("#sText", r).value.trim(), characters: splitChars($("#sChars", r).value), category: v.category,
          transcript: chat.messages.filter((m) => !m.hidden && !m.error).map((m) => ({ role: m.role, content: m.content })) };
        if (!data.title || !data.text) { toast("标题和内容不能为空", true); return false; }
        const opt = readBranchOpt(r);
        insertScene(nodeId, $("#sPos", r).value, data, opt);
        toast("已存为新剧情");
      } },
    ], (root) => {
      wireBranchOpt(root);
      $("#sSum", root).onclick = async () => {
        const st = $("#sSumState", root); st.textContent = "正在概括…"; $("#sSum", root).disabled = true;
        try {
          const out = await callAI([
            { role: "system", content: "你是剧情编辑。请把用户提供的角色扮演记录概括为一段 3–6 句的中文剧情梗概，第三人称、过去时，保留关键事件与情感变化，不要逐句复述台词。只输出梗概本身。" },
            { role: "user", content: `场景背景：${v.text}\n\n演绎记录（用户扮演：${chat.role}）：\n${transcript.slice(0, 12000)}` },
          ], { stream: false, maxTokens: 600 });
          $("#sText", root).value = out.trim(); st.textContent = "已生成，可再修改";
        } catch (e) { st.textContent = "概括失败：" + e.message; st.style.color = "var(--danger)"; }
        finally { const b = $("#sSum", root); if (b) b.disabled = false; }
      };
    });
  }

  /* ============================== 导入 md 文件 ============================== */
  // 仅作为外部链接在新标签页打开，页面本身不会请求该地址
  const GH_HINA_URL = "https://github.com/HePudding/ba-storybook/tree/main/ba-stories/%E7%B5%86%E3%82%B9%E3%83%88%E3%83%BC%E3%83%AA%E3%83%BC/%E3%83%92%E3%83%8A";
  const ghLinkHtml = (small) => `<a class="btn ghost ${small ? "small" : ""} gh-link" href="${GH_HINA_URL}" target="_blank" rel="noopener noreferrer">去 GitHub 下载 ↗</a><span class="hint gh-hint">下载后回到这里选择文件导入</span>`;
  // 只处理用户在自己浏览器里选择的文件（FileReader 本地读取），不会上传到任何地方。
  function openMdPicker() {
    modal("导入 md / txt 文件", `
      <p>选择你<b>自己下载</b>的剧情文本文件（.md / .txt，可多选），例如某个仓库里日奈的羁绊剧情文件夹。文件只在本浏览器中读取，内容会存入对应段落的“参考文本”，并在 AI 演绎该段时作为上下文。</p>
      <p class="hint">自动匹配规则：按文件名中的标题关键词（日文/中文标题）和编号（例如 <code>02_…</code>、<code>05_…</code>）匹配日奈 / 日奈（泳装）/ 日奈（礼服）的羁绊剧情；路径或文件名中含“水着/泳装”“ドレス/礼服”会用于区分版本。下一步可以逐个修正。</p>
      <div class="actions" style="align-items:center">${ghLinkHtml(false)}</div>
      <div class="actions">
        <button class="btn" id="mdPickFiles">选择文件（可多选）…</button>
        <button class="btn ghost" id="mdPickDir">选择整个文件夹…</button>
      </div>
      ${usageHtml(0)}
    `, [{ text: "取消", cls: "ghost" }], (root) => {
      const pick = (inputId) => {
        const fi = $(inputId); fi.value = "";
        fi.onchange = async () => { const files = Array.from(fi.files || []).filter((f) => /\.(md|markdown|txt)$/i.test(f.name)); if (!files.length) { toast("没有找到 .md / .txt 文件", true); return; } await prepareMdImport(files); };
        fi.click();
      };
      $("#mdPickFiles", root).onclick = () => pick("#fileMd");
      $("#mdPickDir", root).onclick = () => pick("#fileMdDir");
    });
  }

  function readFileText(file) {
    return new Promise((resolve, reject) => {
      const fr = new FileReader();
      fr.onload = () => resolve(String(fr.result || "").replace(/^\uFEFF/, ""));
      fr.onerror = () => reject(fr.error || new Error("读取失败"));
      fr.readAsText(file, "utf-8");
    });
  }

  /** 去掉常见的 Markdown 标记，保留正文与换行 */
  function stripMarkdown(t) {
    return String(t)
      .replace(/\r\n?/g, "\n")
      .replace(/^---\n[\s\S]*?\n---\n/, "")              // front matter
      .replace(/<!--[\s\S]*?-->/g, "")                     // 注释
      .replace(/```[^\n]*\n([\s\S]*?)```/g, "$1")          // 代码块围栏
      .replace(/!\[[^\]]*\]\([^)]*\)/g, "")                 // 图片
      .replace(/\[([^\]]+)\]\([^)]*\)/g, "$1")               // 链接 → 文字
      .replace(/<\/?[a-zA-Z][^>]*>/g, "")                   // HTML 标签
      .replace(/^[ \t]{0,3}#{1,6}[ \t]*/gm, "")                   // 标题 #
      .replace(/^[ \t]{0,3}>[ \t]?/gm, "")                        // 引用 >
      .replace(/^[ \t]*([-*_])([ \t]*\1){2,}[ \t]*$/gm, "")            // 分隔线
      .replace(/^[ \t]*\|?[ \t]*:?-{3,}:?[ \t]*(\|[ \t]*:?-{3,}:?[ \t]*)*\|?[ \t]*$/gm, "") // 表格分隔行
      .replace(/(\*\*|__)(.+?)\1/g, "$2")                    // 粗体
      .replace(/(^|[^*\w])\*(?!\s)([^*\n]+?)\*(?!\w)/g, "$1$2")  // 斜体 *x*
      .replace(/`([^`\n]+)`/g, "$1")
      .replace(/[ \t]+$/gm, "")
      .replace(/\n{3,}/g, "\n\n")
      .trim();
  }

  const normName = (s) => String(s || "").normalize("NFKC").toLowerCase().replace(/\.(md|markdown|txt)$/i, "").replace(/[\s_\-—–·・.,，。、:：;；!！?？'"“”‘’「」『』()（）\[\]【】]+/g, "");
  function detectVariant(path) {
    const p = String(path).normalize("NFKC");
    if (/ドレス|礼服|禮服|dress/i.test(p)) return "dress";
    if (/水着|泳装|泳裝|swim/i.test(p)) return "swimsuit";
    const base = p.split("/").pop();
    if (/^\d*[_\-\s.]*(委員長と|与委员长|與委員長)/.test(base)) return "swimsuit";
    return null;
  }
  /** 返回 { canonId, score, reason } */
  function matchFile(name, path) {
    const base = String(name).normalize("NFKC");
    const nn = normName(base);
    const numM = base.match(/^\s*(\d{1,3})(?=[_\-\s.、])/);
    const no = numM ? parseInt(numM[1], 10) : null;
    const variant = detectVariant(path || name);
    let best = { canonId: "", score: 0, reason: "未匹配" };
    const vName = { normal: "日奈", swimsuit: "泳装", dress: "礼服" };
    CANON.forEach((seg) => {
      const fm = seg.fileMatch; let score = 0, reason = "";
      if (fm) {
        for (const k of fm.keys || []) {
          const nk = normName(k);
          if (nk && nn.includes(nk)) { const sc = 100 + nk.length; if (sc > score) { score = sc; reason = `标题关键词「${k}」`; } }
        }
        if (!score && no != null && no === fm.no && (variant || "normal") === fm.variant) { score = 50; reason = `编号 ${no} + 版本（${vName[fm.variant]}）`; }
        if (score && variant && variant !== fm.variant) score -= 60; // 版本冲突降权
      }
      if (!score) { const nt = normName(seg.title); if (nt.length >= 3 && nn.includes(nt)) { score = 80; reason = `段落标题「${seg.title}」`; } }
      if (score > best.score) best = { canonId: seg.id, score, reason };
    });
    if (best.score <= 0) best = { canonId: "", score: 0, reason: no != null ? `编号 ${no}，但无法确定是哪一篇` : "未匹配" };
    return best;
  }

  function usageHtml(extra) {
    const used = storageUsed(); const after = used + extra;
    const pct = Math.min(100, (after / LS_QUOTA) * 100);
    const cls = pct >= 90 ? "bad" : pct >= 70 ? "warn" : "";
    return `<div class="usage ${cls}" id="mdUsage"><div class="usage-bar"><span style="width:${pct.toFixed(1)}%"></span></div>
      <div class="hint" style="margin:4px 0 0">本地存储：当前约 ${(used / 1024).toFixed(0)} K 字符${extra ? `，导入后约 ${(after / 1024).toFixed(0)} K` : ""} / 上限约 ${(LS_QUOTA / 1024).toFixed(0)} K（${pct.toFixed(0)}%）${pct >= 90 ? " —— <b>接近浏览器存储上限，保存可能失败，建议先导出备份并清理旧的演绎记录</b>" : pct >= 70 ? " —— 已用较多，建议定期导出备份" : ""}</div></div>`;
  }

  let mdRows = [];
  async function prepareMdImport(files) {
    const b = branch();
    const rows = [];
    for (const f of files) {
      let raw = "";
      try { raw = await readFileText(f); } catch (e) { toast(`读取 ${f.name} 失败：${e.message}`, true); continue; }
      const path = f.webkitRelativePath || f.name;
      const m = matchFile(f.name, path);
      const node = m.canonId ? b.nodes.find((n) => n.canonId === m.canonId) : null;
      rows.push({ name: f.name, path, size: f.size, raw, target: node ? node.id : "", reason: node ? m.reason : (m.canonId ? "匹配到的段落不在当前分支中" : m.reason) });
    }
    rows.sort((a, b2) => a.path.localeCompare(b2.path, "ja"));
    mdRows = rows;
    showMdPreview();
  }

  function mdPlan(clean, mode) {
    const b = branch(); const byNode = new Map();
    mdRows.forEach((r) => { if (!r.target) return; const t = clean ? stripMarkdown(r.raw) : r.raw.trim(); if (!t) return; if (!byNode.has(r.target)) byNode.set(r.target, []); byNode.get(r.target).push({ name: r.name, text: t }); });
    let delta = 0; const plan = [];
    byNode.forEach((parts, nodeId) => {
      const n = findNode(b, nodeId); if (!n) return;
      const joined = parts.length === 1 && mode === "replace" ? parts[0].text : parts.map((p) => `【文件：${p.name}】\n${p.text}`).join("\n\n");
      const old = n.refText || "";
      const next = mode === "append" && old ? old + "\n\n" + joined : joined;
      delta += next.length - old.length;
      plan.push({ n, next, files: parts.length });
    });
    return { plan, delta };
  }

  function showMdPreview() {
    const b = branch();
    const nodeOpts = (sel) => {
      const bond = b.nodes.filter((n) => view(n).category === "羁绊");
      const others = b.nodes.filter((n) => view(n).category !== "羁绊");
      const opt = (n) => { const v = view(n); return `<option value="${esc(n.id)}" ${n.id === sel ? "selected" : ""}>${esc(v.arc ? v.arc.replace(/\s*·\s*羁绊剧情/, "") + " · " : "")}${esc(v.title)}</option>`; };
      return `<option value="" ${!sel ? "selected" : ""}>（不导入）</option><optgroup label="羁绊 / 个人剧情">${bond.map(opt).join("")}</optgroup><optgroup label="其他段落">${others.map(opt).join("")}</optgroup>`;
    };
    const rowsHtml = mdRows.map((r, i) => `<tr data-i="${i}">
        <td class="fn" title="${esc(r.path)}">${esc(r.name)}<div class="hint" style="margin:0">${(r.size / 1024).toFixed(1)} KB</div></td>
        <td><select class="md-target" data-i="${i}">${nodeOpts(r.target)}</select><div class="hint md-reason" style="margin:2px 0 0">${esc(r.reason)}</div></td>
      </tr>`).join("");
    modal(`导入预览（${mdRows.length} 个文件 · 当前分支「${b.name}」）`, `
      <p class="hint">请确认每个文件对应的段落，有误可直接在下拉框中修改；选择“（不导入）”跳过。多个文件指向同一段时会按顺序合并。</p>
      <div class="table-wrap"><table class="md-table"><thead><tr><th>文件</th><th>导入到段落</th></tr></thead><tbody>${rowsHtml}</tbody></table></div>
      <label class="check"><input type="checkbox" id="mdClean" checked> 清理 Markdown 标记（标题符号、加粗、链接、图片、HTML 标签等）</label>
      <div class="radio-row">
        <label><input type="radio" name="mdMode" value="replace" checked> 替换该段原有的参考文本</label>
        <label><input type="radio" name="mdMode" value="append"> 追加到已有参考文本之后</label>
      </div>
      <label class="check"><input type="checkbox" id="mdUse" checked> AI 演绎时作为参考上下文</label>
      <p class="hint" id="mdSummary"></p>
      <div id="mdUsageWrap"></div>
    `, [
      { text: "取消", cls: "ghost" },
      { text: "确认导入", onClick: () => applyMdImport() },
    ], (root) => {
      const refresh = () => {
        const clean = $("#mdClean", root).checked; const mode = $('input[name="mdMode"]:checked', root).value;
        const { plan, delta } = mdPlan(clean, mode);
        const counts = {}; mdRows.forEach((r) => { if (r.target) counts[r.target] = (counts[r.target] || 0) + 1; });
        $$(".md-target", root).forEach((sel) => { const r = mdRows[+sel.dataset.i]; sel.closest("tr").classList.toggle("dup", !!(r.target && counts[r.target] > 1)); sel.closest("tr").classList.toggle("none", !r.target); });
        const skipped = mdRows.filter((r) => !r.target).length;
        const long = plan.filter((p) => p.next.length > REF_LIMIT).length;
        $("#mdSummary", root).innerHTML = `将写入 <b>${plan.length}</b> 个段落${skipped ? `，跳过 ${skipped} 个文件` : ""}${Object.values(counts).some((c) => c > 1) ? "；<span style=\"color:var(--warn)\">有多个文件指向同一段（已标黄），将合并</span>" : ""}${long ? `；${long} 段超过 ${REF_LIMIT} 字，超出部分不会发送给 AI` : ""}。`;
        $("#mdUsageWrap", root).innerHTML = usageHtml(Math.max(0, delta));
      };
      root.addEventListener("change", (e) => {
        if (e.target.classList.contains("md-target")) { const r = mdRows[+e.target.dataset.i]; r.target = e.target.value; r.reason = r.target ? "手动指定" : "跳过"; const rs = e.target.parentElement.querySelector(".md-reason"); if (rs) rs.textContent = r.reason; }
        refresh();
      });
      refresh();
    });
  }

  function applyMdImport() {
    const root = $("#modalBody");
    const clean = $("#mdClean", root).checked; const mode = $('input[name="mdMode"]:checked', root).value; const use = $("#mdUse", root).checked;
    const { plan } = mdPlan(clean, mode);
    if (!plan.length) { toast("没有要导入的文件（全部为“不导入”）", true); return false; }
    const b = branch();
    const backup = plan.map((p) => ({ n: p.n, refText: p.n.refText, refUse: p.n.refUse }));
    plan.forEach((p) => { p.n.refText = p.next; p.n.refUse = use; });
    if (!saveNow()) {
      backup.forEach((x) => { if (x.refText == null) delete x.n.refText; else x.n.refText = x.refText; if (x.refUse == null) delete x.n.refUse; else x.n.refUse = x.refUse; });
      saveNow();
      toast("导入失败：浏览器本地存储空间不足。请先在“导入/导出”中导出备份，再清理旧的演绎记录或分支后重试。", true);
      return false;
    }
    logOp(b, "导入 md 文件", `${plan.length} 段：${plan.map((p) => view(p.n).title).join("、")}`);
    saveNow();
    mdRows = [];
    renderAll();
    toast(`已导入到 ${plan.length} 个段落的参考文本`);
  }

  /* ============================== 事件绑定 ============================== */
  function bind() {
    $("#branchSelect").onchange = (e) => { state.activeBranchId = e.target.value; ui.chatOpen = null; commit(); };
    $("#btnTree").onclick = openTreeDialog;
    $("#btnData").onclick = openDataDialog;
    $("#btnSettings").onclick = openSettingsDialog;
    $("#modalClose").onclick = closeModal;
    $("#modalBackdrop").addEventListener("mousedown", (e) => { if (e.target.id === "modalBackdrop") closeModal(); });
    document.addEventListener("keydown", (e) => { if (e.key === "Escape" && !$("#modalBackdrop").hidden) closeModal(); });
    $("#search").addEventListener("input", (e) => { ui.q = e.target.value; renderTimeline(); });
    $("#catChips").onclick = (e) => { const c = e.target.closest(".chip"); if (!c) return; ui.cat = c.dataset.cat; renderChips(); renderTimeline(); };
    $("#timeline").onclick = (e) => { if (e.target.closest("[data-md]")) return openMdPicker(); const it = e.target.closest(".tl-item"); if (it) selectNode(it.dataset.id); };
    $("#btnMd").onclick = () => openMdPicker();
    $("#timeline").onkeydown = (e) => { if (e.key === "Enter") { const it = e.target.closest(".tl-item"); if (it) selectNode(it.dataset.id); } };

    $("#detail").addEventListener("click", (e) => {
      const msgBtn = e.target.closest("[data-msg]");
      if (msgBtn) return onMsgAction(msgBtn.dataset.msg, +msgBtn.dataset.i);
      const bt = e.target.closest("[data-act]"); if (!bt) return;
      const b = branch(); const id = state.selected[b.id]; const i = nodeIndex(b, id);
      switch (bt.dataset.act) {
        case "back": document.body.classList.remove("show-detail"); break;
        case "prev": if (i > 0) selectNode(b.nodes[i - 1].id, true); break;
        case "next": if (i < b.nodes.length - 1) selectNode(b.nodes[i + 1].id, true); break;
        case "chat": ui.chatOpen = chatKey(id); renderChat(); setTimeout(() => { const m = $("#chatMount"); if (m) m.scrollIntoView({ behavior: "smooth", block: "start" }); const t = $("#cInput"); if (t) t.focus({ preventScroll: true }); }, 30); break;
        case "close-chat": ui.chatOpen = null; $("#chatMount").innerHTML = ""; break;
        case "insert-before": case "insert-after": case "rewrite": openEditDialog(bt.dataset.act, id); break;
        case "paste": { const ta = $("#refText"); openPasteDialog(id, ta ? ta.value : ""); break; }
        case "ref-save": saveRef(id); break;
        case "ref-clear": { const ta = $("#refText"); if (ta) { ta.value = ""; saveRef(id); renderDetail(); } break; }
        case "ref-file": {
          const fi = $("#fileText"); fi.value = "";
          fi.onchange = async () => { const f = fi.files[0]; if (!f) return; const ta = $("#refText"); if (ta) { ta.value = (ta.value ? ta.value + "\n\n" : "") + (await f.text()); saveRef(id); } };
          fi.click(); break;
        }
        case "set-link": {
          const u = prompt("填写这一段的原文页面链接（http/https）：", findNode(b, id).link || "");
          if (u === null) break;
          const nd = findNode(b, id);
          if (safeUrl(u)) nd.link = safeUrl(u); else if (!u.trim()) delete nd.link; else { toast("链接需以 http:// 或 https:// 开头", true); break; }
          commit(); break;
        }
        case "revert": openRevertDialog(id); break;
        case "revert-from": openRevertFromDialog(id); break;
        case "fork": openForkDialog(id); break;
        case "delete": confirmBox("删除此段", `<p>从当前分支「${esc(b.name)}」中删除「${esc(view(b.nodes[i]).title)}」及其演绎记录？${b.nodes[i].canonId ? "原剧情段落之后可通过“从此处回归原剧情线”找回。" : ""}</p>`, "删除", () => { deleteNode(id); toast("已删除"); }, true); break;
        case "restore": restoreVersion(id, +bt.dataset.idx); toast("已恢复该版本"); break;
        case "send": sendUser(); break;
        case "stop": if (streaming) streaming.controller.abort(); break;
        case "opening": startOpening(); break;
        case "regen": regenerate(); break;
        case "settings": openSettingsDialog(); break;
        case "prompt": modal("系统提示（发送给 AI 的设定）", `<div class="card"><div class="txt" style="font-size:13.5px;font-family:var(--font)">${esc(buildSystemPrompt(id, getChat(id).role))}</div></div>`); break;
        case "save-scene": openSaveSceneDialog(id); break;
        case "clear-chat": confirmBox("清空演绎记录", "<p>清空这一段在当前分支中的全部对话？</p>", "清空", () => { getChat(id).messages = []; saveState(); renderChat(); renderTimeline(); }, true); break;
      }
    });
  }
  document.addEventListener("focusout", (e) => {
    if (e.target && (e.target.id === "refText")) { const id = state.selected[state.activeBranchId]; if (id) saveRef(id, true); }
  });
  document.addEventListener("change", (e) => {
    if (e.target && e.target.id === "refUse") { const id = state.selected[state.activeBranchId]; if (id) saveRef(id, true); }
  });
  document.addEventListener("input", (e) => {
    if (e.target && e.target.id === "refText") { const c = $("#refCount"); if (c) c.textContent = `${e.target.value.length} 字 · 未保存`; }
  });

  function onMsgAction(act, i) {
    const id = state.selected[state.activeBranchId]; const chat = getChat(id); const m = chat.messages[i]; if (!m) return;
    if (act === "copy") { (navigator.clipboard ? navigator.clipboard.writeText(m.content) : Promise.reject()).then(() => toast("已复制"), () => toast("复制失败", true)); }
    else if (act === "del") { chat.messages.splice(i, 1); saveState(); renderChat(); renderTimeline(); }
    else if (act === "edit") {
      modal("编辑消息", `<label class="field"><span>${m.role === "user" ? esc(chat.role) : "AI"}</span><textarea id="eText" rows="8">${esc(m.content)}</textarea></label>`,
        [{ text: "取消", cls: "ghost" }, { text: "保存", onClick: () => { const t = $("#eText").value.trim(); if (!t) return false; m.content = t; saveState(); renderChat(); } }]);
    }
  }

  /* ============================== 启动 ============================== */
  window.addEventListener("error", (e) => { (window.__hinaErrors = window.__hinaErrors || []).push(String(e.message)); });
  loadState();
  bind();
  renderAll();
  renderArchiveLinks();
  if (location.protocol !== "file:") checkLocal();
  document.documentElement.dataset.ready = "1";
  // 供调试 / 自动化检查使用
  window.HinaStory = { get state() { return state; }, buildSystemPrompt, view, callAI };
})();
