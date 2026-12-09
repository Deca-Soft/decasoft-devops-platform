// Builds docs/demo/security-preview.html: the security explainer as a voiced web page with demo-like controls.
const fs = require('fs'), path = require('path');
const demo = '~/source/repos/DevopsApp/docs/demo/';
const narration = JSON.parse(fs.readFileSync(demo + 'narration-security.json', 'utf8'));
let stage = fs.readFileSync(path.join(__dirname, 'stage.html'), 'utf8');
const style = stage.slice(stage.indexOf('<style>') + 7, stage.indexOf('</style>'));
let body = stage.slice(stage.indexOf('<body>') + 6, stage.indexOf('<script>'));

function replaceScene(n, html) {
  const start = body.indexOf('<section class="scene" data-s="' + n + '">'), end = body.indexOf('</section>', start) + 10;
  if (start < 0) throw new Error('scene ' + n);
  body = body.slice(0, start) + '<section class="scene" data-s="' + n + '">\n' + html + '\n</section>' + body.slice(end);
}
function swap(from, to) { if (!body.includes(from)) throw new Error('missing: ' + from.slice(0, 60)); body = body.split(from).join(to); }

// Scene 1: the two cards appear one after the other.
swap('<div class="card red el" data-k="2" style="left:1000px; top:420px; width:800px; height:380px">', '<div class="card red el" data-k="1" data-d="2.4" style="left:1000px; top:420px; width:800px; height:380px">');
swap('<div class="card amber el" data-k="2" style="left:120px; top:420px; width:800px; height:380px">', '<div class="card amber el" data-k="1" data-d="1.2" style="left:120px; top:420px; width:800px; height:380px">');
swap('<h1 class="el" data-k="1">IT asks a fair question</h1>', '<h1 class="el" data-k="0">IT asks a fair question</h1>');
// Scene 2: the platform reads; nothing writes.
swap('Its own code<br>Its own identity<br>Makes the call', 'Its own code<br>Its own identity<br><b style="color:#fff">Reads</b> Azure');
swap('width:160px; text-align:center">call</div>', 'width:160px; text-align:center">read</div>');
// Scene 3
swap('<div class="abs el" data-k="2" style="left:1000px; top:350px; width:800px">', '<div class="abs el" data-k="1" data-d="3.2" style="left:1000px; top:350px; width:800px">');
swap('<div class="row"><div class="dot a">3</div>May this user see it?</div>', '<div class="row" style="margin-bottom:4px"><div class="dot a">3</div>May this user see it?</div><div style="margin-left:68px; font-size:24px; color:var(--soft)">still being designed</div>');
swap('<div class="abs el" data-k="3" style="left:1000px; top:780px">', '<div class="abs el" data-k="2" style="left:1000px; top:800px">');
// Scene 4
swap('<p>cannot be skipped</p>', '<p>platform code</p>');
swap('<h3>Platform</h3><p>calls Azure</p>', '<h3>Platform</h3><p>reads Azure</p>');
swap('✓ Secrets removed<br>', '✓ Secrets it finds removed<br>');
swap('top:800px"><b>An extra layer.</b>', 'top:800px"><span style="display:block; font-size:24px; color:var(--soft); margin-bottom:8px">Hooks run in the platform, outside the model.</span><b>An extra layer.</b>');
// Scene 5
replaceScene(5, `  <div class="kicker el" data-k="0">5 · Limits of each agent</div>
  <h1 class="el" data-k="0">Each agent has a narrow job</h1>
  <div class="card blue el" data-k="1" data-d="1.8" style="left:120px; top:320px; width:800px; height:210px"><h3>Assistant</h3><p style="font-size:40px; color:#fff; margin-top:16px">Writes a proposal only</p><p style="margin-top:6px; color:var(--amber)">Bicep + script · previewed and reviewed before it runs</p></div>
  <div class="card blue el" data-k="1" data-d="11.4" style="left:1000px; top:320px; width:800px; height:210px"><h3>Reviewer</h3><p style="font-size:40px; color:#fff; margin-top:16px">Explains the risks</p></div>
  <div class="abs el" data-k="2" style="left:120px; top:580px; width:1680px; display:flex; gap:80px; font-size:42px; font-weight:700"><div><span class="no">✕</span> Neither one approves</div><div><span class="no">✕</span> Neither one executes</div></div>
  <div class="card amber el" data-k="2" data-d="2.6" style="left:120px; top:690px; width:1680px; height:210px"><h3 style="color:var(--amber)">First stage</h3><p style="color:#fff">The platform changes nothing in Azure. A <b>DevOps person runs the approved script</b> in Azure CLI, <b>with their own Azure rights</b>.<br>The platform compares afterwards; it is not a gate.</p></div>
  <div class="abs el label" data-k="2" data-d="5" style="left:120px; top:930px; font-size:24px">Later phase: a separate identity runs it, only when the approver presses Run</div>`);
