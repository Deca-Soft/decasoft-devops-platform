// Builds a publishable copy of the prototype: the main page without document tags, everything else as is.
const fs = require('fs'), path = require('path');
const src = path.resolve(__dirname, '../../../prototype');
const out = path.join(__dirname, 'artifact');
const tourPath = path.join(src, 'tour/tour.js');
let tour = fs.readFileSync(tourPath, 'utf8');
const from = "  var here = location.pathname.split('/').pop() || 'index.html';";
if (tour.includes(from)) fs.writeFileSync(tourPath, tour.replace(from, "  var here = location.pathname.split('/').pop();\n  if (!/\.html$/.test(here)) here = 'index.html'; // hosted copies may serve the home page without a file name"));
fs.rmSync(out, { recursive: true, force: true });
fs.cpSync(src, out, { recursive: true, filter: p => !/README\.md$/.test(p) });
let home = fs.readFileSync(path.join(out, 'index.html'), 'utf8')
  .replace(/<!doctype html>\r?\n?/i, '').replace(/<\/?(html|head|body)[^>]*>\r?\n?/gi, '')
  .replace(/<meta charset[^>]*>\r?\n?/i, '').replace(/<meta name="viewport"[^>]*>\r?\n?/i, '')
  .replace(/<title>[^<]*<\/title>/, '<title>DevOps Platform Prototype</title>');
fs.writeFileSync(path.join(out, 'index.html'), home);
const files = [];
(function walk(d) { for (const f of fs.readdirSync(d, { withFileTypes: true })) { const p = path.join(d, f.name); if (f.isDirectory()) walk(p); else files.push(path.relative(out, p).split(path.sep).join('/')); } })(out);
console.log(JSON.stringify(files.filter(f => f !== 'index.html')));
console.log(home.slice(0, 400));
