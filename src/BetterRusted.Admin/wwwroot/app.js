// BetterRusted admin panel. Vanilla JS, no build step. Every untrusted value is written with textContent or as an
// attribute through h(); no HTML string is ever parsed.
"use strict";

(function () {
  const ROLES = ["viewer", "moderator", "admin", "owner"];
  const state = { user: null, csrf: null, dbOnline: true, cleanup: [] };
  const app = document.getElementById("app");

  // ---------- DOM helpers ----------

  function h(tag, attrs, ...children) {
    const el = document.createElement(tag);
    if (attrs) {
      for (const [k, v] of Object.entries(attrs)) {
        if (v === null || v === undefined || v === false) continue;
        if (k === "class") el.className = v;
        else if (k === "text") el.textContent = String(v);
        else if (k.startsWith("on") && typeof v === "function") el.addEventListener(k.slice(2), v);
        else if (k === "value") el.value = v;
        else if (k === "checked") el.checked = !!v;
        else el.setAttribute(k, v === true ? "" : String(v));
      }
    }
    append(el, children);
    return el;
  }

  function append(el, children) {
    for (const c of children) {
      if (c === null || c === undefined || c === false) continue;
      if (Array.isArray(c)) append(el, c);
      else if (c instanceof Node) el.appendChild(c);
      else el.appendChild(document.createTextNode(String(c)));
    }
  }

  function clear(el) {
    while (el.firstChild) el.removeChild(el.firstChild);
    return el;
  }

  function toast(message, bad) {
    const t = h("div", { class: bad ? "toast bad" : "toast", text: message });
    document.getElementById("toasts").appendChild(t);
    setTimeout(() => t.remove(), bad ? 7000 : 3500);
  }

  // ---------- formatting ----------

  function fmtTime(v) {
    if (!v) return "";
    const d = new Date(v);
    if (isNaN(d.getTime())) return String(v);
    const p = (n) => String(n).padStart(2, "0");
    return d.getFullYear() + "-" + p(d.getMonth() + 1) + "-" + p(d.getDate()) + " " + p(d.getHours()) + ":" + p(d.getMinutes()) + ":" + p(d.getSeconds());
  }

  function fmtDuration(seconds) {
    seconds = Math.max(0, Math.floor(Number(seconds) || 0));
    const d = Math.floor(seconds / 86400), hrs = Math.floor((seconds % 86400) / 3600), m = Math.floor((seconds % 3600) / 60);
    if (d > 0) return d + "d " + hrs + "h";
    if (hrs > 0) return hrs + "h " + m + "m";
    if (m > 0) return m + "m";
    return seconds + "s";
  }

  function fmtNumber(v) {
    return v === null || v === undefined ? "-" : Number(v).toLocaleString();
  }

  function stateClass(s) {
    switch (s) {
      case "Loaded": case "Online": return "st-ok";
      case "CompileError": case "LoadError": case "Failed": case "Offline": return "st-bad";
      case "Unloaded": case "Migrating": case "Compiling": case "Discovered": return "st-warn";
      default: return "st-info";
    }
  }

  function canRole(min) {
    return !!state.user && ROLES.indexOf(state.user.role) >= ROLES.indexOf(min);
  }

  // ---------- API ----------

  class ApiError extends Error {
    constructor(status, code, message) {
      super(message);
      this.status = status;
      this.code = code;
    }
  }

  async function api(method, path, body) {
    const headers = { "Accept": "application/json" };
    if (method !== "GET") {
      headers["Content-Type"] = "application/json";
      if (state.csrf) headers["X-BR-CSRF"] = state.csrf;
    }
    let res;
    try {
      res = await fetch(path, {
        method,
        headers,
        credentials: "same-origin",
        cache: "no-store",
        body: body === undefined ? undefined : JSON.stringify(body)
      });
    } catch (e) {
      throw new ApiError(0, "network", "Cannot reach the server");
    }
    let data = null;
    try { data = await res.json(); } catch (e) { data = null; }
    if (!res.ok) {
      const code = data && data.error ? data.error : "http_" + res.status;
      const msg = data && data.message ? data.message : "Request failed (" + res.status + ")";
      if (res.status === 401 && code === "unauthenticated" && !path.startsWith("/api/auth/")) {
        state.user = null;
        renderLogin("Your session ended. Log in again.");
      } else if (code === "password_change_required") {
        renderForcedChange();
      }
      throw new ApiError(res.status, code, msg);
    }
    return data;
  }

  function qs(params) {
    const parts = [];
    for (const [k, v] of Object.entries(params)) {
      if (v === null || v === undefined || v === "") continue;
      parts.push(encodeURIComponent(k) + "=" + encodeURIComponent(v));
    }
    return parts.length ? "?" + parts.join("&") : "";
  }

  async function act(promise, okMessage) {
    try {
      const r = await promise;
      if (okMessage) toast(okMessage);
      return r;
    } catch (e) {
      if (e.code !== "password_change_required" && !(e.status === 401 && e.code === "unauthenticated")) toast(e.message, true);
      throw e;
    }
  }

  // ---------- dialogs ----------

  function formDialog(title, fields, submitLabel) {
    return new Promise((resolve) => {
      const inputs = {};
      const err = h("div", { class: "error" });
      const form = h("form", { class: "form", method: "dialog" });
      form.appendChild(h("h2", { text: title }));
      for (const f of fields) {
        let input;
        if (f.type === "select") {
          input = h("select", { name: f.name }, f.options.map((o) => {
            const [val, label] = Array.isArray(o) ? o : [o, o];
            return h("option", { value: val, text: label, selected: String(f.value) === String(val) ? true : null });
          }));
        } else if (f.type === "checkbox") {
          input = h("input", { type: "checkbox", name: f.name, checked: !!f.value });
          inputs[f.name] = input;
          form.appendChild(h("label", { class: "check" }, input, f.label));
          continue;
        } else if (f.type === "textarea") {
          input = h("textarea", { name: f.name, value: f.value ?? "" });
        } else {
          input = h("input", {
            type: f.type || "text", name: f.name, value: f.value ?? "", required: f.required ? true : null,
            autocomplete: f.type === "password" ? "new-password" : "off", step: f.step || null, min: f.min ?? null, max: f.max ?? null,
            placeholder: f.placeholder || null, maxlength: f.maxlength || null
          });
        }
        inputs[f.name] = input;
        form.appendChild(h("label", null, f.label, input, f.hint ? h("span", { class: "muted", text: f.hint }) : null));
      }
      const dlg = h("dialog");
      const cancel = h("button", { type: "button", text: "Cancel", onclick: () => { dlg.close(); } });
      form.appendChild(err);
      form.appendChild(h("div", { class: "actions" }, h("button", { type: "submit", class: "primary", text: submitLabel || "Save" }), cancel));
      let result = null;
      form.addEventListener("submit", (ev) => {
        ev.preventDefault();
        const values = {};
        for (const f of fields) {
          const el = inputs[f.name];
          if (f.type === "checkbox") values[f.name] = el.checked;
          else if (f.type === "number") values[f.name] = el.value === "" ? null : Number(el.value);
          else values[f.name] = el.value;
          if (f.required && (values[f.name] === "" || values[f.name] === null)) {
            err.textContent = f.label + " is required";
            return;
          }
        }
        result = values;
        dlg.close();
      });
      dlg.addEventListener("close", () => { dlg.remove(); resolve(result); });
      dlg.appendChild(form);
      document.body.appendChild(dlg);
      dlg.showModal();
      const first = form.querySelector("input, select, textarea");
      if (first) first.focus();
    });
  }

  function confirmDialog(message, label) {
    return new Promise((resolve) => {
      const dlg = h("dialog");
      let ok = false;
      dlg.appendChild(h("div", { class: "form" },
        h("p", { text: message }),
        h("div", { class: "actions" },
          h("button", { class: "primary", text: label || "Confirm", onclick: () => { ok = true; dlg.close(); } }),
          h("button", { text: "Cancel", onclick: () => dlg.close() }))));
      dlg.addEventListener("close", () => { dlg.remove(); resolve(ok); });
      document.body.appendChild(dlg);
      dlg.showModal();
    });
  }

  const DURATIONS = [["0", "Permanent"], ["60", "1 hour"], ["360", "6 hours"], ["1440", "1 day"], ["4320", "3 days"], ["10080", "7 days"], ["43200", "30 days"]];

  // ---------- tables ----------

  function dataTable(columns, rows, opts) {
    opts = opts || {};
    const thead = h("tr", null, columns.map((c) => {
      const th = h("th", { text: c.label, class: c.sort ? "sortable" : null });
      if (c.sort && opts.sort) {
        if (opts.sort.key === c.sort) th.classList.add(opts.sort.dir === "asc" ? "sorted-asc" : "sorted-desc");
        th.addEventListener("click", () => opts.onSort(c.sort));
      }
      if (c.align === "right") th.classList.add("right");
      return th;
    }));
    const body = h("tbody");
    if (!rows || rows.length === 0) {
      body.appendChild(h("tr", null, h("td", { class: "empty", colspan: columns.length, text: opts.empty || "Nothing to show" })));
    } else {
      for (const r of rows) {
        body.appendChild(h("tr", null, columns.map((c) => {
          const v = c.render ? c.render(r) : r[c.key];
          const td = h("td", { class: c.cls || null });
          if (c.align === "right") td.classList.add("right");
          append(td, [v]);
          return td;
        })));
      }
    }
    return h("div", { class: "table-wrap" }, h("table", null, h("thead", null, thead), body));
  }

  function pager(page, size, total, onPage) {
    const pages = Math.max(1, Math.ceil(total / size));
    return h("div", { class: "pager" },
      h("span", { text: fmtNumber(total) + " total, page " + page + " of " + pages }),
      h("button", { class: "small", text: "Prev", disabled: page <= 1 ? true : null, onclick: () => onPage(page - 1) }),
      h("button", { class: "small", text: "Next", disabled: page >= pages ? true : null, onclick: () => onPage(page + 1) }));
  }

  function searchBox(value, placeholder, onSearch) {
    const input = h("input", { type: "search", value: value || "", placeholder });
    let timer = null;
    input.addEventListener("input", () => {
      clearTimeout(timer);
      timer = setTimeout(() => onSearch(input.value.trim()), 300);
    });
    return input;
  }

  function sparkline(values) {
    const ns = "http://www.w3.org/2000/svg";
    const svg = document.createElementNS(ns, "svg");
    svg.setAttribute("class", "spark");
    svg.setAttribute("viewBox", "0 0 100 30");
    svg.setAttribute("preserveAspectRatio", "none");
    const nums = values.map(Number).filter((v) => isFinite(v));
    if (nums.length > 1) {
      const max = Math.max(...nums), min = Math.min(...nums), span = max - min || 1;
      const pts = nums.map((v, i) => (i / (nums.length - 1) * 100).toFixed(2) + "," + (28 - (v - min) / span * 26).toFixed(2));
      const line = document.createElementNS(ns, "polyline");
      line.setAttribute("points", pts.join(" "));
      svg.appendChild(line);
    }
    return svg;
  }

  // ---------- auth screens ----------

  function renderLogin(message) {
    runCleanup();
    const err = h("div", { class: "error", text: message || "" });
    const user = h("input", { name: "username", autocomplete: "username", required: true, maxlength: 64 });
    const pass = h("input", { name: "password", type: "password", autocomplete: "current-password", required: true });
    const btn = h("button", { class: "primary", type: "submit", text: "Log in" });
    const form = h("form", { class: "form" },
      h("label", null, "Username", user),
      h("label", null, "Password", pass),
      err,
      h("div", { class: "actions" }, btn));
    form.addEventListener("submit", async (ev) => {
      ev.preventDefault();
      btn.disabled = true;
      err.textContent = "";
      try {
        await api("POST", "/api/auth/login", { username: user.value, password: pass.value });
        pass.value = "";
        await boot();
      } catch (e) {
        err.textContent = e.message;
      } finally {
        btn.disabled = false;
      }
    });
    clear(app).className = "";
    app.appendChild(h("div", { class: "login" },
      h("div", { class: "card" },
        h("h1", null, h("span", { text: "Better" }), "Rusted"),
        h("p", { class: "muted", text: state.dbOnline ? "Server administration" : "The database is offline. Login is unavailable until it returns." }),
        form)));
    user.focus();
  }

  function passwordForm(onDone, forced) {
    const err = h("div", { class: "error" });
    const cur = h("input", { type: "password", autocomplete: "current-password", required: true });
    const next = h("input", { type: "password", autocomplete: "new-password", required: true });
    const again = h("input", { type: "password", autocomplete: "new-password", required: true });
    const btn = h("button", { class: "primary", type: "submit", text: "Change password" });
    const form = h("form", { class: "form" },
      h("label", null, "Current password", cur),
      h("label", null, "New password", next, h("span", { class: "muted", text: "At least 12 characters, not the user name, not 'admin', no 'password'." })),
      h("label", null, "Repeat new password", again),
      err,
      h("div", { class: "actions" }, btn,
        forced ? h("button", { type: "button", text: "Log out", onclick: logout }) : null));
    form.addEventListener("submit", async (ev) => {
      ev.preventDefault();
      err.textContent = "";
      if (next.value !== again.value) {
        err.textContent = "The new passwords do not match";
        return;
      }
      btn.disabled = true;
      try {
        await api("POST", "/api/auth/change-password", { currentPassword: cur.value, newPassword: next.value });
        cur.value = next.value = again.value = "";
        toast("Password changed");
        onDone();
      } catch (e) {
        err.textContent = e.message;
      } finally {
        btn.disabled = false;
      }
    });
    return form;
  }

  function renderForcedChange() {
    runCleanup();
    clear(app).className = "";
    const form = passwordForm(() => boot(), true);
    app.appendChild(h("div", { class: "login" },
      h("div", { class: "card" },
        h("h1", { text: "Change your password" }),
        h("p", { class: "muted", text: "This account uses an initial password. Set a new one before continuing." }),
        form)));
    form.querySelector("input").focus();
  }

  async function logout() {
    try { await api("POST", "/api/auth/logout", {}); } catch (e) { /* session may already be gone */ }
    state.user = null;
    state.csrf = null;
    renderLogin("Logged out.");
  }

  // ---------- shell and routing ----------

  const NAV = [
    ["dashboard", "Dashboard", "viewer"],
    ["players", "Players", "viewer"],
    ["bans", "Bans", "viewer"],
    ["mutes", "Mutes", "viewer"],
    ["groups", "Groups & permissions", "viewer"],
    ["plugins", "Plugins", "viewer"],
    ["profiler", "Profiler", "viewer"],
    ["map", "Live map", "viewer"],
    ["wipes", "Wipes", "admin"],
    ["console", "Console", "viewer"],
    ["chat", "Chat", "viewer"],
    ["audit", "Audit log", "admin"],
    ["admins", "Admin users", "owner"],
    ["settings", "Settings", "admin"],
    ["account", "My account", "viewer"]
  ];

  let mainEl = null;
  let navEl = null;

  function renderShell() {
    clear(app).className = "";
    navEl = h("nav", { class: "nav" }, NAV.filter((n) => canRole(n[2])).map((n) => h("a", { href: "#/" + n[0], "data-view": n[0], text: n[1] })));
    mainEl = h("main", { class: "main" });
    app.appendChild(h("div", { class: "shell" },
      h("aside", { class: "side" },
        h("div", { class: "brand" }, h("span", { text: "Better" }), "Rusted"),
        navEl,
        h("div", { class: "whoami" },
          h("div", { text: state.user.username }),
          h("div", { class: "role", text: state.user.role }),
          h("button", { class: "link", text: "Log out", onclick: logout }))),
      mainEl));
  }

  function runCleanup() {
    for (const fn of state.cleanup.splice(0)) {
      try { fn(); } catch (e) { /* ignore */ }
    }
  }

  function onCleanup(fn) {
    state.cleanup.push(fn);
  }

  function route() {
    if (!state.user) return;
    runCleanup();
    const parts = location.hash.replace(/^#\/?/, "").split("/").map(decodeURIComponent);
    const name = parts[0] || "dashboard";
    for (const a of navEl.querySelectorAll("a")) a.classList.toggle("active", a.getAttribute("data-view") === name);
    const view = VIEWS[name];
    const entry = NAV.find((n) => n[0] === name);
    clear(mainEl);
    if (!view || (entry && !canRole(entry[2]))) {
      mainEl.appendChild(h("h1", { text: "Not found" }));
      return;
    }
    Promise.resolve(view(mainEl, parts.slice(1))).catch((e) => {
      if (e && e.code === "password_change_required") return;
      if (e && e.status === 401) return;
      mainEl.appendChild(h("div", { class: "banner bad", text: e && e.message ? e.message : "Failed to load" }));
    });
  }

  // ---------- views ----------

  const VIEWS = {};

  VIEWS.dashboard = async (root) => {
    const body = h("div");
    root.appendChild(h("h1", { text: "Dashboard" }));
    root.appendChild(body);
    async function load() {
      const d = await api("GET", "/api/dashboard");
      clear(body);
      if (d.defaultPasswordActive) {
        body.appendChild(h("div", { class: "banner bad", text: "The default admin account still has its initial password. Change it or disable that account." }));
      }
      if (d.database.state !== "Online") {
        body.appendChild(h("div", { class: "banner bad", text: "Database state: " + d.database.state }));
      }
      const s = d.server;
      const hist = d.history || [];
      const tile = (label, value, sub, series) => h("div", { class: "card stat" },
        h("div", { class: "label", text: label }), h("div", { class: "value", text: value }), sub ? h("div", { class: "sub", text: sub }) : null,
        series ? sparkline(series) : null);
      body.appendChild(h("div", { class: "grid cols-4" },
        tile("FPS", s ? String(s.fps) : "-", s ? null : "game not attached", hist.map((x) => x.fps)),
        tile("Players", s ? s.players + " / " + s.maxPlayers : "-", null, hist.map((x) => x.players)),
        tile("Entities", s ? fmtNumber(s.entities) : "-", null, hist.map((x) => x.entities)),
        tile("Memory", s ? fmtNumber(s.processMemoryMb) + " MB" : "-", s ? "managed " + fmtNumber(s.managedMemoryMb) + " MB" : null, hist.map((x) => x.memory_mb)),
        tile("Server uptime", s ? fmtDuration(s.uptimeSeconds) : "-", "framework " + fmtDuration(d.frameworkUptimeSeconds)),
        tile("Plugins", d.plugins.loaded + " / " + d.plugins.total, d.plugins.failed ? d.plugins.failed + " failed" : "none failed")));
      body.appendChild(h("div", { class: "grid cols-2" },
        h("div", { class: "card" },
          h("h3", { text: "Server" }),
          h("dl", { class: "kv" },
            h("dt", { text: "Hostname" }), h("dd", { text: s ? s.hostname : "-" }),
            h("dt", { text: "Map" }), h("dd", { text: s ? s.map : "-" }),
            h("dt", { text: "Ready" }), h("dd", { text: d.serverReady ? "yes" : "no" }),
            h("dt", { text: "Database" }), h("dd", null, h("span", { class: stateClass(d.database.state), text: d.database.state })),
            h("dt", { text: "Write queue" }), h("dd", { text: fmtNumber(d.database.queuePending) + " pending, " + fmtNumber(d.database.queueDropped) + " dropped" }),
            h("dt", { text: "Main thread queue" }), h("dd", { text: fmtNumber(d.mainThread.pending) + " pending, " + fmtNumber(d.mainThread.failed) + " failed" }),
            h("dt", { text: "Live streams" }), h("dd", { text: String(d.liveStreams) }))),
        h("div", { class: "card" },
          h("h3", { text: "Recent errors" }),
          dataTable([
            { label: "Time", render: (r) => fmtTime(r.created_at), cls: "nowrap" },
            { label: "Source", key: "source" },
            { label: "Message", key: "message" }
          ], d.recentErrors, { empty: "No errors recorded" }))));
    }
    await load();
    const timer = setInterval(() => load().catch(() => {}), 10000);
    onCleanup(() => clearInterval(timer));
  };

  VIEWS.players = async (root, args) => {
    if (args[0]) return playerProfile(root, args[0]);
    const st = { tab: "online", q: "", sort: "last_seen_at", dir: "desc", page: 1 };
    const tabs = h("div", { class: "tabs" });
    const table = h("div");
    root.appendChild(h("h1", { text: "Players" }));
    root.appendChild(tabs);
    root.appendChild(h("div", { class: "toolbar" }, searchBox("", "Search name, SteamID or IP", (q) => { st.q = q; st.page = 1; load(); })));
    root.appendChild(table);
    function renderTabs() {
      clear(tabs);
      for (const [k, label] of [["online", "Online"], ["all", "All players"]]) {
        tabs.appendChild(h("button", { class: st.tab === k ? "active" : null, text: label, onclick: () => { st.tab = k; st.page = 1; renderTabs(); load(); } }));
      }
    }
    async function load() {
      const d = await api("GET", "/api/players" + qs({ online: st.tab === "online" ? "1" : null, q: st.q, sort: st.sort, dir: st.dir, page: st.page, size: 50 }));
      clear(table);
      const link = (r) => h("a", { href: "#/players/" + r.steam_id, text: r.name || r.steam_id });
      const cols = st.tab === "online"
        ? [
          { label: "Name", render: link },
          { label: "SteamID", key: "steam_id", cls: "mono" },
          { label: "Address", key: "address", cls: "mono" },
          { label: "Connected", render: (r) => fmtDuration((Date.now() - new Date(r.connected_at).getTime()) / 1000) }
        ]
        : [
          { label: "Name", render: link, sort: "name" },
          { label: "SteamID", key: "steam_id", cls: "mono" },
          { label: "Last seen", render: (r) => fmtTime(r.last_seen_at), sort: "last_seen_at", cls: "nowrap" },
          { label: "First seen", render: (r) => fmtTime(r.first_seen_at), sort: "first_seen_at", cls: "nowrap" },
          { label: "Playtime", render: (r) => fmtDuration(r.playtime_seconds), sort: "playtime_seconds" },
          { label: "Sessions", key: "session_count", sort: "session_count", align: "right" },
          { label: "Status", render: (r) => r.banned ? h("span", { class: "st-bad", text: "banned" }) : r.online ? h("span", { class: "st-ok", text: "online" }) : "" }
        ];
      table.appendChild(dataTable(cols, d.items, {
        sort: { key: st.sort, dir: st.dir },
        onSort: (k) => { st.dir = st.sort === k && st.dir === "desc" ? "asc" : "desc"; st.sort = k; load(); },
        empty: st.tab === "online" ? "No players online" : "No players found"
      }));
      table.appendChild(pager(st.page, 50, d.total, (p) => { st.page = p; load(); }));
    }
    renderTabs();
    await load();
    const timer = setInterval(() => { if (st.tab === "online") load().catch(() => {}); }, 15000);
    onCleanup(() => clearInterval(timer));
  };

  async function playerProfile(root, steamId) {
    const p = await api("GET", "/api/players/" + encodeURIComponent(steamId));
    const reload = () => route();
    const post = (path, body, msg) => act(api("POST", "/api/players/" + encodeURIComponent(steamId) + path, body), msg).then(reload, () => {});
    root.appendChild(h("p", null, h("a", { href: "#/players", text: "Players" })));
    root.appendChild(h("h1", { text: (p.name || "Unknown player") + " " }, h("span", { class: "muted mono", text: String(p.steam_id) })));
    if (p.activeBan) root.appendChild(h("div", { class: "banner bad", text: "Banned: " + p.activeBan.reason + (p.activeBan.expiresAt ? " (until " + fmtTime(p.activeBan.expiresAt) + ")" : " (permanent)") }));
    if (p.activeMute) root.appendChild(h("div", { class: "banner", text: "Muted: " + p.activeMute.reason + (p.activeMute.expiresAt ? " (until " + fmtTime(p.activeMute.expiresAt) + ")" : " (permanent)") }));

    const actions = h("div", { class: "toolbar" });
    if (canRole("moderator")) {
      if (p.online) {
        actions.appendChild(h("button", { text: "Kick", onclick: async () => {
          const v = await formDialog("Kick " + (p.name || steamId), [{ name: "reason", label: "Reason", value: "Kicked by an administrator", maxlength: 255 }], "Kick");
          if (v) post("/kick", v, "Kicked");
        } }));
      }
      actions.appendChild(p.activeBan
        ? h("button", { text: "Unban", onclick: () => post("/unban", {}, "Unbanned") })
        : h("button", { class: "danger", text: "Ban", onclick: async () => {
          const v = await formDialog("Ban " + (p.name || steamId), [
            { name: "reason", label: "Reason", required: true, maxlength: 255 },
            { name: "durationMinutes", label: "Duration", type: "select", options: DURATIONS, value: "0" }], "Ban");
          if (v) post("/ban", { reason: v.reason, durationMinutes: Number(v.durationMinutes) }, "Banned");
        } }));
      actions.appendChild(p.activeMute
        ? h("button", { text: "Unmute", onclick: () => post("/unmute", {}, "Unmuted") })
        : h("button", { text: "Mute", onclick: async () => {
          const v = await formDialog("Mute " + (p.name || steamId), [
            { name: "reason", label: "Reason", required: true, maxlength: 255 },
            { name: "durationMinutes", label: "Duration", type: "select", options: DURATIONS, value: "60" }], "Mute");
          if (v) post("/mute", { reason: v.reason, durationMinutes: Number(v.durationMinutes) }, "Muted");
        } }));
    }
    if (canRole("admin") && p.online) {
      actions.appendChild(h("button", { text: "Teleport", onclick: async () => {
        const v = await formDialog("Teleport", [
          { name: "x", label: "X", type: "number", step: "any", required: true },
          { name: "y", label: "Y", type: "number", step: "any", required: true },
          { name: "z", label: "Z", type: "number", step: "any", required: true }], "Teleport");
        if (v) post("/teleport", v, "Teleported");
      } }));
      actions.appendChild(h("button", { text: "Give item", onclick: async () => {
        const v = await formDialog("Give item", [
          { name: "item", label: "Item shortname", required: true, maxlength: 64, placeholder: "wood" },
          { name: "amount", label: "Amount", type: "number", value: 1, min: 1, max: 100000 }], "Give");
        if (v) post("/give", v, "Item given");
      } }));
    }
    root.appendChild(actions);

    root.appendChild(h("div", { class: "grid cols-2" },
      h("div", { class: "card" },
        h("h3", { text: "Profile" }),
        h("dl", { class: "kv" },
          h("dt", { text: "Status" }), h("dd", null, p.online ? h("span", { class: "st-ok", text: "online" }) : h("span", { class: "muted", text: "offline" })),
          p.online ? [h("dt", { text: "Address" }), h("dd", { class: "mono", text: p.online.address })] : null,
          h("dt", { text: "First seen" }), h("dd", { text: fmtTime(p.first_seen_at) || "-" }),
          h("dt", { text: "Last seen" }), h("dd", { text: fmtTime(p.last_seen_at) || "-" }),
          h("dt", { text: "Last IP" }), h("dd", { class: "mono", text: p.last_ip || "-" }),
          h("dt", { text: "Playtime" }), h("dd", { text: fmtDuration(p.playtime_seconds) }),
          h("dt", { text: "Sessions" }), h("dd", { text: fmtNumber(p.session_count || 0) }))),
      h("div", { class: "card" },
        h("h3", { text: "Groups" }),
        h("div", { class: "toolbar" }, (p.groups || []).map((g) => h("span", null, g + " ",
          canRole("admin") && g !== "default" ? h("button", { class: "small", text: "remove", onclick: () => post("/groups", { group: g, member: false }, "Removed from " + g) }) : null)),
          canRole("admin") ? h("button", { class: "small", text: "Add to group", onclick: async () => {
            const groups = await api("GET", "/api/groups");
            const v = await formDialog("Add to group", [{ name: "group", label: "Group", type: "select", options: groups.items.map((g) => g.name).filter((n) => (p.groups || []).indexOf(n) < 0) }], "Add");
            if (v && v.group) post("/groups", { group: v.group, member: true }, "Added to " + v.group);
          } }) : null),
        h("h3", { text: "Direct permissions" }),
        h("div", { class: "toolbar" }, (p.permissions || []).map((perm) => h("span", { class: "mono" }, perm + " ",
          canRole("admin") ? h("button", { class: "small", text: "revoke", onclick: () => post("/permissions", { permission: perm, granted: false }, "Revoked") }) : null)),
          canRole("admin") ? h("button", { class: "small", text: "Grant", onclick: async () => {
            const v = await formDialog("Grant permission", [{ name: "permission", label: "Permission", required: true, maxlength: 96, placeholder: "plugin.action" }], "Grant");
            if (v) post("/permissions", { permission: v.permission, granted: true }, "Granted");
          } }) : null))));

    if (p.authLevel !== undefined && p.authLevel !== null) {
      const levels = ["None", "Moderator (auth level 1)", "Owner / super admin (auth level 2)"];
      const card = h("div", { class: "card" },
        h("h3", { text: "Rust admin (vanilla)" }),
        h("p", { class: "muted", text: "Stored in the server's users.cfg, same as the ownerid and moderatorid console commands. Applies immediately if the player is online." }),
        h("div", { class: "toolbar" },
          h("span", null, "Current: ", h("strong", { text: levels[p.authLevel] || String(p.authLevel) })),
          h("span", { class: "grow" }),
          canRole("owner") ? [2, 1, 0].filter((l) => l !== p.authLevel).map((l) => h("button", {
            class: l === 2 ? "small primary" : "small",
            text: l === 0 ? "Remove admin" : l === 1 ? "Make moderator" : "Make owner (super admin)",
            onclick: async () => {
              if (!await confirmDialog("Set vanilla auth level of " + (p.name || p.steam_id) + " to: " + levels[l] + "?", "Apply")) return;
              post("/authlevel", { level: l, name: p.name || "" }, "Auth level updated");
            }
          })) : h("span", { class: "muted", text: "owner role required to change" })));
      root.appendChild(card);
    }

    if (canRole("moderator")) root.appendChild(inventoryCard(steamId));

    const tabs = h("div", { class: "tabs" });
    const pane = h("div", { class: "card" });
    const sections = {
      Sessions: () => dataTable([
        { label: "Connected", render: (r) => fmtTime(r.connected_at), cls: "nowrap" },
        { label: "Disconnected", render: (r) => fmtTime(r.disconnected_at), cls: "nowrap" },
        { label: "Duration", render: (r) => r.duration_seconds === null ? "" : fmtDuration(r.duration_seconds) },
        { label: "IP", key: "ip", cls: "mono" },
        { label: "Reason", key: "disconnect_reason" }], p.sessions),
      Names: () => dataTable([
        { label: "Name", key: "name" },
        { label: "First seen", render: (r) => fmtTime(r.first_seen_at) },
        { label: "Last seen", render: (r) => fmtTime(r.last_seen_at) }], p.names),
      IPs: () => dataTable([
        { label: "IP", key: "ip", cls: "mono" },
        { label: "First seen", render: (r) => fmtTime(r.first_seen_at) },
        { label: "Last seen", render: (r) => fmtTime(r.last_seen_at) }], p.ips),
      Bans: () => sanctionHistory(p.bans),
      Mutes: () => sanctionHistory(p.mutes)
    };
    function show(name) {
      clear(tabs);
      for (const k of Object.keys(sections)) tabs.appendChild(h("button", { class: k === name ? "active" : null, text: k, onclick: () => show(k) }));
      clear(pane).appendChild(sections[name]());
    }
    root.appendChild(tabs);
    root.appendChild(pane);
    show("Sessions");
  }

  function sanctionStatus(r) {
    if (r.revoked_at) return h("span", { class: "muted", text: "revoked" });
    if (r.expires_at && new Date(r.expires_at).getTime() <= Date.now()) return h("span", { class: "muted", text: "expired" });
    return h("span", { class: "st-bad", text: "active" });
  }

  function sanctionHistory(rows) {
    return dataTable([
      { label: "Created", render: (r) => fmtTime(r.created_at), cls: "nowrap" },
      { label: "By", key: "created_by" },
      { label: "Reason", key: "reason" },
      { label: "Expires", render: (r) => r.expires_at ? fmtTime(r.expires_at) : "never" },
      { label: "Status", render: sanctionStatus }], rows);
  }

  function sanctionsView(kind) {
    return async (root) => {
      const st = { status: "active", q: "", page: 1 };
      const table = h("div");
      const title = kind === "bans" ? "Bans" : "Mutes";
      const toolbar = h("div", { class: "toolbar" },
        h("select", { onchange: (e) => { st.status = e.target.value; st.page = 1; load(); } },
          ["active", "expired", "revoked", "all"].map((s) => h("option", { value: s, text: s }))),
        searchBox("", "Search name, SteamID or reason", (q) => { st.q = q; st.page = 1; load(); }),
        h("span", { class: "grow" }));
      if (kind === "bans" && canRole("admin")) {
        toolbar.appendChild(h("button", { text: "Export JSON", onclick: async () => {
          const d = await act(api("GET", "/api/bans/export"));
          const blob = new Blob([JSON.stringify(d, null, 2)], { type: "application/json" });
          const a = h("a", { href: URL.createObjectURL(blob), download: "betterrusted-bans.json" });
          document.body.appendChild(a);
          a.click();
          setTimeout(() => { URL.revokeObjectURL(a.href); a.remove(); }, 1000);
        } }));
        const file = h("input", { type: "file", accept: "application/json,.json", class: "hidden" });
        file.addEventListener("change", async () => {
          const f = file.files[0];
          file.value = "";
          if (!f) return;
          let parsed;
          try { parsed = JSON.parse(await f.text()); } catch (e) { toast("The file is not valid JSON", true); return; }
          const list = Array.isArray(parsed) ? parsed : parsed.bans;
          if (!Array.isArray(list)) { toast("Expected an array or an object with a bans array", true); return; }
          if (!(await confirmDialog("Import " + list.length + " bans?", "Import"))) return;
          const r = await act(api("POST", "/api/bans/import", { bans: list }));
          toast("Imported " + r.imported + ", skipped " + r.skipped);
          load();
        });
        toolbar.appendChild(file);
        toolbar.appendChild(h("button", { text: "Import JSON", onclick: () => file.click() }));
      }
      root.appendChild(h("h1", { text: title }));
      root.appendChild(toolbar);
      root.appendChild(table);
      async function load() {
        const d = await api("GET", "/api/" + kind + qs({ status: st.status, q: st.q, page: st.page, size: 50 }));
        clear(table);
        const cols = [
          { label: "Player", render: (r) => h("a", { href: "#/players/" + r.steam_id, text: r.player_name || r.steam_id }) },
          { label: "SteamID", key: "steam_id", cls: "mono" },
          { label: "Reason", key: "reason" },
          { label: "Created", render: (r) => fmtTime(r.created_at), cls: "nowrap" },
          { label: "By", key: "created_by" },
          { label: "Expires", render: (r) => r.expires_at ? fmtTime(r.expires_at) : "never", cls: "nowrap" },
          { label: "Status", render: sanctionStatus }
        ];
        if (canRole("moderator")) {
          cols.push({ label: "", cls: "actions", render: (r) => r.active ? [
            h("button", { class: "small", text: "Edit", onclick: async () => {
              const v = await formDialog("Edit " + kind.slice(0, -1), [
                { name: "reason", label: "Reason", value: r.reason, required: true, maxlength: 255 },
                { name: "expiresAt", label: "Expires (UTC, empty = permanent)", value: r.expires_at ? new Date(r.expires_at).toISOString().slice(0, 16) : "", type: "datetime-local" }]);
              if (!v) return;
              await act(api("PUT", "/api/" + kind + "/" + r.id, { reason: v.reason, expiresAt: v.expiresAt ? v.expiresAt + ":00Z" : "" }), "Saved").catch(() => {});
              load();
            } }),
            h("button", { class: "small", text: "Expire now", onclick: async () => {
              if (!(await confirmDialog("Expire this " + kind.slice(0, -1) + " now?", "Expire"))) return;
              await act(api("POST", "/api/" + kind + "/" + r.id + "/expire", {}), "Expired").catch(() => {});
              load();
            } })] : null });
        }
        table.appendChild(dataTable(cols, d.items));
        table.appendChild(pager(st.page, 50, d.total, (p) => { st.page = p; load(); }));
      }
      await load();
    };
  }

  VIEWS.bans = sanctionsView("bans");
  VIEWS.mutes = sanctionsView("mutes");

  function normColor(c) {
    if (!c) return "#ffffff";
    if (/^#[0-9a-fA-F]{3}$/.test(c)) return "#" + c[1] + c[1] + c[2] + c[2] + c[3] + c[3];
    return /^#[0-9a-fA-F]{6}$/.test(c) ? c.toLowerCase() : "#ffffff";
  }

  function prefixChip(g) {
    if (!g.chatPrefix) return null;
    const chip = h("span", { class: "chat-prefix", text: g.chatPrefix, title: "Chat prefix" });
    chip.style.color = normColor(g.chatColor);
    return chip;
  }

  VIEWS.groups = async (root) => {
    const [groups, perms] = await Promise.all([api("GET", "/api/groups"), api("GET", "/api/permissions")]);
    const names = groups.items.map((g) => g.name);
    const groupFields = (g) => [
      g ? null : { name: "name", label: "Name", required: true, maxlength: 32, hint: "lowercase letters, digits, _ and -" },
      { name: "title", label: "Title", value: g ? g.title : "", maxlength: 64 },
      { name: "rank", label: "Rank", type: "number", value: g ? g.rank : 0 },
      { name: "parent", label: "Inherits from", type: "select", value: g && g.parent ? g.parent : "", options: [["", "(none)"]].concat(names.filter((n) => !g || n !== g.name)) },
      { name: "chatPrefix", label: "Chat prefix", value: g ? g.chatPrefix || "" : "", maxlength: 32, placeholder: "[VIP]", hint: "shown before member names by BetterChat; empty for none" },
      { name: "chatColor", label: "Prefix color", type: "color", value: normColor(g && g.chatColor) }
    ].filter(Boolean);
    root.appendChild(h("h1", { text: "Groups & permissions" }));
    if (canRole("admin")) {
      root.appendChild(h("div", { class: "toolbar" }, h("button", { class: "primary", text: "New group", onclick: async () => {
        const v = await formDialog("New group", groupFields(null), "Create");
        if (!v) return;
        await act(api("POST", "/api/groups", v), "Group created").catch(() => {});
        route();
      } })));
    }
    for (const g of groups.items) {
      const card = h("div", { class: "card" });
      const head = h("div", { class: "toolbar" },
        h("h2", { text: g.name }),
        h("span", { class: "muted", text: g.title + ", rank " + g.rank + (g.parent ? ", inherits " + g.parent : "") + ", " + g.members + " members" + (g.builtIn ? ", built-in" : "") }),
        prefixChip(g),
        h("span", { class: "grow" }));
      if (canRole("admin")) {
        head.appendChild(h("button", { class: "small", text: "Edit", onclick: async () => {
          const v = await formDialog("Edit " + g.name, groupFields(g));
          if (!v) return;
          await act(api("PUT", "/api/groups/" + encodeURIComponent(g.name), v), "Saved").catch(() => {});
          route();
        } }));
        head.appendChild(h("button", { class: "small", text: "Grant", onclick: async () => {
          const v = await formDialog("Grant permission to " + g.name, [{ name: "permission", label: "Permission", type: "select", options: perms.items.map((p) => p.name).concat(["*"]) }], "Grant");
          if (!v) return;
          await act(api("POST", "/api/groups/" + encodeURIComponent(g.name) + "/permissions", { permission: v.permission, granted: true }), "Granted").catch(() => {});
          route();
        } }));
        if (!g.builtIn) {
          head.appendChild(h("button", { class: "small danger", text: "Delete", onclick: async () => {
            if (!(await confirmDialog("Delete group " + g.name + "? Members lose its permissions.", "Delete"))) return;
            await act(api("DELETE", "/api/groups/" + encodeURIComponent(g.name)), "Deleted").catch(() => {});
            route();
          } }));
        }
      }
      card.appendChild(head);
      const inherited = g.effective.filter((p) => g.permissions.indexOf(p) < 0);
      card.appendChild(h("div", { class: "toolbar" },
        g.permissions.length ? g.permissions.map((p) => h("span", { class: "mono" }, p + " ",
          canRole("admin") ? h("button", { class: "small", text: "revoke", onclick: async () => {
            await act(api("POST", "/api/groups/" + encodeURIComponent(g.name) + "/permissions", { permission: p, granted: false }), "Revoked").catch(() => {});
            route();
          } }) : null)) : h("span", { class: "muted", text: "No direct permissions" })));
      if (inherited.length) card.appendChild(h("div", { class: "muted mono", text: "Inherited: " + inherited.join(", ") }));
      root.appendChild(card);
    }
    root.appendChild(h("div", { class: "card" },
      h("h3", { text: "Registered permissions" }),
      dataTable([{ label: "Permission", key: "name", cls: "mono" }, { label: "Plugin", key: "plugin" }], perms.items, { empty: "No plugin has registered permissions" })));
  };

  VIEWS.plugins = async (root, args) => {
    if (args[0] && args[1] === "config") return pluginConfig(root, args[0]);
    const d = await api("GET", "/api/plugins");
    root.appendChild(h("h1", { text: "Plugins" }));
    if (canRole("admin")) root.appendChild(registryCard());
    const call = async (p, a) => {
      await act(api("POST", "/api/plugins/" + encodeURIComponent(p.name) + "/" + a, {}), p.name + ": " + a + " requested").catch(() => {});
      setTimeout(route, 600);
    };
    for (const p of d.items) {
      const card = h("div", { class: "card" });
      const head = h("div", { class: "toolbar" },
        h("h2", { text: p.name }),
        h("span", { class: "muted", text: "v" + p.version + " by " + p.author + ", " + p.kind + ", " + p.file }),
        h("span", { class: stateClass(p.state), text: p.state }),
        h("span", { class: "grow" }));
      if (canRole("admin")) {
        if (p.state === "Loaded") {
          head.appendChild(h("button", { class: "small", text: "Reload", onclick: () => call(p, "reload") }));
          head.appendChild(h("button", { class: "small", text: "Unload", onclick: () => call(p, "unload") }));
        } else {
          head.appendChild(h("button", { class: "small", text: "Load", onclick: () => call(p, "load") }));
        }
        head.appendChild(h("a", { href: "#/plugins/" + encodeURIComponent(p.name) + "/config", text: "Config" }));
      }
      card.appendChild(head);
      if (p.description) card.appendChild(h("p", { text: p.description }));
      if (p.lastError) card.appendChild(h("pre", { class: "output st-bad", text: p.lastError }));
      card.appendChild(h("div", { class: "muted", text: "Loaded " + (fmtTime(p.loadedAt) || "never") + ", load count " + p.loadCount +
        (p.dependencies && p.dependencies.length ? ", depends on " + p.dependencies.join(", ") : "") +
        (p.commands.length ? ", commands " + p.commands.join(" ") : "") }));
      if (p.hooks.length) {
        card.appendChild(dataTable([
          { label: "Hook", key: "hook", cls: "mono" },
          { label: "Priority", key: "priority", align: "right" },
          { label: "Calls", render: (r) => fmtNumber(r.calls), align: "right" },
          { label: "Avg ms", key: "avgMs", align: "right" },
          { label: "Max ms", key: "maxMs", align: "right" },
          { label: "Total ms", key: "totalMs", align: "right" },
          { label: "Failures", render: (r) => r.failures ? h("span", { class: "st-bad", text: String(r.failures) }) : "0", align: "right" },
          { label: "", render: (r) => r.suspended ? h("span", { class: "st-bad", text: "suspended" }) : "" }
        ], p.hooks));
      }
      root.appendChild(card);
    }
    if (!d.items.length) root.appendChild(h("p", { class: "muted", text: "No plugins found in the plugins and native folders." }));
  };

  // Plugin registry: install and update plugins from a registry index (HTTPS, SHA-256 checked on the server).
  function registryCard() {
    const card = h("div", { class: "card" });
    const body = h("div");
    const head = h("div", { class: "toolbar" }, h("h2", { text: "Plugin registry" }), h("span", { class: "grow" }));
    card.appendChild(head);
    card.appendChild(body);
    let open = false;
    const toggle = h("button", { class: "small", text: "Show", onclick: () => { open = !open; toggle.textContent = open ? "Hide" : "Show"; if (open) load(); else clear(body); } });
    head.appendChild(toggle);
    async function load() {
      clear(body);
      body.appendChild(h("p", { class: "muted", text: "Loading the registry index..." }));
      const d = await api("GET", "/api/registry").catch((e) => ({ error: e.message }));
      clear(body);
      if (canRole("owner")) {
        const url = h("input", { type: "url", placeholder: "https://example.com/betterrusted-registry.json", value: (d && d.url) || "" });
        body.appendChild(h("div", { class: "toolbar" }, h("span", { text: "Index URL" }), url, h("button", { class: "small", text: "Save", onclick: async () => {
          await act(api("PUT", "/api/registry", { url: url.value.trim() }), "Registry URL saved").catch(() => {});
          load();
        } })));
      }
      if (d.error) { body.appendChild(h("div", { class: "banner bad", text: d.error })); return; }
      if (!d.url) { body.appendChild(h("p", { class: "muted", text: "No registry configured." + (canRole("owner") ? " Enter the URL of a registry index above." : "") })); return; }
      for (const problem of d.problems || []) body.appendChild(h("div", { class: "banner", text: "Index entry skipped: " + problem }));
      body.appendChild(dataTable([
        { label: "Plugin", key: "name" },
        { label: "Kind", key: "kind" },
        { label: "Version", key: "version" },
        { label: "Installed", render: (r) => r.installedVersion || "-" },
        { label: "Description", key: "description" },
        { label: "", render: (r) => canRole("owner") && (!r.installedVersion || r.updateAvailable) ? h("button", {
          class: "small primary", text: r.installedVersion ? "Update" : "Install",
          onclick: async () => {
            if (!await confirmDialog((r.installedVersion ? "Update " : "Install ") + r.name + " " + r.version + " by " + (r.author || "unknown") + "?", "Install")) return;
            await act(api("POST", "/api/registry/install", { name: r.name }), r.name + " installed; it loads in a few seconds").catch(() => {});
            setTimeout(route, 2000);
          } }) : "" }
      ], d.plugins, { empty: "The registry lists no plugins" }));
    }
    return card;
  }

  // Inventory of a player who is on the server (online or sleeping): view for moderators, edit and give for admins.
  function inventoryCard(steamId) {
    const card = h("div", { class: "card" }, h("h3", { text: "Inventory" }));
    const body = h("div", null, h("p", { class: "muted", text: "Loading..." }));
    card.appendChild(body);
    const base = "/api/players/" + encodeURIComponent(steamId) + "/inventory";
    async function load() {
      const d = await api("GET", base).catch((e) => ({ error: e.message }));
      clear(body);
      if (d.error) { body.appendChild(h("p", { class: "muted", text: d.error })); return; }
      if (!d.present) { body.appendChild(h("p", { class: "muted", text: "The player is not on the server (neither online nor sleeping)." })); return; }
      for (const [key, label] of [["wear", "Clothing"], ["belt", "Belt"], ["main", "Main"]]) {
        body.appendChild(h("h4", { text: label }));
        body.appendChild(dataTable([
          { label: "Slot", key: "slot", align: "right" },
          { label: "Item", key: "item", cls: "mono" },
          { label: "Amount", render: (r) => canRole("admin") ? amountEditor(key, r) : String(r.amount), align: "right" },
          { label: "Skin", key: "skin", cls: "mono" }
        ], d[key], { empty: "Empty" }));
      }
      if (canRole("admin")) {
        const item = h("input", { type: "text", placeholder: "shortname, e.g. rifle.ak" });
        const amount = h("input", { type: "number", value: "1", min: "1" });
        const where = h("select", null, ["main", "belt", "wear"].map((c) => h("option", { value: c, text: c })));
        body.appendChild(h("div", { class: "toolbar" }, item, amount, where, h("button", { class: "small primary", text: "Give", onclick: async () => {
          const r = await act(api("POST", base + "/give", { item: item.value.trim(), amount: parseInt(amount.value, 10) || 1, container: where.value }), "Given").catch(() => null);
          if (r && r.fitted === false) toast("Inventory full: the item was dropped at the player's feet");
          load();
        } })));
      }
    }
    function amountEditor(container, r) {
      const input = h("input", { type: "number", value: String(r.amount), min: "0", max: String(r.maxStack || 1000000), class: "narrow" });
      return h("span", null, input, h("button", { class: "small", text: "Set", onclick: async () => {
        const n = parseInt(input.value, 10);
        if (isNaN(n) || n < 0) return;
        if (n === 0 && !await confirmDialog("Remove " + r.item + " from slot " + r.slot + "?", "Remove")) return;
        await act(api("POST", base + "/set", { container, slot: r.slot, amount: n }), "Updated").catch(() => {});
        load();
      } }));
    }
    load();
    return card;
  }

  // Live map: rendered world map with players (refreshed every 3 s), plugin zone markers and monuments.
  VIEWS.map = async (root) => {
    root.appendChild(h("h1", { text: "Live map" }));
    const info = h("p", { class: "muted", text: "Rendering the map (first time only, takes a few seconds)..." });
    root.appendChild(info);
    const d = await api("GET", "/api/map");
    const img = new Image();
    img.src = d.image;
    await new Promise((resolve) => { img.onload = resolve; img.onerror = resolve; });
    const canvas = h("canvas", { class: "live-map" });
    canvas.width = img.naturalWidth || d.width;
    canvas.height = img.naturalHeight || d.height;
    const toggles = { players: true, zones: true, monuments: true };
    const bar = h("div", { class: "toolbar" }, Object.keys(toggles).map((k) => {
      const box = h("input", { type: "checkbox" });
      box.checked = true;
      box.onchange = () => { toggles[k] = box.checked; draw(); };
      return h("label", { class: "cfg-check" }, box, " " + k);
    }));
    const list = h("div");
    root.appendChild(bar);
    root.appendChild(h("div", { class: "map-wrap" }, canvas));
    root.appendChild(list);
    const ctx2 = canvas.getContext("2d");
    const size = d.worldSize;
    const px = (x) => (x + size / 2) / size * canvas.width;
    const pz = (z) => (size / 2 - z) / size * canvas.height;
    const scale = canvas.width / size;
    let state = { players: [], markers: [], monuments: [] };
    function draw() {
      ctx2.drawImage(img, 0, 0, canvas.width, canvas.height);
      if (toggles.zones) {
        for (const m of state.markers) {
          ctx2.globalAlpha = Math.max(0.15, Math.min(0.6, m.alpha * 2));
          ctx2.fillStyle = m.color;
          ctx2.beginPath();
          ctx2.arc(px(m.x), pz(m.z), Math.max(2, m.radius * scale), 0, Math.PI * 2);
          ctx2.fill();
        }
        ctx2.globalAlpha = 1;
      }
      ctx2.font = "12px sans-serif";
      if (toggles.monuments) {
        ctx2.fillStyle = "#f2f2f2";
        for (const m of state.monuments) {
          ctx2.fillText(m.name, px(m.x) + 4, pz(m.z) - 4);
        }
      }
      if (toggles.players) {
        for (const p of state.players) {
          const x = px(p.x), y = pz(p.z);
          ctx2.fillStyle = p.dead ? "#888" : "#ffd23f";
          ctx2.beginPath();
          ctx2.arc(x, y, 5, 0, Math.PI * 2);
          ctx2.fill();
          const a = (p.yaw - 90) * Math.PI / 180;
          ctx2.strokeStyle = "#ffd23f";
          ctx2.beginPath();
          ctx2.moveTo(x, y);
          ctx2.lineTo(x + Math.cos(a) * 12, y + Math.sin(a) * 12);
          ctx2.stroke();
          ctx2.fillStyle = "#fff";
          ctx2.fillText(p.name, x + 7, y + 4);
        }
      }
    }
    async function load() {
      state = await api("GET", "/api/map/state");
      info.textContent = "World size " + size + " m, " + state.players.length + " player(s) online, " + state.markers.length + " zone marker(s). Updates every 3 seconds.";
      draw();
      clear(list);
      list.appendChild(dataTable([
        { label: "Player", render: (r) => h("a", { href: "#/players/" + r.steamId, text: r.name }) },
        { label: "Position", render: (r) => Math.round(r.x) + ", " + Math.round(r.z), cls: "mono" },
        { label: "", render: (r) => r.dead ? "dead" : "" }
      ], state.players, { empty: "Nobody online" }));
    }
    await load();
    const timer = setInterval(() => load().catch(() => {}), 3000);
    onCleanup(() => clearInterval(timer));
  };

  VIEWS.wipes = async (root) => {
    root.appendChild(h("h1", { text: "Scheduled wipes" }));
    const body = h("div");
    root.appendChild(body);
    async function load() {
      const d = await api("GET", "/api/wipes");
      clear(body);
      body.appendChild(h("p", { class: "muted", text: "Players get a " + Math.round(d.noticeSeconds / 60) + "-minute countdown. At the time the server saves and quits; " +
        "the updater moves the map and save files (and blueprints for a full wipe) to the backups folder, sets the seed and starts the server again. Nothing is deleted." }));
      if (!d.supported) body.appendChild(h("div", { class: "banner bad", text: "Automatic wipes need a Windows server (updater.ps1)." }));
      body.appendChild(dataTable([
        { label: "When", render: (r) => fmtTime(r.at), cls: "nowrap" },
        { label: "Type", key: "type" },
        { label: "Seed", key: "seed", cls: "mono" },
        { label: "State", render: (r) => h("span", { class: r.state === "failed" || r.state === "missed" ? "st-bad" : r.state === "done" ? "st-ok" : "st-warn", text: r.state }) },
        { label: "Note", render: (r) => r.message || "" },
        { label: "", render: (r) => canRole("owner") && (r.state === "scheduled" || r.state === "announced") ? h("button", { class: "small", text: "Cancel", onclick: async () => {
          if (!await confirmDialog("Cancel the " + r.type + " wipe at " + fmtTime(r.at) + "?", "Cancel wipe")) return;
          await act(api("DELETE", "/api/wipes/" + encodeURIComponent(r.id)), "Wipe cancelled").catch(() => {});
          load();
        } }) : "" }
      ], d.wipes, { empty: "No wipes scheduled" }));
      if (!canRole("owner")) return;
      const at = h("input", { type: "datetime-local" });
      const type = h("select", null, h("option", { value: "map", text: "Map wipe" }), h("option", { value: "full", text: "Full wipe (map + blueprints)" }));
      const seed = h("select", null, ["random", "next", "keep", "custom"].map((s) => h("option", { value: s, text: s === "next" ? "next from seed list" : s === "keep" ? "keep current seed" : s })));
      const custom = h("input", { type: "number", min: "1", max: "2147483647", placeholder: "seed", class: "narrow hidden" });
      seed.onchange = () => custom.classList.toggle("hidden", seed.value !== "custom");
      body.appendChild(h("h2", { text: "Schedule a wipe" }));
      body.appendChild(h("div", { class: "toolbar" }, at, type, seed, custom, h("button", { class: "primary small", text: "Schedule", onclick: async () => {
        if (!at.value) { toast("Pick a date and time", true); return; }
        const when = new Date(at.value);
        const s = seed.value === "custom" ? String(parseInt(custom.value, 10) || "") : seed.value;
        if (!await confirmDialog(type.options[type.selectedIndex].text + " on " + when.toLocaleString() + " with seed " + s + "?", "Schedule")) return;
        await act(api("POST", "/api/wipes", { at: when.toISOString(), type: type.value, seed: s }), "Wipe scheduled").catch(() => {});
        load();
      } })));
      const seeds = h("textarea", { class: "cfg-json", value: d.seeds.join("\n"), placeholder: "one seed per line" });
      body.appendChild(h("h2", { text: "Seed list (used by \"next\")" }));
      body.appendChild(seeds);
      body.appendChild(h("div", { class: "toolbar" }, h("button", { class: "small", text: "Save seed list", onclick: async () => {
        const list = seeds.value.split(/\s+/).filter((x) => x).map((x) => parseInt(x, 10));
        if (list.some((n) => isNaN(n) || n < 1 || n > 2147483647)) { toast("Seeds must be numbers from 1 to 2147483647", true); return; }
        await act(api("PUT", "/api/wipes/seeds", { seeds: list }), "Seed list saved").catch(() => {});
        load();
      } })));
    }
    await load();
  };

  function fmtBytes(v) {
    if (!v) return "0";
    if (v < 1024) return v + " B";
    if (v < 1048576) return (v / 1024).toFixed(1) + " KB";
    return (v / 1048576).toFixed(1) + " MB";
  }

  VIEWS.profiler = async (root) => {
    root.appendChild(h("h1", { text: "Profiler" }));
    const intro = h("p", { class: "muted" });
    const toolbar = h("div", { class: "toolbar" });
    const summary = h("div");
    const detail = h("div");
    root.appendChild(intro);
    root.appendChild(toolbar);
    root.appendChild(summary);
    root.appendChild(detail);
    let paused = false;
    const pauseBtn = h("button", { class: "small", text: "Pause", onclick: () => { paused = !paused; pauseBtn.textContent = paused ? "Resume" : "Pause"; } });
    toolbar.appendChild(pauseBtn);
    if (canRole("admin")) {
      toolbar.appendChild(h("button", { class: "small", text: "Reset counters", onclick: async () => { await api("POST", "/api/profiler/reset"); await load(); } }));
    }
    const ms = (v) => (v === 0 ? "0" : v < 0.01 ? v.toFixed(4) : v.toFixed(2));
    const warn = (r) => r.warning ? h("span", { class: "st-bad", text: r.warning }) : (r.suspended ? h("span", { class: "st-bad", text: "suspended" }) : "");
    async function load() {
      const d = await api("GET", "/api/profiler");
      intro.textContent = "Main-thread time spent in each plugin. \"Last minute\" columns cover the last " + d.windowSeconds +
        " seconds; a source is flagged above " + d.budgetMsPerSecond + " ms per second or for a single call over " + d.slowCallMs +
        " ms. Allocation tracking: " + (d.allocations ? "on" : "not supported by the server runtime") + ".";
      clear(summary);
      summary.appendChild(h("h2", { text: "By plugin" }));
      summary.appendChild(dataTable([
        { label: "Plugin", key: "plugin" },
        { label: "Last minute ms", render: (r) => ms(r.recentMs), align: "right" },
        { label: "ms/s", render: (r) => ms(r.recentMs / d.windowSeconds), align: "right" },
        { label: "Calls (1 min)", render: (r) => fmtNumber(r.recentCalls), align: "right" },
        { label: "Max ms (1 min)", render: (r) => ms(r.recentMaxMs), align: "right" },
        { label: "Total ms", render: (r) => ms(r.totalMs), align: "right" },
        { label: "Allocated", render: (r) => d.allocations ? fmtBytes(r.allocated) : "n/a", align: "right" },
        { label: "Failures", render: (r) => r.failures ? h("span", { class: "st-bad", text: String(r.failures) }) : "0", align: "right" },
        { label: "", render: warn }
      ], d.plugins, { empty: "No plugin has run any hook, timer or command yet" }));
      const w = d.watchdog;
      summary.appendChild(h("h2", { text: "Watchdog" }));
      summary.appendChild(h("p", { class: "muted", text: w.enabled
        ? "Unloads a plugin after " + w.failureLimit + " exceptions within 10 seconds, or " + w.overrunLimit + " calls longer than " + w.overrunMs +
          " ms within " + w.overrunWindowMinutes + " minutes. Load it again from the Plugins page after fixing it."
        : "Disabled." }));
      if (w.events.length) {
        summary.appendChild(dataTable([
          { label: "Time", render: (r) => fmtTime(r.at), cls: "nowrap" },
          { label: "Plugin", key: "plugin" },
          { label: "Reason", key: "reason" }
        ], w.events));
      }
      clear(detail);
      detail.appendChild(h("h2", { text: "By hook, timers and commands" }));
      detail.appendChild(dataTable([
        { label: "Plugin", key: "plugin" },
        { label: "Source", key: "source", cls: "mono" },
        { label: "Last minute ms", render: (r) => ms(r.recentMs), align: "right" },
        { label: "Calls (1 min)", render: (r) => fmtNumber(r.recentCalls), align: "right" },
        { label: "Avg ms", render: (r) => ms(r.avgMs), align: "right" },
        { label: "Max ms", render: (r) => ms(r.maxMs), align: "right" },
        { label: "Calls", render: (r) => fmtNumber(r.calls), align: "right" },
        { label: "Allocated (1 min)", render: (r) => d.allocations ? fmtBytes(r.recentAllocated) : "n/a", align: "right" },
        { label: "", render: warn }
      ], d.rows));
    }
    await load();
    const timer = setInterval(() => { if (!paused) load().catch(() => {}); }, 5000);
    onCleanup(() => clearInterval(timer));
  };

  // Builds an editable form for a JSON value. The schema (JSON Schema subset: type, title, description, enum, minimum,
  // maximum, properties, items, format "color") is optional; without it the form follows the current values.
  function configForm(value, schema, label) {
    schema = schema || {};
    const type = schema.type || (Array.isArray(value) ? "array" : value === null ? "null" : typeof value);
    const title = schema.title || label;
    const describe = (el) => schema.description ? h("div", { class: "cfg-row" }, el, h("div", { class: "muted small", text: schema.description })) : el;
    if (type === "object") {
      const keys = Object.keys(Object.assign({}, schema.properties || {}, value || {}));
      const children = keys.map((k) => {
        const props = (schema.properties || {})[k] || {};
        const v = value && k in value ? value[k] : (props.default !== undefined ? props.default : null);
        return [k, configForm(v, props, k)];
      });
      const body = h("div", { class: "cfg-fields" }, children.map((c) => c[1].el));
      const el = label === undefined ? body : h("fieldset", { class: "cfg-group" }, h("legend", { text: title }), schema.description ? h("p", { class: "muted small", text: schema.description }) : null, body);
      return { el, get: () => { const o = {}; for (const [k, f] of children) o[k] = f.get(); return o; } };
    }
    if (type === "boolean") {
      const box = h("input", { type: "checkbox" });
      box.checked = !!value;
      return { el: describe(h("label", { class: "cfg-check" }, box, " " + title)), get: () => box.checked };
    }
    if (type === "number" || type === "integer") {
      const input = h("input", { type: "number", step: type === "integer" ? "1" : "any", value: value === null || value === undefined ? "" : String(value) });
      if (schema.minimum !== undefined) input.min = schema.minimum;
      if (schema.maximum !== undefined) input.max = schema.maximum;
      return {
        el: describe(h("label", { class: "cfg-field" }, h("span", { text: title }), input)),
        get: () => {
          const n = type === "integer" ? parseInt(input.value, 10) : parseFloat(input.value);
          return isNaN(n) ? value : n;
        }
      };
    }
    if (type === "string") {
      let input;
      if (Array.isArray(schema.enum)) {
        input = h("select", null, schema.enum.map((o) => h("option", { value: o, text: o })));
        input.value = value === null || value === undefined ? schema.enum[0] : value;
      } else if (schema.format === "color" || /^#[0-9a-fA-F]{6}$/.test(value || "")) {
        input = h("input", { type: "color", value: value || "#ffffff" });
      } else {
        input = h("input", { type: "text", value: value === null || value === undefined ? "" : value });
      }
      return { el: describe(h("label", { class: "cfg-field" }, h("span", { text: title }), input)), get: () => input.value };
    }
    if (type === "array" && (value || []).every((x) => x === null || ["string", "number", "boolean"].includes(typeof x)) &&
        (!schema.items || ["string", "number", "integer", "boolean"].includes(schema.items.type))) {
      const kind = (schema.items && schema.items.type) || (value && value.length ? typeof value[0] : "string");
      const list = h("div", { class: "cfg-list" });
      const rows = [];
      const addRow = (v) => {
        const f = configForm(v, Object.assign({ type: kind === "number" ? "number" : kind }, schema.items || {}), "");
        const row = h("div", { class: "cfg-list-row" }, f.el, h("button", { class: "small", text: "Remove", onclick: () => { row.remove(); rows.splice(rows.indexOf(f), 1); } }));
        rows.push(f);
        list.appendChild(row);
      };
      (value || []).forEach(addRow);
      const add = h("button", { class: "small", text: "Add", onclick: () => addRow(kind === "number" || kind === "integer" ? 0 : kind === "boolean" ? false : "") });
      return { el: describe(h("div", { class: "cfg-field" }, h("span", { text: title }), list, add)), get: () => rows.map((f) => f.get()) };
    }
    // Arrays of objects, nulls and anything else: edit that part as JSON.
    const area = h("textarea", { class: "cfg-json", spellcheck: "false", value: JSON.stringify(value, null, 2) });
    return {
      el: describe(h("label", { class: "cfg-field" }, h("span", { text: title + " (JSON)" }), area)),
      get: () => { try { return JSON.parse(area.value); } catch (e) { throw new Error(title + ": " + e.message); } }
    };
  }

  async function pluginConfig(root, name) {
    const d = await api("GET", "/api/plugins/" + encodeURIComponent(name) + "/config");
    const area = h("textarea", { spellcheck: "false", value: d.text });
    const err = h("div", { class: "error" });
    const formHost = h("div", { class: "cfg-form" });
    let form = null;
    let mode = "form";
    root.appendChild(h("p", null, h("a", { href: "#/plugins", text: "Plugins" })));
    root.appendChild(h("h1", { text: name + " configuration" }));
    root.appendChild(h("p", { class: "muted", text: d.path + (d.schema ? " (form from " + name + ".schema.json)" : "") }));
    if (d.schemaError) root.appendChild(h("div", { class: "banner bad", text: "Schema ignored: " + d.schemaError }));
    if (!d.exists) root.appendChild(h("div", { class: "banner", text: "No config file exists yet. Saving creates it." }));
    const buildForm = () => {
      clear(formHost);
      try {
        form = configForm(JSON.parse(area.value || "{}"), d.schema || null);
        formHost.appendChild(form.el);
        return true;
      } catch (e) {
        err.textContent = "Cannot show the form: " + e.message;
        return false;
      }
    };
    const tabForm = h("button", { class: "small", text: "Form" });
    const tabJson = h("button", { class: "small", text: "JSON" });
    const show = (m) => {
      err.textContent = "";
      if (m === "json" && mode === "form" && form) {
        try { area.value = JSON.stringify(form.get(), null, 2); } catch (e) { err.textContent = e.message; return; }
      }
      if (m === "form" && !buildForm()) m = "json";
      mode = m;
      formHost.classList.toggle("hidden", m !== "form");
      area.classList.toggle("hidden", m !== "json");
      tabForm.classList.toggle("primary", m === "form");
      tabJson.classList.toggle("primary", m === "json");
    };
    tabForm.onclick = () => show("form");
    tabJson.onclick = () => show("json");
    root.appendChild(h("div", { class: "toolbar" }, tabForm, tabJson));
    root.appendChild(formHost);
    root.appendChild(area);
    root.appendChild(err);
    show("form");
    root.appendChild(h("div", { class: "toolbar" },
      h("button", { class: "primary", text: "Save", onclick: async () => {
        err.textContent = "";
        let text = area.value;
        if (mode === "form") {
          try { text = JSON.stringify(form.get(), null, 2); area.value = text; } catch (e) { err.textContent = e.message; return; }
        }
        const r = await act(api("PUT", "/api/plugins/" + encodeURIComponent(name) + "/config", { text }), "Saved").catch(() => null);
        if (r && r.reloadRequired && (await confirmDialog("Reload " + name + " to apply the new config?", "Reload"))) {
          await act(api("POST", "/api/plugins/" + encodeURIComponent(name) + "/reload", {}), "Reload requested").catch(() => {});
        }
      } }),
      h("button", { text: "Format JSON", onclick: () => {
        try { area.value = JSON.stringify(JSON.parse(area.value), null, 2); err.textContent = ""; } catch (e) { err.textContent = "Cannot format: " + e.message; }
      } })));
  }


  function liveStream(path, eventName, onData, statusEl) {
    let es = null;
    let stopped = false;
    function open() {
      es = new EventSource(path);
      es.addEventListener(eventName, (ev) => {
        try { onData(JSON.parse(ev.data)); } catch (e) { /* ignore malformed event */ }
      });
      es.addEventListener("open", () => { statusEl.textContent = "live"; statusEl.className = "st-ok"; });
      es.addEventListener("error", () => {
        statusEl.textContent = "reconnecting";
        statusEl.className = "st-warn";
        if (es.readyState === EventSource.CLOSED && !stopped) setTimeout(open, 5000);
      });
    }
    open();
    onCleanup(() => { stopped = true; if (es) es.close(); });
  }

  function appendLine(log, node) {
    const atBottom = log.scrollTop + log.clientHeight >= log.scrollHeight - 30;
    log.appendChild(node);
    while (log.childNodes.length > 1000) log.removeChild(log.firstChild);
    if (atBottom) log.scrollTop = log.scrollHeight;
  }

  function historyPanel(path, columns, filters) {
    const st = { q: "", page: 1, extra: {} };
    const table = h("div");
    const bar = h("div", { class: "toolbar" }, searchBox("", "Search", (q) => { st.q = q; st.page = 1; load(); }), filters ? filters(st, () => { st.page = 1; load(); }) : null);
    async function load() {
      const d = await api("GET", path + qs(Object.assign({ q: st.q, page: st.page, size: 50 }, st.extra)));
      clear(table).appendChild(dataTable(columns, d.items));
      table.appendChild(pager(st.page, 50, d.total, (p) => { st.page = p; load(); }));
    }
    load().catch((e) => clear(table).appendChild(h("div", { class: "banner bad", text: e.message })));
    return h("div", null, bar, table);
  }

  VIEWS.console = async (root) => {
    const tabs = h("div", { class: "tabs" });
    const pane = h("div");
    root.appendChild(h("h1", { text: "Console" }));
    root.appendChild(tabs);
    root.appendChild(pane);
    const status = h("span", { class: "st-warn", text: "connecting" });
    const log = h("div", { class: "log" });
    const output = h("pre", { class: "output hidden" });
    const live = h("div", null, h("div", { class: "toolbar" }, h("span", { class: "muted", text: "Live log:" }), status), log);
    if (canRole("admin")) {
      const history = [];
      let pos = 0;
      const input = h("input", { placeholder: "Console command", autocomplete: "off", maxlength: 1000 });
      input.addEventListener("keydown", (e) => {
        if (e.key === "ArrowUp" && pos > 0) { pos--; input.value = history[pos]; e.preventDefault(); }
        if (e.key === "ArrowDown" && pos < history.length) { pos++; input.value = history[pos] || ""; e.preventDefault(); }
      });
      const form = h("form", { class: "cmdline" }, input, h("button", { class: "primary", type: "submit", text: "Run" }));
      form.addEventListener("submit", async (e) => {
        e.preventDefault();
        const cmd = input.value.trim();
        if (!cmd) return;
        history.push(cmd);
        pos = history.length;
        input.value = "";
        try {
          const r = await act(api("POST", "/api/console", { command: cmd }));
          output.textContent = "> " + cmd + "\n" + (r.output || "(no output)");
          output.classList.remove("hidden");
        } catch (err) { /* toast shown */ }
      });
      live.appendChild(form);
      live.appendChild(output);
    }
    liveStream("/api/stream/console", "log", (e) => {
      appendLine(log, h("div", { class: "line lv-" + e.level },
        h("span", { class: "t", text: fmtTime(e.t) }), h("span", { class: "src", text: e.source }), e.message));
    }, status);
    const historyCols = [
      { label: "Time", render: (r) => fmtTime(r.created_at), cls: "nowrap" },
      { label: "Level", render: (r) => h("span", { class: r.level === "ERROR" ? "st-bad" : r.level === "WARNING" ? "st-warn" : null, text: r.level }) },
      { label: "Source", key: "source" },
      { label: "Message", key: "message", cls: "mono" }
    ];
    const levelFilter = (st, reload) => h("select", { onchange: (e) => { st.extra.level = e.target.value; reload(); } },
      ["", "INFO", "WARNING", "ERROR"].map((l) => h("option", { value: l, text: l || "all levels" })));
    function show(which) {
      clear(tabs);
      tabs.appendChild(h("button", { class: which === "live" ? "active" : null, text: "Live", onclick: () => show("live") }));
      tabs.appendChild(h("button", { class: which === "history" ? "active" : null, text: "History", onclick: () => show("history") }));
      clear(pane).appendChild(which === "live" ? live : historyPanel("/api/console/history", historyCols, levelFilter));
    }
    show("live");
  };

  VIEWS.chat = async (root) => {
    const tabs = h("div", { class: "tabs" });
    const pane = h("div");
    root.appendChild(h("h1", { text: "Chat" }));
    root.appendChild(tabs);
    root.appendChild(pane);
    const status = h("span", { class: "st-warn", text: "connecting" });
    const log = h("div", { class: "log" });
    const live = h("div", null, h("div", { class: "toolbar" }, h("span", { class: "muted", text: "Live chat:" }), status), log);
    liveStream("/api/stream/chat", "chat", (c) => {
      appendLine(log, h("div", { class: c.blocked ? "line blocked" : "line" },
        h("span", { class: "t", text: fmtTime(c.t) }),
        h("span", { class: "src", text: "[" + c.channel + "]" }),
        h("a", { href: "#/players/" + c.steamId, text: c.name }), ": ", c.message));
    }, status);
    const cols = [
      { label: "Time", render: (r) => fmtTime(r.created_at), cls: "nowrap" },
      { label: "Player", render: (r) => h("a", { href: "#/players/" + r.steam_id, text: r.name }) },
      { label: "Channel", key: "channel" },
      { label: "Message", render: (r) => r.blocked ? h("span", { class: "muted", text: r.message + " (blocked)" }) : r.message }
    ];
    const idFilter = (st, reload) => {
      const input = h("input", { placeholder: "SteamID", class: "mono", maxlength: 20 });
      input.addEventListener("change", () => { st.extra.steamId = input.value.trim(); reload(); });
      return input;
    };
    function show(which) {
      clear(tabs);
      tabs.appendChild(h("button", { class: which === "live" ? "active" : null, text: "Live", onclick: () => show("live") }));
      tabs.appendChild(h("button", { class: which === "history" ? "active" : null, text: "History", onclick: () => show("history") }));
      clear(pane).appendChild(which === "live" ? live : historyPanel("/api/chat", cols, idFilter));
    }
    show("live");
  };

  VIEWS.audit = async (root) => {
    root.appendChild(h("h1", { text: "Audit log" }));
    const filters = (st, reload) => {
      const user = h("input", { placeholder: "Admin user", maxlength: 64 });
      const action = h("input", { placeholder: "Action, e.g. player.ban", maxlength: 64 });
      user.addEventListener("change", () => { st.extra.user = user.value.trim(); reload(); });
      action.addEventListener("change", () => { st.extra.action = action.value.trim(); reload(); });
      return [user, action];
    };
    root.appendChild(historyPanel("/api/audit", [
      { label: "Time", render: (r) => fmtTime(r.created_at), cls: "nowrap" },
      { label: "Admin", key: "admin_username" },
      { label: "IP", key: "ip", cls: "mono" },
      { label: "Action", key: "action", cls: "mono" },
      { label: "Target", key: "target" },
      { label: "Details", key: "payload", cls: "mono" }
    ], filters));
  };

  VIEWS.admins = async (root) => {
    const d = await api("GET", "/api/admins");
    root.appendChild(h("h1", { text: "Admin users" }));
    root.appendChild(h("div", { class: "toolbar" }, h("button", { class: "primary", text: "New admin", onclick: async () => {
      const v = await formDialog("New admin user", [
        { name: "username", label: "Username", required: true, maxlength: 64 },
        { name: "role", label: "Role", type: "select", options: ROLES, value: "moderator" },
        { name: "password", label: "Initial password", type: "password", required: true, hint: "The user must change it at first login." }], "Create");
      if (!v) return;
      await act(api("POST", "/api/admins", v), "Created").catch(() => {});
      route();
    } })));
    root.appendChild(h("div", { class: "card" }, dataTable([
      { label: "User", key: "username" },
      { label: "Role", key: "role" },
      { label: "State", render: (u) => u.disabled ? h("span", { class: "st-bad", text: "disabled" })
        : u.lockedUntil && new Date(u.lockedUntil).getTime() > Date.now() ? h("span", { class: "st-warn", text: "locked" })
        : u.mustChangePassword ? h("span", { class: "st-warn", text: "password change pending" }) : h("span", { class: "st-ok", text: "active" }) },
      { label: "Last login", render: (u) => u.lastLoginAt ? fmtTime(u.lastLoginAt) + " from " + (u.lastLoginIp || "?") : "never" },
      { label: "Created", render: (u) => fmtTime(u.createdAt) },
      { label: "", cls: "actions", render: (u) => [
        h("button", { class: "small", text: "Edit", onclick: async () => {
          const v = await formDialog("Edit " + u.username, [
            { name: "role", label: "Role", type: "select", options: ROLES, value: u.role },
            { name: "disabled", label: "Disabled", type: "checkbox", value: u.disabled }]);
          if (!v) return;
          await act(api("PUT", "/api/admins/" + u.id, v), "Saved").catch(() => {});
          route();
        } }),
        h("button", { class: "small", text: "Reset password", onclick: async () => {
          const v = await formDialog("Reset password for " + u.username, [{ name: "password", label: "New password", type: "password", required: true, hint: "The user must change it at next login; their sessions end." }], "Reset");
          if (!v) return;
          await act(api("POST", "/api/admins/" + u.id + "/password", v), "Password reset").catch(() => {});
          route();
        } }),
        u.id === state.user.id ? null : h("button", { class: "small danger", text: "Delete", onclick: async () => {
          if (!(await confirmDialog("Delete admin user " + u.username + "?", "Delete"))) return;
          await act(api("DELETE", "/api/admins/" + u.id), "Deleted").catch(() => {});
          route();
        } })] }
    ], d.items)));
  };

  VIEWS.settings = async (root) => {
    const d = await api("GET", "/api/settings");
    const c = d.config;
    const owner = canRole("owner");
    root.appendChild(h("h1", { text: "Settings" }));
    if (d.restartRequired) root.appendChild(h("div", { class: "banner", text: "Saved settings differ from the running ones. Restart the server to apply items marked restart." }));
    const fields = {};
    const restartMark = () => h("span", { class: "restart", text: "restart" });
    const field = (key, label, value, opts) => {
      opts = opts || {};
      let input;
      if (opts.type === "checkbox") input = h("input", { type: "checkbox", checked: !!value, disabled: owner ? null : true });
      else if (opts.options) input = h("select", { disabled: owner ? null : true }, opts.options.map((o) => h("option", { value: o, text: o, selected: o === value ? true : null })));
      else input = h("input", { type: opts.type || "text", value: value ?? "", step: opts.step || null, placeholder: opts.placeholder || null, autocomplete: opts.type === "password" ? "new-password" : null, disabled: owner ? null : true });
      fields[key] = { input, type: opts.type };
      return opts.type === "checkbox"
        ? h("label", { class: "check" }, input, label, opts.restart ? restartMark() : null)
        : h("label", null, h("span", null, label, opts.restart ? restartMark() : null), input, opts.hint ? h("span", { class: "muted", text: opts.hint }) : null);
    };
    const err = h("div", { class: "error" });
    const form = h("form", { class: "form" },
      h("h3", { text: "Admin panel" }),
      field("admin.enabled", "Enabled", c.admin.enabled, { type: "checkbox", restart: true }),
      field("admin.bind", "Bind address", c.admin.bind, { restart: true }),
      field("admin.port", "Port", c.admin.port, { type: "number", restart: true }),
      field("admin.tls.pfxPath", "TLS certificate (.pfx)", c.admin.tls.pfxPath, { restart: true, hint: "Empty serves plain HTTP." }),
      field("admin.tls.pfxPassword", "TLS certificate password", "", { type: "password", restart: true, placeholder: c.admin.tls.pfxPasswordSet ? "unchanged" : "not set" }),
      h("h3", { text: "MySQL" }),
      field("mysql.host", "Host", c.mysql.host, { restart: true }),
      field("mysql.port", "Port", c.mysql.port, { type: "number", restart: true }),
      field("mysql.database", "Database", c.mysql.database, { restart: true }),
      field("mysql.user", "User", c.mysql.user, { restart: true }),
      field("mysql.password", "Password", "", { type: "password", restart: true, placeholder: c.mysql.passwordSet ? "unchanged" : "not set" }),
      field("mysql.maxPoolSize", "Max pool size", c.mysql.maxPoolSize, { type: "number", restart: true }),
      h("h3", { text: "Runtime" }),
      field("logLevel", "Log level", c.logLevel, { options: ["Debug", "Info", "Warning", "Error"] }),
      field("frameBudgetMs", "Main thread budget per frame (ms)", c.frameBudgetMs, { type: "number", step: "0.1" }),
      field("metricsIntervalSeconds", "Metrics interval (s)", c.metricsIntervalSeconds, { type: "number" }),
      field("historyRetentionDays", "History retention (days)", c.historyRetentionDays, { type: "number" }),
      err,
      owner ? h("div", { class: "actions" }, h("button", { class: "primary", type: "submit", text: "Save" })) : h("p", { class: "muted", text: "Only owners can change settings." }));
    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      err.textContent = "";
      const body = {};
      for (const [key, f] of Object.entries(fields)) {
        let v = f.type === "checkbox" ? f.input.checked : f.input.value;
        if (f.type === "number") v = Number(v);
        if (f.type === "password" && v === "") continue;
        const path = key.split(".");
        let o = body;
        for (let i = 0; i < path.length - 1; i++) o = o[path[i]] = o[path[i]] || {};
        o[path[path.length - 1]] = v;
      }
      try {
        const r = await api("PUT", "/api/settings", body);
        toast(r.restartRequired ? "Saved. Restart required for some changes." : "Saved and applied");
        route();
      } catch (ex) {
        err.textContent = ex.message;
      }
    });
    root.appendChild(h("div", { class: "grid cols-2" },
      h("div", { class: "card" }, form),
      h("div", { class: "card" },
        h("h3", { text: "Status" }),
        h("dl", { class: "kv" },
          h("dt", { text: "Database" }), h("dd", null, h("span", { class: stateClass(d.database.state), text: d.database.state })),
          h("dt", { text: "Endpoint" }), h("dd", { class: "mono", text: d.database.endpoint }),
          d.database.lastError ? [h("dt", { text: "Last error" }), h("dd", { class: "st-bad", text: d.database.lastError })] : null,
          h("dt", { text: "Root" }), h("dd", { class: "mono", text: d.paths.root }),
          h("dt", { text: "C# plugins" }), h("dd", { class: "mono", text: d.paths.plugins }),
          h("dt", { text: "Native plugins" }), h("dd", { class: "mono", text: d.paths.native }),
          h("dt", { text: "Logs" }), h("dd", { class: "mono", text: d.paths.logs })))));
  };

  VIEWS.account = async (root) => {
    root.appendChild(h("h1", { text: "My account" }));
    root.appendChild(h("div", { class: "card" },
      h("dl", { class: "kv" },
        h("dt", { text: "User" }), h("dd", { text: state.user.username }),
        h("dt", { text: "Role" }), h("dd", { text: state.user.role }),
        h("dt", { text: "Last login" }), h("dd", { text: state.user.lastLoginAt ? fmtTime(state.user.lastLoginAt) + " from " + (state.user.lastLoginIp || "?") : "-" }))));
    root.appendChild(h("div", { class: "card" }, h("h2", { text: "Change password" }), passwordForm(() => {}, false)));
  };

  // ---------- boot ----------

  async function boot() {
    runCleanup();
    let s;
    try {
      s = await api("GET", "/api/session");
    } catch (e) {
      clear(app).appendChild(h("div", { class: "login" }, h("div", { class: "card" }, h("h1", { text: "Unavailable" }), h("p", { text: e.message }))));
      return;
    }
    state.dbOnline = s.dbOnline;
    if (!s.authenticated) {
      state.user = null;
      state.csrf = null;
      renderLogin(s.dbOnline ? "" : "The database is offline.");
      return;
    }
    state.user = s.user;
    state.csrf = s.csrf;
    if (s.user.mustChangePassword) {
      renderForcedChange();
      return;
    }
    renderShell();
    route();
  }

  window.addEventListener("hashchange", route);
  boot();
})();
