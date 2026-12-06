/*
  Guided demo tour (scenario A: make test match dev), with voice-over.
  Plays on top of the real prototype: each step highlights an element, shows a title,
  plays its audio clip and, on Next, performs the action (click, role switch, navigation).
  Tour progress lives in localStorage so it survives page loads and role switches.
  Audio: tour/audio/NN.mp3 (generated once with docs/demo/generate-voice-*.ps1).
*/
(function () {
  'use strict';
  var KEY = 'dp-tour-v1';
  var A = window.App;
  if (!A) return;

  // ---------- storage ----------
  function load() { try { return JSON.parse(localStorage.getItem(KEY) || 'null'); } catch (e) { return null; } }
  function save(s) { try { localStorage.setItem(KEY, JSON.stringify(s)); } catch (e) { /* ignore */ } }
  function clear() { try { localStorage.removeItem(KEY); } catch (e) { /* ignore */ } }

  var here = location.pathname.split('/').pop();
  if (!/.html$/.test(here)) here = 'index.html'; // hosted copies may serve the home page without a file name
  var qsId = new URLSearchParams(location.search).get('id');
  var M = 'Martina · developer', S = 'Sebastián Rojo · DevOps approver';

  // ---------- helpers ----------
  function $(sel) { return typeof sel === 'function' ? sel() : document.querySelector(sel); }
  function wait(ms) { return new Promise(function (r) { setTimeout(r, ms); }); }
  function waitFor(sel, ms) {
    var end = Date.now() + (ms || 4000);
    return new Promise(function (res) {
      (function poll() { var el = $(sel); if (el || Date.now() > end) return res(el || null); setTimeout(poll, 100); })();
    });
  }
  function byText(sel, text) {
    return function () { return Array.prototype.filter.call(document.querySelectorAll(sel), function (e) { return e.textContent.indexOf(text) > -1; })[0] || null; };
  }
  function last(sel) { return function () { var l = document.querySelectorAll(sel); return l[l.length - 1] || null; }; }
  function go(page) { location.href = page; return new Promise(function () {}); }
  function setRole(key) {
    if (A.state.ui.role === key) return Promise.resolve(false);
    A.state.ui.role = key; A.save(); location.reload(); return new Promise(function () {});
  }
  function rid(st) { return st.rid || ''; }

  // ---------- steps ----------
  // page: where the step is shown (function of tour state). role: role needed. target: element to highlight.
  // enter: prepares the screen. next: performs the action, may navigate.
  var STEPS = [
    { card: 'intro', audio: '00-title', title: 'Make test match dev',
      text: 'A developer asks for an environment in plain words. DevOps reviews it, asks for one change, approves it, and everything is recorded.' },
    { page: 'index.html', who: M, audio: '01', title: 'Welcome to the Decasoft Agentic DevOps Platform' },
    { page: 'index.html', who: M, audio: '02', title: 'Martina needs a test environment', target: '[data-scenario="A"]', nav: true,
      next: function () { A.startScenario('A'); return new Promise(function () {}); } },
    { page: 'new-request.html', who: M, audio: '03', title: 'She asks in plain words', target: '#chat-log .msg' },
    { page: 'new-request.html', who: M, audio: '04', title: 'The assistant checks both environments', target: byText('#chat-log button.chip', 'Keep S2'),
      next: function () { var b = byText('#chat-log button.chip', 'Keep S2')(); if (b) b.click(); return wait(900); } },
    { page: 'new-request.html', who: M, audio: '05', title: 'Safe by default', target: byText('#chat-log button.chip', 'Sounds good'),
      next: function () { var b = byText('#chat-log button.chip', 'Sounds good')(); if (b) b.click(); return wait(900); } },
    { page: 'new-request.html', who: M, audio: '06', title: 'The proposal is ready', target: '[data-component="ProposalHeader"]' },
    { page: 'new-request.html', who: M, audio: '07', title: 'Development vs test, side by side', target: '[data-component="EnvironmentComparison"]' },
    { page: 'new-request.html', who: M, audio: '08', title: 'The cost is visible before anything happens', target: '[data-component="CostCard"]' },
    { page: 'new-request.html', who: M, audio: '09', title: 'Send it for approval', target: '#submit',
      next: function (st) {
        var b = $('#submit'); if (b) b.click();
        return wait(900).then(function () {
          var r = A.state.requests.filter(function (x) { return x.title && x.title.indexOf('Make test match dev') > -1; }).pop();
          if (r) { st.rid = r.id; save(st); }
        });
      } },
    { page: 'new-request.html', who: M, audio: '10', title: 'Submitted', target: '[data-component="SubmittedPanel"]' },
    { page: 'new-request.html', who: M, audio: '11', title: 'Now we switch people', target: '#role-select', nav: true,
      next: function () { return setRole('approver'); } },
    { page: 'new-request.html', role: 'approver', who: S, audio: '12', title: 'He gets a Teams message', target: '[data-component="TeamsToast"]' },
    { page: function () { return 'approval-inbox.html'; }, role: 'approver', who: S, audio: '13', title: 'His approval inbox', nav: true,
      target: function () { var st = load(); return document.querySelector('[data-component="PendingListItem"] a[data-id="' + rid(st) + '"]'); },
      next: function (st) { return go('approval-inbox.html?id=' + rid(st)); } },
    { page: function (st) { return 'approval-inbox.html?id=' + rid(st); }, role: 'approver', who: S, audio: '14', title: 'A second assistant double-checks', target: '[data-component="ReviewerPanel"]' },
    { page: function (st) { return 'approval-inbox.html?id=' + rid(st); }, role: 'approver', who: S, audio: '15', title: 'He can ask questions', target: byText('[data-ask]', 'public blob'),
      next: function () { var b = byText('[data-ask]', 'public blob')() || $('[data-ask]'); if (b) b.click(); return wait(900); } },
    { page: function (st) { return 'approval-inbox.html?id=' + rid(st); }, role: 'approver', who: S, audio: '16', title: 'A clear answer', target: '[data-component="AskReviewer"]' },
    { page: function (st) { return 'approval-inbox.html?id=' + rid(st); }, role: 'approver', who: S, audio: '17', title: 'He asks for a small change', target: '[data-decide="ChangesRequested"]',
      enter: function () { var t = $('#decision-comment'); if (t && !t.value) { t.value = 'Keep public blob access off in test: set storagePublicAccess to false.'; t.dispatchEvent(new Event('input', { bubbles: true })); } },
      next: function () { var b = $('[data-decide="ChangesRequested"]'); if (b) b.click(); return wait(900); } },
    { page: function (st) { return 'my-requests.html?id=' + rid(st); }, role: 'requester', who: M, audio: '18', title: 'Martina sees the feedback', target: '[data-component="ApproverFeedback"]',
      next: function () { var b = $('#new-version'); if (b) b.click(); return wait(1000); } },
    { page: function (st) { return 'my-requests.html?id=' + rid(st); }, role: 'requester', who: M, audio: '19', title: 'Version 2 is ready', target: '[data-component="VersionDiff"]',
      next: function () { var b = $('#submit-version'); if (b) b.click(); return wait(900); } },
    { page: function (st) { return 'approval-inbox.html?id=' + rid(st); }, role: 'approver', who: S, audio: '20', title: 'Green light', target: '[data-component="ReviewerPanel"]' },
    { page: function (st) { return 'approval-inbox.html?id=' + rid(st); }, role: 'approver', who: S, audio: '21', title: 'Approve', target: '[data-decide="Approved"]',
      next: function () { var b = $('[data-decide="Approved"]'); if (b) b.click(); return wait(900); } },
    { page: function (st) { return 'execution.html?id=' + rid(st); }, role: 'approver', who: S, audio: '22', title: 'Run it', target: '#mark-manual',
      next: function () {
        var b = $('#mark-manual'); if (b) b.click();
        return waitFor(byText('dialog[open] button', 'Mark as run'), 2000).then(function (d) { if (d) d.click(); return wait(1800); });
      } },
    { page: function (st) { return 'execution.html?id=' + rid(st); }, role: 'approver', who: S, audio: '23', title: 'Double-checked automatically', target: '[data-component="VerificationPanel"]' },
    { page: 'history.html', role: 'approver', who: S, audio: '24', title: 'Everything is on record', target: '[data-component="AuditTable"]',
      enter: function (st) { var f = $('#f-text'); if (f && f.value !== rid(st)) { f.value = rid(st); f.dispatchEvent(new Event('input', { bubbles: true })); } } },
    { card: 'end', audio: '99-end', title: 'From request to verified, with nobody in the portal',
      text: 'Martina asked in plain words. Sebastián reviewed, asked for a change and approved. The platform checked the result and kept the full history.' }
  ];
  // Second demo (scenario F): DevOps edits, validates, approves; the requester compares. Voice plus captions.
  function click(sel) { var b = $(sel); if (b) b.click(); return wait(700); }
  function ensureEditor() { return $('dialog[open] #ed-bicep') ? Promise.resolve() : click('#edit-version'); }
  function validated() { return ensureEditor().then(function () { return $('[data-component="ValidationResult"]') ? null : click(byText('dialog[open] button', 'Validate')); }); }
  function fixed() { return validated().then(function () { return $('[data-fix]') ? click('[data-fix]') : null; }); }
  function withReason() { return fixed().then(function () { var i = $('#ed-reason'); if (i && !i.value) i.value = 'Naming convention'; }); }
  var STEPS_F = [
    { card: 'intro', kicker: 'DevOps fixes and approves', audio: 'f-00', title: 'DevOps fixes and approves', text: 'DevOps fixes and approves. In this demo, DevOps finds a mistake in a request, corrects it, and approves it. The developer sees exactly what changed.' },
    { page: 'index.html', who: S, audio: 'f-01', title: 'A request with a mistake', text: 'This scenario starts in the approval inbox, seen by Sebastián, the DevOps approver.', target: '[data-scenario="F"]', nav: true,
      next: function () { A.startScenario('F'); return new Promise(function () {}); } },
    { page: 'approval-inbox.html?id=PR-1039', role: 'approver', who: S, audio: 'f-02', title: 'The reviewer spots it', text: 'The reviewer points out a problem. The name of the new storage account does not follow the naming convention.', target: '[data-component="ReviewerPanel"]' },
    { page: 'approval-inbox.html?id=PR-1039', role: 'approver', who: S, audio: 'f-03', title: 'He edits it himself', text: 'Instead of sending it back and waiting, Sebastián can edit the request himself: the template, the parameters and the script.', target: '#edit-version' },
    { page: 'approval-inbox.html?id=PR-1039', role: 'approver', who: S, audio: 'f-04', title: 'Validate first', text: 'Before saving, he validates. Syntax first, then the rules of the platform. Nothing in Azure is touched.', enter: validated, target: '[data-component="ValidationResult"]' },
    { page: 'approval-inbox.html?id=PR-1039', role: 'approver', who: S, audio: 'f-05', title: 'The reviewer helps, he decides', text: 'The reviewer helps by suggesting a fix. Sebastián decides whether to apply it or dismiss it.', enter: validated, target: '[data-component="ReviewerSuggestions"]', next: fixed },
    { page: 'approval-inbox.html?id=PR-1039', role: 'approver', who: S, audio: 'f-06', title: 'Say why, and save', text: 'He says why he changed it, and saves. This creates a new version.', enter: withReason, target: '#ed-reason',
      next: function () { return withReason().then(function () { return click(function () { return Array.prototype.filter.call(document.querySelectorAll('dialog[open] .modal-f button'), function (b) { return /^Save/.test(b.textContent); })[0]; }); }); } },
    { page: 'approval-inbox.html?id=PR-1039', role: 'approver', who: S, audio: 'f-07', title: 'Asked for vs proposed', text: 'The platform shows what was asked next to what is proposed now, line by line.', target: '[data-component="RequestedVsApproved"]' },
    { page: 'approval-inbox.html?id=PR-1039', role: 'approver', who: S, audio: 'f-08', title: 'Approve', text: 'He can approve his own correction. The platform records that he edited it and approved it.', target: '[data-decide="Approved"]', next: function () { return click('[data-decide="Approved"]'); } },
    { page: 'my-requests.html?id=PR-1039', role: 'requester', who: M, audio: 'f-09', title: 'Martina sees what changed', text: 'Martina receives the report: what she asked for, what was approved, who changed it and why.', target: '[data-component="RequestedVsApproved"]' },
    { card: 'end', kicker: 'Done', audio: 'f-end', title: 'Fixed, approved and on record', text: 'No waiting for a small mistake, and nothing changes without a record.' }
  ];
  var TOURS = { A: STEPS, F: STEPS_F };
  function stepsOf(st) { return TOURS[st.t] || STEPS; }

  // ---------- UI ----------
  var root, ring, dim, cardEl, audio = new Audio();
  function build() {
    root = document.createElement('div'); root.className = 'tour-root';
    dim = document.createElement('div'); dim.className = 'tour-dim';
    ring = document.createElement('div'); ring.className = 'tour-ring';
    cardEl = document.createElement('div'); cardEl.className = 'tour-card'; cardEl.setAttribute('role', 'dialog'); cardEl.setAttribute('aria-live', 'polite');
    root.appendChild(dim); root.appendChild(ring); root.appendChild(cardEl);
    window.addEventListener('resize', place); window.addEventListener('scroll', place, true);
  }
  // A modal dialog sits above everything: while one is open the tour has to live inside it.
  function mountRoot() { var host = document.querySelector('dialog[open]') || document.body; if (root.parentNode !== host) host.appendChild(root); }
  var cur = null;
  function place() {
    if (!cur) return;
    var el = cur.el;
    if (el && el.getClientRects().length) {
      var r = el.getBoundingClientRect(), p = 6;
      ring.style.display = 'block';
      ring.style.left = (r.left - p) + 'px'; ring.style.top = (r.top - p) + 'px';
      ring.style.width = (r.width + 2 * p) + 'px'; ring.style.height = (r.height + 2 * p) + 'px';
    } else ring.style.display = 'none';
    // card: corner farthest from the target
    var W = innerWidth, H = innerHeight, cw = cardEl.offsetWidth, ch = cardEl.offsetHeight, m = 20;
    var spots = [[W - cw - m, H - ch - m], [W - cw - m, 76], [m, H - ch - m], [m, 76]], best = spots[0], bs = -1;
    if (el && el.getClientRects().length) {
      var b = el.getBoundingClientRect();
      spots.forEach(function (s) {
        var ox = Math.max(0, Math.min(s[0] + cw, b.right + 16) - Math.max(s[0], b.left - 16));
        var oy = Math.max(0, Math.min(s[1] + ch, b.bottom + 16) - Math.max(s[1], b.top - 16));
        var sc = 1e9 - ox * oy; if (sc > bs) { bs = sc; best = s; }
      });
    }
    cardEl.style.left = Math.max(m, best[0]) + 'px'; cardEl.style.top = Math.max(m, best[1]) + 'px';
  }

  function render(st) {
    var list = stepsOf(st), s = list[st.i], n = list.slice(0, st.i + 1).filter(function (x) { return !x.card; }).length;
    var total = list.filter(function (x) { return !x.card; }).length;
    mountRoot();
    var isCard = !!s.card;
    root.classList.toggle('is-card', isCard);
    var lastStep = st.i === list.length - 1;
    cardEl.innerHTML =
      (isCard ? '<div class="tour-kicker">' + (s.card === 'intro' ? 'Guided demo · ' + (s.kicker || 'Decasoft Agentic DevOps Platform') : (s.kicker || "That's the happy path")) + '</div>'
              : '<div class="tour-kicker">Step ' + n + ' of ' + total + (s.who ? ' <span>· ' + s.who + '</span>' : '') + '</div>') +
      '<h3>' + s.title + '</h3>' + (s.text ? '<p>' + s.text + '</p>' : '') +
      '<div class="tour-ctrl">' +
        '<button type="button" class="tour-btn" data-t="exit">Exit</button>' +
        '<button type="button" class="tour-btn" data-t="replay" title="Play the voice again">&#8635; Replay</button>' +
        '<button type="button" class="tour-btn' + (st.paused ? ' tour-pulse' : '') + '" data-t="pause" aria-pressed="' + !!st.paused + '">' + pauseLabel(st.paused) + '</button>' +
        '<label class="tour-auto"><input type="checkbox" data-t="auto"' + (st.auto ? ' checked' : '') + '> Auto</label>' +
        '<span class="tour-sp"></span>' +
        '<button type="button" class="tour-btn tour-pri" data-t="next">' + (lastStep ? 'Finish' : (s.card === 'intro' ? 'Start' : 'Next &#8594;')) + '</button>' +
      '</div>';
    cardEl.querySelector('[data-t="exit"]').onclick = stop;
    cardEl.querySelector('[data-t="replay"]').onclick = function () { setPaused(false); play(s); };
    cardEl.querySelector('[data-t="pause"]').onclick = function () { togglePause(s); };
    cardEl.querySelector('[data-t="auto"]').onchange = function (e) { var now = load() || st; st.auto = now.auto = e.target.checked; save(now); if (now.auto && !now.paused && audio.ended) next(); };
    cardEl.querySelector('[data-t="next"]').onclick = next;
    place();
  }

  var busy = false, autoTimer = null;
  function pauseLabel(paused) { return paused ? '&#9654; Resume' : '&#10074;&#10074; Pause'; }
  // The pause is stored with the tour, so it holds across page loads.
  function setPaused(paused) {
    var st = load(); if (!st) return; st.paused = paused; save(st);
    var b = cardEl && cardEl.querySelector('[data-t="pause"]');
    if (b) { b.innerHTML = pauseLabel(paused); b.setAttribute('aria-pressed', String(paused)); b.classList.toggle('tour-pulse', paused); }
  }
  function togglePause(s) {
    var st = load(); if (!st) return;
    if (!st.paused) { setPaused(true); clearTimeout(autoTimer); audio.pause(); return; }
    setPaused(false);
    if (audio.error) audio.onerror();
    else if (audio.ended) { if (st.auto) autoTimer = setTimeout(next, 600); }
    else audio.play().catch(function () { play(s); });
  }
  function play(s) {
    clearTimeout(autoTimer);
    try { audio.pause(); } catch (e) {}
    audio = new Audio('tour/audio/' + s.audio + '.mp3');
    audio.onended = function () { var st = load(); if (st && st.auto && !st.paused) autoTimer = setTimeout(next, 1200); };
    // No clip yet: Auto waits long enough to read the caption.
    audio.onerror = function () { var st = load(); if (st && st.auto && !st.paused && s.text) { clearTimeout(autoTimer); autoTimer = setTimeout(next, 2500 + s.text.split(' ').length * 350); } };
    var now = load(); if (now && now.paused) return;
    var p = audio.play();
    if (p && p.catch) p.catch(function (err) {
      if (err && err.name !== 'NotAllowedError') return; // missing clip: handled by onerror
      // The browser blocked sound until the viewer clicks on this page: ask for one click.
      var b = cardEl && cardEl.querySelector('[data-t="replay"]'); if (b) { b.classList.add('tour-pulse'); b.innerHTML = '&#9654; Play voice'; }
    });
  }

  function show() {
    var st = load(); if (!st) return;
    var s = stepsOf(st)[st.i];
    if (!s.card) {
      var want = typeof s.page === 'function' ? s.page(st) : s.page;
      var wantFile = want.split('?')[0], wantId = (want.split('id=')[1] || null);
      if (wantFile !== here || (wantId && wantId !== qsId)) {
        if (s.role && A.state.ui.role !== s.role) { A.state.ui.role = s.role; A.save(); } // switch role with the navigation, no extra reload
        go(want); return;
      }
      if (s.role && A.state.ui.role !== s.role) { setRole(s.role); return; }
    }
    if (!root) build();
    Promise.resolve(s.enter ? s.enter(st) : null).then(function () { return s.target ? waitFor(s.target, 2500) : null; }).then(function (el) {
      cur = { el: el };
      if (el && el.scrollIntoView) { el.scrollIntoView({ block: 'center', behavior: 'smooth' }); }
      render(st);
      setTimeout(place, 450);
      play(s);
    });
  }

  function next() {
    if (busy) return; busy = true; clearTimeout(autoTimer);
    var st = load(); if (!st) { busy = false; return; }
    var s = stepsOf(st)[st.i];
    if (st.i >= stepsOf(st).length - 1) { busy = false; stop(); return; }
    try { audio.pause(); } catch (e) {}
    if (st.paused) { st.paused = false; save(st); } // pressing Next means "go on"
    if (s.nav) { st.i += 1; save(st); s.next(st); return; } // the action leaves this page; the next page resumes the tour
    Promise.resolve(s.next ? s.next(st) : null).then(function () {
      st = load() || st; st.i += 1; save(st); busy = false; show();
    });
  }

  function stop() {
    clear(); clearTimeout(autoTimer); try { audio.pause(); } catch (e) {}
    if (root) root.remove(); root = null; cur = null; addLauncher();
  }

  function start(auto, tourKey) {
    save({ i: 0, auto: !!auto, rid: '', t: tourKey || 'A' });
    if (here !== 'index.html') { go('index.html'); return; }
    show();
  }

  function addLauncher() {
    if (here !== 'index.html' || document.querySelector('.tour-launch')) return;
    [ [ 'A', 'Guided demo', 'with voice', '' ], [ 'F', 'DevOps fixes and approves', 'with voice', ' second' ] ].forEach(function (d) {
      var b = document.createElement('button');
      b.type = 'button'; b.className = 'tour-launch' + d[3];
      b.innerHTML = '&#9654; ' + d[1] + ' <span>' + d[2] + '</span>';
      b.onclick = function () { Array.prototype.forEach.call(document.querySelectorAll('.tour-launch'), function (x) { x.remove(); }); start(true, d[0]); };
      document.body.appendChild(b);
    });
  }

  function boot() {
    if (load()) { setTimeout(show, 350); }
    else addLauncher();
  }
  if (document.readyState === 'complete') boot(); else window.addEventListener('load', boot);
})();
