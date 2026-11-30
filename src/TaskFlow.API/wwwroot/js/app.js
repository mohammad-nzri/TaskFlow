// TaskFlow demo client: a small kanban board on top of the public API.
(() => {
  "use strict";

  const DEMO_USERS = [
    { label: "Admin", email: "admin@taskflow.local", password: "Admin123!" },
    { label: "Sara · Admin", email: "sara@taskflow.local", password: "Demo123!" },
    { label: "David · Member", email: "david@taskflow.local", password: "Demo123!" },
    { label: "Omid · Viewer", email: "omid@taskflow.local", password: "Demo123!" }
  ];
  const COLUMN_COLORS = { Todo: "#94a3b8", InProgress: "#6366f1", Review: "#f59e0b", Done: "#22c55e" };
  const PRIORITIES = ["Low", "Medium", "High", "Urgent"];

  const state = {
    session: JSON.parse(sessionStorage.getItem("taskflow.session") || "null"),
    workspaces: [], workspace: null, projects: [], project: null, board: null, members: [],
    view: "board", hub: null, joinedProject: null, refreshing: null
  };

  const $ = (sel) => document.querySelector(sel);
  const el = (tag, attrs = {}, ...children) => {
    const node = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs)) {
      if (k === "class") node.className = v;
      else if (k === "style") node.style.cssText = v;
      else if (k.startsWith("on")) node.addEventListener(k.slice(2), v);
      else if (v !== false && v != null) node.setAttribute(k, v === true ? "" : v);
    }
    for (const child of children.flat()) {
      if (child != null && child !== false) node.append(child.nodeType ? child : document.createTextNode(String(child)));
    }
    return node;
  };

  // ---- API ---------------------------------------------------------------

  function saveSession(auth) {
    state.session = auth;
    if (auth) sessionStorage.setItem("taskflow.session", JSON.stringify(auth));
    else sessionStorage.removeItem("taskflow.session");
  }

  async function refreshTokens() {
    // One refresh at a time: refresh tokens are single-use, so parallel refreshes would trip reuse detection.
    state.refreshing ??= fetch("/api/auth/refresh", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ refreshToken: state.session?.refreshToken })
    }).then(async (res) => {
      if (!res.ok) throw new Error("Session expired");
      saveSession(await res.json());
    }).finally(() => { state.refreshing = null; });
    return state.refreshing;
  }

  async function api(path, { method = "GET", body, headers = {}, retry = true } = {}) {
    const res = await fetch(path, {
      method,
      headers: {
        ...(body ? { "Content-Type": "application/json" } : {}),
        ...(state.session ? { Authorization: `Bearer ${state.session.accessToken}` } : {}),
        ...headers
      },
      body: body ? JSON.stringify(body) : undefined
    });

    if (res.status === 401 && retry && state.session?.refreshToken) {
      try {
        await refreshTokens();
      } catch {
        signOut();
        throw new Error("Your session has expired.");
      }
      return api(path, { method, body, headers, retry: false });
    }

    if (res.status === 204) return null;
    const data = res.headers.get("content-type")?.includes("json") ? await res.json() : null;
    if (!res.ok) {
      const error = new Error(data?.detail || data?.title || `Request failed (${res.status})`);
      error.status = res.status;
      error.code = data?.code;
      throw error;
    }
    return data;
  }

  const ws = (path = "") => `/api/workspaces/${state.workspace.id}${path}`;

  // ---- UI helpers --------------------------------------------------------

  function toast(message, isError = false) {
    const node = el("div", { class: `toast${isError ? " error" : ""}` }, message);
    $("#toasts").append(node);
    setTimeout(() => node.remove(), 4000);
  }

  const initials = (name) => name.split(/\s+/).map((p) => p[0]).join("").slice(0, 2).toUpperCase();
  const avatar = (user) => user
    ? el("span", { class: "avatar", style: `background:${user.avatarColor}`, title: user.displayName }, initials(user.displayName))
    : el("span", { class: "avatar", style: "background:#cbd5e1", title: "Unassigned" }, "?");
  const label = (l) => el("span", { class: "label", style: `background:${l.color}22;color:${l.color}` }, l.name);
  const formatDate = (iso) => new Date(iso).toLocaleDateString(undefined, { month: "short", day: "numeric" });
  const isOverdue = (task) => task.dueDate && new Date(task.dueDate) < new Date();
  const canEdit = () => ["Editor", "Manager"].includes(state.board?.myRole);

  // ---- Sign in -----------------------------------------------------------

  function showLogin() {
    $("#app").classList.add("hidden");
    $("#login").classList.remove("hidden");
    const list = $("#demo-users");
    list.replaceChildren(...DEMO_USERS.map((u) => el("button", {
      type: "button", class: "chip",
      onclick: () => { $("#login-email").value = u.email; $("#login-password").value = u.password; }
    }, u.label)));
  }

  $("#login-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("#login-error").textContent = "";
    try {
      saveSession(await api("/api/auth/login", {
        method: "POST", retry: false,
        body: { email: $("#login-email").value, password: $("#login-password").value }
      }));
      await start();
    } catch (err) {
      $("#login-error").textContent = err.message;
    }
  });

  async function signOut() {
    if (state.session?.refreshToken) {
      api("/api/auth/logout", { method: "POST", body: { refreshToken: state.session.refreshToken }, retry: false }).catch(() => {});
    }
    saveSession(null);
    if (state.hub) await state.hub.stop().catch(() => {});
    state.hub = null;
    showLogin();
  }
  $("#logout").addEventListener("click", signOut);

  // ---- Workspaces and projects --------------------------------------------

  async function start() {
    $("#login").classList.add("hidden");
    $("#app").classList.remove("hidden");

    const me = state.session.user;
    $("#me").replaceChildren(avatar(me), el("span", {}, me.displayName));
    $("#jobs-link").classList.toggle("hidden", !me.isSystemAdmin);

    state.workspaces = await api("/api/workspaces");
    if (!state.workspaces.length) {
      $("#view-title").textContent = "No workspace yet";
      return;
    }

    const select = $("#workspace-select");
    select.replaceChildren(...state.workspaces.map((w) => el("option", { value: w.id }, w.name)));
    await selectWorkspace(state.workspaces[0].id);
    await connectHub();
    await refreshUnread();
  }

  $("#workspace-select").addEventListener("change", (e) => selectWorkspace(e.target.value));

  async function selectWorkspace(id) {
    state.workspace = state.workspaces.find((w) => w.id === id);
    const [projects, members] = await Promise.all([api(ws("/projects?pageSize=50")), api(ws("/members"))]);
    state.projects = projects.items;
    state.members = members;
    $("#board-members").replaceChildren(...members.slice(0, 6).map((m) => avatar(m.user)));
    renderProjects();
    if (state.hub?.state === "Connected") await state.hub.invoke("JoinWorkspace", id).catch(() => {});
    if (state.projects.length) await selectProject(state.projects.find((p) => p.key === "WEB")?.id ?? state.projects[0].id);
  }

  function renderProjects() {
    $("#project-list").replaceChildren(...state.projects.map((p) => el("li", {
      class: p.id === state.project?.id ? "active" : "",
      onclick: () => selectProject(p.id)
    }, el("span", { class: "dot", style: `background:${p.color}` }), p.name, el("span", { class: "count" }, p.openTaskCount))));
  }

  async function selectProject(id) {
    state.project = state.projects.find((p) => p.id === id);
    renderProjects();
    if (state.hub?.state === "Connected") await joinProjectGroup();
    setView("board");
  }

  // ---- Views ---------------------------------------------------------------

  document.querySelectorAll(".nav a").forEach((a) => a.addEventListener("click", (e) => {
    e.preventDefault();
    setView(a.dataset.view);
  }));

  function setView(view) {
    state.view = view;
    document.querySelectorAll(".nav a").forEach((a) => a.classList.toggle("active", a.dataset.view === view));
    $("#board").classList.toggle("hidden", view !== "board");
    $("#list").classList.toggle("hidden", view === "board");
    $("#filters").classList.toggle("hidden", view !== "board");
    if (view === "board") return loadBoard();
    if (view === "mine") return loadMyTasks();
    if (view === "activity") return loadActivity();
  }

  async function loadBoard() {
    if (!state.project) return;
    $("#crumb").textContent = `${state.workspace.name} / ${state.project.key}`;
    $("#view-title").textContent = state.project.name;
    try {
      state.board = await api(ws(`/projects/${state.project.id}/board`));
      renderBoard();
    } catch (err) {
      toast(err.message, true);
    }
  }

  function renderBoard() {
    const priority = $("#filter-priority").value;
    $("#board").replaceChildren(...state.board.columns.map((col) => {
      const tasks = col.tasks.filter((t) => !priority || t.priority === priority);
      const cards = el("div", { class: "cards" }, tasks.map((t) => renderCard(t, col)));
      const column = el("div", { class: "column", "data-column": col.id },
        el("div", { class: "column-head" },
          el("span", { class: "bar", style: `background:${COLUMN_COLORS[col.category] ?? "#94a3b8"}` }),
          col.name, el("span", { class: "pill" }, col.tasks.length)),
        cards,
        canEdit() ? el("button", { class: "add-card", onclick: (e) => showNewCard(e.target, col) }, "+ Add task") : null);
      enableDrop(column, cards, col);
      return column;
    }));
  }

  function renderCard(task, col) {
    const card = el("div", {
      class: "card", draggable: canEdit() ? "true" : false, "data-task": task.id,
      onclick: () => openTask(task.id)
    },
      task.labels.length ? el("div", { class: "card-labels" }, task.labels.map(label)) : null,
      el("div", { class: "card-title" }, task.title),
      el("div", { class: "card-meta" },
        el("span", { class: `priority ${task.priority}` }, task.priority),
        task.dueDate ? el("span", { class: isOverdue(task) && col.category !== "Done" ? "overdue" : "" }, `📅 ${formatDate(task.dueDate)}`) : null,
        task.checklistTotal ? el("span", {}, `☑ ${task.checklistDone}/${task.checklistTotal}`) : null,
        task.commentCount ? el("span", {}, `💬 ${task.commentCount}`) : null,
        el("span", { class: "spacer" }),
        el("span", { class: "small" }, task.key),
        avatar(task.assignee)));

    card.addEventListener("dragstart", (e) => {
      e.dataTransfer.setData("text/plain", task.id);
      card.classList.add("dragging");
    });
    card.addEventListener("dragend", () => card.classList.remove("dragging"));
    return card;
  }

  function enableDrop(column, cards, col) {
    column.addEventListener("dragover", (e) => { e.preventDefault(); column.classList.add("drag-over"); });
    column.addEventListener("dragleave", () => column.classList.remove("drag-over"));
    column.addEventListener("drop", async (e) => {
      e.preventDefault();
      column.classList.remove("drag-over");
      const taskId = e.dataTransfer.getData("text/plain");
      const task = state.board.columns.flatMap((c) => c.tasks).find((t) => t.id === taskId);
      if (!task) return;

      // Index among the other cards of the target column, based on where the card was dropped.
      const others = [...cards.querySelectorAll(".card")].filter((c) => c.dataset.task !== taskId);
      const index = others.filter((c) => c.getBoundingClientRect().top + c.offsetHeight / 2 < e.clientY).length;

      try {
        await api(ws(`/tasks/${taskId}/move`), { method: "POST", body: { columnId: col.id, index, version: task.version } });
      } catch (err) {
        toast(err.code === "concurrency_conflict" ? "Someone else changed this card. The board was reloaded." : err.message, true);
      }
      await loadBoard();
    });
  }

  function showNewCard(button, col) {
    const input = el("input", { placeholder: "Task title, then Enter" });
    const wrapper = el("div", { class: "new-card" }, input);
    button.replaceWith(wrapper);
    input.focus();
    input.addEventListener("keydown", async (e) => {
      if (e.key === "Escape") return renderBoard();
      if (e.key !== "Enter" || !input.value.trim()) return;
      input.disabled = true;
      try {
        await api(ws(`/projects/${state.project.id}/tasks`), {
          method: "POST",
          headers: { "Idempotency-Key": crypto.randomUUID() },
          body: { title: input.value.trim(), columnId: col.id, priority: "Medium" }
        });
        await loadBoard();
      } catch (err) {
        toast(err.message, true);
        input.disabled = false;
      }
    });
  }

  function renderTable(title, crumb, tasks) {
    $("#crumb").textContent = crumb;
    $("#view-title").textContent = title;
    const rows = tasks.map((t) => el("tr", { onclick: () => openTask(t.id) },
      el("td", { class: "muted" }, t.key),
      el("td", {}, t.title),
      el("td", {}, t.columnName),
      el("td", {}, el("span", { class: `priority ${t.priority}` }, t.priority)),
      el("td", { class: isOverdue(t) && t.columnCategory !== "Done" ? "overdue" : "" }, t.dueDate ? formatDate(t.dueDate) : "—"),
      el("td", {}, avatar(t.assignee))));
    $("#list").replaceChildren(tasks.length
      ? el("table", { class: "table" },
        el("thead", {}, el("tr", {}, ["Key", "Title", "Status", "Priority", "Due", "Assignee"].map((h) => el("th", {}, h)))),
        el("tbody", {}, rows))
      : el("p", { class: "muted" }, "Nothing here."));
  }

  async function loadMyTasks() {
    const page = await api(ws("/tasks?assignedToMe=true&includeCompleted=false&sortBy=DueDate&descending=false&pageSize=50"));
    renderTable("My tasks", state.workspace.name, page.items);
  }

  async function loadActivity() {
    if (!state.project) return;
    const page = await api(ws(`/projects/${state.project.id}/activity?limit=30`));
    $("#crumb").textContent = `${state.workspace.name} / ${state.project.key}`;
    $("#view-title").textContent = "Activity";
    $("#list").replaceChildren(el("ul", { class: "feed" }, page.items.map((a) => el("li", {},
      avatar(a.actor),
      el("div", {}, el("b", {}, a.actor?.displayName ?? "Someone"), " ", describe(a),
        el("div", { class: "muted small" }, new Date(a.createdAt).toLocaleString()))))));
  }

  function describe(a) {
    const d = a.data || {};
    const quoted = (v) => (v ? `“${v}”` : "a task");
    switch (a.type) {
      case "ProjectCreated": return `created the project ${d.name ?? ""}`;
      case "TaskCreated": return `created ${quoted(d.title)}${d.column ? ` in ${d.column}` : ""}`;
      case "TaskMoved": return `moved a task from ${d.from} to ${d.to}`;
      case "TaskAssigned": return `assigned a task to ${d.assignee ?? "someone"}`;
      case "TaskUnassigned": return "unassigned a task";
      case "TaskUpdated": return `updated ${d.fields ?? "a task"}`;
      case "TaskDeleted": return `deleted ${d.key ?? ""} ${quoted(d.title)}`;
      case "CommentAdded": return `commented: ${quoted(d.excerpt)}`;
      case "ChecklistItemAdded": return `added checklist item ${quoted(d.text)}`;
      case "ChecklistItemCompleted": return `completed ${quoted(d.text)}`;
      case "ChecklistItemReopened": return `reopened ${quoted(d.text)}`;
      default: return a.type.replace(/([A-Z])/g, " $1").toLowerCase();
    }
  }

  let searchTimer;
  $("#search").addEventListener("input", (e) => {
    clearTimeout(searchTimer);
    const term = e.target.value.trim();
    searchTimer = setTimeout(async () => {
      if (!term) return setView(state.view === "board" ? "board" : state.view);
      $("#board").classList.add("hidden");
      $("#filters").classList.add("hidden");
      $("#list").classList.remove("hidden");
      const page = await api(ws(`/tasks?search=${encodeURIComponent(term)}&pageSize=50&sortBy=Updated`));
      renderTable(`Search: “${term}”`, `${page.totalCount} result(s)`, page.items);
    }, 250);
  });

  $("#filter-priority").addEventListener("change", () => state.board && renderBoard());

  // ---- Task drawer ---------------------------------------------------------

  $("#drawer-close").addEventListener("click", () => $("#drawer").classList.add("hidden"));

  async function openTask(taskId) {
    try {
      const [task, comments, activity] = await Promise.all([
        api(ws(`/tasks/${taskId}`)),
        api(ws(`/tasks/${taskId}/comments?limit=50`)),
        api(ws(`/tasks/${taskId}/activity?limit=10`))
      ]);
      renderTask(task, comments.items, activity.items);
      $("#drawer").classList.remove("hidden");
    } catch (err) {
      toast(err.message, true);
    }
  }

  function renderTask(task, comments, activity) {
    const editable = canEdit() && task.projectId === state.project?.id;
    $("#drawer-key").textContent = `${task.key} · ${task.columnName}`;

    const assignee = el("select", { disabled: !editable }, el("option", { value: "" }, "Unassigned"),
      state.members.filter((m) => m.role !== "Viewer").map((m) =>
        el("option", { value: m.user.id, selected: m.user.id === task.assignee?.id }, m.user.displayName)));
    assignee.addEventListener("change", () => update(api(ws(`/tasks/${task.id}/assignee`), {
      method: "PUT", body: { assigneeId: assignee.value || null, version: task.version }
    })));

    const priority = el("select", { disabled: !editable },
      PRIORITIES.map((p) => el("option", { value: p, selected: p === task.priority }, p)));
    priority.addEventListener("change", () => update(api(ws(`/tasks/${task.id}`), {
      method: "PUT",
      body: {
        title: task.title, description: task.description, priority: priority.value, dueDate: task.dueDate,
        labelIds: task.labels.map((l) => l.id), version: task.version
      }
    })));

    const done = task.checklist.filter((i) => i.isDone).length;
    const checklist = el("ul", { class: "checklist" }, task.checklist.map((item) => {
      const box = el("input", { type: "checkbox", checked: item.isDone, disabled: !editable });
      box.addEventListener("change", () => update(api(ws(`/tasks/${task.id}/checklist/${item.id}`), {
        method: "PUT", body: { text: item.text, isDone: box.checked }
      })));
      return el("li", { class: item.isDone ? "done" : "" }, box, el("span", {}, item.text));
    }));

    const newItem = el("input", { class: "inline-input", placeholder: "Add an item, then Enter" });
    newItem.addEventListener("keydown", (e) => {
      if (e.key === "Enter" && newItem.value.trim()) {
        update(api(ws(`/tasks/${task.id}/checklist`), { method: "POST", body: { text: newItem.value.trim() } }));
      }
    });

    const commentBox = el("textarea", { rows: 2, placeholder: "Write a comment… use @Name to mention" });
    const commentForm = el("form", { class: "comment-form" }, commentBox, el("button", { class: "btn primary", type: "submit" }, "Comment"));
    commentForm.addEventListener("submit", async (e) => {
      e.preventDefault();
      if (!commentBox.value.trim()) return;
      try {
        await api(ws(`/tasks/${task.id}/comments`), { method: "POST", body: { body: commentBox.value.trim() } });
        await openTask(task.id);
        await loadBoard();
      } catch (err) {
        toast(err.message, true);
      }
    });

    async function update(request) {
      try {
        await request;
        await Promise.all([openTask(task.id), loadBoard()]);
      } catch (err) {
        toast(err.code === "concurrency_conflict" ? "This task was changed by someone else. Reloaded." : err.message, true);
        await openTask(task.id);
      }
    }

    $("#drawer-body").replaceChildren(...[
      el("h3", {}, task.title),
      task.labels.length ? el("div", { class: "card-labels" }, task.labels.map(label)) : null,
      el("div", { class: "props" },
        el("span", { class: "muted" }, "Assignee"), assignee,
        el("span", { class: "muted" }, "Priority"), priority,
        el("span", { class: "muted" }, "Due date"), el("span", { class: isOverdue(task) && !task.completedAt ? "overdue" : "" }, task.dueDate ? new Date(task.dueDate).toLocaleDateString() : "—"),
        el("span", { class: "muted" }, "Reporter"), el("span", {}, task.reporter?.displayName ?? "—")),
      el("h4", {}, "Description"),
      el("p", {}, task.description || el("span", { class: "muted" }, "No description.")),
      el("h4", {}, `Checklist ${task.checklist.length ? `(${done}/${task.checklist.length})` : ""}`),
      task.checklist.length ? el("div", { class: "progress" }, el("div", { style: `width:${(done / task.checklist.length) * 100}%` })) : null,
      checklist,
      editable ? newItem : null,
      el("h4", {}, `Comments (${comments.length})`),
      el("div", { class: "comments" }, comments.map((c) => el("div", { class: "comment" }, avatar(c.author),
        el("div", { class: "comment-body" }, el("b", {}, c.author?.displayName ?? "Former member"),
          el("span", { class: "muted small" }, ` · ${new Date(c.createdAt).toLocaleString()}`), el("div", {}, c.body))))),
      ["Editor", "Manager"].includes(state.board?.myRole) ? commentForm : null,
      el("h4", {}, "History"),
      el("ul", { class: "feed" }, activity.map((a) => el("li", {}, avatar(a.actor),
        el("div", {}, el("b", {}, a.actor?.displayName ?? "Someone"), " ", describe(a),
          el("div", { class: "muted small" }, new Date(a.createdAt).toLocaleString())))))
    ].filter(Boolean));
  }

  // ---- Notifications and real time ----------------------------------------

  async function refreshUnread() {
    const { count } = await api("/api/notifications/unread-count");
    $("#unread").textContent = count;
    $("#unread").classList.toggle("hidden", count === 0);
  }

  $("#bell").addEventListener("click", async () => {
    const pop = $("#notifications");
    if (!pop.classList.contains("hidden")) return pop.classList.add("hidden");
    const page = await api("/api/notifications?limit=20");
    pop.replaceChildren(
      el("div", { class: "head" }, "Notifications",
        el("a", { href: "#", onclick: async (e) => { e.preventDefault(); await api("/api/notifications/read-all", { method: "POST" }); pop.classList.add("hidden"); refreshUnread(); } }, "Mark all read")),
      page.items.length ? page.items.map((n) => el("div", { class: `item${n.isRead ? "" : " unread"}` },
        el("div", {}, el("b", {}, n.title)), n.body ? el("div", { class: "small" }, n.body) : null,
        el("div", { class: "muted small" }, new Date(n.createdAt).toLocaleString())))
        : el("div", { class: "item muted" }, "You're all caught up."));
    pop.classList.remove("hidden");
  });

  async function joinProjectGroup() {
    if (state.joinedProject && state.joinedProject !== state.project.id) {
      await state.hub.invoke("LeaveProject", state.joinedProject).catch(() => {});
    }
    await state.hub.invoke("JoinProject", state.workspace.id, state.project.id).catch(() => {});
    state.joinedProject = state.project.id;
  }

  async function connectHub() {
    if (!window.signalR) return;
    const hub = new signalR.HubConnectionBuilder()
      .withUrl("/hubs/notifications", { accessTokenFactory: () => state.session?.accessToken })
      .withAutomaticReconnect()
      .build();

    hub.on("notification", (n) => { toast(`🔔 ${n.title}`); refreshUnread(); });
    hub.on("boardChanged", (e) => { if (e.projectId === state.project?.id && state.view === "board") loadBoard(); });
    hub.on("projectChanged", () => selectWorkspace(state.workspace.id));
    hub.on("membershipChanged", () => start());
    hub.onreconnecting(() => $("#live").classList.remove("on"));
    hub.onreconnected(async () => {
      $("#live").classList.add("on");
      await hub.invoke("JoinWorkspace", state.workspace.id).catch(() => {});
      state.joinedProject = null;
      if (state.project) await joinProjectGroup();
    });

    try {
      await hub.start();
      state.hub = hub;
      $("#live").classList.add("on");
      await hub.invoke("JoinWorkspace", state.workspace.id);
      if (state.project) await joinProjectGroup();
    } catch {
      $("#live").classList.remove("on");
    }
  }

  $("#jobs-link").addEventListener("click", async (e) => {
    e.preventDefault();
    try {
      await api("/api/auth/jobs-dashboard-session", { method: "POST" });
      window.open("/hangfire", "_blank", "noopener");
    } catch (err) {
      toast(err.message, true);
    }
  });

  // ---- Boot ----------------------------------------------------------------

  if (state.session) start().catch(() => signOut());
  else showLogin();
})();