// Scene 6
swap('<p style="margin-top:22px">Goal set. <span style="color:var(--amber)">How to enforce it: not decided yet.</span></p>', '<p style="margin-top:22px; color:var(--amber)">Check still being designed</p>');
swap('<p style="color:#fff; font-size:32px">Removed by the platform</p>', '<p style="color:#fff; font-size:32px">The platform strips the secrets it finds</p>');
swap('<p style="margin-top:22px">Note: the platform itself <span style="color:var(--amber)">does read setting values</span> when Azure returns them.</p>', '<p style="margin-top:22px">So that code <span style="color:var(--amber)">does see the values</span>.</p>');
swap('<p style="margin-top:10px">→ Claude API, the Claude API</p>', '<p style="margin-top:10px">→ Claude API, the Claude API</p><p style="margin-top:8px; font-size:24px">Includes names, for example in owner tags</p>');
swap('<p style="color:#fff; font-size:32px">The platform strips the secrets it finds</p>', '<p style="color:#fff; font-size:32px">The platform filters out secrets before anything reaches the agent.</p>');
swap('<p style="margin-top:22px">So that code <span style="color:var(--amber)">does see the values</span>.</p>', '');
// On screen only: the Azure hosting option under the data cards.
const sixthEnd = body.indexOf('</section>', body.indexOf('<section class="scene" data-s="6">'));
body = body.slice(0, sixthEnd) + '<div class="callout el" data-k="3" data-d="6" style="top:915px; padding:20px 32px; font-size:30px"><b>Option:</b> run Claude in Microsoft Foundry on Azure, so prompts are processed on Azure.<span style="display:block; font-size:22px; color:var(--soft); margin-top:6px">Anthropic still operates the model.</span></div>\n' + body.slice(sixthEnd);
// Scene 7
swap('Code check: role not allowed', 'Planned code check: role not on the allow-list');
// Scene 8
replaceScene(8, `  <div class="kicker el" data-k="0">8 · People decide</div>
  <h1 class="el" data-k="0">Approval is a human decision</h1>
  <div class="abs el" data-k="1" style="left:120px; top:258px"><span class="tag" style="font-size:24px; padding:10px 22px">Entra ID sign-in · Microsoft Entra MFA · a new MFA sign-in before each approval</span></div>
  <div class="card red el" data-k="1" data-d="3.4" style="left:120px; top:350px; width:800px; height:230px"><h3>Requester</h3><p style="font-size:32px; color:#fff"><span class="no">✕</span> Never approves their own request</p></div>
  <div class="card green el" data-k="1" data-d="6.4" style="left:1000px; top:350px; width:800px; height:230px"><h3>Production</h3><p style="font-size:32px; color:#fff"><span class="yes">✓ ✓</span> Two approvals planned</p><p style="margin-top:8px; font-size:24px">from people who are not the requester · approver pool not set yet</p></div>
  <div class="card amber el" data-k="2" style="left:120px; top:610px; width:800px; height:340px"><h3>Approver edits</h3><p style="font-size:30px; color:#fff">May approve their own edit</p><p style="margin-top:16px; color:var(--amber)">Outside production: one person can change, approve and run it</p><p style="margin-top:12px; font-size:24px">The requester's report informs; it is not a check</p></div>
  <div class="card amber el" data-k="3" style="left:1000px; top:610px; width:800px; height:340px"><h3>Admin settings</h3><p style="font-size:30px; color:#fff">Changes or loosens a setting alone</p><p style="margin-top:16px">Recorded as self-approved<br>Applies to new versions only<br>Settings only, never requests</p></div>`);
