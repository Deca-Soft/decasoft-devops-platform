/*
  Components for the approver's view of a request (Approval inbox):
    ApprovalOverview  – one-line risk summary (environment, changes, deletions, policy, reviewer, cost)
    ChangeMap         – interactive diagram of the target environment: resources grouped by role,
                        colored by change (create / modify / replace / delete / unchanged),
                        connections as lines; hover highlights neighbors, click shows before → after.
                        Toggle "Today" / "After approval" and "Only changes".
    CostChart         – current vs new monthly cost and project forecast vs budget, as bars.
  Blazor port: ChangeMap maps to a component with a ChangeMapNode child and a NodeDetail panel;
  the graph data comes from BuildGraph(request, version) below.
*/
(function () {
  'use strict';
  var A = window.App; if (!A) return;
  var esc = A.esc;

  var LANES = [
    { key: 'compute', label: 'Apps & compute', test: /App Service|Function|plan/i },
    { key: 'data', label: 'Data', test: /SQL|Storage|Cosmos|Redis|Service Bus/i },
    { key: 'security', label: 'Security & network', test: /Key Vault|identity|endpoint|VNet|network|firewall|DNS/i },
    { key: 'ops', label: 'Monitoring', test: /Insights|Log Analytics|Monitor/i }
  ];
  var CHG = {
    Create: { label: 'Create', sym: '+', cls: 'cm-create' },
    Modify: { label: 'Change', sym: '~', cls: 'cm-modify' },
    Replace: { label: 'Replace', sym: '!', cls: 'cm-replace' },
    Delete: { label: 'Delete', sym: '−', cls: 'cm-delete' },
    NoChange: { label: 'No change', sym: '=', cls: 'cm-same' }
  };
  function laneOf(type) { for (var i = 0; i < LANES.length; i++) if (LANES[i].test.test(type)) return LANES[i].key; return 'security'; }
  function short(type) { return (type || '').replace('Application Insights', 'App Insights').replace('Azure SQL database', 'Azure SQL'); }

  // ---------- graph from request + version ----------
  function buildGraph(req, v) {
    var tgt = A.targetEnv(req), src = req.sourceEnvironmentId ? A.env(req.sourceEnvironmentId) : null;
    var current = tgt ? A.resourcesOf(tgt.id) : [];
    var nodes = {}, byName = {};
    current.forEach(function (r) {
      nodes[r.id] = { id: r.id, name: r.name, type: r.type, change: 'NoChange', before: r.sku + (r.config ? ' · ' + r.config : ''), after: null, existed: true, conns: (r.connections || []).slice() };
      byName[r.name] = r.id;
    });
    (v.whatIf || []).forEach(function (w, i) {
      var base = (w.resource || '').split('/')[0];
      var id = byName[w.resource] || byName[base];
      if (id) {
        var n = nodes[id]; n.change = w.change; n.after = w.detail; n.detail = w.detail;
        if (w.resource !== n.name) n.sub = w.resource.slice(base.length + 1);
      } else {
        id = 'new/' + i;
        // New resource: copy its connections from the same resource in the source environment.
        var conns = [];
        if (src && tgt) {
          var srcName = w.resource.replace(new RegExp('-' + tgt.name + '\\b'), '-' + src.name);
          var twin = A.resourcesOf(src.id).filter(function (r) { return r.name === srcName; })[0];
          if (twin) conns = (twin.connections || []).map(function (c) { return { to: c.to.replace(src.id + '/', tgt.id + '/'), kind: c.kind }; });
        }
        nodes[id] = { id: id, name: w.resource, type: w.type, change: w.change, before: null, after: w.detail, detail: w.detail, existed: false, conns: conns };
        byName[w.resource] = id;
      }
    });
    var list = Object.keys(nodes).map(function (k) { var n = nodes[k]; n.lane = laneOf(n.type); return n; });
    var edges = [];
    list.forEach(function (n) {
      n.conns.forEach(function (c) { if (nodes[c.to]) edges.push({ from: n.id, to: c.to, kind: c.kind }); });
    });
    return { nodes: list, edges: edges, env: tgt, src: src };
  }

  // ---------- overview ----------
  function overview(req, v) {
    var c = A.whatIfCounts(v), cost = A.costOf(v, req), prod = A.isProdReq(req);
    var pol = (v.policy || []), blocks = pol.filter(function (p) { return p.result === 'Block'; }).length;
    var lvl = (v.reviewer || {}).level || 'green';
    function tile(label, value, tone, hint) {
      return '<div class="ov-tile ' + (tone || '') + '"><div class="ov-v">' + value + '</div><div class="ov-l">' + label + '</div>' + (hint ? '<div class="ov-h">' + hint + '</div>' : '') + '</div>';
    }
    var destr = c.Delete + c.Replace;
    return '<section class="card ov" data-component="ApprovalOverview"><div class="card-h"><h2>What you are approving</h2><span class="meta">v' + v.no + ' · ' + esc(A.targetLabel(req)) + '</span></div>' +
      '<div class="ov-grid">' +
        tile('Environment', prod ? 'PROD' : esc((A.targetEnv(req) || {}).name || '—'), prod ? 'bad' : 'ok', prod ? 'Two approvals' : 'One approval') +
        tile('Changes', '<span class="ok-text">+' + c.Create + '</span> <span class="warn-text">~' + c.Modify + '</span>', '', 'create · change') +
        tile('Deletes / replaces', String(destr), destr ? 'bad' : 'ok', destr ? 'Data or uptime at risk' : 'Nothing removed') +
        tile('Azure Policy', blocks ? blocks + ' block' + (blocks > 1 ? 's' : '') : 'Passes', blocks ? 'warn' : 'ok', blocks ? 'Azure will stop it' : 'Enforced by Azure') +
        tile('Reviewer', lvl.charAt(0).toUpperCase() + lvl.slice(1), lvl === 'green' ? 'ok' : lvl === 'red' ? 'bad' : 'warn', ((v.reviewer || {}).findings || []).filter(function (f) { return f.level !== 'green'; }).length + ' to check') +
        (cost ? tile('Cost / month', (cost.delta >= 0 ? '+' : '−') + A.money(Math.abs(cost.delta)), cost.level === 'ok' ? 'ok' : cost.level === 'danger' ? 'bad' : 'warn', cost.pct + '% of budget after') : '') +
      '</div></section>';
  }

  // ---------- change map ----------
  var uid = 0;
  function changeMap(req, v) {
    var g = buildGraph(req, v), id = 'cm' + (++uid);
    var c = A.whatIfCounts(v);
    var lanes = LANES.map(function (L) {
      var ns = g.nodes.filter(function (n) { return n.lane === L.key; });
      if (!ns.length) return '';
      return '<div class="cm-lane"><div class="cm-lane-h">' + L.label + '</div>' + ns.map(function (n) {
        var k = CHG[n.change] || CHG.NoChange;
        return '<button type="button" class="cm-node ' + k.cls + (n.existed ? '' : ' cm-new') + '" data-node="' + esc(n.id) + '" data-change="' + n.change + '" aria-label="' + esc(n.name + ', ' + n.type + ', ' + k.label) + '">' +
          '<span class="cm-badge" aria-hidden="true">' + k.sym + '</span>' +
          '<span class="cm-name">' + esc(n.name) + (n.sub ? '<span class="cm-sub">/' + esc(n.sub) + '</span>' : '') + '</span>' +
          '<span class="cm-type">' + esc(short(n.type)) + ' · ' + k.label + '</span></button>';
      }).join('') + '</div>';
    }).join('');
    return '<section class="card" data-component="ChangeMap" id="' + id + '" data-req="' + esc(req.id) + '" data-v="' + v.no + '">' +
      '<div class="card-h"><h2>Change map</h2><div class="cm-tools" role="group" aria-label="Map view">' +
        '<div class="seg2"><button type="button" data-view="after" aria-pressed="true">After approval</button><button type="button" data-view="today" aria-pressed="false">Today</button></div>' +
        '<label class="cm-only"><input type="checkbox" data-only> Only changes</label></div></div>' +
      '<div class="card-b" style="padding-top:4px">' +
        '<div class="cm-legend small">' + ['Create', 'Modify', 'Replace', 'Delete', 'NoChange'].filter(function (k) { return k === 'NoChange' || c[k]; }).map(function (k) {
          return '<span><i class="' + CHG[k].cls + '"></i>' + CHG[k].label + (k !== 'NoChange' ? ' (' + c[k] + ')' : '') + '</span>'; }).join('') +
          '<span class="muted">Lines: how resources connect. Hover or click a resource.</span></div>' +
        '<div class="cm-wrap"><svg class="cm-edges" aria-hidden="true"></svg><div class="cm-lanes">' + lanes + '</div></div>' +
        '<div class="cm-detail" aria-live="polite"><div class="muted small">Select a resource to see what changes, before and after, and what it connects to.</div></div>' +
      '</div></section>';
  }

  function mountMap(sec) {
    if (sec.getAttribute('data-mounted')) return; sec.setAttribute('data-mounted', '1');
    var req = A.request(sec.getAttribute('data-req')); if (!req) return;
    var v = A.version(req, +sec.getAttribute('data-v'));
    var g = buildGraph(req, v), map = {}; g.nodes.forEach(function (n) { map[n.id] = n; });
    var svg = sec.querySelector('.cm-edges'), wrap = sec.querySelector('.cm-wrap'), detail = sec.querySelector('.cm-detail');
    var view = 'after', only = false, sel = null, hover = null;

    function el(id) { return sec.querySelector('[data-node="' + CSS.escape(id) + '"]'); }
    function visible(n) {
      if (view === 'today' && !n.existed) return false;
      if (only && n.change === 'NoChange') return false;
      return true;
    }
    function draw() {
      g.nodes.forEach(function (n) { var e = el(n.id); if (e) { e.hidden = !visible(n); e.classList.toggle('cm-today', view === 'today'); } });
      sec.querySelectorAll('.cm-lane').forEach(function (l) { l.hidden = !l.querySelector('.cm-node:not([hidden])'); });
      var wr = wrap.getBoundingClientRect();
      svg.setAttribute('width', wr.width); svg.setAttribute('height', wr.height);
      var focus = hover || sel, out = '';
      g.nodes.forEach(function (n) { var e = el(n.id); if (e) e.classList.toggle('cm-gone', view === 'after' && n.change === 'Delete'); });
      g.edges.forEach(function (e) {
        var a = el(e.from), b = el(e.to); if (!a || !b || a.hidden || b.hidden) return;
        var ra = a.getBoundingClientRect(), rb = b.getBoundingClientRect();
        var x1, y1 = ra.top + ra.height / 2 - wr.top, x2, y2 = rb.top + rb.height / 2 - wr.top;
        if (Math.abs(ra.left - rb.left) < 4) { // same lane: hook on the left side
          x1 = ra.left - wr.left; x2 = rb.left - wr.left; var bx = x1 - 22;
          var d = 'M' + x1 + ' ' + y1 + ' C' + bx + ' ' + y1 + ' ' + bx + ' ' + y2 + ' ' + x2 + ' ' + y2;
        } else {
          var lr = ra.left < rb.left; x1 = (lr ? ra.right : ra.left) - wr.left; x2 = (lr ? rb.left : rb.right) - wr.left;
          var mx = (x1 + x2) / 2; d = 'M' + x1 + ' ' + y1 + ' C' + mx + ' ' + y1 + ' ' + mx + ' ' + y2 + ' ' + x2 + ' ' + y2;
        }
        var on = focus && (e.from === focus || e.to === focus);
        var dimOthers = !!hover;
        var isNew = !map[e.from].existed || !map[e.to].existed;
        out += '<path d="' + d + '" class="cm-edge' + (on ? ' on' : '') + (dimOthers && !on ? ' off' : '') + (isNew && view === 'after' ? ' new' : '') + '"/>';
      });
      svg.innerHTML = out;
      g.nodes.forEach(function (n) {
        var e = el(n.id); if (!e) return;
        var linked = focus && (n.id === focus || g.edges.some(function (x) { return (x.from === focus && x.to === n.id) || (x.to === focus && x.from === n.id); }));
        e.classList.toggle('cm-dim', !!hover && !linked); e.classList.toggle('cm-sel', n.id === sel);
      });
    }
    function showDetail(n) {
      var k = CHG[n.change] || CHG.NoChange;
      var links = g.edges.filter(function (e) { return e.from === n.id || e.to === n.id; }).map(function (e) {
        var other = map[e.from === n.id ? e.to : e.from];
        return '<li><button type="button" class="linklike" data-jump="' + esc(other.id) + '">' + esc(other.name) + '</button> <span class="muted">· ' + esc(e.kind) + '</span></li>';
      }).join('');
      detail.innerHTML = '<div class="cm-d-h"><span class="cm-pill ' + k.cls + '">' + k.sym + ' ' + k.label + '</span> <strong class="break">' + esc(n.name) + '</strong> <span class="muted">' + esc(n.type) + '</span></div>' +
        '<div class="cm-ba"><div><div class="cm-ba-l">Today</div><div class="cm-ba-v">' + (n.before ? esc(n.before) : '<span class="muted">Does not exist</span>') + '</div></div>' +
        '<div class="cm-arrow" aria-hidden="true">→</div>' +
        '<div><div class="cm-ba-l">After approval</div><div class="cm-ba-v">' + (n.change === 'Delete' ? '<span class="danger-text strong">Removed</span>' : n.change === 'NoChange' ? '<span class="muted">Unchanged</span>' : esc(n.after || '')) + '</div></div></div>' +
        (n.change === 'Replace' ? '<div class="callout callout-danger" style="margin-top:10px"><div><strong>Replace</strong> is a platform flag: this property can\'t change in place, so the deployment would fail. Getting there means delete and create again: data and connections can be lost.</div></div>' : '') +
        (links ? '<div class="cm-ba-l" style="margin-top:10px">Connected to</div><ul class="cm-links">' + links + '</ul>' : '');
    }
    sec.addEventListener('mouseover', function (e) { var b = e.target.closest('.cm-node'); var id = b ? b.getAttribute('data-node') : null; if (id !== hover) { hover = id; draw(); } });
    sec.addEventListener('mouseleave', function () { hover = null; draw(); });
    sec.addEventListener('click', function (e) {
      var b = e.target.closest('.cm-node, [data-jump]');
      if (b) { sel = b.getAttribute('data-node') || b.getAttribute('data-jump'); showDetail(map[sel]); draw(); var t = el(sel); if (t && b.hasAttribute('data-jump')) t.focus(); return; }
      var vb = e.target.closest('[data-view]');
      if (vb) { view = vb.getAttribute('data-view'); sec.querySelectorAll('[data-view]').forEach(function (x) { x.setAttribute('aria-pressed', String(x === vb)); }); draw(); }
    });
    sec.querySelector('[data-only]').addEventListener('change', function (e) { only = e.target.checked; draw(); });
    window.addEventListener('resize', draw);
    // Start with the most important change selected.
    var first = g.nodes.filter(function (n) { return n.change === 'Replace' || n.change === 'Delete'; })[0] || g.nodes.filter(function (n) { return n.change !== 'NoChange'; })[0];
    if (first) { sel = first.id; showDetail(first); }
    requestAnimationFrame(draw); setTimeout(draw, 300);
  }

  // ---------- cost chart ----------
  function costChart(req, v) {
    var c = A.costOf(v, req); if (!c) return '';
    var max = Math.max(c.current, c.next, 1);
    function bar(label, val, cls) {
      return '<div class="cc-row"><div class="cc-l">' + label + '</div><div class="cc-track"><div class="cc-fill ' + cls + '" style="width:' + (val / max * 100).toFixed(1) + '%"></div></div><div class="cc-v">' + A.money(val) + '</div></div>';
    }
    var scale = Math.max(c.after, c.before, c.budget) * 1.1 || 1;
    var parts = (c.components || []).map(function (comp) {
      var val = v.params[comp.param], price = ((A.state.pricing || {})[comp.table] || {})[val] || 0; return { label: comp.label + ' (' + val + ')', value: price * (comp.multiplier || 1) };
    });
    if (c.fixed) parts.push({ label: c.fixedLabel || 'Other', value: c.fixed });
    var pmax = Math.max.apply(null, parts.map(function (p) { return p.value; }).concat([1]));
    return '<section class="card" data-component="CostChart"><div class="card-h"><h2>Cost at a glance</h2><span class="meta">Monthly, estimated</span></div><div class="card-b stack-sm">' +
      bar('Today', c.current, 'cc-now') + bar('After approval', c.next, c.delta > 0 ? 'cc-up' : 'cc-now') +
      '<div class="cc-row"><div class="cc-l">Project vs budget</div><div class="cc-track cc-budget" role="img" aria-label="Forecast ' + c.pct + '% of budget">' +
        '<div class="cc-fill cc-now" style="width:' + (Math.min(c.before, c.after) / scale * 100).toFixed(1) + '%"></div>' +
        (c.after > c.before ? '<div class="cc-fill cc-up cc-stack" style="left:' + (c.before / scale * 100).toFixed(1) + '%;width:' + ((c.after - c.before) / scale * 100).toFixed(1) + '%"></div>' : '') +
        '<div class="cc-mark" style="left:' + (c.budget / scale * 100).toFixed(1) + '%" title="Budget ' + A.money(c.budget) + '"></div></div><div class="cc-v ' + (c.level === 'ok' ? '' : c.level === 'danger' ? 'danger-text' : 'warn-text') + '">' + c.pct + '%</div></div>' +
      (parts.length ? '<details class="cc-parts"><summary>Where the money goes</summary>' + parts.map(function (p) {
        return '<div class="cc-row"><div class="cc-l small">' + esc(p.label) + '</div><div class="cc-track thin"><div class="cc-fill cc-part" style="width:' + (p.value / pmax * 100).toFixed(1) + '%"></div></div><div class="cc-v small">' + A.money(p.value) + '</div></div>';
      }).join('') + '</details>' : '') +
      '</div></section>';
  }


  // ---------- what-if noise (two layers: deterministic filter, then reviewer agent) ----------
  // Prototype: noise items are generated from the target environment's resources so every request shows realistic examples.
  function noiseItems(req, v) {
    var tgt = A.targetEnv(req); if (!tgt) return [];
    var rs = A.resourcesOf(tgt.id), out = [];
    function first(re) { return rs.filter(function (r) { return re.test(r.type); })[0]; }
    var app = first(/App Service$/), sql = first(/SQL/), kv = first(/Key Vault/), st = first(/Storage/), ai = first(/Insights/);
    if (app) out.push({ id: 'n1', resource: app.name, property: 'siteConfig.minTlsVersion', from: '(not set)', to: '1.2', source: 'filter', verdict: 'noise', reason: 'Azure default value. The template does not set it, so nothing changes.' });
    if (sql) out.push({ id: 'n2', resource: sql.name, property: 'location', from: 'eastus2', to: 'East US 2', source: 'filter', verdict: 'noise', reason: 'Same region written two ways.' });
    if (kv) out.push({ id: 'n3', resource: kv.name, property: 'properties.provisioningState', from: 'Succeeded', to: '(computed)', source: 'filter', verdict: 'noise', reason: 'Read-only value calculated by Azure (NoEffect).' });
    if (st) out.push({ id: 'n4', resource: st.name, property: 'properties.networkAcls.bypass', from: 'AzureServices', to: 'AzureServices, Logging', source: 'reviewer', verdict: 'likely', reason: 'Azure adds Logging automatically when diagnostics are on. Very likely no real change.' });
    if (ai) out.push({ id: 'n5', resource: ai.name, property: 'tags.hidden-link:/app-insights-resource-id', from: '(portal tag)', to: '(missing)', source: 'reviewer', verdict: 'unsure', reason: 'The portal added this tag. Removing it is harmless, but confirm nobody relies on it.' });
    if (app && !out.some(function (i) { return i.source === 'reviewer'; })) {
      out.push({ id: 'n6', resource: app.name, property: 'tags.hidden-related:/serverfarms', from: '(portal tag)', to: '(missing)', source: 'reviewer', verdict: 'likely', reason: 'The portal adds this tag when the app is created by hand. Removing it does not change how the app runs.' });
      out.push({ id: 'n7', resource: app.name, property: 'siteConfig.http20Enabled', from: 'true', to: 'false', source: 'reviewer', verdict: 'unsure', reason: 'Dev has it on and the template does not set it. Probably a default, but confirm before approving.' });
    }
    return out;
  }
  var NOISE_VERDICT = { noise: ['Filtered', 'b-outline'], likely: ['Likely noise', 'b-warn'], unsure: ['Unsure', 'b-warn'] };
  var noiseState = {};
  function noise(req, v) {
    var items = noiseItems(req, v); if (!items.length) return '';
    var real = (v.whatIf || []).length, raw = real + items.length;
    var nFilter = items.filter(function (i) { return i.source === 'filter'; }).length, nAgent = items.length - nFilter;
    return '<section class="card" data-component="WhatIfNoise"><div class="card-h"><h2>What-if noise</h2><span class="meta">Delete and Replace are never treated as noise</span></div>' +
      '<div class="card-b stack-sm">' +
        '<div class="nz-funnel" role="img" aria-label="' + raw + ' raw changes, ' + items.length + ' set aside, ' + real + ' real">' +
          '<div><b>' + raw + '</b><span>raw what-if changes</span></div><i aria-hidden="true">→</i>' +
          '<div><b>' + nFilter + '</b><span>removed by filter rules</span></div><i aria-hidden="true">→</i>' +
          '<div><b>' + nAgent + '</b><span>labeled by the reviewer</span></div><i aria-hidden="true">→</i>' +
          '<div class="nz-real"><b>' + real + '</b><span>real changes shown above</span></div></div>' +
        '<details class="nz-list"><summary>Probably no real change (' + items.length + ')</summary>' +
          items.map(function (i) {
            var vd = NOISE_VERDICT[i.verdict], st = noiseState[req.id + i.id];
            return '<div class="nz-item" data-noise="' + i.id + '" data-req="' + esc(req.id) + '">' +
              '<div class="nz-top"><code class="break">' + esc(i.resource) + '</code> <span class="muted">·</span> <code class="break">' + esc(i.property) + '</code>' +
                ' <span class="badge ' + vd[1] + '">' + vd[0] + '</span> <span class="small muted">' + (i.source === 'filter' ? 'Filter rule' : 'Reviewer agent') + '</span></div>' +
              '<div class="small"><span class="muted">' + esc(i.from) + ' → ' + esc(i.to) + '</span> — ' + esc(i.reason) + '</div>' +
              '<div class="nz-act">' + (st === 'rule' ? '<span class="small ok-text strong">Saved as a filter rule. Next time it is removed automatically.</span>'
                : st === 'real' ? '<span class="small warn-text strong">Marked as a real change for this request.</span>'
                : (i.source === 'filter' ? '<button type="button" class="btn btn-sm" data-nz="real">Treat as real</button>'
                  : '<button type="button" class="btn btn-sm" data-nz="rule">Make it a rule</button><button type="button" class="btn btn-sm" data-nz="real">Treat as real</button>')) + '</div></div>';
          }).join('') + '</details></div></section>';
  }
  document.addEventListener('click', function (e) {
    var b = e.target.closest('[data-nz]'); if (!b) return;
    var it = b.closest('.nz-item'), key = it.getAttribute('data-req') + it.getAttribute('data-noise'), kind = b.getAttribute('data-nz');
    noiseState[key] = kind;
    var act = it.querySelector('.nz-act');
    act.innerHTML = kind === 'rule' ? '<span class="small ok-text strong">Saved as a filter rule. Next time it is removed automatically.</span>' : '<span class="small warn-text strong">Marked as a real change for this request.</span>';
    if (A.toast) A.toast({ title: kind === 'rule' ? 'Filter rule added' : 'Marked as real', body: kind === 'rule' ? 'Recorded in History with your name.' : 'The reviewer will treat it as a real change.' });
  });


  // ---------- preview cleanup (assistant removes what-if noise before the request reaches the approver) ----------
  function explicitItems(req) {
    var tgt = A.targetEnv(req); if (!tgt) return [];
    var rs = A.resourcesOf(tgt.id), out = [];
    function first(re) { return rs.filter(function (r) { return re.test(r.type); })[0]; }
    var app = first(/App Service$/), sql = first(/SQL/), kv = first(/Key Vault/), st = first(/Storage/), plan = first(/plan/i);
    if (app) out.push({ resource: app.name, property: 'httpsOnly', value: 'true' });
    if (app) out.push({ resource: app.name, property: 'siteConfig.ftpsState', value: "'Disabled'" });
    if (plan) out.push({ resource: plan.name, property: 'zoneRedundant', value: /zone redundant/i.test(plan.config || '') ? 'true' : 'false' });
    if (sql) out.push({ resource: sql.name, property: 'zoneRedundant', value: 'false' });
    if (kv) out.push({ resource: kv.name, property: 'enableSoftDelete', value: 'true' });
    if (st) out.push({ resource: st.name, property: 'minimumTlsVersion', value: "'TLS1_2'" });
    return out;
  }
  function cleanup(req, v) {
    var ex = explicitItems(req), nz = noiseItems(req, v); if (!ex.length) return '';
    var real = (v.whatIf || []).length, run2 = real + nz.length, run1 = run2 + ex.length;
    var nFilter = nz.filter(function (i) { return i.source === 'filter'; }).length, nAgent = nz.length - nFilter;
    var unsure = nz.filter(function (i) { return i.verdict === 'unsure'; }).length;
    function step(n, title, num, note, body) {
      return '<li class="pc-step"><div class="pc-dot" aria-hidden="true">' + n + '</div><div class="pc-main"><div class="pc-top"><strong>' + title + '</strong><span class="pc-num">' + num + '</span></div>' +
        '<div class="small muted">' + note + '</div>' + (body || '') + '</div></li>';
    }
    var list = '<details class="pc-more"><summary>Values made explicit (' + ex.length + ')</summary><ul class="pc-ex">' + ex.map(function (e) {
      return '<li><code class="break">' + esc(e.resource) + '</code> · <code>' + esc(e.property) + ': ' + esc(e.value) + '</code></li>'; }).join('') + '</ul></details>';
    return '<section class="card" data-component="PreviewCleanup"><div class="card-h"><h2>Preview cleanup</h2><span class="meta">Done by the assistant agent before submitting · read-only (validate + what-if)</span></div>' +
      '<div class="card-b stack-sm"><div class="callout"><div>Azure what-if can report changes that won\'t really happen. The assistant removed them before sending this to you. Delete and Replace are never removed.</div></div>' +
      '<ol class="pc-steps">' +
        step(1, 'What-if run #1', run1 + ' changes', 'Compared the template with the live environment.') +
        step(2, 'Made default values explicit in the Bicep', '−' + ex.length, 'Azure was filling these in by itself, so what-if saw a difference.', list) +
        step(3, 'What-if run #2', run2 + ' changes', 'Same template, now with the explicit values.') +
        step(4, 'Filter rules and reviewer labels', '−' + nz.length, nFilter + ' removed by known filter rules · ' + nAgent + ' labeled by the reviewer agent' + (unsure ? ' (' + unsure + ' unsure)' : '') + '. See What-if noise below.') +
        step(5, 'Ready for your review', real + ' real changes', 'These are the changes in the change map above.') +
      '</ol><div class="pc-bar" role="img" aria-label="' + run1 + ' changes reduced to ' + real + '">' +
        '<span class="pc-seg pc-real" style="flex:' + real + '">' + real + ' real</span>' +
        '<span class="pc-seg pc-ex" style="flex:' + ex.length + '">' + ex.length + ' made explicit</span>' +
        '<span class="pc-seg pc-nz" style="flex:' + nz.length + '">' + nz.length + ' noise</span></div>' +
      '</div></section>';
  }

  window.ChangeMap = { overview: overview, map: changeMap, cost: costChart, noise: noise, cleanup: cleanup, buildGraph: buildGraph };

  // Mount maps whenever the page renders them.
  function scan() { document.querySelectorAll('[data-component="ChangeMap"]:not([data-mounted])').forEach(mountMap); }
  new MutationObserver(scan).observe(document.documentElement, { childList: true, subtree: true });
  document.addEventListener('DOMContentLoaded', scan);
})();
