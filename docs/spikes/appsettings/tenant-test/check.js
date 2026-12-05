// Checks a captured settings list against expectations. Prints names and PASS/FAIL only, never values.
// Usage: node check.js <list-output.txt> <canaries.env> '<expectations json>'
// expectations: { equals: {NAME: "plain expected value"}, canary: {NAME: "CANARY_KEY"}, absent: [NAME], present: [NAME] }
const fs = require('fs');
const raw = fs.readFileSync(process.argv[2], 'utf8');
const canaries = Object.fromEntries(fs.readFileSync(process.argv[3], 'utf8').split(/\r?\n/).filter(Boolean).map(l => l.split('=')).map(([k, ...v]) => [k, v.join('=')]));
const exp = JSON.parse(process.argv[4] || '{}');
let props;
try { props = JSON.parse(raw).properties || {}; } catch (e) { console.log('  could not read the settings output'); process.exit(0); }
const names = Object.keys(props).sort();
console.log('  names: ' + names.join(' '));
const report = (ok, text) => console.log('  ' + (ok ? 'PASS' : 'FAIL') + '  ' + text);
for (const [k, v] of Object.entries(exp.equals || {})) report(props[k] === v, k + ' has the expected ordinary value');
for (const [k, c] of Object.entries(exp.canary || {})) report(props[k] === canaries[c], k + ' still holds its secret (compared in script)');
for (const k of exp.absent || []) report(!(k in props), k + ' is absent');
for (const k of exp.present || []) report(k in props, k + ' is present');
if (exp.sameNamesAs) { const before = Object.keys(JSON.parse(fs.readFileSync(exp.sameNamesAs, 'utf8')).properties || {}).sort(); report(before.join() === names.join(), 'same names as before (' + before.length + ')'); }
