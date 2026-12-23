// Build a portable, network-free preview from an extracted PUBLIC Parity installer.
// Run from the repository root. See tools/launch/README.md.
import fs from 'node:fs';
import path from 'node:path';
import { execFileSync } from 'node:child_process';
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
const grids = {};
// The different turns don't start at the same angle. For paused playback
// and the model menu, take each pair's open three-quarter pose directly
// from its own turn. Keep the original closed still for the opening clip.
const poseSeconds = {
  pro3:4.3, pro2:3.3, pro1:4.3, airpods5:4.2, 'airpods4-anc':4.08,
  airpods4:4.08, airpods3:4.22, airpods2:4.33, airpods1:4.33
};
const models = ['pro3','pro2','pro1','airpods5','airpods4-anc','airpods4',
  'airpods3','airpods2','airpods1','max1','max2','max-space-gray','max-sky-blue',
  'max-green','max-pink','max-midnight','max-blue','max-purple','max-orange'];
for (const id of models) {
  const sequence = JSON.parse(read(fallbackArg,'local-'+id+'-frames.json'));
  const [w,h] = id.startsWith('max') ? [260,272] : [320,248];
  if(sequence.width!==w||sequence.height!==h||sequence.loop!==180||
    !Number.isInteger(sequence.intro)||sequence.intro<1||sequence.intro>180)throw Error('Bad frame count for '+id);
  grids[id]=sequence;
  if (!id.startsWith('max')) {
    if (!Number.isInteger(sequence.success)||sequence.success<1||sequence.success>60)throw Error('Missing lift for '+id);
    const lift='local-'+id+'-success-grid.webp';
    gallery[lift]=path.join(fallbackArg,lift);
    if (!poseSeconds[id]) throw Error('Missing still pose for '+id);
    const name = 'local-'+id+'-open.webp';
    const file = path.join(out,'web','art',name);
    fs.mkdirSync(path.dirname(file),{recursive:true});
    execFileSync('ffmpeg',['-v','error','-nostdin','-y','-c:v','libvpx-vp9',
      '-i',path.join(web,'local-'+id+'-loop.webm'),'-ss',String(poseSeconds[id]),
      '-frames:v','1','-an','-map_metadata','-1','-c:v','libwebp','-quality','92',file]);
    if (!fs.statSync(file).size) throw Error('Missing open frame for '+id);
    gallery[name]=file;
  }
  for (const type of ['poster.webp','intro.webm','loop.webm','intro.mp4','loop.mp4','intro-grid.webp','loop-grid.webp']) {
    const name = 'local-'+id+'-'+type;
    const file = path.join(type.endsWith('.mp4')||type.endsWith('-grid.webp') ? fallbackArg : web,name);
    if (!fs.statSync(file).size) throw Error('Empty gallery file '+name);
    gallery[name]=file;
  }
}
// Only the desktop connection stage needs an alternative on browsers
// without VP9 frame callbacks. Fail packaging if the pinned factories move.
const factories=/document\.createElement\("video"\)(?=;(?:return )?[\w$]+\.className="wp-connect-(?:motion|wait)")/g;
const code=bundle.outputFiles[0].text;
if (code.match(factories)?.length!==2) throw Error('Check connection clip factories in this UI build');
// A cached index from the older inline preview has no clip adapter.
const main = code.replace(factories,'(globalThis.createPreviewClip?.() ?? document.createElement("video"))').replace(/(["'])\.\/([a-z0-9_.-]+\.(webp|webm))\1/gi, (_,quote,name,ext)=>{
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
// This embedded demo has a fixed viewport. Keep the tall Max artwork
// in proportion to the player without reducing the whole app's font size.
const css = read(web,'app.css')+`
@media(min-width:441px){
  html:not([data-presentation='tray']) .wp-device-home .wp-hero--controls .wp-hero__visual--headphones:not(.wp-hero__visual--film){
    --headphone-stage:195px;
  }
}
@media(max-width:440px){
  html:not([data-presentation='tray']) .wp-device-home .wp-hero--controls .wp-hero__visual--headphones:not(.wp-hero__visual--film) .wp-battery__art{
    scale:1.14;transform-origin:center bottom;
  }
}`;
const en = JSON.parse(read(root,'src/WPods/locales/en-US.json').replace(/^\uFEFF/,''));
const paths = Object.fromEntries(Object.keys(art).map(name=>[name,'./art/'+name]));
// Sandboxed srcdoc uses an opaque origin. Firefox and WebKit can reject
// even the same-site bundle when 'self' is evaluated in that origin.
// Use a separate immutable document and scope its permissions to its
// own files before any resource loads. Never give it allow-same-origin.
const policy = "default-src 'none'; style-src 'unsafe-inline'; frame-src 'none'; connect-src 'none'; base-uri 'none'; form-action 'none';";
const revision = code => createHash('sha256').update(code).digest('hex').slice(0,16);
const onlineHead = `<script>{
  const base = new URL('./',location.href).href;
  const policy = document.createElement('meta');
  policy.httpEquiv = 'Content-Security-Policy';
  policy.content = "${policy} script-src 'unsafe-inline' "+base+"ui.js; img-src data: blob: "+base+"art/; media-src data: blob: "+base+"art/";
  document.head.append(policy);
  // Preload the UI in parallel with the rest of the document. WebKit can
  // cache a failed script across frames. Use a new key only on recovery,
  // for the same pinned local resource as the original request.
  const repeat = new URLSearchParams(location.search).get('retry');
  const ui = document.createElement('link');
  ui.rel='preload';ui.as='script';ui.id='desktop-bundle';
  ui.href='./ui.js?v=${revision(main)}'+(/^[0-9]{1,9}$/.test(repeat)?'&retry='+repeat:'');
  document.head.append(ui);
  // A network error page fires iframe.load too. Tell the owner that our
  // real document started before waiting for the rest of the desktop.
  if (parent !== window) {
    parent.postMessage({parityTour:true,boot:true},'*');
    window.addEventListener('error',event=>{
      if(event.target?.localName==='script')parent.postMessage({parityTour:true,scriptFailed:true},'*');
    },true);
  }
  const pair = new URLSearchParams(location.hash.slice(1));
  window.__pair={model:pair.get('model'),finish:pair.get('finish'),listening:pair.get('listening'),frames:pair.get('frames')==='true'};
  window.__art=${JSON.stringify(paths)};
}</script>`;
const offlineHead = `<meta http-equiv="Content-Security-Policy" content="${policy} script-src 'unsafe-inline'; img-src data: blob:; media-src data: blob:">`;
const loadDesktop = `<script>{
  const script=document.createElement('script');
  script.src=document.getElementById('desktop-bundle').href;
  document.body.append(script);
}</script>`;
const child = hosted => '<!doctype html><html lang="en-US" data-theme="dark"><head><meta charset="utf-8"><meta name="referrer" content="no-referrer">'+
  (hosted?onlineHead:offlineHead)+
  '<title>Interactive Parity preview</title><style>'+css+'</style></head><body><script>'+
  scriptText('const ART=window.__art; const previewLocales='+JSON.stringify({'en-US':en})+';\n'+
  'window.__grids='+JSON.stringify(grids)+';\n'+htmlPart('preview-motion.js')+'\n'+htmlPart('frame.js')+'\n'+customized)+'</script>'+
  (hosted?loadDesktop:'<script>'+scriptText(main)+'</script>')+'</body></html>';
const preview=child(true);
const site = (hosted) => htmlPart('index.html').replaceAll('%%LOGO%%',asData(path.join(root,'docs/media/parity-mark.png'),'image/png'))
  .replace('%%SOURCE%%', (hosted?'./':'./web/')+'source/Parity-0.33.1-demo-source.zip')
  .replace('%%NOTICES%%',(hosted?'./':'./web/')+'THIRD-PARTY-NOTICES.txt')
  .replace('%%LICENSE%%',(hosted?'./':'./web/')+'LICENSE')
  .replace('%%CSS%%',()=>htmlPart('site.css'))
  .replace('%%PAGE%%',()=>scriptText(htmlPart('gallery.js')+'\n'+htmlPart('site.js')))
  .replace('%%DATA%%',()=>JSON.stringify({
    poseSeconds,grids,
    page:hosted ? './preview.html' : child(false),
    revision:hosted ? revision(preview) : undefined,
    art:hosted ? paths : art,
    // The standalone preview keeps the gallery in its sibling web folder.
    // The app stays embedded and can be tried without any network connection.
    media:Object.fromEntries(Object.keys(gallery).map(name=>[name,(hosted?'./art/':'./web/art/')+name])),
  }).replaceAll('<','\\u003c'));
fs.mkdirSync(path.join(out,'web','art'),{recursive:true});
fs.writeFileSync(path.join(out,'index.html'),site(false));
fs.writeFileSync(path.join(out,'web','index.html'),site(true));
fs.writeFileSync(path.join(out,'web','preview.html'),preview);
fs.writeFileSync(path.join(out,'web','ui.js'),main);
for(const name of Object.keys(art)) fs.copyFileSync(path.join(web,name),path.join(out,'web','art',name));
for(const [name,file] of Object.entries(gallery)) {
  const target=path.join(out,'web','art',name);
  if(file!==target)fs.copyFileSync(file,target);
}
// A file: srcdoc has an opaque origin. It cannot play relative files or use
// the parent’s Blob URLs. Only the offline preview needs these local packs.
fs.mkdirSync(path.join(out,'motion'),{recursive:true});
for(const id of models) {
  const clips={},sheets={};
  for(const stage of ['intro','loop','success']){
    const key='local-'+id+'-'+stage+'.webm';
    if(art[key])clips[key]=fs.readFileSync(path.join(web,key)).toString('base64');
    const sheet='local-'+id+'-'+stage+'-grid.webp';
    if (gallery[sheet])sheets[sheet]=asData(gallery[sheet]);
  }
  fs.writeFileSync(path.join(out,'motion',id+'.js'),'document.currentScript.clips='+JSON.stringify(clips)+';');
  fs.writeFileSync(path.join(out,'motion',id+'-frames.js'),'document.currentScript.clips='+JSON.stringify(sheets)+';');
}
console.log('Model gallery:',models.length,'devices and finishes, two video formats');
console.log('Packaging',Object.keys(art).length,'art references. Standalone / hosted HTML sizes',fs.statSync(path.join(out,'index.html')).size,fs.statSync(path.join(out,'web','index.html')).size);
console.log('UI',hash(path.join(web,'main.js')),'\nCSS',hash(path.join(web,'app.css')),'\nPage',hash(path.join(out,'index.html')));
