// Scans captured outputs for the dummy canary values. Prints only which canary and encoding matched, never the value.
// Usage: node scan.js <canaries.env> <file-or-dir> [...]
const fs = require('fs'), path = require('path');
const canaries = Object.fromEntries(fs.readFileSync(process.argv[2], 'utf8').split(/\r?\n/).filter(Boolean).map(l => l.split('=')).map(([k, ...v]) => [k, v.join('=')]));
const variants = value => ({
  literal: value,
  base64: Buffer.from(value).toString('base64').replace(/=+$/, ''),
  urlenc: encodeURIComponent(value),
  json: JSON.stringify(value).slice(1, -1),
  sub12: value.slice(6, 18)
});
const targets = [];
for (const arg of process.argv.slice(3)) {
  const st = fs.statSync(arg);
  if (st.isDirectory()) (function walk(d) { for (const f of fs.readdirSync(d, { withFileTypes: true })) { const p = path.join(d, f.name); f.isDirectory() ? walk(p) : targets.push(p); } })(arg);
  else targets.push(arg);
}
let hits = 0;
for (const file of targets) {
  const text = fs.readFileSync(file).toString('latin1');
  const found = [];
  for (const [name, value] of Object.entries(canaries)) for (const [enc, v] of Object.entries(variants(value))) if (v && text.includes(v)) found.push(name + '(' + enc + ')');
  if (found.length) { hits++; console.log('HIT  ' + path.basename(file) + ': ' + [...new Set(found)].join(', ')); }
}
console.log('scanned ' + targets.length + ' files, ' + hits + ' with canaries');