// Scene 9
swap('<p>Existing resources are only flagged</p>', '<p>Existing resources are only flagged. Only assigned policies apply. Owners can create exemptions</p>');
swap('Only alert. Never stop spending. Data can be a day late', 'Only alert. Never stop spending. Data can be a day or more late');
// Scene 10
replaceScene(10, `  <div class="kicker el" data-k="0">10 · Everything is recorded</div>
  <h1 class="el" data-k="0">A full history in Azure SQL</h1>
  <div class="abs el" data-k="1" data-d="1.8" style="left:120px; top:330px"><div class="row"><div class="dot a">1</div><b>Who asked</b></div></div>
  <div class="abs el" data-k="1" data-d="3.2" style="left:120px; top:430px"><div class="row"><div class="dot a">2</div><b>What was queried</b></div></div>
  <div class="abs el" data-k="1" data-d="4.6" style="left:120px; top:530px"><div class="row"><div class="dot a">3</div><b>Who approved</b></div></div>
  <div class="abs el" data-k="1" data-d="5.8" style="left:120px; top:630px"><div class="row"><div class="dot a">4</div><b>What ran</b><span class="label">as far as Azure's records show</span></div></div>
  <div class="abs el label" data-k="1" data-d="6.8" style="left:120px; top:730px">Changes outside the platform: only partly detected</div>
  <div class="callout el" data-k="1" data-d="7.6" style="top:830px">Append-only ledger: <b>tamper-evident</b>, not tamper-proof.</div>`);
// Scene 11
replaceScene(11, `  <div class="kicker el" data-k="0">11 · Before you decide</div>
  <h1 class="el" data-k="0">Good to know</h1>
  <div class="abs el" data-k="1" data-d="1.6" style="left:120px; top:320px; width:1680px"><div class="row"><div class="dot r">!</div>The agent can make mistakes. A person reviews before approving.</div></div>
  <div class="abs el" data-k="2" style="left:120px; top:420px; width:1680px"><div class="row"><div class="dot r">!</div>Scripts need extra care, especially when edited by hand.</div><div class="label" style="margin:-16px 0 0 68px; font-size:24px">They run with the administrator's rights</div></div>
  <div class="abs el" data-k="2" data-d="4" style="left:120px; top:540px; width:1680px"><div class="row"><div class="dot r">!</div>With manual runs, the platform can only check the result afterwards.</div></div>
  <div class="abs el" data-k="3" style="left:120px; top:640px; width:1680px"><div class="row"><div class="dot r">!</div>The platform itself is a target.</div></div>
  <div class="abs el" data-k="3" data-d="2.2" style="left:120px; top:740px; width:1680px"><div class="row"><div class="dot g">✓</div>This is a starting point. We'll refine it and test it together.</div></div>`);
// Scene 12
replaceScene(12, `  <div class="abs el" data-k="0" style="left:120px; top:300px; width:1680px"><div style="color:var(--amber); font-weight:700; letter-spacing:.12em; font-size:24px; text-transform:uppercase">In one line</div>
    <div style="font-size:70px; font-weight:700; line-height:1.18; margin-top:26px">The agent proposes.<br>A person decides,<br>and runs the approved script.</div></div>
  <div class="abs el" data-k="1" data-d="3" style="left:120px; top:760px; font-size:30px; color:var(--muted)">Later: the platform runs it, only when a person presses Run.</div>
  <div class="abs el" data-k="1" data-d="4.2" style="left:120px; top:830px; font-size:30px; color:var(--soft)">A prototype: anything here can change when the team reviews it.</div>`);

const scenes = [
  ['Title', ['s-00']], ["IT's question", ['s-01']], ['The agent asks, the platform decides', ['s-02a', 's-02b']], ['Closed catalog', ['s-03a', 's-03b']],
  ['Hooks', ['s-04a', 's-04b', 's-04c']], ['Limits of each agent', ['s-05a', 's-05b']], ['What data the agent sees', ['s-06a', 's-06b', 's-06c']],
  ['An attack attempt', ['s-07a', 's-07b', 's-07c']], ['People decide', ['s-08a', 's-08b', 's-08c']], ['Second barrier: Azure', ['s-09a', 's-09b', 's-09c']],
  ['Everything is recorded', ['s-10']], ['Good to know', ['s-11a', 's-11b', 's-11c']], ['End', ['s-12']]
];
const text = Object.fromEntries(narration.map(x => [x.id, x.text]));
const used = scenes.flatMap(s => s[1]);
if (used.join() !== narration.map(x => x.id).join()) throw new Error('scene list does not match the narration');

