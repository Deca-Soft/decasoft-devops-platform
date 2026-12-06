/*
  Manual edits (docs/09-agent-review-rules.md §7).
  - VersionEditor: edit template, parameters and script by hand, validate, take or dismiss the reviewer's suggestions, save as a new version.
  - RequestedVsApproved: what the requester sent compared with the version that was edited by an approver.
  The checks are real text checks over the sample data. Nothing is compiled and nothing talks to Azure.
*/
(function () {
  'use strict';
  var A = window.App, esc = A.esc;

  /* ---------- Reading the three texts ---------- */
  function textsOf(v) {
    return { bicep: (v.bicep || []).join('\n'), params: JSON.stringify(v.params || {}, null, 2), script: v.steps.map(function (s) { return s.command; }).join('\n') };
  }
  function scriptLines(text) { return text.split('\n').map(function (l) { return l.trim(); }).filter(Boolean); }

  /* ---------- 1. Syntax (basic) ---------- */
  function bicepSyntax(text) {
    var errors = [], stack = [], pairs = { '}': '{', ']': '[', ')': '(' };
    text.split('\n').forEach(function (line, i) {
      var quote = false;
      for (var c = 0; c < line.length; c++) {
        var ch = line[c];
        if (quote) { if (ch === '\\') c++; else if (ch === '\'') quote = false; continue; }
        if (ch === '/' && line[c + 1] === '/') break;
        if (ch === '\'') quote = true;
        else if (ch === '{' || ch === '[' || ch === '(') stack.push({ ch: ch, line: i + 1 });
        else if (pairs[ch]) { var open = stack.pop(); if (!open || open.ch !== pairs[ch]) errors.push('Template line ' + (i + 1) + ': unexpected "' + ch + '".'); }
      }
      if (quote) errors.push('Template line ' + (i + 1) + ': a text value is missing its closing quote.');
    });
    stack.forEach(function (o) { errors.push('Template line ' + o.line + ': "' + o.ch + '" is never closed.'); });
    return errors;
  }
  function scriptSyntax(text) {
    var errors = [], lines = scriptLines(text);
    if (!lines.length) errors.push('The script is empty.');
    lines.forEach(function (line, i) {
      if (!/^az\s/.test(line)) errors.push('Script step ' + (i + 1) + ': only Azure CLI commands (starting with "az") are accepted.');
      var q = null;
      for (var c = 0; c < line.length; c++) { var ch = line[c]; if (q) { if (ch === q) q = null; } else if (ch === '"' || ch === '\'') q = ch; }
      if (q) errors.push('Script step ' + (i + 1) + ': unbalanced ' + q + ' quote.');
    });
    return errors;
  }
  function paramsSyntax(text) {
    try { var o = JSON.parse(text); if (!o || typeof o !== 'object' || Array.isArray(o)) return [ 'Parameters must be a JSON object.' ]; return []; }
    catch (e) { return [ 'Parameters are not valid JSON: ' + e.message ]; }
  }

  /* ---------- 2. Platform rules over the inventory ---------- */
  var NAMED = { 'Microsoft.Storage/storageAccounts': 'Storage account', 'Microsoft.Web/serverfarms': 'App Service plan', 'Microsoft.KeyVault/vaults': 'Key Vault', 'Microsoft.Insights/components': 'Application Insights' };
  function newResourceNames(bicep) {
    var out = [], re = /resource\s+\w+\s+'([^'@]+)@[^']*'\s*(existing)?\s*=\s*\{[^}]*?\bname:\s*'([^'$]+)'/g, m;
    while ((m = re.exec(bicep))) if (!m[2] && NAMED[m[1]]) out.push({ type: NAMED[m[1]], name: m[3] });
    return out;
  }
  function ruleChecks(req, original, t) {
    var found = [], e = A.targetEnv(req), project = A.project(req.projectId), naming = A.state.goldenPath.naming;
    if (e) newResourceNames(t.bicep).forEach(function (r) {
      var rule = naming.filter(function (n) { return n.type === r.type; })[0]; if (!rule) return;
      var expected = rule.pattern.replace(/\{code\}/g, project.code).replace(/\{env\}/g, e.name);
      if (r.name !== expected) found.push({ title: 'Name doesn\'t follow the convention', detail: r.type + ' "' + r.name + '": the convention ' + rule.pattern + ' gives "' + expected + '".', fix: { from: r.name, to: expected } });
    });
    if (e) scriptLines(t.script).forEach(function (line, i) {
      var m = line.match(/\s(?:-g|--resource-group)\s+([\w.-]+)/);
      if (m && m[1] !== e.resourceGroup) {
        var other = A.state.environments.filter(function (x) { return x.resourceGroup === m[1]; })[0];
        found.push({ title: 'Step ' + (i + 1) + ' points outside this request', detail: m[1] + (other ? ' belongs to ' + A.project(other.projectId).name + ' · ' + other.name : ' is not in the inventory') + '; this request targets ' + e.resourceGroup + '.', fix: { from: m[1], to: e.resourceGroup } });
      }
    });
    var before = scriptLines(original.script);
    scriptLines(t.script).forEach(function (line, i) {
      if (before.indexOf(line) < 0 && /\sdelete\b|\spurge\b/.test(line)) found.push({ title: 'Step ' + (i + 1) + ' deletes something', detail: 'Added or changed by hand. A rollback does not undo it.' });
    });
    return found;
  }
  function check(req, original, t) {
    var syntax = paramsSyntax(t.params).concat(bicepSyntax(t.bicep), scriptSyntax(t.script));
    var before = scriptLines(original.script);
    return { syntax: syntax, rules: ruleChecks(req, original, t), byHand: scriptLines(t.script).filter(function (l) { return before.indexOf(l) < 0; }).length };
  }

  /* ---------- Saving a new version ---------- */
  function replaceAll(s, fixes) { return fixes.reduce(function (a, f) { return a.split(f.from).join(f.to); }, String(s || '')); }
  function buildSteps(oldSteps, text, fixes) {
    var used = [];
    function take(test) { for (var i = 0; i < oldSteps.length; i++) if (used.indexOf(i) < 0 && test(oldSteps[i])) { used.push(i); return oldSteps[i]; } return null; }
    var head = function (c) { return c.split(' ').slice(0, 4).join(' '); };
    return scriptLines(text).map(function (line) {
      var same = take(function (s) { return s.command === line; });
      if (same) return A.clone(same);
      var changed = take(function (s) { return head(replaceAll(s.command, fixes)) === head(line); });
      var step = changed ? A.clone(changed) : { explanation: 'Added by hand by ' + A.me().name + '.', outOfBand: !/^az (account set|stack |deployment )/.test(line) };
      step.command = line; step.explanation = replaceAll(step.explanation, fixes); step.handEdited = true; step.tone = step.tone || 'warn';
      return step;
    });
  }
  function saveVersion(req, texts, reason, fixes, result) {
    var cur = A.currentVersion(req), mine = req.requesterId === A.me().id;
    A.tick(5);
    var nv = A.clone(cur);
    nv.no = cur.no + 1; nv.createdAt = A.nowIso(); nv.createdBy = A.me().id; nv.editedBy = A.me().id; nv.handEdited = true;
    nv.editReason = reason; nv.reason = 'Edited by ' + A.me().name + ': ' + reason;
    nv.bicep = texts.bicep.split('\n'); nv.params = JSON.parse(texts.params); nv.steps = buildSteps(cur.steps, texts.script, fixes);
    nv.whatIf = cur.whatIf.map(function (w) { return Object.assign({}, w, { resource: replaceAll(w.resource, fixes), detail: replaceAll(w.detail, fixes) }); });
    var findings = result.rules.map(function (r) { return { level: 'warn', title: r.title, detail: r.detail }; });
    var hand = nv.steps.filter(function (s) { return s.handEdited; }).length;
    if (hand) findings.push({ level: 'info', title: hand + ' command' + (hand > 1 ? 's' : '') + ' edited by hand', detail: 'Highlighted in the script. Syntax checks can\'t tell what a command will do.' });
    findings.push({ level: result.rules.length ? 'info' : 'ok', title: result.rules.length ? 'Reviewed again after the edit' : 'Platform rules pass after the edit', detail: 'Prototype: the new what-if and cost are not recalculated.' });
    nv.reviewer = { level: result.rules.length ? 'yellow' : 'green', findings: findings };
    if (!mine && req.status === 'InReview' && !req.editBase) req.editBase = cur.no;
    req.versions.push(nv); req.currentVersion = nv.no;
    if (req.status !== 'InReview') req.status = 'Draft';
    A.addEvent({ type: 'VersionCreated', projectId: req.projectId, requestId: req.id, versionNo: nv.no, comment: reason, summary: 'v' + nv.no + ' edited by hand by ' + A.me().name + '. Validated and reviewed again; previous approvals no longer apply.' });
    if (!mine) A.notify(req.requesterId, { title: req.id + ' was edited by ' + A.me().name, body: reason + ' · compare it with what you asked for', href: 'my-requests.html?id=' + req.id });
    A.save();
    return nv;
  }

  /* ---------- Component: VersionEditor ---------- */
  function open(req, onSaved) {
    var cur = A.currentVersion(req), original = textsOf(cur), accepted = [], dismissed = [];
    var field = function (id, label, rows, value) { return '<div class="field"><label for="' + id + '">' + label + '</label><textarea id="' + id + '" class="textarea code-edit" rows="' + rows + '" spellcheck="false">' + esc(value) + '</textarea></div>'; };
    var body = '<div class="stack-sm" data-component="VersionEditor"><div class="small muted">Edit anything, then validate. Saving creates v' + (cur.no + 1) + ': earlier approvals no longer apply.</div>' +
      field('ed-bicep', 'Template (Bicep excerpt)', 10, original.bicep) + field('ed-params', 'Parameters (JSON)', 3, original.params) +
      field('ed-script', 'Script · one command per line', 6, original.script) +
      '<div id="ed-result" aria-live="polite"></div>' +
      '<div class="field"><label for="ed-reason">Why are you changing it? <span class="muted">(required; shown to the requester)</span></label><input id="ed-reason" class="input"></div>' +
      '<div class="error-text" id="ed-error" role="alert"></div></div>';
    function read(d) { return { bicep: d.querySelector('#ed-bicep').value, params: d.querySelector('#ed-params').value, script: d.querySelector('#ed-script').value }; }
    function validate(d) {
      var r = check(req, original, read(d));
      var h = '<section class="card" data-component="ValidationResult"><div class="card-b stack-sm">';
      h += r.syntax.length ? '<div class="callout callout-danger"><div><strong>1 · Syntax: ' + r.syntax.length + ' error' + (r.syntax.length > 1 ? 's' : '') + '. Fix before saving.</strong><ul class="list-plain">' + r.syntax.map(function (x) { return '<li>' + esc(x) + '</li>'; }).join('') + '</ul></div></div>'
        : '<div class="callout callout-ok"><div><strong>1 · Syntax: passes</strong> the basic checks of this prototype (the platform would compile the Bicep).</div></div>';
      var open = r.rules.filter(function (x) { return dismissed.indexOf(x.detail) < 0; });
      h += r.rules.length ? '<div class="callout callout-warn"><div><strong>2 · Platform rules: ' + r.rules.length + ' warning' + (r.rules.length > 1 ? 's' : '') + '.</strong> They don\'t block you.</div></div>'
        : '<div class="callout callout-ok"><div><strong>2 · Platform rules: no warnings.</strong></div></div>';
      h += '<div class="callout"><div><strong>3 · Azure validation and what-if:</strong> not run. This prototype has no connection to Azure.</div></div>';
      if (open.length) h += '<div data-component="ReviewerSuggestions" class="stack-sm"><div class="small strong">The reviewer can help. You decide.</div>' + open.map(function (x) {
        var i = r.rules.indexOf(x);
        return '<div class="row-between suggestion"><div class="small"><strong>' + esc(x.title) + '</strong> — ' + esc(x.detail) + '</div><div class="row" style="flex-wrap:nowrap">' +
          (x.fix ? '<button type="button" class="btn btn-sm btn-primary" data-fix="' + i + '">Apply "' + esc(x.fix.to) + '"</button>' : '') + '<button type="button" class="btn btn-sm" data-dismiss="' + i + '">Dismiss</button></div></div>';
      }).join('') + '</div>';
      if (r.byHand) h += '<div class="small muted">' + r.byHand + ' command' + (r.byHand > 1 ? 's' : '') + ' changed by hand: highlighted for whoever approves.</div>';
      d.querySelector('#ed-result').innerHTML = h + '</div></section>';
      return r;
    }
    A.modal({ title: 'Edit ' + req.id + ' v' + cur.no + ' by hand', component: 'VersionEditorDialog', body: body,
      actions: [
        { label: 'Validate', onClick: function (d) { validate(d); d.querySelector('#ed-result').scrollIntoView({ block: 'nearest' }); return false; } },
        { label: 'Save as v' + (cur.no + 1), cls: 'btn-primary', onClick: function (d) {
            var t = read(d), r = validate(d), reason = d.querySelector('#ed-reason').value.trim(), err = d.querySelector('#ed-error');
            if (r.syntax.length) { err.textContent = 'Fix the syntax errors first.'; return false; }
            if (t.bicep === original.bicep && t.params === original.params && t.script === original.script) { err.textContent = 'Nothing changed.'; return false; }
            if (!reason) { err.textContent = 'Write why you are changing it.'; d.querySelector('#ed-reason').focus(); return false; }
            var nv = saveVersion(req, t, reason, accepted, r);
            A.toast({ title: req.id + ' v' + nv.no + ' saved', body: 'Validated and reviewed again.' + (req.requesterId !== A.me().id ? ' ' + A.user(req.requesterId).name + ' was notified.' : '') });
            if (onSaved) onSaved(nv);
          } },
        { label: 'Cancel' } ],
      onOpen: function (d) {
        d.classList.add('modal-wide');
        d.addEventListener('click', function (e) {
          var f = e.target.closest('[data-fix]'), x = e.target.closest('[data-dismiss]');
          if (!f && !x) return;
          var r = check(req, original, read(d)), item = r.rules[+(f || x).getAttribute(f ? 'data-fix' : 'data-dismiss')];
          if (!item) return;
          if (f) { accepted.push(item.fix); [ '#ed-bicep', '#ed-params', '#ed-script' ].forEach(function (s) { var el = d.querySelector(s); el.value = replaceAll(el.value, [ item.fix ]); }); }
          else dismissed.push(item.detail);
          validate(d);
        });
      } });
  }

  /* ---------- Component: RequestedVsApproved ---------- */
  function diffRows(a, b) {
    var n = a.length, m = b.length, t = [], i, j;
    for (i = n; i >= 0; i--) { t[i] = []; for (j = m; j >= 0; j--) t[i][j] = i === n || j === m ? 0 : a[i] === b[j] ? t[i + 1][j + 1] + 1 : Math.max(t[i + 1][j], t[i][j + 1]); }
    var rows = [], del = [], add = [];
    function flush() { for (var k = 0; k < Math.max(del.length, add.length); k++) rows.push([ del[k] || '', add[k] || '' ]); del = []; add = []; }
    i = 0; j = 0;
    while (i < n || j < m) {
      if (i < n && j < m && a[i] === b[j]) { flush(); i++; j++; }
      else if (j >= m || (i < n && t[i + 1][j] >= t[i][j + 1])) del.push(a[i++]);
      else add.push(b[j++]);
    }
    flush();
    return rows;
  }
  function compare(req) {
    if (!req.editBase || req.editBase === req.currentVersion) return '';
    var base = A.version(req, req.editBase), cur = A.currentVersion(req), mine = req.requesterId === A.me().id;
    var who = mine ? 'What you asked for' : 'What ' + A.user(req.requesterId).name + ' asked for';
    var done = req.status === 'Verified', approved = [ 'Approved', 'Running', 'Failed', 'Executed' ].indexOf(req.status) >= 0;
    var right = done ? 'Approved and deployed' : approved ? 'Approved' : 'Edited · not approved yet';
    var edits = req.versions.filter(function (v) { return v.no > base.no && v.editedBy; });
    var approvals = (req.decisions || []).filter(function (d) { return d.decision === 'Approved' && d.versionNo === cur.no; });
    var a = textsOf(base), b = textsOf(cur);
    var sections = [ [ 'Template', a.bicep, b.bicep ], [ 'Parameters', a.params, b.params ], [ 'Script', a.script, b.script ] ].map(function (s) {
      var rows = diffRows(s[1].split('\n'), s[2].split('\n'));
      if (!rows.length) return '';
      return '<div><div class="small strong">' + s[0] + ' · ' + rows.length + ' line' + (rows.length > 1 ? 's' : '') + ' changed</div><div class="tbl-wrap"><table class="tbl diff-tbl"><thead><tr><th>' + esc(who) + ' (v' + base.no + ')</th><th>' + esc(right) + ' (v' + cur.no + ')</th></tr></thead><tbody>' +
        rows.map(function (r) { return '<tr><td class="diff-old"><code>' + esc(r[0]) + '</code></td><td class="diff-new"><code>' + esc(r[1]) + '</code></td></tr>'; }).join('') + '</tbody></table></div></div>';
    }).join('');
    var res = cur.whatIf.filter(function (w, i) { var p = base.whatIf[i]; return !p || p.resource !== w.resource; }).map(function (w) { var p = base.whatIf[cur.whatIf.indexOf(w)]; return '<li><code>' + esc(p ? p.resource : '—') + '</code> → <code>' + esc(w.resource) + '</code></li>'; });
    var c0 = A.costOf(base, req), c1 = A.costOf(cur, req);
    return '<section class="card" data-component="RequestedVsApproved"><div class="card-h"><h2>' + esc(who) + ' vs what ' + (done ? 'was deployed' : approved ? 'was approved' : 'is proposed now') + '</h2><span class="badge ' + (approved || done ? 'b-ok' : 'b-warn') + '">' + esc(right) + '</span></div><div class="card-b stack-sm">' +
      '<ul class="list-plain small">' + edits.map(function (v) { return '<li><strong>' + esc(A.user(v.editedBy).name) + '</strong> edited v' + v.no + ' · ' + A.fmtDateTime(v.createdAt) + ' · “' + esc(v.editReason) + '”</li>'; }).join('') +
      approvals.map(function (d) { return '<li><strong>' + esc(A.user(d.userId).name) + '</strong> approved v' + d.versionNo + ' · ' + A.fmtDateTime(d.at) + (d.userId === cur.editedBy ? ' · <span class="badge b-warn">approved their own edit</span>' : '') + '</li>'; }).join('') + '</ul>' +
      sections + (res.length ? '<div class="small"><strong>Resources:</strong><ul class="list-plain">' + res.join('') + '</ul></div>' : '') +
      (c0 && c1 ? '<div class="small muted">Monthly cost: ' + A.money(c0.next) + ' → ' + A.money(c1.next) + ' (not recalculated for hand edits in this prototype).</div>' : '') +
      (done ? '<div class="small muted">Deployed: the verification run matched v' + cur.no + ' (simulated).</div>' : '') + '</div></section>';
  }

  A.editor = { open: open, compare: compare, check: check, textsOf: textsOf };
})();
