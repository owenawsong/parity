'use strict';
const $ = s=>document.querySelector(s);
const payload = $('#payload');
const {art,page,sheet} = JSON.parse(payload.textContent);
payload.remove();
const reduced = matchMedia('(prefers-reduced-motion: reduce)');
const frameTemplate=$('#demo-frame').content.firstElementChild, stage=$('#stage'), shell=$('#screen');
let frame=frameTemplate.cloneNode(false);
let mode='home', trayHeight=530, demoReady=false, popupTimer, readyTimer, feedbackTimer;
// Browsers pause drawing an off-screen, sandboxed iframe. A direct link to setup
// or a trip back from a document must not use up the demo's load timeout.
let visibleStage=false,visiting=false;
function watchFirstPaint(){
  clearTimeout(readyTimer);
  if(!visiting||demoReady||!visibleStage||document.hidden)return;
  readyTimer=setTimeout(()=>{
    if(!demoReady&&visibleStage&&!document.hidden)$('#loading').textContent='The demo didn’t load. Try the reset button or open this page in Edge.';
  },9500);
}
new IntersectionObserver(([entry])=>{visibleStage=entry.isIntersecting;watchFirstPaint();}).observe(stage);
document.addEventListener('visibilitychange',watchFirstPaint);
function notice(message){
  $('#toast').textContent=message; $('#toast').classList.add('visible');
  clearTimeout(popupTimer);
  popupTimer=setTimeout(()=>$('#toast').classList.remove('visible'),3300);
}
function size() {
  let w=mode==='tray'?344:520, h=mode==='tray'?trayHeight:650;
  const gutter=stage.clientWidth<500?16:48;
  const scale=Math.min(1,(stage.clientWidth-gutter)/w,(stage.clientHeight-gutter)/h);
  Object.assign(frame.style,{width:w+'px',height:h+'px',transform:'scale('+scale+')'});
  Object.assign(shell.style,{width:(w*scale)+'px',height:(h*scale)+'px'});
}
new ResizeObserver(size).observe(stage);
function markTab(){
  for(const b of document.querySelectorAll('[data-tab]')) b.setAttribute('aria-pressed',String(mode===b.dataset.tab));
}
const post = msg=>frame.contentWindow.postMessage(msg,'*');
function view(name,scroll=false) {
  const wasTray=mode==='tray';mode=name;markTab();size();
  if(demoReady) {
    if(wasTray || mode==='tray') post({pairsidePreview:true,presentation:mode==='tray'?'tray':'full'});
    if(mode!=='tray')post({parityTour:true,go:name});
  }
  if(scroll){
    $('#experience').focus({preventScroll:true});
    $('#experience').scrollIntoView({behavior:reduced.matches?'instant':'smooth',block:'center'});
  }
}
window.addEventListener('message',event=>{
  if(!frame.isConnected || event.source!==frame.contentWindow || !event.data) return;
  const d=event.data;
  if(d.parityTour){
    if(d.pcOnly) notice('This action needs the Windows app. The preview stays on this page.');
    if(d.ready){
      clearTimeout(readyTimer);
      if(!demoReady&&!performance.getEntriesByName('parity-demo-ready','mark').length)performance.mark('parity-demo-ready');
      demoReady=true;
      if(mode!=='home')view(mode);
      else {markTab();size();}
      $('#loading').hidden=true;shell.classList.add('ready');shell.inert=false;
    }
    if(d.active && mode!=='tray'){mode=d.active;markTab();}
  }
  if(!d.pairsidePreview)return;
  if(d.hint==='pose')notice('Move your pointer inside the preview to simulate turning your head. Audio stays off.');
  if(Number.isFinite(d.trayHeight) && d.trayHeight>100) {trayHeight=Math.min(790,Math.ceil(d.trayHeight));size();}
  if(d.action==='compact') view('tray');
  if(d.action==='expand'){
    // The inner app already chose a destination, e.g. a specific battery or Spatial Audio.
    mode='home';markTab();size();post({pairsidePreview:true,presentation:'full'});
  }
  if(d.action==='hide') view('home');
});
for(const b of document.querySelectorAll('[data-tab]')) b.addEventListener('click',()=>view(b.dataset.tab));
for(const b of document.querySelectorAll('[data-tour]')) b.addEventListener('click',()=>view(b.dataset.tour,true));
$('#start-demo').addEventListener('click',e=>{e.preventDefault();view('tray',true);});
$('[data-focus-preview]').addEventListener('click',e=>{e.preventDefault();view('home',true);});
let srcdoc;
const initial=new URLSearchParams(location.search).get('demo') || (innerWidth<=480?'tray':null);
let firstLaunch=true;
function launch(){
  clearTimeout(readyTimer);demoReady=false;shell.classList.remove('ready');mode=innerWidth<=480?'tray':'home';trayHeight=530;markTab();size();
  shell.inert=true;
  $('#loading').hidden=false;$('#loading').textContent='Opening the demo…';
  // A parser-created blank frame can restore its old history entry over srcdoc
  // when returning from Credits in Edge. Mount one complete document per visit.
  frame=frameTemplate.cloneNode(false);
  frame.srcdoc=srcdoc;
  shell.replaceChildren(frame);size();
  if(firstLaunch && ['home','tray','audioMotion','micSetup','pulse','controls'].includes(initial)){
    mode=initial;markTab();size();
    if(location.hash==='#experience') $('#experience').scrollIntoView({behavior:'instant',block:'center'});
  }
  firstLaunch=false;
  visiting=true;watchFirstPaint();
}
$('#reset').addEventListener('click',()=>{
  if(!srcdoc)return;
  clearTimeout(popupTimer);clearTimeout(feedbackTimer);$('#toast').classList.remove('visible');
  launch();
  $('.sample').textContent='Demo reset';
  feedbackTimer=setTimeout(()=>$('.sample').textContent='Sample data · No audio',1800);
});
async function boot(){
  // Use the existing public screenshot as a sprite, rendering the 58px album tile only.
  let tile=null;
  try{
    const sprite = new Image(); sprite.src=sheet; await sprite.decode();
    const c=document.createElement('canvas');c.width=c.height=58;
    c.getContext('2d').drawImage(sprite,85,464,58,58,0,0,58,58);tile=c.toDataURL();
  }catch{}
  // Blob URLs are created in the sandbox, never in the visitor's origin.
  const preload = 'window.__cover='+JSON.stringify(tile)+';window.__art='+JSON.stringify(art)+';'+
    'for(const key in __art) if(key.endsWith(".webm")&&__art[key].startsWith("data:")) {const s=atob(__art[key].split(",")[1]);'+
    'const a=new Uint8Array(s.length);for(let i=0;i<s.length;i++)a[i]=s.charCodeAt(i);'+
    '__art[key]=URL.createObjectURL(new Blob([a],{type:"video/webm"}));}';
  srcdoc=page.replace('<script>','<script>'+preload);
  launch();
}
boot();
const names={
  pro3:'AirPods Pro 3', pro2:'AirPods Pro 2', pro1:'AirPods Pro 1',
  'airpods4-anc':'AirPods 4 with ANC',airpods4:'AirPods 4',airpods3:'AirPods 3',airpods2:'AirPods 2',airpods1:'AirPods 1',
  max1:'AirPods Max 1',max2:'AirPods Max 2',airpods5:'AirPods 5'
};
const select=$('#pair'), video=$('#spin'), still=$('#still'), control=$('#motion');
for (const [id,name] of Object.entries(names)) select.add(new Option(name,id));
let inView=false,paused=reduced.matches,failed=false;
function animate(){
  const canPlay=inView && !document.hidden && select.value==='pro3' && !paused && !failed;
  if(canPlay) {
    if(!video.hasAttribute('src'))video.src=art['local-pro3-loop.webm'];
    video.play().catch(e=>{if(e.name!=='AbortError'){paused=true;animate();}});
  } else video.pause();
  control.hidden=select.value!=='pro3'||failed;
  control.setAttribute('aria-label',paused?'Play animation':'Pause animation');
  control.firstElementChild.textContent=paused?'▶':'Ⅱ';
}
function pick(){
  const model=select.value, pro=model==='pro3', max=model.startsWith('max');
  video.hidden=!pro||failed;still.hidden=!video.hidden;
  if(!still.hidden){
    still.src=art[pro?'local-pro3-poster.webp':'local-'+model+(max?'-headphone.webp':'-poster.webp')]||art['local-'+model+'-left.webp'];
    still.alt=names[model];
  }
  const plain=/^airpods[1-4]$/.test(model), basic=['pro1','max1'].includes(model);
  $('#modes').textContent=plain?'Playback with no listening mode switch.':basic?'Off, Transparency and Noise Cancellation.':
    'Transparency, Adaptive and Noise Cancellation. '+(['pro2','pro3'].includes(model)?'Enable Off in Advanced settings.':'Off is available too.');
  $('#proof').textContent=pro?'Our main hardware test pair. Features vary by firmware and audio route.':'Checked in a simulated layout. Hardware support on this model is still being verified.';
  animate();
}
video.poster=art['local-pro3-poster.webp'];
video.addEventListener('error',()=>{failed=true;pick();});
new IntersectionObserver(entries=>{inView=entries[0].isIntersecting;animate();}).observe(video);
select.addEventListener('change',pick);control.addEventListener('click',()=>{paused=!paused;animate();});
document.addEventListener('visibilitychange',animate);
reduced.addEventListener('change',()=>{paused=reduced.matches;animate();});pick();
// Mirrors the *caution* outcomes of installer/AdapterCheck.cs. No USB or Bluetooth API access.
const radio=$('#usb'),verdict=$('#verdict');
function inspectRadio(){
  const raw=radio.value.trim().toUpperCase();
  const result=/^USB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})(?:&REV_([0-9A-F]{4}))?(?:&MI_[0-9A-F]{2})?$/.exec(raw)
    || /^([0-9A-F]{4}):([0-9A-F]{4})(?:\s+(?:REV\s+)?([0-9A-F]{4}))?$/.exec(raw);
  verdict.dataset.warning='false';
  if(!result){
    verdict.textContent='Enter one USB hardware ID or a code like 2357:0604 rev 0200. For other radio types, start with Desktop app only.';
    return;
  }
  const key=result[1]+':'+result[2],rev=result[3];
  const watch={'0BDA:0852':'*','13D3:3563':'*','2357:0604':'0200','0489:E0CD':'0100'}[key];
  if(watch && (watch==='*'||rev===watch)){
    verdict.dataset.warning='true';
    verdict.textContent='Choose Desktop app only. There are reports of Bluetooth problems with this radio in related apps.';
  } else if(watch && !rev) {
    verdict.dataset.warning='true';
    verdict.textContent='Check the revision. '+key+' rev '+watch+' has reports of Bluetooth problems. Stay with Desktop app only if the revision is missing.';
  } else {
    verdict.textContent='No specific warning for this ID. Compatibility is unconfirmed. Let Setup check the active radio before enabling full controls.';
  }
}
$('#match').addEventListener('click',inspectRadio);
radio.addEventListener('keydown',e=>{if(e.key==='Enter')inspectRadio();});
radio.addEventListener('input',()=>{verdict.textContent='';});
window.addEventListener('pagehide',()=>{radio.value='';verdict.textContent='';});
const tag='v0.33.1', file='Parity-0.33.1-Setup-x64.exe';
const digest='97cb3c327a85ff5b4ebd8429921b4042ec2721255d15c477c4f8d2f4110dc9c5';
const checksumDigest='1f642ead8533947abb1985b4f164fc4057bacd87a0fefe26c8d089d56abb3a25';
const sourceDigest='ebdd470435d5fb79d3e36d5985a3475a0974bb0d27df429b90c6b173379c42a2';
const endpoint='https://api.github.com/repos/owenawsong/parity/releases/tags/'+tag;
const check=$('#check'), statusBox=$('#status');
check.addEventListener('click',async()=>{
  $('#releases').href='https://github.com/owenawsong/parity/releases';
  $('#releases').textContent='Browse all releases ↗';
  const abort=new AbortController(), timer=setTimeout(()=>abort.abort(),8000);
  statusBox.textContent='Checking the public release and its files…';check.disabled=true;
  try{
    const res=await fetch(endpoint,{signal:abort.signal,cache:'no-store',redirect:'error',credentials:'omit',referrerPolicy:'no-referrer'});
    if(res.status===404) {statusBox.textContent='0.33.1 isn’t public yet. Try the demo or watch Releases on GitHub for the beta.';return;}
    if(!res.ok)throw Error();
    const r=await res.json(), assets=Array.isArray(r.assets)?r.assets:[];
    const matches=(name,hash,size)=>{
      const found=assets.filter(a=>a.name===name);
      return found.length===1 && found[0].state==='uploaded' && found[0].size===size && found[0].digest==='sha256:'+hash;
    };
    if(r.tag_name!==tag||r.draft!==false||r.prerelease!==true||!Number.isFinite(Date.parse(r.published_at))||
      !matches(file,digest,173947392)||!matches(file+'.sha256',checksumDigest,95)||
      !matches('Parity-0.33.1-source.zip',sourceDigest,8872855)){
      statusBox.textContent='We couldn’t verify this build against its release files. Check the notes on GitHub before installing.';return;
    }
    const link=$('#releases');
    link.href='https://github.com/owenawsong/parity/releases/tag/'+tag;
    link.textContent='Open the 0.33.1 release ↗';
    statusBox.textContent='The 0.33.1 installer matches this preview. Read the notes first. Setup is unsigned.';
  }catch{statusBox.textContent='GitHub couldn’t be reached. Look for v0.33.1 in Releases. Earlier versions work differently.';}
  finally{clearTimeout(timer);check.disabled=false;}
});
