// Build a portable, network-free preview from an extracted PUBLIC Parity installer.
// Run from the repository root. See tools/launch/README.md.
import fs from 'node:fs';
import path from 'node:path';
import { createHash } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import { build } from '../../ui/node_modules/esbuild/lib/main.js';
const root = fileURLToPath(new URL('../../', import.meta.url));
const base = path.join(root, 'tools', 'launch');
const [webArg, outputArg, fallbackArg] = process.argv.slice(2);
if (!webArg || !outputArg || !fallbackArg) throw new Error('Usage: node tools/launch/build.mjs <extracted/web> <out> <h264-directory>');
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
// Reuse the exact same motion files in the gallery and sandbox. Keep URLs
// lazy so a demo reset doesn't decode a library of unrelated video.
const gallery = {};
const models = ['pro3','pro2','pro1','airpods5','airpods4-anc','airpods4',
  'airpods3','airpods2','airpods1','max1','max2','max-space-gray','max-sky-blue',
  'max-green','max-pink','max-midnight','max-blue','max-purple','max-orange'];
for (const id of models) {
  for (const type of ['poster.webp','intro.webm','loop.webm','intro.mp4','loop.mp4']) {
    const name = 'local-'+id+'-'+type;
    const file = path.join(type.endsWith('.mp4') ? fallbackArg : web,name);
    if (!fs.statSync(file).size) throw Error('Empty gallery file '+name);
    gallery[name]=file;
  }
}
const main = bundle.outputFiles[0].text.replace(/(["'])\.\/([a-z0-9_.-]+\.(webp|webm))\1/gi, (_,quote,name,ext)=>{
  if (ext==='webm') {
    // The tray popup isn't part of this tour. The Overview and all nine
    // earbud lift-outs are. Max uses its on-device settle transition.
    if (!gallery[name] && !/^local-[a-z0-9-]+-success\.webm$/.test(name)) return '""';
    art[name]='./web/art/'+name;
  } else art[name] ??= asData(path.join(web,name));
  return 'ART['+JSON.stringify(name)+']';
});
for (const name of ['pro3-left.webp','pro3-right.webp','pro3-case.webp',
      ...Object.keys(gallery).filter(x=>x.endsWith('.webm')),
      ...models.filter(m=>!m.startsWith('max')).map(m=>'local-'+m+'-success.webm')]) {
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
  ["device.id === 'pro' ? onboardEq","device.model === 'AirPods Pro 3' ? onboardEq"],
  ["device.id === 'pro' ? (device.optimizedCharging","device.model === 'AirPods Pro 3' ? (device.optimizedCharging"],
  ["device.id === 'pro' ? (device.callMutePresses","device.model === 'AirPods Pro 3' ? (device.callMutePresses"],
  ["if (attached === 'pro' && state) {","if (attached === 'pro' && state && input().art !== 'max') {"],
  ["devices[1].conn = 'notConnected';", "if (devices[1]) devices[1].conn = 'notConnected';"],
  ["connect(next === 'max' ? 'max' : 'pro');","connect(next === 'max' && devices.some(d => d.id === 'max') ? 'max' : 'pro');"],
  ['Headset (A2DP, ${input().name})', "${input().stereoMicSupported === false ? 'Headset' : 'Headset (A2DP)'} (${input().name})"],
  ["outputName: 'Headphones (AirPods Pro)'", "outputName: 'Headphones (' + (input()?.name ?? 'AirPods Pro') + ')'"],
  // The shipping service supplies both earbud timelines. Reuse the preview
  // timeline for each side so the paired chart and estimates see both samples.
  ["const points = [];\n    if (enabled && !cleared)", "const series = part => {\n    const points = [];\n    if (enabled && !cleared)"],
  ['14-(i-12)));', "14-(i-12)) + (part==='right'?Math.round((28-i)/4):0));"],
  ["send({type:'batteryHistory',id,part,enabled,points,target:", `return points;
    };
    const peer=part==='left'?'right':part==='right'?'left':null;
    send({type:'batteryHistory',id,part,enabled,points:series(part),otherBudPoints:peer?series(peer):undefined,target:`],
  ["mode: 'stereo', status, speakerAngle", "mode: tourMode, routed: tourMode !== 'stereo', status: tourMode==='stereo'?status:'playing', speakerAngle"],
  ["const onCommand = (command) => {", htmlPart('interactions.js') + '\n' + htmlPart('models.js') +
    "\nconst onCommand = (command) => {\nif(modelCommandBlocked(command) || tourCommand(command)) return;"],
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
  .replace('%%PAGE%%',()=>scriptText(htmlPart('gallery.js')+'\n'+htmlPart('site.js')))
  .replace('%%DATA%%',()=>JSON.stringify({
    page:child+(hosted?'<script src="./ui.js"></script>':'<script>'+scriptText(main)+'</script>')+'</body></html>',
    art:hosted ? Object.fromEntries(Object.keys(art).map(name=>[name,'./art/'+name])) : art,
    // The standalone preview keeps the gallery in its sibling web folder.
    // The app stays embedded and can be tried without any network connection.
    media:Object.fromEntries(Object.keys(gallery).map(name=>[name,(hosted?'./art/':'./web/art/')+name])),
  }).replaceAll('<','\\u003c'));
fs.mkdirSync(path.join(out,'web','art'),{recursive:true});
fs.writeFileSync(path.join(out,'index.html'),site(false));
fs.writeFileSync(path.join(out,'web','index.html'),site(true));
fs.writeFileSync(path.join(out,'web','ui.js'),main);
for(const name of Object.keys(art)) fs.copyFileSync(path.join(web,name),path.join(out,'web','art',name));
for(const [name,file] of Object.entries(gallery)) fs.copyFileSync(file,path.join(out,'web','art',name));
// A file: srcdoc has an opaque origin. It cannot play relative files or use
// the parent’s Blob URLs. Only the offline preview needs these local packs.
fs.mkdirSync(path.join(out,'motion'),{recursive:true});
for(const id of models) {
  const clips={};
  for(const stage of ['intro','loop','success']){
    const key='local-'+id+'-'+stage+'.webm';
    if(art[key])clips[key]=fs.readFileSync(path.join(web,key)).toString('base64');
  }
  fs.writeFileSync(path.join(out,'motion',id+'.js'),'document.currentScript.clips='+JSON.stringify(clips)+';');
}
console.log('Model gallery:',models.length,'devices and finishes, two video formats');
console.log('Packaging',Object.keys(art).length,'art references. Standalone / hosted HTML sizes',fs.statSync(path.join(out,'index.html')).size,fs.statSync(path.join(out,'web','index.html')).size);
console.log('UI',hash(path.join(web,'main.js')),'\nCSS',hash(path.join(web,'app.css')),'\nPage',hash(path.join(out,'index.html')));
