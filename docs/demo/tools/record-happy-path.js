// Re-records the happy path demo videos from the current prototype, one captioned still per narration scene.
const fs = require('fs'), path = require('path'), { execFileSync } = require('child_process');
const { chromium } = require('../browser/node_modules/playwright-core');
const ffmpeg = require('ffmpeg-static');
const repo = path.resolve(__dirname, '../../..').replace(/\\/g, '/') + '/';
const base = 'file:///' + repo + 'prototype/';
const shots = path.join(__dirname, 'shots');
fs.rmSync(shots, { recursive: true, force: true }); fs.mkdirSync(shots);
const narration = Object.fromEntries(require(repo + 'docs/demo/narration.json').map(x => [x.id, x.text]));
const ids = ['00-title', ...Array.from({ length: 24 }, (_, i) => String(i + 1).padStart(2, '0')), '99-end'];
const pills = { '02': 'Click "Start A"', '04': 'Click "Keep S2"', '05': 'Click "Sounds good"', '09': 'Click "Submit for approval"', '11': 'Switch role',
  '13': 'Open the request', '15': 'Ask the question', '17': 'Click "Request changes"', '18': 'Create version 2', '19': 'Resubmit version 2', '21': 'Click "Approve v2"', '22': 'Click "Mark as run"' };

const css = `
.tour-ctrl { display: none !important; }
.tour-card p.v-text { margin-top: 8px; }
.v-pill { display: inline-block; margin-top: 14px; background: #F5B427; color: #12161F; font-weight: 700; font-size: 14px; padding: 8px 16px; border-radius: 999px; }
.v-screen { position: fixed; inset: 0; z-index: 2147483647; display: flex; flex-direction: column; justify-content: center; padding: 0 80px; gap: 18px;
  background: radial-gradient(900px 600px at 0% 0%, #17233F 0%, #0B0F17 70%); color: #EEF1F6; font-family: Inter, system-ui, "Segoe UI", sans-serif; }
.v-kicker { color: #F5B427; font-weight: 700; letter-spacing: .12em; font-size: 15px; text-transform: uppercase; }
.v-screen h1 { margin: 0; font-size: 54px; line-height: 1.12; max-width: 1000px; color: #fff; }
.v-screen p { margin: 0; font-size: 21px; line-height: 1.6; max-width: 940px; color: #C6CEDB; }
.v-screen p.v-next { color: #9FB4D6; }
.v-tags { display: flex; gap: 12px; margin-top: 10px; }
.v-tags span { border: 1px solid rgba(255,255,255,.22); border-radius: 999px; padding: 9px 18px; font-size: 17px; }
.v-tags b { color: #F5B427; }`;

const screens = {
  '00-title': '<div class="v-kicker">Decasoft Agentic DevOps Platform · Prototype demo</div><h1>Make test match dev</h1><p>A developer asks for an environment in plain words. DevOps reviews it, asks for one change, approves it, and everything is recorded.</p><div class="v-tags"><span><b>AI</b> proposes</span><span><b>A person</b> decides</span><span><b>The platform</b> executes</span></div>',
  '99-end': '<div class="v-kicker">That\'s the happy path</div><h1>From request to verified, with nobody in the portal</h1><p>Martina asked in plain words. Sebastián Rojo reviewed, asked for a change and approved. The platform checked the result and kept the full history.</p><p class="v-next">Next demos: a risky production change, a run that fails halfway, and a change made by hand.</p>'
};

