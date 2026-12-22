// Build a portable, network-free preview from an extracted PUBLIC Parity installer.
// Run from the repository root. See tools/launch/README.md.
import fs from 'node:fs';
import path from 'node:path';
import { createHash } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import { build } from '../../ui/node_modules/esbuild/lib/main.js';
const root = fileURLToPath(new URL('../../', import.meta.url));
const base = path.join(root, 'tools', 'launch');
const [webArg, outputArg] = process.argv.slice(2);
if (!webArg || !outputArg) throw new Error('Usage: node tools/launch/build.mjs <extracted/web> <out>');
const web = path.resolve(webArg), out = path.resolve(outputArg);
const read = (...names) => fs.readFileSync(path.join(...names),'utf8');
const scriptText = s => s.replace(/<\/script/gi, '<\\/script');
const asData = (filename, mime = 'image/webp') => 'data:' + mime + ';base64,' + fs.readFileSync(filename).toString('base64');
const hash = file => createHash('sha256').update(fs.readFileSync(file)).digest('hex');
if (read(web, 'index.html').includes('Owner Preview') || fs.existsSync(path.join(web,'owner.js'))) {
  throw new Error('Use a public build, never a personal installation.');
}
const bundle = await build({
  entryPoints: [path.join(web, 'main.js')], bundle: true, format:'iife', platform:'browser',
  target:'es2022', write:false, minify:true, legalComments:'inline',
  plugins:[{ name:'demo-locales', setup(b) {
    // Optional word-break dictionaries for languages outside this English-only demo.
    b.onResolve({ filter:/\/[a-z]{2}(?:-[a-z0-9]+)?-[A-Z0-9]{8}\.js$/ }, a =>
      a.kind === 'dynamic-import' && !/\/en-us-/.test(a.path) ? {path:a.path,namespace:'no-dict'} : null);
    b.onLoad({filter:/.*/,namespace:'no-dict'},()=>({contents:'export default null'}));
  }}],
});
const art = {};
const main = bundle.outputFiles[0].text.replace(/(["'])\.\/([a-z0-9_.-]+\.(webp|webm))\1/gi, (_,quote,name,ext)=>{
  if (ext==='webm' && !/^local-pro3-(?:intro|loop|success)\.webm$/.test(name)) return '""';
  art[name] ??= asData(path.join(web,name), ext==='webm'?'video/webm':'image/webp');
  return 'ART['+JSON.stringify(name)+']';
});
for (const name of ['pro3-left.webp','pro3-right.webp','pro3-case.webp','local-pro3-loop.webm']) {
  if(!art[name]) throw new Error('Missing embedded artwork reference '+name);
}
const htmlPart = file => read(base,file);
const host = read(root,'ui/preview/host.js').replaceAll('\r\n','\n');
function substitute(input,from,to) {
  if (!input.includes(from)) throw new Error('The app preview format changed, review '+from);
  return input.replace(from,()=>to);
}
const customized = [
  ["version: '0.33.0', serviceVersion: '0.33.0.0'","version: '0.33.1', serviceVersion: '0.33.1.0'"],
  ["['Low Tide', 'Field Notes']","['Cry for Me', 'Magdalena Bay']"],
  ["[204000, 256000]","[307000, 256000]"], ['position = 38000','position = 81000'],
  ["app: 'Music'", "app: trackIndex===0?'Spotify':'Music'"],
  ['artwork: null, playing', 'artwork: trackIndex===0?cover:null, playing'],
  ['let airPodsCalls = false;', 'let airPodsCalls = true;'],
  // The shipping service supplies both earbud timelines. Reuse the preview
  // timeline for each side so the paired chart and estimates see both samples.
  ["const points = [];\n    if (enabled && !cleared)", "const series = part => {\n    const points = [];\n    if (enabled && !cleared)"],
  ['14-(i-12)));', "14-(i-12)) + (part==='right'?Math.round((28-i)/4):0));"],
  ["send({type:'batteryHistory',id,part,enabled,points,target:", `return points;
    };
    const peer=part==='left'?'right':part==='right'?'left':null;
    send({type:'batteryHistory',id,part,enabled,points:series(part),otherBudPoints:peer?series(peer):undefined,target:`],
  ["mode: 'stereo', status, speakerAngle", "mode: tourMode, routed: tourMode !== 'stereo', status: tourMode==='stereo'?status:'playing', speakerAngle"],
  ["const onCommand = (command) => {", htmlPart('interactions.js') + "\nconst onCommand = (command) => {\nif(tourCommand(command)) return;"],
  ['postMessage: (command) => queueMicrotask(() => onCommand(command)),',
   'postMessage: (command) => queueMicrotask(() => { if (window.previewHandles(command)) return; onCommand(command); }),'],
].reduce((s, [from,to]) => substitute(s,from,to),host);
const css = read(web,'app.css');
const en = JSON.parse(read(root,'src/WPods/locales/en-US.json').replace(/^\uFEFF/,''));
const child = '<!doctype html><html lang="en-US" data-theme="dark"><head><meta charset="utf-8">'+
  '<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; script-src \'self\' \'unsafe-inline\'; style-src \'unsafe-inline\'; img-src \'self\' data: blob:; media-src \'self\' data: blob:; frame-src \'none\'; connect-src \'none\'; base-uri \'none\'; form-action \'none\'">'+
  '<title>Interactive Parity preview</title><style>'+css+'</style></head><body><script>'+
  scriptText('const ART=window.__art; const cover=window.__cover; const previewLocales='+JSON.stringify({'en-US':en})+';\n'+
  htmlPart('frame.js')+'\n'+customized)+'<\/script>';
const site = (hosted) => htmlPart('index.html').replaceAll('%%LOGO%%',asData(path.join(root,'docs/media/parity-mark.png'),'image/png'))
  .replace('%%SOURCE%%', (hosted?'./':'./web/')+'source/Parity-0.33.1-demo-source.zip')
  .replace('%%NOTICES%%',(hosted?'./':'./web/')+'THIRD-PARTY-NOTICES.txt')
  .replace('%%LICENSE%%',(hosted?'./':'./web/')+'LICENSE')
  .replace('%%CSS%%',()=>htmlPart('site.css'))
  .replace('%%PAGE%%',()=>scriptText(htmlPart('site.js')))
  .replace('%%DATA%%',()=>JSON.stringify({
    page:child+(hosted?'<script src="./ui.js"></script>':'<script>'+scriptText(main)+'</script>')+'</body></html>',
    art:hosted ? Object.fromEntries(Object.keys(art).map(name=>[name,'./art/'+name])) : art,
    sheet:asData(path.join(root,'docs/media/overview.webp')),
  }).replaceAll('<','\\u003c'));
fs.mkdirSync(path.join(out,'web','art'),{recursive:true});
fs.writeFileSync(path.join(out,'index.html'),site(false));
fs.writeFileSync(path.join(out,'web','index.html'),site(true));
fs.writeFileSync(path.join(out,'web','ui.js'),main);
for(const name of Object.keys(art)) fs.copyFileSync(path.join(web,name),path.join(out,'web','art',name));
console.log('Packaging',Object.keys(art).length,'art references. Standalone / hosted HTML sizes',fs.statSync(path.join(out,'index.html')).size,fs.statSync(path.join(out,'web','index.html')).size);
console.log('UI',hash(path.join(web,'main.js')),'\nCSS',hash(path.join(web,'app.css')),'\nPage',hash(path.join(out,'index.html')));
