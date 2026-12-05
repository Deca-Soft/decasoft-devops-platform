/*
  Decasoft Agentic DevOps Platform prototype: shared shell, state and helpers.

  Load order on every page (classic scripts, works from file://):
    <script src="assets/data.js"></script>   -> window.DEVOPS_SEED
    <script src="assets/app.js"></script>    -> window.App
    page script at the end of <body>          -> App.mount({ page, render })

  Sections:
    1. Storage (sessionStorage with fallback) and theme (localStorage)
    2. State: seed, load, save, reset, clock
    3. Lookups and formatting helpers
    4. Domain: approvals, pending work, requests, versions, decisions, runs, builders
    5. Shared component renderers (WhatIfSummary, ScriptSteps, ReviewerPanel, PolicyCheck, CostCard, ...)
    6. Shell: AppHeader, NavMenu, AppFooter, TeamsToast, Modal
    7. Demo scenarios

  Blazor mapping: each render* function in section 5/6 is one component; pages call them.
*/
(function () {
  'use strict';

  var STATE_KEY = 'devops-proto-state-v7';
  var THEME_KEY = 'devops-proto-theme';
  var memory = {};

  /* ===================== 1. Storage and theme ===================== */

  function sessionGet(key) {
    try { var v = window.sessionStorage.getItem(key); if (v !== null) return v; } catch (e) { /* blocked */ }
    if (memory[key] !== undefined) return memory[key];
    // Fallback that survives navigation in the same tab when sessionStorage is unavailable.
    try { var wn = JSON.parse(window.name || '{}'); if (wn && wn[key]) return wn[key]; } catch (e2) { /* not ours */ }
    return null;
  }
  function sessionSet(key, value) {
    memory[key] = value;
    try { window.sessionStorage.setItem(key, value); return; } catch (e) { /* blocked */ }
    try { var wn = {}; wn[key] = value; window.name = JSON.stringify(wn); } catch (e2) { /* ignore */ }
  }
  function sessionRemove(key) {
    delete memory[key];
    try { window.sessionStorage.removeItem(key); } catch (e) { /* ignore */ }
    try { window.name = ''; } catch (e2) { /* ignore */ }
  }
  // Light is built in styles.css but not offered yet; a stored 'light' falls back to dark.
  function getThemeChoice() {
    try { var t = window.localStorage.getItem(THEME_KEY); return t === 'dark' || t === 'dark-ds' ? t : null; } catch (e) { return null; }
  }
  function setThemeChoice(t) {
    try { window.localStorage.setItem(THEME_KEY, t); } catch (e) { /* ignore */ }
  }
  function applyTheme() {
    document.documentElement.setAttribute('data-theme', getThemeChoice() || 'dark');
  }
  function effectiveTheme() {
    var choice = getThemeChoice();
    return choice || 'dark';
  }
  applyTheme(); // as early as possible to avoid a flash

  /* ===================== 2. State ===================== */

  function clone(o) { return JSON.parse(JSON.stringify(o)); }

  function freshState() {
    var s = clone(window.DEVOPS_SEED);
    s.ui = { role: 'requester' };
    s.notifications = [
      { id: 'n-1', toUserId: 'u-srojo', title: 'PR-1039 needs your approval', body: 'New Storage account for Reporting exports (dev) · requested by Diego Pérez', href: 'approval-inbox.html?id=PR-1039', delivered: false },
      { id: 'n-2', toUserId: 'u-srojo', title: 'AR-208 access request', body: 'Diego Pérez asks for Contributor on rg-customers-test for 8 h', href: 'approval-inbox.html?id=AR-208', delivered: false },
      { id: 'n-3', toUserId: 'u-lgomez', title: 'PR-1037 needs your approval', body: 'Sebastián Rojo requested a production change, so two other production approvers must approve it.', href: 'approval-inbox.html?id=PR-1037', delivered: false },
      { id: 'n-4', toUserId: 'u-nvega', title: 'PR-1037 needs your approval', body: 'Sebastián Rojo requested a production change, so two other production approvers must approve it.', href: 'approval-inbox.html?id=PR-1037', delivered: false }
    ];
    s.seq = s.meta.seq;
    // Materialize seeded requests that come from a blueprint (their versions are generated, not stored in data.js).
    s.requests.forEach(function (r) {
      if (r.blueprint && r.seedVariants && !r.versions.length) {
        var params = clone(s.blueprints[r.blueprint].defaultParams);
        r.seedVariants.forEach(function (variant, i) {
          var v = instantiateVersion(s, r.blueprint, variant, params, i + 1, 'u-assistant');
          var vd = s.blueprints[r.blueprint].variants[variant];
          if (vd.createdAt) v.createdAt = vd.createdAt;
          params = v.params;
          r.versions.push(v);
        });
        delete r.seedVariants;
      }
    });
    return s;
  }

  var state;
  function load() {
    var raw = sessionGet(STATE_KEY);
    if (raw) { try { state = JSON.parse(raw); } catch (e) { state = null; } }
    if (!state || !state.meta) { state = freshState(); save(); }
  }
  function save() { sessionSet(STATE_KEY, JSON.stringify(state)); }
  function reset() { sessionRemove(STATE_KEY); state = freshState(); save(); }

  function nowIso() { return state.meta.now; }
  function tick(minutes) {
    var t = Date.parse(state.meta.now) + (minutes || 1) * 60000;
    state.meta.now = new Date(t).toISOString().replace('.000Z', 'Z');
    return state.meta.now;
  }
  function nextId(kind, prefix) { state.seq[kind] = (state.seq[kind] || 0) + 1; return prefix + state.seq[kind]; }

  /* ===================== 3. Lookups and formatting ===================== */

  function byId(list, id) { for (var i = 0; i < list.length; i++) if (list[i].id === id) return list[i]; return null; }
  function user(id) { return byId(state.users, id) || { id: id, name: id || 'Unknown', initials: '?' }; }
  function roleDef(key) { for (var i = 0; i < state.roles.length; i++) if (state.roles[i].key === key) return state.roles[i]; return state.roles[0]; }
  function role() { return roleDef(state.ui.role); }
  function me() { return user(role().userId); }
  function roleKeyOfUser(uid) { for (var i = 0; i < state.roles.length; i++) if (state.roles[i].userId === uid) return state.roles[i].key; return null; }
  function isApproverRole() { return state.ui.role === 'approver' || state.ui.role === 'backup' || state.ui.role === 'prodapprover' || state.ui.role === 'admin'; }
  function project(id) { return byId(state.projects, id) || { id: id, name: id || '—', code: id }; }
  function env(id) { return id ? byId(state.environments, id) : null; }
  function resource(id) { return byId(state.resources, id); }
  function request(id) { return byId(state.requests, id); }
  function access(id) { return byId(state.accessRequests, id); }
  function budgetFor(projectId) { for (var i = 0; i < state.budgets.length; i++) if (state.budgets[i].projectId === projectId) return state.budgets[i]; return null; }
  function envsOf(projectId) { return state.environments.filter(function (e) { return e.projectId === projectId && !e.deleted; }); }
  function resourcesOf(envId) { return state.resources.filter(function (r) { return r.environmentId === envId; }); }

  function esc(s) {
    return String(s === undefined || s === null ? '' : s).replace(/[&<>"']/g, function (c) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
    });
  }
  function fill(str, params) {
    return String(str).replace(/\{\{(\w+)\}\}/g, function (m, k) { return params && params[k] !== undefined ? params[k] : m; });
  }
  function fillDeep(o, params) {
    if (o === null || o === undefined) return o;
    if (typeof o === 'string') return fill(o, params);
    if (Array.isArray(o)) return o.map(function (x) { return fillDeep(x, params); });
    if (typeof o === 'object') { var r = {}; Object.keys(o).forEach(function (k) { r[k] = fillDeep(o[k], params); }); return r; }
    return o;
  }
  var MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
  function pad(n) { return n < 10 ? '0' + n : '' + n; }
  function fmtDateTime(iso) {
    if (!iso) return '—';
    var d = new Date(iso);
    return MONTHS[d.getUTCMonth()] + ' ' + d.getUTCDate() + ', ' + pad(d.getUTCHours()) + ':' + pad(d.getUTCMinutes());
  }
  function fmtDate(iso) {
    if (!iso) return '—';
    var d = new Date(iso.length === 10 ? iso + 'T00:00:00Z' : iso);
    return MONTHS[d.getUTCMonth()] + ' ' + d.getUTCDate() + ', ' + d.getUTCFullYear();
  }
  function minutesSince(iso) { return Math.max(0, Math.round((Date.parse(nowIso()) - Date.parse(iso)) / 60000)); }
  function age(iso) {
    if (!iso) return '—';
    var m = minutesSince(iso);
    if (m < 1) return 'just now';
    if (m < 60) return m + ' min';
    if (m < 60 * 24) return Math.floor(m / 60) + ' h';
    return Math.floor(m / 1440) + ' d';
  }
  function daysUntil(dateStr) {
    if (!dateStr) return null;
    return Math.ceil((Date.parse(dateStr + 'T00:00:00Z') - Date.parse(nowIso())) / 86400000);
  }
  function money(n) { return 'USD ' + Math.round(n).toLocaleString('en-US'); }
  function signedMoney(n) { return (n > 0 ? '+' : n < 0 ? '−' : '±') + money(Math.abs(n)).replace('USD ', 'USD '); }
  function qs(name) { try { return new URLSearchParams(window.location.search).get(name); } catch (e) { return null; } }
  function $(sel, root) { return (root || document).querySelector(sel); }
  function $all(sel, root) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); }
  function on(root, type, selector, handler) {
    root.addEventListener(type, function (e) {
      var t = e.target.closest ? e.target.closest(selector) : null;
      if (t && root.contains(t)) handler(e, t);
    });
  }

  /* ===================== 4. Domain ===================== */

  var STATUS = {
    Draft: ['Draft', 'b-outline'], InReview: ['In review', 'b-info'], ChangesRequested: ['Changes requested', 'b-warn attn'],
    Approved: ['Approved', 'b-ok'], Running: ['Running', 'b-info'], Failed: ['Failed', 'b-danger'], Executed: ['Executed', 'b-info'],
    Verified: ['Verified', 'b-ok'], Rejected: ['Rejected', 'b-danger'], Pending: ['Pending', 'b-info'], Active: ['Active', 'b-ok'],
    Expired: ['Expired', 'b-outline'], Withdrawn: ['Withdrawn', 'b-outline']
  };
  var TYPES = {
    InfraChange: 'Infra change', NewProject: 'New project', AccessRequest: 'Access request', DriftAdoption: 'Drift adoption',
    DriftRevert: 'Drift revert', Rollback: 'Redeploy last good', EnvironmentDelete: 'Environment deletion', ResourceDelete: 'Resource deletion'
  };
  var EVENT_TYPES = {
    Submitted: 'Submitted', VersionCreated: 'New version', DraftSaved: 'Draft saved', ReviewerReport: 'Reviewer report', ReviewerQuestion: 'Asked the reviewer',
    Comment: 'Comment', ChangesRequested: 'Changes requested', Approved: 'Approved', Rejected: 'Rejected', ScriptCopied: 'Script copied',
    RunStarted: 'Run started', RunFailed: 'Run failed', RunSucceeded: 'Run succeeded', MarkedRunManually: 'Marked as run manually',
    VerificationEmpty: 'Verification empty', VerificationDiff: 'Verification found differences', Verified: 'Verified',
    DriftDetected: 'Drift detected', PortalChange: 'Portal change', BreakGlass: 'Break-glass elevation', FollowUpClosed: 'Follow-up closed',
    AccessRequested: 'Access requested', AccessGranted: 'Access granted', AccessRejected: 'Access rejected', EnvironmentExtended: 'Expiry extended',
    TagUpdated: 'Tag updated', SettingChanged: 'Setting changed'
  };

  function currentVersion(req) { return version(req, req.currentVersion); }
  function version(req, no) { for (var i = 0; i < req.versions.length; i++) if (req.versions[i].no === no) return req.versions[i]; return req.versions[req.versions.length - 1]; }
  function targetEnv(req) { return env(req.targetEnvironmentId); }
  function isProdReq(req) { var e = targetEnv(req); if (e) return !!e.isProduction; return /-prod$/.test(req.resourceGroup || ''); }
  function targetLabel(req) {
    if (req.resourceGroup) return req.resourceGroup;
    var e = targetEnv(req); return e ? e.resourceGroup : (req.targetLabel || '—');
  }

  function instantiateVersion(s, bpKey, variantKey, params, no, createdBy, reason) {
    var bp = s.blueprints[bpKey];
    var vd = bp.variants[variantKey];
    var p = clone(params || bp.defaultParams);
    Object.keys(vd.paramsPatch || {}).forEach(function (k) { p[k] = vd.paramsPatch[k]; });
    return {
      no: no, createdAt: s.meta.now, createdBy: createdBy || 'u-assistant', variant: variantKey,
      reason: reason || vd.reason, template: bp.template, params: p,
      whatIf: fillDeep(vd.whatIf, p), steps: fillDeep(vd.steps, p), reviewer: fillDeep(vd.reviewer, p), policy: fillDeep(vd.policy, p),
      cost: clone(vd.cost || bp.cost || null), clonePlan: fillDeep(bp.clonePlan || [], p), bicep: fillDeep(bp.bicep || [], p),
      comparison: clone(bp.comparison || []), failure: vd.failure ? fillDeep(vd.failure, p) : null
    };
  }
  function variantFor(bpKey, params) {
    var bp = state.blueprints[bpKey];
    if (typeof bp.initial === 'string') return bp.initial;
    return bp.initial.map[params[bp.initial.param]] || Object.keys(bp.variants)[0];
  }
  function previewVersion(bpKey, params) { return instantiateVersion(state, bpKey, variantFor(bpKey, params), params, 1, 'u-assistant'); }

  function whatIfCounts(v) {
    var c = { Create: 0, Modify: 0, Delete: 0, Replace: 0, NoChange: 0 };
    (v.whatIf || []).forEach(function (w) { c[w.change] = (c[w.change] || 0) + 1; });
    return c;
  }
  function isDestructive(v) { var c = whatIfCounts(v); return c.Delete + c.Replace > 0; }

  function costOf(v, req) {
    var c = v && v.cost; if (!c) return null;
    var current = c.currentMonthly || 0, next;
    if (c.newMonthly !== undefined && c.newMonthly !== null) next = c.newMonthly;
    else {
      next = c.fixed || 0;
      (c.components || []).forEach(function (comp) {
        var table = state.pricing[comp.table] || {};
        next += (table[v.params[comp.param]] || 0) * (comp.multiplier || 1);
      });
    }
    var b = budgetFor(req.projectId);
    var monthly = b ? b.monthly : 0, before = b ? b.forecast : 0, after = before + (next - current);
    var pct = monthly ? Math.round(after / monthly * 100) : 0;
    return { current: current, next: next, delta: next - current, budget: monthly, before: before, after: after, pct: pct,
      level: pct > 100 ? 'danger' : pct >= 80 ? 'warn' : 'ok', components: c.components || [], fixed: c.fixed, fixedLabel: c.fixedLabel, params: v.params };
  }

  /* --- Approvals --- */
  // Production: always two approvals from the pool, never the requester.
  var PROD_APPROVERS = [ 'u-srojo', 'u-lgomez', 'u-nvega' ];
  function approvalPlan(item) {
    var isAccess = item.kind === 'access' || /^AR-|^BG-/.test(item.id || '');
    var prod = !isAccess && isProdReq(item);
    var others = PROD_APPROVERS.filter(function (u) { return u !== item.requesterId; });
    if (prod && item.requesterId === 'u-srojo') {
      return { prod: prod, slots: [ { key: 'devops', label: 'First production approver', allowed: others }, { key: 'second', label: 'Second production approver', allowed: others } ],
        note: 'Production change requested by the DevOps approver: the two other production approvers must approve.' };
    }
    if (prod) {
      return { prod: prod, slots: [ { key: 'devops', label: 'DevOps approver', allowed: [ 'u-srojo' ] }, { key: 'second', label: 'Second approver (production)', allowed: others.filter(function (u) { return u !== 'u-srojo'; }) } ],
        note: 'Production change: needs the DevOps approver and a second production approver.' };
    }
    if (item.requesterId === 'u-srojo') {
      return { prod: prod, slots: [ { key: 'backup', label: 'Backup approver', allowed: [ 'u-lgomez' ] } ],
        note: 'Requested by the DevOps approver, so the backup approver must approve.' };
    }
    return { prod: prod, slots: [ { key: 'devops', label: 'DevOps approver', allowed: [ 'u-srojo', 'u-lgomez' ].filter(function (u) { return u !== item.requesterId; }) } ],
      note: 'One approval. The backup approver covers when the DevOps approver is away.' };
  }
  function versionNoOf(item) { return item.currentVersion || 1; }
  function slotState(item) {
    var plan = approvalPlan(item), vno = versionNoOf(item);
    var approvals = (item.decisions || []).filter(function (d) { return d.decision === 'Approved' && d.versionNo === vno; });
    return plan.slots.map(function (s) {
      var d = null; approvals.forEach(function (a) { if (a.slot === s.key) d = a; });
      return { slot: s, decision: d };
    });
  }
  function openStatus(item) { return item.status === 'InReview' || item.status === 'Pending'; }
  function canApprove(uid, item) {
    if (!openStatus(item) || uid === item.requesterId) return false;
    var already = (item.decisions || []).some(function (d) { return d.decision === 'Approved' && d.versionNo === versionNoOf(item) && d.userId === uid; });
    if (already) return false;
    return slotState(item).some(function (s) { return !s.decision && s.slot.allowed.indexOf(uid) >= 0; });
  }
  function canDecide(uid, item) {
    if (!openStatus(item) || uid === item.requesterId) return false;
    return uid === 'u-srojo' || uid === 'u-lgomez' || (uid === 'u-nvega' && approvalPlan(item).prod);
  }
  function needsSpecifically(uid, item) {
    if (!canApprove(uid, item)) return false;
    var open = slotState(item).filter(function (s) { return !s.decision; });
    // Needed when every person allowed in a slot is required to fill the open slots that share them.
    return open.some(function (s) {
      if (s.slot.allowed.indexOf(uid) < 0) return false;
      var same = open.filter(function (o) { return o.slot.allowed.join() === s.slot.allowed.join(); }).length;
      return same >= s.slot.allowed.length;
    });
  }
  function canRun(uid) { return uid === 'u-srojo' || uid === 'u-lgomez'; }

  /* --- Pending work per role --- */
  function inboxItems() {
    var items = [];
    state.requests.forEach(function (r) { if (r.status === 'InReview') items.push({ kind: 'request', id: r.id, ref: r, type: r.type, title: r.title, since: r.submittedAt, requesterId: r.requesterId }); });
    state.accessRequests.forEach(function (a) { if (a.status === 'Pending') items.push({ kind: 'access', id: a.id, ref: a, type: 'AccessRequest', title: a.role + ' on ' + a.resourceGroup, since: a.requestedAt, requesterId: a.requesterId }); });
    items.sort(function (a, b) { return Date.parse(a.since) - Date.parse(b.since); });
    return items;
  }
  function pendingFor(roleKey) {
    var uid = roleDef(roleKey).userId, out = [];
    if (roleKey === 'requester') {
      state.requests.forEach(function (r) {
        if (r.requesterId !== uid || r.closed) return;
        if (r.status === 'ChangesRequested') out.push({ id: r.id, title: r.title, reason: 'Approver asked for changes', href: 'my-requests.html?id=' + r.id, tone: 'warn' });
        else if (r.status === 'Rejected') out.push({ id: r.id, title: r.title, reason: 'Rejected · create a new version or close it', href: 'my-requests.html?id=' + r.id, tone: 'danger' });
        else if (r.status === 'Draft') out.push({ id: r.id, title: r.title, reason: 'Draft · not submitted yet', href: 'my-requests.html?id=' + r.id, tone: 'neutral' });
      });
      return out;
    }
    inboxItems().forEach(function (it) {
      var item = it.ref;
      var include = roleKey === 'backup' ? needsSpecifically(uid, item) || (approvalPlan(item).prod && canApprove(uid, item)) : canApprove(uid, item);
      if (include) out.push({ id: it.id, title: it.title, reason: (it.kind === 'access' ? 'Access request' : TYPES[it.type]) + ' · waiting ' + age(it.since), href: 'approval-inbox.html?id=' + it.id, tone: 'info' });
    });
    if (roleKey === 'approver' || roleKey === 'admin') {
      state.requests.forEach(function (r) {
        if (r.status === 'Approved') out.push({ id: r.id, title: r.title, reason: 'Approved · ready to run (manual)', href: 'execution.html?id=' + r.id, tone: 'ok' });
        if (r.status === 'Failed') out.push({ id: r.id, title: r.title, reason: 'Run failed · choose how to recover', href: 'execution.html?id=' + r.id, tone: 'danger' });
      });
    }
    return out;
  }

  /* --- Events and notifications --- */
  function addEvent(e) {
    var ev = { id: nextId('event', 'ev-'), at: nowIso(), type: e.type, actorId: e.actorId || me().id, projectId: e.projectId || null,
      requestId: e.requestId || null, accessId: e.accessId || null, environmentId: e.environmentId || null, resourceId: e.resourceId || null,
      versionNo: e.versionNo || null, summary: e.summary, comment: e.comment || '', related: e.related || [] };
    state.events.push(ev);
    (ev.related || []).forEach(function (rid) { var o = byId(state.events, rid); if (o) { o.related = o.related || []; if (o.related.indexOf(ev.id) < 0) o.related.push(ev.id); } });
    return ev;
  }
  function notify(uid, n) {
    if (!uid || uid === me().id) return;
    state.notifications.push({ id: 'n-' + (state.notifications.length + 1) + '-' + Date.now(), toUserId: uid, title: n.title, body: n.body, href: n.href, delivered: false });
  }
  function notifyApprovers(item, title, body, href) {
    var plan = approvalPlan(item), notified = [];
    slotState(item).forEach(function (s) {
      if (s.decision) return;
      s.slot.allowed.forEach(function (uid) { if (uid !== item.requesterId && notified.indexOf(uid) < 0 && (s.slot.allowed.length === 1 || uid === 'u-srojo' || plan.prod)) { notified.push(uid); notify(uid, { title: title, body: body, href: href }); } });
    });
    return notified;
  }

  /* --- Requests --- */
  function createRequestFromBlueprint(bpKey, params, opts) {
    opts = opts || {};
    var bp = state.blueprints[bpKey];
    tick(2);
    var id = nextId('request', 'PR-');
    var v = instantiateVersion(state, bpKey, variantFor(bpKey, params), params, 1, 'u-assistant');
    var req = { id: id, type: bp.type, projectId: bp.projectId, title: bp.title, sourceEnvironmentId: bp.sourceEnvironmentId, targetEnvironmentId: bp.targetEnvironmentId,
      requesterId: me().id, status: 'Draft', createdAt: nowIso(), submittedAt: null, currentVersion: 1, blueprint: bpKey,
      versions: [ v ], decisions: [], reviewerChat: [], runs: [], chat: opts.chat || [], editedParams: opts.editedParams || [] };
    state.requests.push(req);
    return req;
  }
  function addRequest(req) {
    tick(2);
    req.id = nextId('request', 'PR-');
    req.requesterId = req.requesterId || me().id;
    req.status = 'Draft'; req.createdAt = nowIso(); req.submittedAt = null; req.currentVersion = 1;
    req.decisions = []; req.reviewerChat = []; req.runs = [];
    req.versions[0].createdAt = nowIso();
    state.requests.push(req);
    return req;
  }
  function submit(req) {
    tick(1);
    var v = currentVersion(req);
    req.status = 'InReview'; req.submittedAt = nowIso();
    delete req.editBase; // what the requester submits is the new baseline for "requested vs approved"
    addEvent({ type: 'Submitted', projectId: req.projectId, requestId: req.id, versionNo: v.no, summary: (v.no > 1 ? 'Resubmitted v' : 'Submitted v') + v.no + ': ' + req.title });
    tick(1);
    var r = v.reviewer || { level: 'green', findings: [] };
    var warn = r.findings.filter(function (f) { return f.level === 'warn'; }).length, danger = r.findings.filter(function (f) { return f.level === 'danger'; }).length;
    addEvent({ type: 'ReviewerReport', actorId: 'u-reviewer', projectId: req.projectId, requestId: req.id, versionNo: v.no,
      summary: 'Reviewer on v' + v.no + ': ' + r.level + (danger ? ' · ' + danger + ' high risk' + (danger > 1 ? 's' : '') : '') + (warn ? ' · ' + warn + ' warning' + (warn > 1 ? 's' : '') : '') });
    var who = notifyApprovers(req, req.id + ' · v' + v.no + ' needs your approval', req.title + ' · requested by ' + user(req.requesterId).name + (isProdReq(req) ? ' · PRODUCTION' : ''), 'approval-inbox.html?id=' + req.id);
    save();
    return who;
  }
  function decide(item, decision, comment, opts) {
    opts = opts || {};
    var uid = me().id, isAccess = item.kind === 'access' || /^AR-/.test(item.id);
    tick(opts.minutes || 4);
    var vno = versionNoOf(item);
    var d = { versionNo: vno, userId: uid, decision: decision, at: nowIso(), comment: comment || '' };
    item.decisions = item.decisions || [];
    var label = isAccess ? item.id : item.id + ' v' + vno;
    if (decision === 'Approved') {
      var slot = null;
      slotState(item).forEach(function (s) { if (!slot && !s.decision && s.slot.allowed.indexOf(uid) >= 0) slot = s.slot; });
      d.slot = slot ? slot.key : 'devops';
      d.mode = 'Manual';
      item.decisions.push(d);
      var remaining = slotState(item).filter(function (s) { return !s.decision; });
      if (remaining.length) {
        addEvent({ type: 'Approved', projectId: item.projectId, requestId: isAccess ? null : item.id, accessId: isAccess ? item.id : null, versionNo: vno, comment: comment,
          summary: 'Approved ' + label + ' (' + (slotState(item).length - remaining.length) + ' of ' + slotState(item).length + ')' });
        notifyApprovers(item, item.id + ' needs the second approval', item.title + ' · approved by ' + me().name + ', waiting for you', 'approval-inbox.html?id=' + item.id);
        save();
        return { complete: false, waitingFor: remaining.map(function (s) { return s.slot.allowed.map(function (u) { return user(u).name; }).join(' or '); }) };
      }
      if (isAccess) {
        item.status = 'Active'; item.decidedBy = uid; item.decidedAt = nowIso(); item.activatedAt = nowIso();
        item.expiresAt = new Date(Date.parse(nowIso()) + item.durationHours * 3600000).toISOString().replace('.000Z', 'Z');
        addEvent({ type: 'AccessGranted', projectId: item.projectId, accessId: item.id, comment: comment, summary: item.role + ' on ' + item.resourceGroup + ' granted to ' + user(item.requesterId).name + ' until ' + fmtDateTime(item.expiresAt) + ' (PIM, auto-expires)' });
        notify(item.requesterId, { title: item.id + ' approved', body: item.role + ' on ' + item.resourceGroup + ' is active until ' + fmtDateTime(item.expiresAt), href: 'access-requests.html' });
      } else {
        item.status = 'Approved';
        addEvent({ type: 'Approved', projectId: item.projectId, requestId: item.id, versionNo: vno, comment: comment, summary: 'Approved ' + label + ' · manual mode' + (slotState(item).length > 1 ? ' · all ' + slotState(item).length + ' approvals in' : '') });
        notify(item.requesterId, { title: item.id + (item.editBase ? ' approved with changes' : ' approved'), body: item.title + (item.editBase ? ' · v' + vno + ' differs from what you asked for: see the comparison' : ' · v' + vno + ' will be run manually by DevOps'), href: 'my-requests.html?id=' + item.id });
        if (uid !== 'u-srojo') notify('u-srojo', { title: item.id + ' is ready to run', body: item.title + ' · approved, manual mode', href: 'execution.html?id=' + item.id });
      }
      save();
      return { complete: true };
    }
    item.decisions.push(d);
    if (decision === 'Rejected') {
      item.status = 'Rejected';
      if (isAccess) { item.decidedBy = uid; item.decidedAt = nowIso(); }
      addEvent({ type: isAccess ? 'AccessRejected' : 'Rejected', projectId: item.projectId, requestId: isAccess ? null : item.id, accessId: isAccess ? item.id : null, versionNo: vno, comment: comment, summary: 'Rejected ' + label });
      notify(item.requesterId, { title: item.id + ' was rejected', body: me().name + ': ' + comment, href: isAccess ? 'access-requests.html' : 'my-requests.html?id=' + item.id });
    } else if (decision === 'ChangesRequested') {
      item.status = 'ChangesRequested';
      addEvent({ type: 'ChangesRequested', projectId: item.projectId, requestId: item.id, versionNo: vno, comment: comment, summary: 'Changes requested on ' + label });
      notify(item.requesterId, { title: 'Changes requested on ' + item.id, body: me().name + ': ' + comment, href: 'my-requests.html?id=' + item.id });
    } else if (decision === 'Comment') {
      addEvent({ type: 'Comment', projectId: item.projectId, requestId: isAccess ? null : item.id, accessId: isAccess ? item.id : null, versionNo: vno, comment: comment, summary: 'Comment on ' + label });
      if (item.requesterId !== uid) notify(item.requesterId, { title: 'New comment on ' + item.id, body: me().name + ': ' + comment, href: 'my-requests.html?id=' + item.id });
    }
    save();
    return { complete: true };
  }
  function createNextVersion(req, reason) {
    tick(6);
    var cur = currentVersion(req), nv;
    if (req.blueprint && state.blueprints[req.blueprint] && !cur.handEdited) {
      var bp = state.blueprints[req.blueprint];
      var nextKey = (bp.next && bp.next[cur.variant]) || cur.variant;
      nv = instantiateVersion(state, req.blueprint, nextKey, cur.params, cur.no + 1, 'u-assistant', nextKey === cur.variant ? (reason || 'Revised after review') : null);
    } else {
      nv = clone(cur); nv.no = cur.no + 1; nv.createdAt = nowIso(); nv.createdBy = 'u-assistant'; nv.reason = reason || 'Revised after review';
      delete nv.editedBy; delete nv.editReason;
    }
    req.versions.push(nv); req.currentVersion = nv.no; req.status = 'Draft';
    addEvent({ type: 'VersionCreated', projectId: req.projectId, requestId: req.id, versionNo: nv.no, summary: 'v' + nv.no + ' created by the assistant: ' + nv.reason + '. Previous approvals no longer apply.' });
    save();
    return nv;
  }

  /* --- Runs (execution and verification) --- */
  function lastRun(req) { return req.runs && req.runs.length ? req.runs[req.runs.length - 1] : null; }
  function startRun(req) {
    tick(3);
    var v = currentVersion(req);
    var run = { versionNo: v.no, mode: 'Manual', status: 'Running', attempt: (req.runs || []).filter(function (r) { return r.versionNo === v.no; }).length + 1,
      startedAt: nowIso(), finishedAt: null, steps: v.steps.map(function () { return 'pending'; }), failedStep: null, error: null, verification: { status: 'NotRun', diff: [] } };
    req.runs.push(run); req.status = 'Running';
    addEvent({ type: 'RunStarted', projectId: req.projectId, requestId: req.id, versionNo: v.no, summary: 'Run of v' + v.no + ' started (manual mode' + (run.attempt > 1 ? ', attempt ' + run.attempt : '') + ')' });
    save();
    return run;
  }
  function failRun(req, stepIndex) {
    var run = lastRun(req), v = currentVersion(req), f = v.failure;
    tick(2);
    run.status = 'Failed'; run.failedStep = stepIndex + 1; run.finishedAt = nowIso();
    run.error = f ? f.code + ': ' + f.message : 'Step failed';
    for (var i = 0; i < run.steps.length; i++) run.steps[i] = i < stepIndex ? 'done' : i === stepIndex ? 'failed' : 'skipped';
    run.verification = { status: 'Diff', at: nowIso(), diff: f ? clone(f.verificationDiff) : [] };
    req.status = 'Failed';
    var ev = addEvent({ type: 'RunFailed', projectId: req.projectId, requestId: req.id, versionNo: v.no, summary: 'Run of v' + v.no + ' failed at step ' + (stepIndex + 1) + ' of ' + run.steps.length + (f ? ' · ' + f.code : '') });
    req.failureEventId = ev.id;
    tick(1);
    addEvent({ type: 'VerificationDiff', actorId: 'u-platform', projectId: req.projectId, requestId: req.id, versionNo: v.no, summary: 'Verification what-if not empty: ' + run.verification.diff.length + ' differences left (partial state)', related: [ ev.id ] });
    notify(req.requesterId, { title: req.id + ' run failed at step ' + (stepIndex + 1), body: 'DevOps is on it. Partial state recorded.', href: 'my-requests.html?id=' + req.id });
    save();
  }
  function finishRun(req, manual) {
    var run = lastRun(req), v = currentVersion(req);
    tick(manual ? 12 : 2);
    run.status = 'Succeeded'; run.finishedAt = nowIso();
    for (var i = 0; i < run.steps.length; i++) run.steps[i] = 'done';
    run.verification = { status: 'Running', diff: [] };
    req.status = 'Executed';
    addEvent({ type: manual ? 'MarkedRunManually' : 'RunSucceeded', projectId: req.projectId, requestId: req.id, versionNo: v.no, summary: manual ? 'v' + v.no + ' marked as run manually in Azure CLI by ' + me().name : 'All ' + run.steps.length + ' steps of v' + v.no + ' succeeded' });
    save();
  }
  function verify(req) {
    var run = lastRun(req), v = currentVersion(req);
    tick(2);
    run.verification = { status: 'Empty', at: nowIso(), diff: [] };
    req.status = 'Verified';
    addEvent({ type: 'VerificationEmpty', actorId: 'u-platform', projectId: req.projectId, requestId: req.id, versionNo: v.no, summary: 'Verification what-if is empty: Azure matches the approved preview of v' + v.no });
    addEvent({ type: 'Verified', actorId: 'u-platform', projectId: req.projectId, requestId: req.id, versionNo: v.no, summary: req.id + ' verified', related: req.failureEventId ? [ req.failureEventId ] : [] });
    applyEffects(req);
    notify(req.requesterId, { title: req.id + ' verified', body: req.title + ' · Azure matches what was approved', href: 'my-requests.html?id=' + req.id });
    save();
  }
  function applyEffects(req) {
    var l = req.links || {};
    if ((req.type === 'DriftAdoption' || req.type === 'DriftRevert') && l.resourceId) {
      var res = resource(l.resourceId);
      if (res && res.drift) {
        var ch = res.drift.changes[0];
        if (req.type === 'DriftRevert' && res.settings) res.settings[ch.property.replace('App setting ', '')] = ch.templateValue;
        res.drift = null; res.managedBy = 'platform';
      }
      var bg = l.breakGlassId && access(l.breakGlassId);
      if (bg && bg.followUp && bg.followUp.status === 'Open') {
        bg.followUp.status = 'Done';
        addEvent({ type: 'FollowUpClosed', actorId: 'u-platform', projectId: req.projectId, accessId: bg.id, requestId: req.id, summary: 'Break-glass ' + bg.id + ' follow-up closed by ' + req.id, related: l.relatedEvents || [] });
      }
    }
    if (req.type === 'EnvironmentDelete' && l.environmentId) { var e = env(l.environmentId); if (e) e.deleted = true; state.resources = state.resources.filter(function (r) { return r.environmentId !== l.environmentId; }); }
    if (req.type === 'ResourceDelete' && l.resourceId) { state.resources = state.resources.filter(function (r) { return r.id !== l.resourceId; }); }
    if (req.type === 'NewProject' && l.projectId) {
      var p = project(l.projectId); p.status = 'Active';
      var code = p.code, eid = code + '-dev';
      if (!env(eid)) {
        state.environments.push({ id: eid, projectId: p.id, name: 'dev', subscriptionId: 'sub-nonprod', resourceGroup: 'rg-' + code + '-dev', region: l.region || 'East US 2', isProduction: false, expiresAt: l.expires || '2027-06-30', ownerId: p.ownerId, locks: [] });
        var tags = { owner: user(p.ownerId).upn, 'cost-center': (p.costCenter || '').split(' ')[0], expires: l.expires || '2027-06-30', environment: 'dev' };
        [ [ 'asp', 'asp-' + code + '-dev', 'App Service plan', 'B2 × 1' ], [ 'app-api', 'app-' + code + '-api-dev', 'App Service', 'on asp-' + code + '-dev' ], [ 'app-web', 'app-' + code + '-web-dev', 'App Service', 'on asp-' + code + '-dev' ],
          [ 'sqldb', 'sql-' + code + '-dev/sqldb-' + code, 'Azure SQL database', 'S1' ], [ 'kv', 'kv-' + code + '-dev', 'Key Vault', 'Standard' ], [ 'appi', 'appi-' + code + '-dev', 'Application Insights', 'Workspace-based' ], [ 'st', 'st' + code + 'dev', 'Storage account', 'Standard_LRS' ] ]
          .forEach(function (x) { state.resources.push({ id: eid + '/' + x[0], environmentId: eid, resourceGroup: 'rg-' + code + '-dev', logicalKey: x[0], name: x[1], type: x[2], sku: x[3], config: 'Golden path', managedBy: 'platform', tags: clone(tags), connections: [] }); });
      }
    }
  }

  /* --- Builders for requests created outside the chat --- */
  /*
    Every script follows the same shape (docs/06-deployment-model.md):
      1. select subscription   2. what-if preview   3. ONE deployment stack   4. what-if verification
    Convention: one deployment stack per environment, stack-<project>-<env>, deployed with
    --action-on-unmanage detachAll --deny-settings-mode none. Rollback = redeploy the last good
    template version to the same stack. A step outside the deployment is allowed only when Azure
    requires it; it is marked outOfBand with tone warn or danger and explains why.
  */
  var ARM_TYPES = { 'Storage account': 'Microsoft.Storage/storageAccounts', 'Virtual machine': 'Microsoft.Compute/virtualMachines',
    'Public IP address': 'Microsoft.Network/publicIPAddresses', 'App Service': 'Microsoft.Web/sites', 'Key Vault': 'Microsoft.KeyVault/vaults' };
  function stackName(rg) { return 'stack-' + String(rg || '').replace(/^rg-/, ''); }
  function subOf(e) { var s = e && byId(state.subscriptions, e.subscriptionId); return s ? s.name : 'sub-contoso-nonprod'; }
  var script = {
    select: function (sub) { return { command: 'az account set --subscription ' + sub, explanation: 'Switches to the ' + (/prod$/.test(sub) && !/nonprod$/.test(sub) ? 'production' : 'non-production') + ' subscription.' }; },
    whatIf: function (rg, tpl, params, explanation) { return { command: 'az deployment group what-if -g ' + rg + ' --template-file ' + tpl + (params ? ' --parameters ' + params : ''), explanation: explanation || 'Preview only; changes nothing.' }; },
    stack: function (rg, tpl, params, explanation, opts) {
      opts = opts || {};
      var s = { command: 'az stack group create --name ' + stackName(rg) + ' -g ' + rg + ' --template-file ' + tpl + (params ? ' --parameters ' + params : '') +
        ' --action-on-unmanage ' + (opts.unmanage || 'detachAll') + ' --deny-settings-mode none --yes', explanation: explanation };
      if (opts.tone) s.tone = opts.tone;
      return s;
    },
    verify: function (rg, tpl, params) { return { command: 'az deployment group what-if -g ' + rg + ' --template-file ' + tpl + (params ? ' --parameters ' + params : ''), explanation: 'Verification: should come back empty.' }; }
  };

  var build = {
    drift: function (res, mode) {
      var e = env(res.environmentId), d = res.drift, ch = d.changes[0], adopt = mode === 'adopt';
      var tpl = d.template.split(' ')[0], setting = ch.property.replace('App setting ', ''), rg = e.resourceGroup, pf = '@' + e.name + '.params.json';
      var tv = (d.template.match(/v(\d+)/) || [ 0, '14' ])[1], nextTv = +tv + 1;
      var v = { no: 1, createdBy: 'u-assistant', reason: adopt ? 'Adopt the portal change into the template' : 'Revert Azure to the template', template: tpl, params: {},
        whatIf: adopt ? [
          { resource: res.name, type: res.type, change: 'NoChange', detail: 'Azure already has ' + setting + ' = ' + ch.actualValue },
          { resource: tpl, type: 'Template (platform store)', change: 'Modify', detail: setting + ': ' + ch.templateValue + ' → ' + ch.actualValue + ' (template v' + tv + ' → v' + nextTv + ')' } ] : [
          { resource: res.name, type: res.type, change: 'Modify', detail: setting + ': ' + ch.actualValue + ' → ' + ch.templateValue + ' (app restarts)' } ],
        steps: adopt ? [
          script.select(subOf(e)),
          script.whatIf(rg, tpl, pf, 'Preview of template v' + nextTv + ' (the assistant already wrote ' + setting + ' = ' + ch.actualValue + ' into it): no change in Azure, because Azure already has this value.'),
          script.stack(rg, tpl, pf, 'One deployment (' + stackName(rg) + ') of template v' + nextTv + '. Changes nothing in Azure; it records v' + nextTv + ' as the stack\'s last good version, so a later redeploy can\'t silently undo the portal change.'),
          script.verify(rg, tpl, pf) ] : [
          script.select(subOf(e)),
          script.whatIf(rg, tpl, pf, 'Preview: one app setting goes back to the template value.'),
          script.stack(rg, tpl, pf, 'One deployment (' + stackName(rg) + ') of the current template v' + tv + ': sets ' + setting + ' back to ' + ch.templateValue + '. The app restarts.', { tone: 'warn' }),
          script.verify(rg, tpl, pf) ],
        reviewer: adopt ? { level: 'yellow', summary: 'Review before approving · 1 warning', findings: [
          { level: 'warn', title: 'Change made during break-glass ' + (d.breakGlassId || ''), detail: 'Confirm with ' + user(d.changedBy).name + ' that the flag is meant to stay on after the incident.' },
          { level: 'ok', title: 'Nothing changes in Azure', detail: 'The deployment only records template v' + nextTv + '; the preview and the verification what-if should be empty.' },
          { level: 'ok', title: 'Closes the follow-up', detail: 'The break-glass follow-up is closed when this is verified.' } ] } : { level: 'yellow', summary: 'Review before approving · 2 warnings', findings: [
          { level: 'warn', title: 'May bring the incident back', detail: 'The flag was turned on to fix ' + (d.breakGlassId ? 'the incident behind ' + d.breakGlassId : 'an incident') + '. Reverting re-enables the old behavior.' },
          { level: 'warn', title: 'App restart in production', detail: 'Schedule it outside business hours.' } ] },
        policy: [ { rule: 'Production change', result: 'Warn', detail: 'Extra approval required' }, { rule: 'Required tags', result: 'Pass', detail: 'owner, cost-center' } ],
        cost: { currentMonthly: 0, newMonthly: 0 }, clonePlan: [],
        bicep: [ '// ' + tpl + ' v' + (adopt ? nextTv : tv) + ' (excerpt)', '// Azure replaces the whole app settings list on every write. The platform\'s merge module', '// keeps every other setting of ' + res.name + ' as it is at deploy time; no person or agent sees their values', 'module settings \'platform/appsettings-merge.bicep\' = {', '  name: \'appsettings-merge\'', '  params: {', '    appName: \'' + res.name + '\'', '    managedSettings: {',
          '      \'' + setting + '\': \'' + (adopt ? ch.actualValue : ch.templateValue) + '\'' + (adopt ? '   // adopted from the portal change (' + (d.breakGlassId || 'drift') + ')' : ''), '    }', '    removeSettings: []', '  }', '}' ],
        comparison: [], failure: null };
      return { type: adopt ? 'DriftAdoption' : 'DriftRevert', projectId: e.projectId, title: (adopt ? 'Adopt portal change into template — ' : 'Revert portal change — ') + res.name,
        sourceEnvironmentId: null, targetEnvironmentId: e.id, blueprint: null, versions: [ v ], links: { resourceId: res.id, breakGlassId: d.breakGlassId, relatedEvents: d.eventIds || [] } };
    },
    deleteEnvironment: function (e) {
      var rs = resourcesOf(e.id);
      var v = { no: 1, createdBy: 'u-assistant', reason: 'Environment reached its expiry date', template: '—', params: {},
        whatIf: rs.map(function (r) { return { resource: r.name, type: r.type, change: 'Delete', detail: r.type === 'Azure SQL database' ? 'Data is deleted with the server, including its point-in-time backups (export first if it matters)' : r.type === 'Key Vault' ? 'Soft-deleted for 90 days; name stays reserved' : '' }; }),
        steps: [ script.select(subOf(e)),
          { command: 'az resource list -g ' + e.resourceGroup + ' -o table', explanation: 'Preview: lists the ' + rs.length + ' resources that will be deleted. Deleting an environment is not a deployment, so there is no what-if.' },
          { command: 'az group delete --name ' + e.resourceGroup + ' --yes', explanation: 'A deployment can\'t delete a resource group. Deletes the group and everything in it in one Azure operation. Nothing to roll back: data goes with it (deleting the SQL server also deletes its point-in-time backups; Key Vaults stay soft-deleted for 90 days).', tone: 'danger', outOfBand: true },
          { command: 'az group exists --name ' + e.resourceGroup, explanation: 'Verification: should return false.' } ],
        reviewer: { level: 'yellow', summary: 'Irreversible · confirm with the owner', findings: [ { level: 'warn', title: 'Deletes ' + rs.length + ' resources', detail: 'Owner: ' + user(e.ownerId).name + '. Key Vaults stay soft-deleted for 90 days and keep their names reserved.' }, { level: 'info', title: 'Out-of-band delete', detail: 'Not a deployment, so there is no rollback; only backups and soft delete can bring something back.' }, { level: 'ok', title: 'Not production', detail: 'No locks involved.' } ] },
        policy: [ { rule: 'Lifecycle: expires tag', result: 'Pass', detail: 'Expired on ' + fmtDate(e.expiresAt) } ], cost: { currentMonthly: 300, newMonthly: 0 }, clonePlan: [], bicep: [ '// No template: deletes ' + e.resourceGroup, '// A deployment can\'t delete a resource group, so this request uses az group delete (out-of-band step 3).' ], comparison: [], failure: null };
      return { type: 'EnvironmentDelete', projectId: e.projectId, title: 'Delete environment ' + e.resourceGroup, sourceEnvironmentId: null, targetEnvironmentId: e.id, blueprint: null, versions: [ v ], links: { environmentId: e.id } };
    },
    deleteResource: function (r) {
      var e = r.environmentId ? env(r.environmentId) : null, t = ARM_TYPES[r.type] || '<type>';
      var v = { no: 1, createdBy: 'u-assistant', reason: 'Orphaned resource without owner tag', template: '—', params: {},
        whatIf: [ { resource: r.name, type: r.type, change: 'Delete', detail: r.config } ],
        steps: [ script.select(subOf(e)),
          { command: 'az resource show -g ' + r.resourceGroup + ' -n ' + r.name + ' --resource-type ' + t, explanation: 'Preview: shows the resource that will be deleted. No template manages it, so there is no what-if.' },
          { command: 'az resource delete -g ' + r.resourceGroup + ' -n ' + r.name + ' --resource-type ' + t, explanation: 'It was made by hand and no template or stack owns it, so a deployment can\'t delete it. Irreversible.', tone: 'danger', outOfBand: true },
          { command: 'az resource show -g ' + r.resourceGroup + ' -n ' + r.name + ' --resource-type ' + t, explanation: 'Verification: should return not found.' } ],
        reviewer: { level: 'yellow', summary: '1 warning', findings: [ { level: 'warn', title: 'No owner to confirm with', detail: 'Activity Log shows it was created by hand. Ask in the team channel before deleting.' }, { level: 'info', title: 'Out-of-band delete', detail: 'Not a deployment, so there is no rollback.' } ] },
        policy: [ { rule: 'Required tags', result: 'Warn', detail: 'Missing owner tag (why it is flagged); Policy does not block the delete' } ], cost: { currentMonthly: 40, newMonthly: 0 }, clonePlan: [], bicep: [ '// No template: deletes ' + r.name, '// Made by hand; no template or stack manages it, so this request deletes it directly (out-of-band step 3).' ], comparison: [], failure: null };
      return { type: 'ResourceDelete', projectId: r.environmentId ? env(r.environmentId).projectId : null, title: 'Delete orphaned ' + r.name, sourceEnvironmentId: null, targetEnvironmentId: r.environmentId, resourceGroup: r.resourceGroup, blueprint: null, versions: [ v ], links: { resourceId: r.id } };
    },
    rollback: function (req) {
      var e = targetEnv(req), f = currentVersion(req).failure || { created: [] }, rg = e.resourceGroup;
      var tpl = (currentVersion(req).template || '').replace('.bicep', '.last-good.json');
      var v = { no: 1, createdBy: 'u-assistant', reason: 'Redeploy the last verified template after a failed run of ' + req.id, template: tpl, params: {},
        whatIf: f.created.map(function (c) { return { resource: c.split(' · ')[0], type: 'Partial change', change: /created/.test(c) ? 'Delete' : 'Modify', detail: 'Undo: not in the last verified deployment' }; }),
        steps: [ script.select(subOf(e)),
          script.whatIf(rg, tpl, null, 'Preview: compares Azure with the last verified version; shows what the failed run left behind.'),
          script.stack(rg, tpl, null, 'One deployment (' + stackName(rg) + ') of the last verified version. deleteResources, instead of the standard detachAll, deletes what the failed run added that the last good version doesn\'t have. Resources the stack never managed are left alone. Data is not restored.', { unmanage: 'deleteResources', tone: 'danger' }),
          script.verify(rg, tpl, null) ],
        reviewer: { level: 'yellow', summary: '1 warning', findings: [ { level: 'warn', title: 'deleteResources deletes extras', detail: 'Anything the stack manages that is not in the last good version is removed, including what the failed run created.' }, { level: 'ok', title: 'Same stack, previous version', detail: 'This is the standard rollback: redeploy the last good template to the same stack.' } ] },
        policy: [ { rule: 'Required tags', result: 'Pass', detail: '' } ], cost: { currentMonthly: 412, newMonthly: 120 }, clonePlan: [], bicep: [ '// ' + tpl + ': deployment snapshot verified on ' + fmtDate('2026-11-28') + ' (last good version)', '// Redeployed to ' + stackName(rg) + ' with --action-on-unmanage deleteResources' ], comparison: [], failure: null };
      return { type: 'Rollback', projectId: req.projectId, title: 'Redeploy last good — ' + e.resourceGroup, sourceEnvironmentId: null, targetEnvironmentId: e.id, blueprint: null, versions: [ v ], links: { fromRequestId: req.id } };
    },
    newProject: function (f) {
      var gp = state.goldenPath, code = f.code, envName = 'dev';
      function n(s) { return s.replace(/\{code\}/g, code).replace(/\{env\}/g, envName); }
      var owner = user(f.ownerId), cc = f.costCenter.split(' ')[0], loc = f.region.toLowerCase().replace(/ /g, '');
      var tpl = 'golden-path/new-project.bicep', pf = '@golden-path/' + code + '-dev.params.json', stack = n('stack-{code}-{env}');
      var whatIf = [ { resource: n('rg-{code}-{env}'), type: 'Resource group', change: 'Create', detail: 'Tags owner=' + owner.upn + ', cost-center=' + cc + ', expires=' + f.expires + ', environment=dev' } ];
      gp.naming.slice(1).forEach(function (x) { whatIf.push({ resource: n(x.pattern), type: x.type, change: 'Create', detail: x.type.indexOf('SQL') >= 0 ? 'Entra-only authentication' : x.type === 'Key Vault' ? 'RBAC · purge protection' : x.type.indexOf('App Service (') === 0 ? 'System-assigned managed identity' : '' }); });
      whatIf.push({ resource: n('id-{code}-{env}-pipeline'), type: 'Managed identity', change: 'Create', detail: 'Identity the Azure DevOps service connection uses' });
      gp.identities.forEach(function (x) { whatIf.push({ resource: n(x.identity).replace(/ \(.*\)$/, '') + ' → ' + n(x.scope), type: 'Role assignment', change: 'Create', detail: x.role }); });
      whatIf.push({ resource: 'bud-' + code, type: 'Budget', change: 'Create', detail: money(f.budget) + '/mo · alerts at 80% and 100%' });
      whatIf.push({ resource: n('sc-{code}-{env}'), type: 'Azure DevOps service connection', change: 'Create', detail: 'Workload identity federation (no secret) · created in Azure DevOps after the deployment' });
      whatIf.push({ resource: 'fic-' + n('sc-{code}-{env}'), type: 'Federated credential', change: 'Create', detail: 'Added after the service connection exists: Azure DevOps issues its issuer and subject' });
      gp.pipelines.forEach(function (p) { whatIf.push({ resource: n(p.name), type: 'Azure DevOps pipeline', change: 'Create', detail: p.purpose }); });
      var total = gp.monthlyCost.reduce(function (a, c) { return a + c.usd; }, 0);
      var subWhatIf = 'az deployment sub what-if --location ' + loc + ' --template-file ' + tpl + ' --parameters ' + pf;
      var v = { no: 1, createdBy: 'u-assistant', reason: 'Golden path: standard stack, dev only', template: tpl, params: { code: code },
        whatIf: whatIf,
        steps: [
          script.select('sub-contoso-nonprod'),
          { command: subWhatIf, explanation: 'Preview only. Subscription scope, because the resource group itself is part of the template.' },
          { command: 'az stack sub create --name ' + stack + ' --location ' + loc + ' --template-file ' + tpl + ' --parameters ' + pf + ' --action-on-unmanage detachAll --deny-settings-mode none --yes',
            explanation: 'One deployment (' + stack + '): the resource group with its mandatory tags and the standard stack: plan, 2 apps with managed identities, Azure SQL (Entra-only), Key Vault, App Insights, Log Analytics, storage, role assignments, the pipeline identity, and the monthly budget with alerts at 80% and 100%.' },
          { command: 'az devops service-endpoint create --service-endpoint-configuration ' + n('sc-{code}-{env}') + '.json --organization https://' + state.meta.devopsOrg + ' --project "' + f.name + '"', explanation: 'The service connection lives in Azure DevOps, not in Azure, so Bicep can\'t create it. ' + n('sc-{code}-{env}') + '.json (generated with the request) uses scheme WorkloadIdentityFederation, so there is no secret to rotate. Put the client id of the pipeline identity created in step 3 into the file before running.', tone: 'warn', outOfBand: true },
          { command: 'az identity federated-credential create --name fic-' + n('sc-{code}-{env}') + ' --identity-name ' + n('id-{code}-{env}-pipeline') + ' -g ' + n('rg-{code}-{env}') + ' --issuer "$(az devops service-endpoint list --organization https://' + state.meta.devopsOrg + ' --project "' + f.name + '" --query "[?name==\'' + n('sc-{code}-{env}') + '\'].authorization.parameters.workloadIdentityFederationIssuer | [0]" -o tsv)" --subject "$(az devops service-endpoint list --organization https://' + state.meta.devopsOrg + ' --project "' + f.name + '" --query "[?name==\'' + n('sc-{code}-{env}') + '\'].authorization.parameters.workloadIdentityFederationSubject | [0]" -o tsv)" --audiences api://AzureADTokenExchange', explanation: 'Lets the service connection sign in as the pipeline identity. It can only run now: Azure DevOps produces the issuer and subject when the connection is created.', tone: 'warn', outOfBand: true },
          { command: 'az pipelines create --name ' + n('{code}-infra') + ' --repository ' + code + ' --repository-type tfsgit --branch main --yml-path infra/azure-pipelines.yml --skip-first-run true --organization https://' + state.meta.devopsOrg + ' --project "' + f.name + '"', explanation: 'Same reason: the infra pipeline (what-if on pull requests, deploy after approval) is an Azure DevOps object.', tone: 'warn', outOfBand: true },
          { command: subWhatIf, explanation: 'Verification: should come back empty.' } ],
        reviewer: { level: 'green', summary: 'Standard template, no deviations', findings: [
          { level: 'ok', title: 'Golden path unchanged', detail: 'Only name, owner, cost center and expiry differ from the standard template.' },
          { level: 'ok', title: 'No secrets anywhere', detail: 'Managed identities, Key Vault references and workload identity federation.' },
          { level: 'ok', title: 'Azure SQL Entra-only', detail: 'SQL logins with passwords are disabled.' },
          { level: 'info', title: 'Three steps after the deployment', detail: 'The service connection and the pipeline are Azure DevOps objects, and the federated credential needs values the service connection produces.' },
          { level: 'info', title: 'Dev only', detail: 'Test and prod come later by cloning ("Make test match dev").' } ] },
        policy: [ { rule: 'Allowed locations', result: 'Pass', detail: f.region }, { rule: 'Required tags', result: 'Pass', detail: 'owner, cost-center, expires' }, { rule: 'SQL Entra-only authentication', result: 'Pass', detail: '' }, { rule: 'Public blob access disabled', result: 'Pass', detail: '' } ],
        cost: { currentMonthly: 0, newMonthly: total }, clonePlan: [], comparison: [], failure: null,
        bicep: [ '// golden-path/new-project.bicep · standard stack · subscription scope', 'targetScope = \'subscription\'', '',
          'param code string = \'' + code + '\'', 'param env string = \'dev\'', 'param location string = \'' + loc + '\'', 'param monthlyBudget int = ' + f.budget,
          'param tags object = { owner: \'' + owner.upn + '\', \'cost-center\': \'' + cc + '\', expires: \'' + f.expires + '\', environment: env }', '',
          '// The resource group is part of the template, so the whole project is one deployment', 'resource rg \'Microsoft.Resources/resourceGroups@2024-03-01\' = {', '  name: \'rg-${code}-${env}\'', '  location: location', '  tags: tags', '}', '',
          'module stack \'modules/standard-stack.bicep\' = {', '  name: \'stack-${code}-${env}\'', '  scope: rg', '  params: {', '    code: code', '    env: env', '    appServicePlanSku: \'B2\'', '    sqlSku: \'S1\'',
          '    sqlAuth: \'EntraOnly\'          // azureADOnlyAuthentication: true', '    sqlAdminGroup: \'sg-${code}-sql-admins\'', '    keyVaultRbac: true', '    appInsights: true               // workspace-based, log-${code}-${env}',
          '    managedIdentities: true         // system-assigned on both apps', '    roleAssignments: true           // Key Vault Secrets User, Storage Blob Data Contributor',
          '    pipelineIdentity: \'id-${code}-${env}-pipeline\'   // used by sc-${code}-${env} (federated credential added after it), Contributor on the RG',
          '    monthlyBudget: monthlyBudget    // bud-${code}, alerts at 80% and 100%', '    tags: tags', '  }', '}' ] };
      return { type: 'NewProject', projectId: code, title: 'New project: ' + f.name + ' (dev, golden path)', sourceEnvironmentId: null, targetEnvironmentId: null, targetLabel: n('rg-{code}-{env}'), blueprint: null, versions: [ v ], links: { projectId: code, region: f.region, expires: f.expires } };
    }
  };

  /* ===================== 5. Shared component renderers ===================== */

  var ICONS = {
    home: '<path d="M3 10.5 12 3l9 7.5V21H3z"/><path d="M9 21v-6h6v6"/>',
    plus: '<path d="M12 5v14M5 12h14"/>',
    folder: '<path d="M3 6h6l2 2h10v11H3z"/><path d="M12 11v5M9.5 13.5h5"/>',
    chat: '<path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/>',
    list: '<path d="M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01"/>',
    key: '<circle cx="7.5" cy="15.5" r="4.5"/><path d="m11 12 9-9M16 7l3 3"/>',
    inbox: '<path d="M22 12h-6l-2 3h-4l-2-3H2"/><path d="M5.5 5h13L22 12v7H2v-7z"/>',
    play: '<path d="M6 4l14 8-14 8z"/>',
    tree: '<rect x="3" y="3" width="7" height="6" rx="1"/><rect x="14" y="15" width="7" height="6" rx="1"/><path d="M6.5 9v6a2 2 0 0 0 2 2H14"/>',
    compare: '<path d="M16 3h5v5M21 3l-7 7M8 21H3v-5M3 21l7-7"/>',
    history: '<path d="M3 12a9 9 0 1 0 3-6.7L3 8"/><path d="M3 3v5h5M12 7v5l3 2"/>',
    shield: '<path d="M12 3 4 6v6c0 5 3.5 8 8 9 4.5-1 8-4 8-9V6z"/>',
    lock: '<rect x="4" y="11" width="16" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/>',
    info: '<circle cx="12" cy="12" r="10"/><path d="M12 8v4M12 16h.01"/>',
    alert: '<path d="M10.3 3.9 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0z"/><path d="M12 9v4M12 17h.01"/>',
    check: '<path d="M20 6 9 17l-5-5"/>',
    x: '<path d="M18 6 6 18M6 6l12 12"/>',
    copy: '<rect x="9" y="9" width="12" height="12" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/>',
    send: '<path d="M22 2 11 13M22 2l-7 20-4-9-9-4z"/>',
    sun: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/>',
    moon: '<path d="M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8z"/>',
    menu: '<path d="M3 6h18M3 12h18M3 18h18"/>',
    reset: '<path d="M3 12a9 9 0 1 0 3-6.7L3 8"/><path d="M3 3v5h5"/>',
    chev: '<path d="m9 6 6 6-6 6"/>',
    flag: '<path d="M4 22V4M4 4h13l-2 4 2 4H4"/>',
    clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>',
    budget: '<path d="M3 3v18h18"/><path d="M7 15l4-4 3 3 5-6"/>',
    code: '<path d="m16 18 6-6-6-6M8 6l-6 6 6 6"/>',
    bolt: '<path d="M13 2 3 14h9l-1 8 10-12h-9z"/>'
  };
  function icon(name, size) {
    return '<svg width="' + (size || 16) + '" height="' + (size || 16) + '" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' + (ICONS[name] || '') + '</svg>';
  }
  function statusBadge(status) { var s = STATUS[status] || [status, '']; return '<span class="badge ' + s[1] + '">' + esc(s[0]) + '</span>'; }
  function typeLabel(t) { return TYPES[t] || t; }
  function envBadge(e) {
    if (!e) return '';
    return e.isProduction ? '<span class="badge b-prod" title="Production">PROD</span>' : '<span class="badge b-outline">' + esc(e.name) + '</span>';
  }
  function reqEnvBadge(req) {
    var e = targetEnv(req);
    if (e) return envBadge(e);
    if (isProdReq(req)) return '<span class="badge b-prod">PROD</span>';
    return '<span class="badge b-outline">dev</span>';
  }
  function userChip(uid) {
    var u = user(uid), rk = roleKeyOfUser(uid);
    var cls = rk === 'approver' ? 'approver' : rk === 'backup' ? 'backup' : u.system ? 'system' : '';
    return '<span class="row" style="gap:6px;display:inline-flex"><span class="avatar sm ' + cls + '" aria-hidden="true">' + esc(u.initials) + '</span>' + esc(u.name) + '</span>';
  }
  function levelDot(level) { return { ok: 'd-ok', green: 'd-ok', warn: 'd-warn', yellow: 'd-warn', danger: 'd-danger', red: 'd-danger', info: 'd-info' }[level] || ''; }
  var CHANGE_SYM = { Create: '+', Modify: '~', Delete: '−', Replace: '!', NoChange: '=' };
  var CHANGE_LABEL = { Create: 'Create', Modify: 'Modify', Delete: 'Delete', Replace: 'Replace (platform rule)', NoChange: 'No change' };

  // Component: WhatIfCounts
  function renderCounts(v) {
    var c = whatIfCounts(v);
    var html = '<div class="counts" data-component="WhatIfCounts" aria-label="What-if summary">' +
      '<div class="count c-create' + (c.Create ? '' : ' zero') + '"><b>+' + c.Create + '</b><span>create</span></div>' +
      '<div class="count c-modify' + (c.Modify ? '' : ' zero') + '"><b>~' + c.Modify + '</b><span>modify</span></div>' +
      '<div class="count c-danger' + (c.Delete ? '' : ' zero') + '"><b>−' + c.Delete + '</b><span>delete</span></div>';
    if (c.Replace) html += '<div class="count c-danger"><b>!' + c.Replace + '</b><span>replace</span></div>';
    return html + '</div>';
  }
  // Component: WhatIfTable
  function renderWhatIfTable(rows, opts) {
    opts = opts || {};
    if (!rows || !rows.length) return '<div class="empty">' + esc(opts.emptyText || 'No changes.') + '</div>';
    return '<div class="tbl-wrap"><table class="tbl" data-component="WhatIfTable"><thead><tr><th>Change</th><th>Resource</th><th class="hide-sm">Type</th><th>Detail</th></tr></thead><tbody>' +
      rows.map(function (w) {
        var danger = w.change === 'Delete' || w.change === 'Replace';
        return '<tr class="' + (danger ? 'row-danger' : '') + '"><td><span class="chg chg-' + w.change + '">' + CHANGE_SYM[w.change] + ' ' + CHANGE_LABEL[w.change] + '</span></td>' +
          '<td class="break"><code>' + esc(w.resource) + '</code></td><td class="hide-sm muted">' + esc(w.type) + '</td><td>' + (danger ? '<strong>' + esc(w.detail) + '</strong>' : esc(w.detail)) + '</td></tr>';
      }).join('') + '</tbody></table></div>';
  }
  // Component: WhatIfSummary (card)
  function renderWhatIfCard(v, opts) {
    opts = opts || {};
    var destructive = isDestructive(v);
    return '<section class="card' + (destructive ? ' prod' : '') + '" data-component="WhatIfSummary"><div class="card-h"><h2>' + esc(opts.title || 'What-if preview') + '</h2>' +
      '<span class="meta">' + (destructive ? '<span class="danger-text strong">Contains deletions or replacements</span>' : 'Bicep what-if · nothing is touched') + '</span></div>' +
      '<div class="card-b" style="padding-bottom:6px">' + renderCounts(v) + (whatIfCounts(v).Replace ? '<div class="small muted">Replace is flagged by the platform: ARM what-if has no such change type.</div>' : '') + '</div>' + renderWhatIfTable(v.whatIf) + '</section>';
  }
  // Component: ScriptSteps
  function deployCount(v) { return (v.steps || []).filter(function (s) { return /^az (stack (group|sub) create|deployment (group|sub) create)\b/.test(s.command); }).length; }
  function oobCount(v) { return (v.steps || []).filter(function (s) { return s.outOfBand; }).length; }
  function oobBadge(s) { return (s.handEdited ? '<span class="badge b-warn oob" title="Typed or changed by a person">Hand-edited</span> ' : '') + (s.outOfBand ? '<span class="badge b-' + (s.tone === 'danger' ? 'danger' : 'warn') + ' oob" title="Runs outside the deployment: not covered by a rollback">Out-of-band</span> ' : ''); }
  // One line under the script: the standard shape and what is outside it.
  function scriptShape(v) {
    var d = deployCount(v), o = oobCount(v);
    return (d === 1 ? 'One deployment: approved and rolled back as a unit (redeploy the last good version).' : d === 0 ? 'No deployment: a delete that no template manages, so there is no rollback.' : d + ' deployments.') +
      (o ? ' ' + o + ' out-of-band step' + (o > 1 ? 's' : '') + ' (marked) that Azure requires outside the deployment.' : '');
  }
  function renderSteps(v, opts) {
    opts = opts || {};
    return '<section class="card" data-component="ScriptSteps"><div class="card-h"><h2>' + esc(opts.title || 'Step-by-step script (az CLI)') + '</h2><span class="meta">Generated from <code>' + esc(v.template) + '</code> · ' + v.steps.length + ' steps</span></div>' +
      '<ol class="steps">' + v.steps.map(function (s, i) {
        return '<li class="' + (s.tone ? 'tone-' + s.tone : '') + '"><span class="n">' + (i + 1) + '</span><code>' + esc(s.command) + '</code><span class="ex">' + oobBadge(s) + esc(s.explanation) + '</span></li>';
      }).join('') + '</ol><div class="card-b small muted" data-component="ScriptShape" style="padding-top:0">' + esc(scriptShape(v)) + '</div></section>';
  }
  var REVIEW_LABEL = { green: ['Green · no blocking risks', 'ok-text'], yellow: ['Yellow · review before approving', 'warn-text'], red: ['Red · do not approve as is', 'danger-text'] };
  // Component: ReviewerPanel
  function renderReviewer(v) {
    var r = v.reviewer || { level: 'green', findings: [] }, l = REVIEW_LABEL[r.level] || REVIEW_LABEL.green;
    return '<section class="card" data-component="ReviewerPanel"><div class="card-h" style="display:block"><div class="row" style="gap:10px;flex-wrap:nowrap">' +
      '<div class="signal ' + r.level + '" role="img" aria-label="Reviewer signal: ' + r.level + '"><span></span><span></span><span></span></div>' +
      '<div><h2>Reviewer agent · v' + v.no + '</h2><div class="small strong ' + l[1] + '">' + esc(l[0]) + '</div></div></div>' +
      '<div class="small muted" style="margin-top:8px">Explains risks. Does not approve or execute.</div></div>' +
      '<ul class="findings">' + r.findings.map(function (f) {
        return '<li><span class="dot ' + levelDot(f.level) + '" aria-hidden="true"></span><div><strong>' + esc(f.title) + '</strong> — ' + esc(f.detail) + '</div></li>';
      }).join('') + '</ul></section>';
  }
  // Component: PolicyCheck
  function renderPolicy(v) {
    var cls = { Pass: 'callout-ok', Block: 'callout-danger', Warn: 'callout-warn' };
    var lbl = { Pass: 'Passes', Block: 'Blocks', Warn: 'Note' };
    return '<section class="card" data-component="PolicyCheck"><div class="card-h"><h2>Azure Policy check</h2><span class="meta">Deterministic · enforced by Azure</span></div><div class="card-b"><div class="grid-auto" style="gap:8px">' +
      (v.policy || []).map(function (p) { return '<div class="callout ' + cls[p.result] + '"><div><strong>' + lbl[p.result] + '</strong> · ' + esc(p.rule) + (p.detail ? ' <span style="opacity:.85">(' + esc(p.detail) + ')</span>' : '') + '</div></div>'; }).join('') +
      '</div></div></section>';
  }
  // Component: CostCard
  function renderCost(v, req, opts) {
    opts = opts || {};
    var c = costOf(v, req);
    if (!c) return '';
    var b = budgetFor(req.projectId);
    var scale = Math.max(c.after, c.before, c.budget) * 1.08 || 1;
    var w1 = Math.max(0, Math.min(c.before, c.after)) / scale * 100, w2 = Math.abs(c.after - c.before) / scale * 100, mark = c.budget / scale * 100;
    var badge = c.level === 'danger' ? '<span class="badge b-danger">Over budget</span>' : c.level === 'warn' ? '<span class="badge b-warn">Close to budget</span>' : '<span class="badge b-ok">Within budget</span>';
    var lines = '';
    if (c.components.length) {
      lines = '<table class="tbl" style="margin-top:10px"><tbody>' + c.components.map(function (comp) {
        var val = v.params[comp.param]; var price = (state.pricing[comp.table] || {})[val] || 0;
        return '<tr><td>' + esc(comp.label) + ' <span class="muted">(' + esc(val) + (comp.multiplier ? ' × ' + comp.multiplier : '') + ')</span></td><td class="num">' + money(price * (comp.multiplier || 1)) + '</td></tr>';
      }).join('') + (c.fixed ? '<tr><td class="muted">' + esc(c.fixedLabel || 'Other') + '</td><td class="num">' + money(c.fixed) + '</td></tr>' : '') + '</tbody></table>';
    }
    return '<section class="card" data-component="CostCard"><div class="card-h"><h2>' + esc(opts.title || 'Cost vs budget') + '</h2>' + (c.delta === 0 ? '<span class="badge b-outline">No cost change</span>' : badge) + '</div><div class="card-b">' +
      '<div class="row-between"><div><div class="small muted">Monthly cost of this ' + (req.type === 'NewProject' ? 'project (dev)' : 'environment') + '</div><div style="font-size:18px;font-weight:700">' + money(c.current) + ' → ' + money(c.next) + ' <span class="small ' + (c.delta > 0 ? 'warn-text' : 'ok-text') + '">(' + signedMoney(c.delta) + '/mo)</span></div></div>' +
      '<div style="text-align:right"><div class="small muted">Project forecast after change</div><div class="strong">' + money(c.after) + ' of ' + money(c.budget) + ' · ' + c.pct + '%</div></div></div>' +
      (b ? '<div style="margin-top:12px"><div class="bar" role="img" aria-label="Forecast ' + c.pct + '% of budget"><div class="bar-fill ' + (c.level === 'ok' ? '' : c.level) + '" style="width:' + w1.toFixed(1) + '%"></div>' +
        (c.delta > 0 ? '<div class="bar-fill ghost" style="left:' + w1.toFixed(1) + '%;width:' + w2.toFixed(1) + '%"></div>' : '') +
        '<div class="bar-mark" style="left:' + mark.toFixed(1) + '%" title="Budget"></div></div>' +
        '<div class="bar-legend"><span>Solid: forecast before (' + money(c.before) + ')</span><span>Striped: this change</span><span>Line: budget ' + money(c.budget) + '/mo</span></div></div>' : '') +
      lines + '</div></section>';
  }
  // Component: ClonePlan
  var PLAN_KIND = { secrets: 'Secrets', identity: 'Identities', network: 'Network', sql: 'SQL', data: 'Data', lock: 'Locks' };
  function renderClonePlan(list, opts) {
    opts = opts || {};
    if (!list || !list.length) return '';
    return '<section class="card" data-component="ClonePlan"><div class="card-h"><h2>' + esc(opts.title || 'Clone plan') + '</h2><span class="meta">Secrets, identities, network</span></div><div class="card-b"><ul class="plan-list">' +
      list.map(function (p) { return '<li><span class="k">' + esc(PLAN_KIND[p.kind] || p.kind) + '</span><span>' + esc(p.text) + '</span></li>'; }).join('') + '</ul></div></section>';
  }
  // Component: VersionChips
  function renderVersionChips(req, selectedNo) {
    var vs = req.versions.slice().reverse();
    return '<div class="row" data-component="VersionSelector" role="group" aria-label="Versions"><span class="small strong">Version</span>' + vs.map(function (v) {
      var cur = v.no === req.currentVersion;
      return '<button type="button" class="chip" data-version="' + v.no + '" aria-pressed="' + (v.no === selectedNo) + '">v' + v.no + (cur ? ' · current' : '') + ' — ' + esc(v.reason) + '</button>';
    }).join('') + '</div>';
  }
  // Component: ApprovalRequirements
  function renderApprovals(item) {
    var plan = approvalPlan(item), ss = slotState(item);
    return '<div data-component="ApprovalRequirements" class="stack-sm"><div class="small strong">Approvals for ' + (item.kind === 'access' || /^AR-/.test(item.id) ? item.id : 'v' + versionNoOf(item)) + ' · ' + ss.filter(function (s) { return s.decision; }).length + ' of ' + ss.length + '</div>' +
      ss.map(function (s) {
        var who = s.slot.allowed.map(function (u) { return user(u).name; }).join(' or ');
        return '<div class="row small"><span class="dot ' + (s.decision ? 'd-ok' : 'd-neutral') + '" aria-hidden="true"></span><span class="strong">' + esc(s.slot.label) + ':</span> ' +
          (s.decision ? '<span class="ok-text strong">approved by ' + esc(user(s.decision.userId).name) + '</span> <span class="muted">' + fmtDateTime(s.decision.at) + '</span>' : '<span class="muted">waiting for ' + esc(who) + '</span>') + '</div>';
      }).join('') + '<div class="small muted">' + esc(plan.note) + '</div></div>';
  }
  // Component: Timeline
  function renderTimeline(req) {
    var evs = state.events.filter(function (e) { return e.requestId === req.id; }).sort(function (a, b) { return Date.parse(a.at) - Date.parse(b.at); });
    if (!evs.length) return '<div class="empty">No events yet.</div>';
    var dotCls = { Approved: 'd-ok', Verified: 'd-ok', VerificationEmpty: 'd-ok', RunSucceeded: 'd-ok', MarkedRunManually: 'd-ok', Rejected: 'd-danger', RunFailed: 'd-danger', VerificationDiff: 'd-danger', ChangesRequested: 'd-warn', ReviewerReport: 'd-info', Submitted: 'd-info', VersionCreated: 'd-info' };
    return '<ol class="timeline" data-component="Timeline">' + evs.map(function (e) {
      var comment = e.comment;
      if (!comment) { (req.decisions || []).forEach(function (d) { if (d.at === e.at && d.comment && d.userId === e.actorId) comment = d.comment; }); }
      var cc = e.type === 'Rejected' ? 'c-reject' : e.type === 'ChangesRequested' ? '' : 'c-plain';
      return '<li><span class="tl-dot ' + (dotCls[e.type] || '') + '" aria-hidden="true"></span><div><strong>' + esc(EVENT_TYPES[e.type] || e.type) + '</strong> · ' + esc(e.summary) + '</div>' +
        '<div class="tl-meta">' + esc(user(e.actorId).name) + ' · ' + fmtDateTime(e.at) + '</div>' +
        (comment ? '<div class="tl-comment ' + cc + '">“' + esc(comment) + '”</div>' : '') + '</li>';
    }).join('') + '</ol>';
  }

  /* ===================== 6. Shell ===================== */

  var NAV = [
    { group: 'Overview', items: [ { page: 'home', href: 'index.html', label: 'Home', icon: 'home' } ] },
    { group: 'Request', items: [
      { page: 'new-request', href: 'new-request.html', label: 'New request', icon: 'chat' },
      { page: 'new-project', href: 'new-project.html', label: 'New project', icon: 'folder' },
      { page: 'my-requests', href: 'my-requests.html', label: 'My requests', icon: 'list', count: 'mine' },
      { page: 'access', href: 'access-requests.html', label: 'Access requests', icon: 'key' } ] },
    { group: 'Approve & run', items: [
      { page: 'inbox', href: 'approval-inbox.html', label: 'Approval inbox', icon: 'inbox', count: 'inbox' },
      { page: 'execution', href: 'execution.html', label: 'Execution', icon: 'play', count: 'runs' } ] },
    { group: 'Explore', items: [
      { page: 'inventory', href: 'inventory.html', label: 'Inventory', icon: 'tree', count: 'drift' },
      { page: 'compare', href: 'compare.html', label: 'Compare environments', icon: 'compare' },
      { page: 'history', href: 'history.html', label: 'History', icon: 'history' },
      { page: 'policies', href: 'policies-budgets.html', label: 'Policies & budgets', icon: 'budget' } ] },
    { group: 'Administration', adminOnly: true, items: [ { page: 'settings', href: 'settings.html', label: 'Settings', icon: 'shield' } ] }
  ];
  function navCount(kind) {
    var rk = state.ui.role, p = pendingFor(rk);
    if (kind === 'mine') return rk === 'requester' ? p.length : 0;
    if (kind === 'inbox') return rk === 'requester' ? 0 : p.filter(function (x) { return /approval-inbox/.test(x.href); }).length;
    if (kind === 'runs') return rk === 'approver' || rk === 'admin' ? p.filter(function (x) { return /execution/.test(x.href); }).length : 0;
    if (kind === 'drift') return state.resources.filter(function (r) { return r.drift && r.drift.status === 'Open'; }).length;
    return 0;
  }
  function renderHeader() {
    var el = $('#app-header'); if (!el) return;
    var r = role(), u = me(), pending = pendingFor(r.key), theme = effectiveTheme();
    var pendHref = pending.length ? pending[0].href : (r.key === 'requester' ? 'my-requests.html' : 'approval-inbox.html');
    el.className = 'app-header';
    el.innerHTML =
      '<button type="button" class="btn btn-sm menu-btn" id="menu-btn" aria-controls="app-nav" aria-expanded="false">' + icon('menu') + '<span>Menu</span></button>' +
      '<a class="brand" href="index.html"><span class="brand-mark" aria-hidden="true">DS</span><span class="brand-name">Decasoft Agentic DevOps Platform</span><span class="brand-tag">Prototype</span></a>' +
      '<div class="header-tools">' +
        '<a class="pending-pill' + (pending.length ? ' has' : '') + '" href="' + pendHref + '" data-component="PendingCounter" title="Items waiting for ' + esc(r.label) + '">' + icon('bolt', 14) + '<span id="pending-count">' + pending.length + '</span> pending</a>' +
        '<div class="role-picker" data-component="RoleSelector"><label for="role-select" class="small muted">Role</label><select id="role-select">' +
          state.roles.map(function (x) { return '<option value="' + x.key + '"' + (x.key === r.key ? ' selected' : '') + '>' + esc(x.label) + ' · ' + esc(user(x.userId).name) + '</option>'; }).join('') +
        '</select></div>' +
        '<div class="seg-group" role="group" aria-label="Theme" data-component="ThemeToggle">' +
          '<button type="button" class="seg" data-theme-set="dark" aria-pressed="' + (theme === 'dark') + '">' + icon('moon', 14) + 'Dark</button>' +
          '<button type="button" class="seg" data-theme-set="dark-ds" aria-pressed="' + (theme === 'dark-ds') + '" title="Dark, Decasoft Agentic Platform colours">' + icon('moon', 14) + 'Dark DS</button></div>' +
        '<button type="button" class="btn btn-sm" id="reset-demo" title="Reset all sample data">' + icon('reset', 14) + 'Reset demo</button>' +
        '<span class="persona" data-component="ProfileMenu"><span class="avatar ' + (r.key === 'approver' ? 'approver' : r.key === 'backup' ? 'backup' : '') + '" title="' + esc(u.name) + ' · ' + esc(r.label) + '" aria-hidden="true">' + esc(u.initials) + '</span><span class="t"><b>' + esc(u.name) + '</b><span>' + esc(r.label) + '</span></span></span>' +
      '</div>';
  }
  function renderNav(page) {
    var el = $('#app-nav'); if (!el) return;
    el.className = 'side-nav';
    el.setAttribute('aria-label', 'Main');
    el.innerHTML = '<div class="nav-inner"><div class="nav-groups">' + NAV.filter(function (g) { return !g.adminOnly || state.ui.role === 'admin'; }).map(function (g) {
      return '<div class="nav-group"><div class="nav-group-label">' + esc(g.group) + '</div>' + g.items.map(function (it) {
        var n = it.count ? navCount(it.count) : 0;
        return '<a class="nav-link" href="' + it.href + '"' + (it.page === page ? ' aria-current="page"' : '') + '>' + icon(it.icon) + '<span>' + esc(it.label) + '</span>' +
          (n ? '<span class="nav-count" aria-label="' + n + ' pending">' + n + '</span>' : '') + '</a>';
      }).join('') + '</div>';
    }).join('') + '</div><div class="nav-footnote">Signed in as <strong>' + esc(me().name) + '</strong><br>' + esc(role().label) + '<br><span class="muted">' + esc(me().title || '') + '</span></div></div>';
  }
  function renderFooter() {
    var el = $('#app-footer'); if (!el) return;
    el.className = 'app-footer';
    el.innerHTML = icon('shield', 14) + '<span><strong>This platform manages infrastructure only.</strong> App deployments and database schema migrations stay in your pipelines.</span>' +
      '<span style="margin-left:auto">Prototype · sample data · no connection to Azure · demo clock ' + fmtDateTime(nowIso()) + ' UTC</span>';
  }
  function bindShell() {
    var rs = $('#role-select');
    if (rs) rs.addEventListener('change', function () { state.ui.role = rs.value; save(); window.location.reload(); });
    $all('[data-theme-set]').forEach(function (b) {
      b.addEventListener('click', function () {
        setThemeChoice(b.getAttribute('data-theme-set')); applyTheme();
        $all('[data-theme-set]').forEach(function (x) { x.setAttribute('aria-pressed', String(x.getAttribute('data-theme-set') === effectiveTheme())); });
      });
    });
    try {
      window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', function () {
        $all('[data-theme-set]').forEach(function (x) { x.setAttribute('aria-pressed', String(x.getAttribute('data-theme-set') === effectiveTheme())); });
      });
    } catch (e) { /* old browsers */ }
    var rb = $('#reset-demo');
    if (rb) rb.addEventListener('click', function () {
      modal({ title: 'Reset demo?', body: '<p>All requests, approvals and runs you created in this tab are discarded and the sample data is restored. Your theme choice is kept.</p>',
        actions: [ { label: 'Cancel' }, { label: 'Reset demo', cls: 'btn-danger', onClick: function () { reset(); window.location.href = 'index.html'; } } ] });
    });
    var mb = $('#menu-btn'), nav = $('#app-nav');
    if (mb && nav) mb.addEventListener('click', function () { var open = nav.classList.toggle('open'); mb.setAttribute('aria-expanded', String(open)); });
  }
  function refreshShell(page) { renderHeader(); renderNav(page || currentPage); renderFooter(); bindShell(); }

  // Component: TeamsToast (mock Microsoft Teams notification) and plain toasts
  function toastRegion() {
    var r = $('#toast-region');
    if (!r) { r = document.createElement('div'); r.id = 'toast-region'; document.body.appendChild(r); }
    r.className = 'toast-region'; r.setAttribute('aria-live', 'polite'); r.setAttribute('data-component', 'ToastRegion');
    return r;
  }
  function toast(opts) {
    var r = toastRegion(), t = document.createElement('div');
    t.className = 'toast' + (opts.teams ? ' teams' : '');
    t.setAttribute('role', 'status');
    if (opts.teams) t.setAttribute('data-component', 'TeamsToast');
    t.innerHTML = '<div class="t-icon" aria-hidden="true">' + (opts.teams ? icon('chat', 16) : icon(opts.icon || 'check', 16)) + '</div><div style="min-width:0;flex:1">' +
      (opts.teams ? '<div class="t-app">Microsoft Teams (mock) · Decasoft Agentic DevOps Platform → ' + esc(me().name) + '</div>' : '') +
      '<div class="t-title">' + esc(opts.title) + '</div>' + (opts.body ? '<div class="text-2 break">' + esc(opts.body) + '</div>' : '') +
      (opts.href ? '<div class="t-actions"><a class="btn btn-sm btn-primary" href="' + esc(opts.href) + '">' + esc(opts.action || 'Open') + '</a></div>' : '') +
      '</div><button type="button" class="t-close" aria-label="Dismiss notification">' + icon('x', 14) + '</button>';
    t.querySelector('.t-close').addEventListener('click', function () { t.remove(); });
    r.appendChild(t);
    var ms = opts.ms || (opts.teams ? 9000 : 4500);
    setTimeout(function () { if (t.parentNode) t.remove(); }, ms);
    return t;
  }
  function deliverNotifications() {
    var uid = me().id;
    var mine = state.notifications.filter(function (n) { return n.toUserId === uid && !n.delivered; });
    mine.slice(-2).forEach(function (n, i) { setTimeout(function () { toast({ teams: true, title: n.title, body: n.body, href: n.href }); }, 350 + i * 250); });
    mine.forEach(function (n) { n.delivered = true; });
    if (mine.length) save();
  }

  // Component: Modal (native <dialog>)
  function modal(opts) {
    var d = document.createElement('dialog');
    d.className = 'modal'; d.setAttribute('data-component', opts.component || 'Modal');
    d.setAttribute('aria-labelledby', 'modal-title');
    d.innerHTML = '<div class="modal-h"><h2 id="modal-title">' + esc(opts.title) + '</h2><button type="button" class="btn btn-sm btn-ghost icon-btn" data-close aria-label="Close">' + icon('x') + '</button></div>' +
      '<div class="modal-b">' + (opts.body || '') + '</div>' +
      (opts.actions ? '<div class="modal-f">' + opts.actions.map(function (a, i) { return '<button type="button" class="btn ' + (a.cls || '') + '" data-act="' + i + '">' + esc(a.label) + '</button>'; }).join('') + '</div>' : '');
    document.body.appendChild(d);
    function close() { try { d.close(); } catch (e) { /* ignore */ } d.remove(); }
    d.addEventListener('close', function () { if (d.parentNode) d.remove(); });
    d.addEventListener('click', function (e) {
      if (e.target === d) close();
      if (e.target.closest('[data-close]')) close();
      var b = e.target.closest('[data-act]');
      if (b) { var a = opts.actions[+b.getAttribute('data-act')]; var keep = a.onClick ? a.onClick(d) === false : false; if (!keep) close(); }
    });
    try { d.showModal(); } catch (e) { d.setAttribute('open', ''); }
    if (opts.onOpen) opts.onOpen(d);
    return { el: d, close: close };
  }
  function showBicep(v, title) {
    modal({ title: title || 'Bicep template', component: 'BicepViewer',
      body: '<p class="small muted" style="margin-bottom:8px"><code>' + esc(v.template) + '</code> · v' + v.no + ' · generated by the assistant agent (read-only in Azure)</p><pre class="code">' + esc((v.bicep || []).join('\n')) + '</pre>',
      actions: [ { label: 'Copy', onClick: function () { copyText((v.bicep || []).join('\n')); toast({ title: 'Template copied' }); return false; } }, { label: 'Close', cls: 'btn-primary' } ] });
  }

  // Component: ScriptViewer — the approved script, formatted for reading (Bash or PowerShell), with copy and download.
  function stepMarks(s) { return (s.tone === 'danger' ? '[DANGER] ' : s.tone === 'warn' ? '[CHECK] ' : '') + (s.outOfBand ? '[OUT-OF-BAND] ' : '') + (s.handEdited ? '[HAND-EDITED] ' : ''); }
  // Long explanations become several comment lines so the script reads without horizontal scrolling.
  function wrapComment(text, width) {
    width = width || 96;
    var words = text.split(' '), out = [], cur = '';
    words.forEach(function (w) {
      if (cur && (cur + ' ' + w).length > width) { out.push(cur); cur = '#    ' + w; }
      else cur = cur ? cur + ' ' + w : w;
    });
    if (cur) out.push(cur);
    return out;
  }
  // PowerShell reads a bare @name as the splatting operator: quote parameter files ('@test.params.json'). Bash accepts the quotes too.
  function quoteParamFiles(cmd) { return cmd.replace(/(\s)@([\w.\/-]+)/g, "$1'@$2'"); }
  function formatScript(req, v, shell) {
    var cont = shell === 'ps' ? ' `' : ' \\';
    var lines = ['# ' + req.id + ' v' + v.no + ' · ' + req.title, '# Target: ' + targetLabel(req) + ' · ' + v.steps.length + ' steps', '# ' + scriptShape(v), '# Run in Azure CLI, then mark it as run in the platform.'].reduce(function (a, l) { return a.concat(wrapComment(l)); }, []);
    v.steps.forEach(function (s, i) {
      lines.push('');
      wrapComment('# ' + (i + 1) + '. ' + stepMarks(s) + s.explanation).forEach(function (l) { lines.push(l); });
      var cmd = shell === 'ps' ? quoteParamFiles(s.command) : s.command;
      var parts = cmd.split(/ (?=--?[a-zA-Z])/);
      if (parts.length <= 2 || cmd.length < 70) { lines.push(cmd); return; }
      lines.push(parts[0] + cont);
      for (var j = 1; j < parts.length; j++) lines.push('    ' + parts[j] + (j < parts.length - 1 ? cont : ''));
    });
    return lines.join('\n') + '\n';
  }
  function highlightScript(text) {
    var tone = '';
    return text.split('\n').map(function (ln, i) {
      var h;
      if (/^\s*#/.test(ln)) {
        // A continuation line ("#    …") keeps the tone of the comment it continues.
        if (!/^#    /.test(ln)) tone = /\[DANGER\]/.test(ln) ? ' sx-danger' : /\[CHECK\]|\[OUT-OF-BAND\]/.test(ln) ? ' sx-warn' : '';
        h = '<span class="sx-c' + tone + '">' + esc(ln) + '</span>';
      } else {
        h = esc(ln)
          .replace(/^(\s*)(az|bicep)\b/, '$1<span class="sx-k">$2</span>')
          .replace(/(\s)(--?[a-zA-Z][\w-]*)/g, '$1<span class="sx-f">$2</span>')
          .replace(/(&quot;[^&]*&quot;|'[^']*')/g, '<span class="sx-s">$1</span>')
          .replace(/( [\\`])$/, '<span class="sx-c">$1</span>');
      }
      return '<span class="sx-ln" aria-hidden="true">' + (i + 1) + '</span>' + h;
    }).join('\n');
  }
  function showScript(req, v) {
    var shell = 'bash';
    function body() {
      return '<div class="row-between" style="margin-bottom:10px;gap:8px"><div class="small muted"><code>' + esc(v.template) + '</code> · v' + v.no + ' · ' + v.steps.length + ' steps · ' + esc(targetLabel(req)) + '</div>' +
        '<div class="seg2" role="group" aria-label="Shell"><button type="button" data-shell="bash" aria-pressed="' + (shell === 'bash') + '">Bash</button><button type="button" data-shell="ps" aria-pressed="' + (shell === 'ps') + '">PowerShell</button></div></div>' +
        (isDestructive(v) ? '<div class="callout callout-danger" style="margin-bottom:10px"><div>This script deletes or replaces resources. Lines marked <strong>[DANGER]</strong> need extra care.</div></div>' : '') +
        (oobCount(v) ? '<div class="callout callout-warn" style="margin-bottom:10px"><div>Steps marked <strong>[OUT-OF-BAND]</strong> run outside the deployment because Azure requires it. A rollback does not cover them.</div></div>' : '') +
        '<pre class="code sx">' + highlightScript(formatScript(req, v, shell)) + '</pre>';
    }
    var m = modal({ title: 'Script · ' + req.id + ' v' + v.no, component: 'ScriptViewer', body: body(),
      actions: [
        { label: 'Copy', onClick: function () { copyText(formatScript(req, v, shell)); toast({ title: 'Script copied', body: shell === 'ps' ? 'PowerShell format' : 'Bash format' }); return false; } },
        { label: 'Download', onClick: function () {
            try {
              var blob = new Blob([formatScript(req, v, shell)], { type: 'text/plain' }), a = document.createElement('a');
              a.href = URL.createObjectURL(blob); a.download = req.id + '-v' + v.no + (shell === 'ps' ? '.ps1' : '.sh'); document.body.appendChild(a); a.click(); a.remove();
            } catch (e) { toast({ title: 'Download not available here' }); }
            return false; } },
        { label: 'Close', cls: 'btn-primary' } ],
      onOpen: function (d) {
        d.classList.add('modal-wide');
        d.addEventListener('click', function (e) { var b = e.target.closest('[data-shell]'); if (!b) return; shell = b.getAttribute('data-shell'); d.querySelector('.modal-b').innerHTML = body(); });
      } });
    return m;
  }

  function copyText(text) {
    var ok = false;
    try { if (navigator.clipboard && window.isSecureContext) { navigator.clipboard.writeText(text).catch(function () {}); ok = true; } } catch (e) { /* ignore */ }
    if (!ok) {
      try { var ta = document.createElement('textarea'); ta.value = text; ta.setAttribute('readonly', ''); ta.style.position = 'fixed'; ta.style.left = '-9999px'; document.body.appendChild(ta); ta.select(); ok = document.execCommand('copy'); ta.remove(); } catch (e2) { ok = false; }
    }
    return ok;
  }
  function scriptText(req, v) {
    return '# ' + req.id + ' v' + v.no + ' · ' + req.title + '\n# Approved script · run in Azure CLI, then mark as run in the platform\n' +
      '# ' + scriptShape(v) + '\n' + v.steps.map(function (s, i) { return '\n# ' + (i + 1) + '. ' + stepMarks(s) + s.explanation + '\n' + quoteParamFiles(s.command); }).join('\n') + '\n';
  }

  var currentPage = null;
  function mount(opts) {
    load();
    currentPage = opts.page;
    renderHeader(); renderNav(opts.page); renderFooter(); bindShell();
    toastRegion();
    if (opts.render) opts.render();
    deliverNotifications();
  }

  /* ===================== 7. Demo scenarios ===================== */
  var SCENARIOS = [
    { key: 'A', title: 'Happy path: make test match dev', desc: 'Billing. Requester submits, approver asks the reviewer and requests changes, v2 is approved, run manually and verified.', role: 'requester', href: 'new-request.html?flow=test-match-dev' },
    { key: 'B', title: 'Destructive prod change', desc: 'Customers. Make prod match test replaces the database: red what-if, red reviewer, two approvals, backup approver rejects, v2 without the database.', role: 'requester', href: 'new-request.html?flow=prod-match-test' },
    { key: 'C', title: 'Failure mid-run', desc: 'Logistics PR-1046 v2 is approved. Its single deployment (step 3 of 4) fails on a soft-deleted Key Vault, leaving partial state; v3 purges the vault out-of-band first, is approved, runs and verifies.', role: 'approver', href: 'execution.html?id=PR-1046' },
    { key: 'D', title: 'Drift in production', desc: 'Billing prod app setting changed in the portal during break-glass BG-17. Adopt it into the template: new request, two other production approvers approve.', role: 'approver', href: 'inventory.html?resource=billing-prod%2Fapp-api' },
    { key: 'E', title: 'Request that doesn\'t add up', desc: 'Delete a database "from Billing" that belongs to Customers. The assistant detects it, asks, and shows what uses the database before accepting a confirmation.', role: 'requester', href: 'new-request.html?flow=delete-check' },
    { key: 'F', title: 'DevOps fixes and approves', desc: 'Reporting. A name breaks the convention. DevOps edits the version, validates it, takes the reviewer\'s suggestion and approves; the requester compares what was asked with what was approved.', role: 'approver', href: 'approval-inbox.html?id=PR-1039' }
  ];
  function startScenario(key) {
    var sc = SCENARIOS.filter(function (s) { return s.key === key; })[0];
    if (!sc) return;
    reset();
    state.notifications.forEach(function (n) { n.delivered = true; });
    state.ui.role = sc.role;
    if (key === 'F') { // told from Martina's side, so the demo can switch to the Requester role
      var r = request('PR-1039'); r.requesterId = roleDef('requester').userId;
      state.events.forEach(function (e) { if (e.requestId === r.id && e.type === 'Submitted') e.actorId = r.requesterId; });
    }
    save();
    window.location.href = sc.href;
  }

  /* ===================== Public API ===================== */
  window.App = {
    get state() { return state; },
    load: load, save: save, reset: reset, tick: tick, nowIso: nowIso, nextId: nextId, clone: clone,
    esc: esc, fill: fill, fmtDateTime: fmtDateTime, fmtDate: fmtDate, age: age, minutesSince: minutesSince, daysUntil: daysUntil, money: money, signedMoney: signedMoney,
    qs: qs, $: $, $all: $all, on: on, icon: icon,
    user: user, role: role, me: me, roleDef: roleDef, roleKeyOfUser: roleKeyOfUser, isApproverRole: isApproverRole,
    project: project, env: env, resource: resource, request: request, access: access, budgetFor: budgetFor, envsOf: envsOf, resourcesOf: resourcesOf,
    STATUS: STATUS, TYPES: TYPES, EVENT_TYPES: EVENT_TYPES, typeLabel: typeLabel,
    currentVersion: currentVersion, version: version, targetEnv: targetEnv, isProdReq: isProdReq, targetLabel: targetLabel,
    previewVersion: previewVersion, variantFor: variantFor, whatIfCounts: whatIfCounts, isDestructive: isDestructive, costOf: costOf,
    approvalPlan: approvalPlan, slotState: slotState, canApprove: canApprove, canDecide: canDecide, needsSpecifically: needsSpecifically, canRun: canRun,
    inboxItems: inboxItems, pendingFor: pendingFor, addEvent: addEvent, notify: notify, notifyApprovers: notifyApprovers,
    createRequestFromBlueprint: createRequestFromBlueprint, addRequest: addRequest, submit: submit, decide: decide, createNextVersion: createNextVersion,
    lastRun: lastRun, startRun: startRun, failRun: failRun, finishRun: finishRun, verify: verify, build: build,
    ui: { statusBadge: statusBadge, envBadge: envBadge, reqEnvBadge: reqEnvBadge, userChip: userChip, levelDot: levelDot, counts: renderCounts, whatIfTable: renderWhatIfTable,
      whatIfCard: renderWhatIfCard, steps: renderSteps, oobBadge: oobBadge, scriptShape: scriptShape, reviewer: renderReviewer, policy: renderPolicy, cost: renderCost, clonePlan: renderClonePlan,
      versionChips: renderVersionChips, approvals: renderApprovals, timeline: renderTimeline, CHANGE_SYM: CHANGE_SYM, CHANGE_LABEL: CHANGE_LABEL },
    toast: toast, modal: modal, showBicep: showBicep, showScript: showScript, copyText: copyText, scriptText: scriptText,
    mount: mount, refreshShell: refreshShell, SCENARIOS: SCENARIOS, startScenario: startScenario
  };
})();
