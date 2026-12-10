// Builds the publishable copy of the security page: no document tags, plus only the clips it uses.
const fs = require('fs'), path = require('path');
const demo = path.resolve(__dirname, '..').replace(/\\/g, '/') + '/', out = path.join(__dirname, 'artifact-security');
fs.rmSync(out, { recursive: true, force: true }); fs.mkdirSync(path.join(out, 'audio'), { recursive: true });
let html = fs.readFileSync(demo + 'security-preview.html', 'utf8')
  .replace(/<!doctype html>\r?\n?/i, '').replace(/<\/?(html|head|body)(\s[^>]*)?>\r?\n?/gi, '')
  .replace(/<meta charset[^>]*>/i, '').replace(/<meta name="viewport"[^>]*>/i, '')
  .replace(/<title>[^<]*<\/title>/, '<title>Decasoft Platform Security</title>')
  .replace('</style>', 'html, body { width:100%; height:100%; }\n#bar { padding-bottom: calc(12px + env(safe-area-inset-bottom, 0px)); }\n</style>');
fs.writeFileSync(path.join(out, 'index.html'), html);
const clips = JSON.parse(fs.readFileSync(demo + 'narration-security.json', 'utf8')).map(x => 'audio/' + x.id + '.mp3');
clips.forEach(c => fs.copyFileSync(demo + c, path.join(out, c)));
console.log(JSON.stringify(clips.map(c => ({ path: c }))));
console.log('title at', html.indexOf('<title>'), '| repo refs:', (html.match(/docs\/|\.md\b|Users/g) || []).length);