const player = `
(function () {
  'use strict';
  var SCENES = ${JSON.stringify(scenes)}, TEXT = ${JSON.stringify(text)};
  var LEAD = 1.7, GAP = 1.8, TAIL = 1.8, FADE = 0.6, EL = 0.8;
  var sections = Array.prototype.slice.call(document.querySelectorAll('.scene'));
  var audio = {}, plan = [], cur = 0, t = 0, paused = true, started = false, auto = true, last = null, playing = null;
  function byId(id) { return document.getElementById(id); }
  function fitStage() {
    var bar = byId('bar').offsetHeight, s = Math.min(innerWidth / 1920, (innerHeight - bar) / 1080);
    byId('stage').style.transform = 'translate(' + ((innerWidth - 1920 * s) / 2) + 'px,' + Math.max(0, (innerHeight - bar - 1080 * s) / 2) + 'px) scale(' + s + ')';
  }
  function load() {
    return Promise.all(Object.keys(TEXT).map(function (id) {
      return new Promise(function (resolve) {
        var a = new Audio('audio/' + id + '.mp3'); a.preload = 'auto'; audio[id] = a;
        a.onloadedmetadata = function () { resolve(); }; a.onerror = function () { a.missing = true; resolve(); };
      });
    })).then(function () {
      plan = SCENES.map(function (s) {
        var at = LEAD, clips = s[1].map(function (id) {
          var d = audio[id].missing ? TEXT[id].length / 16 : audio[id].duration, c = { id: id, start: at, end: at + d };
          at += d + GAP; return c;
        });
        return { title: s[0], clips: clips, length: clips[clips.length - 1].end + TAIL };
      });
    });
  }
  function draw() {
    var p = plan[cur];
    sections.forEach(function (sc, i) {
      if (i !== cur) { sc.style.display = 'none'; return; }
      sc.style.display = 'block';
      var o = Math.min(1, t / FADE);
      if (auto && cur < plan.length - 1 && t > p.length) o = Math.max(0, 1 - (t - p.length) / FADE);
      sc.style.opacity = o;
      sc.querySelectorAll('.el').forEach(function (el) {
        var k = +el.dataset.k, v = 1;
        if (k > 0) { var clip = p.clips[Math.min(k, p.clips.length) - 1]; v = Math.max(0, Math.min(1, (t - (clip.start - 0.2 + (+el.dataset.d || 0))) / EL)); }
        v = v * v * (3 - 2 * v);
        el.style.opacity = v; el.style.transform = 'translateY(' + ((1 - v) * 16).toFixed(1) + 'px)';
      });
    });
    var now = p.clips.filter(function (c) { return t >= c.start; }).pop();
    byId('caption').textContent = started && now ? TEXT[now.id] : '';
    byId('count').textContent = 'Scene ' + (cur + 1) + ' of ' + plan.length + ' · ' + p.title;
    byId('progress').style.width = Math.min(100, t / p.length * 100) + '%';
  }
  function stopSound() { if (playing) { playing.pause(); playing = null; } }
  function syncSound() {
    var c = plan[cur].clips.filter(function (x) { return t >= x.start && t < x.end; })[0];
    if (!c) { if (playing && playing.ended) playing = null; return; }
    var a = audio[c.id]; if (a.missing) return;
    if (playing !== a) { stopSound(); playing = a; a.currentTime = Math.max(0, t - c.start); a.play().catch(function () { setPaused(true); }); }
    else if (a.paused && !a.ended) a.play().catch(function () { setPaused(true); });
  }
  function showScene(i) { stopSound(); cur = Math.max(0, Math.min(plan.length - 1, i)); t = 0; buttons(); draw(); }
  function setPaused(v) { paused = v; if (v && playing) playing.pause(); buttons(); }
  function buttons() {
    byId('pause').innerHTML = paused ? '&#9654; Resume' : '&#10074;&#10074; Pause';
    byId('pause').classList.toggle('pulse', paused);
    byId('back').disabled = cur === 0; byId('next').disabled = cur === plan.length - 1;
  }
  function tick(ts) {
    var dt = last === null ? 0 : Math.min(0.1, (ts - last) / 1000); last = ts;
    if (started && !paused) {
      var p = plan[cur]; t += dt;
      syncSound();
      if (auto && cur < plan.length - 1 && t >= p.length + FADE) showScene(cur + 1);
      else if (t >= p.length && (!auto || cur === plan.length - 1)) t = p.length;
      draw();
    }
    requestAnimationFrame(tick);
  }
  function begin() { started = true; byId('start').hidden = true; showScene(0); setPaused(false); }
  load().then(function () {
    byId('begin').disabled = false; byId('begin').innerHTML = '&#9654; Start';
    byId('begin').onclick = begin;
    byId('pause').onclick = function () { if (!started) return begin(); setPaused(!paused); };
    byId('next').onclick = function () { showScene(cur + 1); if (started) setPaused(false); };
    byId('back').onclick = function () { showScene(cur - 1); if (started) setPaused(false); };
    byId('replay').onclick = function () { if (!started) return begin(); showScene(cur); setPaused(false); };
    byId('auto').onchange = function (e) { auto = e.target.checked; };
    byId('exit').onclick = function () { setPaused(true); started = false; showScene(0); byId('start').hidden = false; };
    addEventListener('resize', fitStage);
    addEventListener('keydown', function (e) {
      if (e.target.tagName === 'BUTTON' || e.target.tagName === 'INPUT') return;
      if (e.code === 'Space') { e.preventDefault(); byId('pause').click(); }
      if (e.code === 'ArrowRight') byId('next').click();
      if (e.code === 'ArrowLeft') byId('back').click();
    });
    fitStage(); showScene(0); requestAnimationFrame(tick);
    // Used to check or render a given moment without playing.
    window.preview = { plan: plan, show: function (i, at) { started = true; paused = true; byId('start').hidden = true; cur = i; t = at; draw(); }, state: function () { return { scene: cur, t: t, paused: paused, sound: playing ? playing.currentTime : null }; } };
  });
})();`;