(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const context = await browser.newContext({ viewport: { width: 1280, height: 720 }, deviceScaleFactor: 1.5, colorScheme: 'dark' });
  await context.addInitScript(() => { try { localStorage.setItem('devops-proto-theme', 'dark'); } catch (e) {} });
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  await page.goto(base + 'index.html'); await page.evaluate(() => localStorage.removeItem('dp-tour-v1')); await page.reload();
  await page.click('.tour-launch:not(.second)'); await page.waitForSelector('.tour-card');
  await page.uncheck('[data-t="auto"]');
  let previous = '';
  for (const id of ids) {
    // Wait for the tour to reach the next step (it may change page or role on the way).
    let key = '';
    for (let k = 0; k < 60; k++) {
      await page.waitForTimeout(300);
      key = await page.evaluate(() => { const s = JSON.parse(localStorage.getItem('dp-tour-v1') || 'null'); return s && document.querySelector('.tour-card h3') ? s.i + ':' + document.querySelector('.tour-card h3').textContent : ''; }).catch(() => '');
      if (key && key !== previous && key.startsWith(ids.indexOf(id) + ':')) break;
    }
    if (!key.startsWith(ids.indexOf(id) + ':')) throw new Error('step not reached: ' + id + ' (' + key + ')');
    previous = key;
    await page.waitForTimeout(1100);
    await page.addStyleTag({ content: css });
    await page.evaluate(({ id, text, pill, screen }) => {
      if (screen) { const d = document.createElement('div'); d.className = 'v-screen'; d.innerHTML = screen; document.body.appendChild(d); return; }
      const card = document.querySelector('.tour-card'), title = card.querySelector('h3').textContent;
      const first = text.split('. ')[0];
      const body = first.length < 60 && text.length > first.length + 2 ? text.slice(first.length + 2) : text;
      card.querySelectorAll('p').forEach(p => p.remove());
      const p = document.createElement('p'); p.className = 'v-text'; p.textContent = body; card.querySelector('h3').after(p);
      if (pill) { const s = document.createElement('div'); s.className = 'v-pill'; s.textContent = '▶ ' + pill; p.after(s); }
      window.dispatchEvent(new Event('resize'));
    }, { id, text: narration[id], pill: pills[id] || '', screen: screens[id] || '' });
    await page.waitForTimeout(700);
    await page.screenshot({ path: path.join(shots, id + '.png') });
    console.log('shot', id, key.split(':').slice(1).join(':'));
    if (id !== '99-end') {
      await page.evaluate(() => { document.querySelectorAll('.v-screen').forEach(x => x.remove()); });
      await page.evaluate(() => document.querySelector('.tour-card [data-t="next"]').click()).catch(() => {});
    }
  }
  await browser.close();
  if (errors.length) throw new Error('page errors: ' + errors.slice(0, 3).join(' | '));

  /* ---------- Assemble ---------- */
  function seconds(file) {
    let out = '';
    try { execFileSync(ffmpeg, ['-hide_banner', '-i', file], { stdio: 'pipe' }); } catch (e) { out = e.stderr.toString(); }
    const m = out.match(/Duration: (\d+):(\d+):([\d.]+)/);
    return +m[1] * 3600 + +m[2] * 60 + +m[3];
  }
  const FADE = 0.4, LEAD = 0.45, TAIL = 0.85;
  const scenes = []; let at = 0;
  for (const id of ids) {
    const audio = repo + 'docs/demo/audio/' + id + '.mp3';
    const length = Math.round((LEAD + seconds(audio) + TAIL + (id === '99-end' ? 2 : 0)) * 30) / 30;
    scenes.push({ id, audio, start: at, length }); at += length;
  }
  const inputs = [], filters = [];
  scenes.forEach((s, i) => inputs.push('-loop', '1', '-framerate', '30', '-t', (s.length + (i < scenes.length - 1 ? FADE : 0)).toFixed(3), '-i', path.join(shots, s.id + '.png')));
  scenes.forEach((s, i) => filters.push(`[${i}:v]scale=1920:1080,format=yuv420p,settb=AVTB,setsar=1[v${i}]`));
  let last = 'v0';
  for (let i = 1; i < scenes.length; i++) { filters.push(`[${last}][v${i}]xfade=transition=fade:duration=${FADE}:offset=${scenes[i].start.toFixed(3)}[x${i}]`); last = 'x' + i; }
  const silent = path.join(__dirname, 'happy-path.mp4'), voiced = path.join(__dirname, 'happy-path-voice.mp4');
  execFileSync(ffmpeg, ['-loglevel', 'error', '-y', ...inputs, '-filter_complex', filters.join(';'), '-map', `[${last}]`, '-r', '30', '-c:v', 'libx264', '-profile:v', 'high', '-pix_fmt', 'yuv420p', '-crf', '20', '-movflags', '+faststart', '-t', at.toFixed(3), silent], { stdio: 'inherit' });
  const audioInputs = [], mix = [];
  scenes.forEach((s, i) => { audioInputs.push('-i', s.audio); const ms = Math.round((s.start + LEAD) * 1000); mix.push(`[${i + 1}:a]aresample=48000,aformat=channel_layouts=stereo,adelay=${ms}|${ms}[a${i}]`); });
  mix.push(scenes.map((s, i) => `[a${i}]`).join('') + `amix=inputs=${scenes.length}:normalize=0,apad[out]`);
  execFileSync(ffmpeg, ['-loglevel', 'error', '-y', '-i', silent, ...audioInputs, '-filter_complex', mix.join(';'), '-map', '0:v', '-map', '[out]', '-c:v', 'copy', '-c:a', 'aac', '-b:a', '128k', '-t', at.toFixed(3), '-movflags', '+faststart', voiced], { stdio: 'inherit' });
  fs.writeFileSync(path.join(__dirname, 'scenes.json'), JSON.stringify(scenes.map(s => ({ id: s.id, start: s.start, length: s.length })), null, 1));
  for (const f of [silent, voiced]) console.log(path.basename(f), seconds(f).toFixed(2) + ' s', (fs.statSync(f).size / 1e6).toFixed(1) + ' MB');
})().catch(e => { console.error(e.message); process.exit(1); });