const css = style.replace('html, body { margin:0; width:1920px; height:1080px; overflow:hidden;', 'html, body { margin:0; width:100vw; height:100vh; overflow:hidden;') + `
#stage { position:absolute; left:0; top:0; width:1920px; height:1080px; transform-origin:0 0; }
#bar { position:fixed; left:0; right:0; bottom:0; background:rgba(12,15,21,.97); border-top:1px solid rgba(255,255,255,.14); padding:10px 16px 12px; z-index:5; }
#track { height:4px; background:rgba(255,255,255,.12); border-radius:4px; margin-bottom:8px; } #progress { height:100%; width:0; background:var(--amber); border-radius:4px; }
#caption { min-height:44px; font-size:16px; line-height:1.4; color:#D3D9E4; max-width:1100px; }
#controls { display:flex; flex-wrap:wrap; gap:8px; align-items:center; margin-top:6px; }
#count { font-size:12px; letter-spacing:.1em; text-transform:uppercase; color:var(--amber); font-weight:700; margin-right:auto; }
#bar button, #begin { font:600 14px Inter, system-ui, sans-serif; min-height:36px; padding:0 14px; border-radius:8px; cursor:pointer; border:1px solid rgba(255,255,255,.22); background:transparent; color:#EEF1F6; }
#bar button:disabled { opacity:.4; cursor:default; }
#bar label { font-size:13px; color:#C9D1DE; display:inline-flex; gap:6px; align-items:center; }
#bar #next, #begin { background:#F5B427; border-color:#F5B427; color:#12161F; }
#bar .pulse { border-color:#F5B427; }
#start { position:fixed; inset:0; z-index:10; display:flex; flex-direction:column; align-items:center; justify-content:center; gap:18px; background:rgba(8,11,16,.92); text-align:center; padding:24px; }
#start[hidden] { display:none; } #start h1 { position:static; font-size:30px; max-width:640px; } #start p { margin:0; color:var(--muted); max-width:560px; }
#begin { min-height:48px; padding:0 28px; font-size:17px; }
@media (prefers-reduced-motion: reduce) { .el { transform:none !important; } }`;

const html = `<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Security overview · Decasoft Agentic DevOps Platform</title>
<link href="https://fonts.googleapis.com/css2?family=Inter:wght@400;500;600;700;800&family=JetBrains+Mono:wght@400;500&display=swap" rel="stylesheet">
<style>${css}</style></head>
<body>
<div id="stage">${body}</div>
<div id="bar"><div id="track"><div id="progress"></div></div><div id="caption" aria-live="polite"></div>
<div id="controls"><span id="count"></span><button type="button" id="exit">Exit</button><button type="button" id="back">&#8592; Back</button><button type="button" id="replay">&#8635; Replay</button><button type="button" id="pause">&#10074;&#10074; Pause</button><label><input type="checkbox" id="auto" checked> Auto</label><button type="button" id="next">Next &#8594;</button></div></div>
<div id="start"><h1>Why the agents can't do what they shouldn't</h1><p>Narrated security overview, about four minutes. A design and a prototype: nothing is built yet.</p><button type="button" id="begin" disabled>Loading voice…</button></div>
<script>${player}</script>
</body></html>
`;
fs.writeFileSync(demo + 'security-preview.html', html);
console.log('written', (html.length / 1000).toFixed(1) + ' kB');

// The three data cards need a little more height for their text.
const fixed = fs.readFileSync(demo + 'security-preview.html', 'utf8').split('top:330px; width:540px; height:470px').join('top:330px; width:540px; height:560px');
fs.writeFileSync(demo + 'security-preview.html', fixed);
