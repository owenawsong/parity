'use strict';
const $ = s=>document.querySelector(s);
const payload = $('#payload');
const {art,page,media} = JSON.parse(payload.textContent);
payload.remove();
const reduced = matchMedia('(prefers-reduced-motion: reduce)');
const frameTemplate=$('#demo-frame').content.firstElementChild, stage=$('#stage'), shell=$('#screen');
let frame=frameTemplate.cloneNode(false);
const query=new URLSearchParams(location.search);
let trial=selectedPair(query.get('model'),query.get('finish'));
for(const img of document.querySelectorAll('img[data-art]'))img.src=art[img.dataset.art];
let mode='home', trayHeight=530, demoReady=false, popupTimer, readyTimer, pendingBattery=false;
const sections = new Set(['home','tray','audioMotion','micSetup','pulse','controls','windows']);
const share=$('#share'),manual=$('#manual-share');
// A shared tour opens the section only. Never include local state, adapter text,
// the current page's host, tracking parameters or a visitor's file path.
function shareURL(){
  const destination = sections.has(mode) ? mode : 'home';
  const link=new URL('https://owenawsong.github.io/parity/');
  link.searchParams.set('demo',destination);
  if(trial.model!=='pro3')link.searchParams.set('model',trial.model);
  if(trial.finish)link.searchParams.set('finish',trial.finish);
  link.hash='experience';return link.href;
}
function closeShare(focus=false){
  manual.hidden=true;$('#demo-url').value='';
  if(focus) share.focus({preventScroll:true});
}
share.hidden=location.protocol==='file:';
share.addEventListener('click',async()=>{
  const url=shareURL();
  closeShare();
  try{
    await navigator.clipboard.writeText(url);
    notice('Link copied. It opens this section with fresh sample data.');
  }catch{
    if(url!==shareURL())return;
    manual.hidden=false;
    const input=$('#demo-url');input.value=url;input.focus();input.select();
  }
});
$('#share-close').addEventListener('click',()=>closeShare(true));
manual.addEventListener('keydown',e=>{if(e.key==='Escape')closeShare(true);});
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
  const tray=mode==='tray', layout=tray?'tray':'full';
  if(stage.parentElement.dataset.layout!==layout)stage.parentElement.dataset.layout=layout;
  const gutter=stage.clientWidth<500?24:40;
  const available=stage.clientWidth-gutter, height=stage.clientHeight-gutter;
  // Give the actual app less space before scaling its text and controls.
  const w=tray?344:Math.min(520,Math.max(376,available));
  const h=tray?trayHeight:Math.min(650,Math.max(624,height));
  const scale=Math.min(1,available/w,height/h);
  const zoom=CSS.supports('zoom','1');
  Object.assign(frame.style,{width:w+'px',height:h+'px',zoom:zoom?scale:'',
    transform:zoom||scale===1?'none':'scale('+scale+')'});
  Object.assign(shell.style,{width:Math.ceil(w*scale)+'px',height:Math.ceil(h*scale)+'px'});
}
new ResizeObserver(size).observe(stage);
function markTab(){
  if(!manual.hidden && $('#demo-url').value!==shareURL())closeShare();
  for(const b of document.querySelectorAll('[data-tab]')) b.setAttribute('aria-pressed',String(mode===b.dataset.tab));
}
const post = msg=>frame.contentWindow.postMessage(msg,'*');
function view(name,scroll=false,battery=false) {
  pendingBattery=battery;
  if(name==='pulse'&&trial.model!=='pro3')name='home';
  const wasTray=mode==='tray';mode=name;markTab();size();
  if(demoReady) {
    if(wasTray || mode==='tray') post({pairsidePreview:true,presentation:mode==='tray'?'tray':'full'});
    if(mode!=='tray')post({parityTour:true,go:name,battery});
    pendingBattery=false;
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
      if(mode!=='home'||pendingBattery)view(mode,false,pendingBattery);
      else {markTab();size();}
      $('#loading').hidden=true;shell.classList.add('ready');shell.inert=false;
    }
    if(sections.has(d.active) && mode!=='tray'){mode=d.active;markTab();}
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
for(const b of document.querySelectorAll('[data-tour]')) b.addEventListener('click',()=>{
  // Sample readings and onboard EQ in these two examples refer to Pro 3.
  const battery=b.dataset.battery==='right';
  if(trial.model!=='pro3' && b.dataset.tour!=='micSetup')startPair(selectedPair('pro3'),b.dataset.tour,battery);
  else view(b.dataset.tour,true,battery);
});
$('#start-demo').addEventListener('click',e=>{e.preventDefault();view('tray',true);});
$('[data-focus-preview]').addEventListener('click',e=>{e.preventDefault();view('home',true);});
let srcdoc;
const initial=query.get('demo') || (innerWidth<=480?'tray':null);
let firstLaunch=true, loadId=0;
function localMotion(artId){
  // artId is selected from the catalog. No URL or free text is interpolated.
  return new Promise(resolve=>{
    const loader=document.createElement('script');
    loader.src='./motion/'+artId+'.js';
    loader.onload=loader.onerror=()=>{loader.remove();resolve(loader.clips||{});};
    document.head.append(loader);
  });
}
async function launch(requested,battery=false){
  const request=++loadId;
  pendingBattery=battery;
  clearTimeout(readyTimer);demoReady=false;shell.classList.remove('ready');mode=innerWidth<=480?'tray':'home';trayHeight=530;markTab();size();
  shell.inert=true;
  $('#loading').hidden=false;$('#loading').textContent='Opening the demo…';
  // A parser-created blank frame can restore its old history entry over srcdoc
  // when returning from Credits in Edge. Mount one complete document per visit.
  frame=frameTemplate.cloneNode(false);
  shell.replaceChildren();
  let loadMotion='';
  if(location.protocol==='file:'&&art['local-pro3-loop.webm'].startsWith('./web/')){
    const clips=await localMotion(trial.art);
    if(request!==loadId)return;
    loadMotion='window.__motion='+JSON.stringify(clips)+';';
  }
  frame.srcdoc=srcdoc.replace('<script>',()=>'<script>'+loadMotion+'window.__pair='+JSON.stringify({model:trial.model,finish:trial.finish,listening:trial.listening})+';');
  shell.replaceChildren(frame);size();
  if(requested){mode=requested;markTab();size();}
  else if(firstLaunch && sections.has(initial)){
    mode=initial==='pulse'&&trial.model!=='pro3'?'home':initial;markTab();size();
    if(location.hash==='#experience') $('#experience').scrollIntoView({behavior:'instant',block:'center'});
  }
  firstLaunch=false;
  visiting=true;watchFirstPaint();
}
function startPair(pair,section='home',battery=false){
  if(!pair.fromPicker && trial.model===pair.model&&trial.finish===pair.finish){view(section,true,battery);return;}
  trial=pair;
  clearTimeout(popupTimer);closeShare();$('#toast').classList.remove('visible');
  launch(section,battery);$('#experience').focus({preventScroll:true});
  $('#experience').scrollIntoView({behavior:reduced.matches?'instant':'smooth',block:'center'});
}
$('#reset').addEventListener('click',()=>{
  if(!srcdoc)return;
  clearTimeout(popupTimer);closeShare();$('#toast').classList.remove('visible');
  launch();
  notice('Demo reset.');
});
function recordSleeve(){
  // An original printed sleeve for the simulated player. No music service,
  // visitor media, third-party cover image or full desktop capture is needed.
  const c=document.createElement('canvas'); c.width=c.height=144;
  const g=c.getContext('2d'); if(!g)return null;
  g.fillStyle='#a9cffe'; g.fillRect(0,0,144,144);
  g.translate(90,81); g.rotate(-.29);
  const disk=g.createConicGradient(.15,0,0);
  for(const [offset,color] of [[0,'#101838'],[.16,'#314585'],[.26,'#121932'],[.42,'#050812'],[.65,'#29396c'],[.76,'#161e40'],[.9,'#050812'],[1,'#101838']])disk.addColorStop(offset,color);
  function circle(r,color){g.fillStyle=color;g.beginPath();g.arc(0,0,r,0,2*Math.PI);g.fill();}
  circle(73,disk);
  g.strokeStyle='#b5d7ff55';g.lineWidth=.6;
  for(let i=29;i<73;i+=2.6){g.beginPath();g.arc(0,0,i,0,2*Math.PI);g.stroke();}
  circle(25,'#3959ff');circle(5,'#d5eaff');
  g.setTransform(1,0,0,1,0,0);g.fillStyle='#21367a';g.fillRect(9,9,27,4);g.fillRect(9,16,15,2);
  return c.toDataURL();
}
function boot(){
  let tile=null;try {tile=recordSleeve();}catch{}
  // Each video is requested only when the app enters that connection state.
  const preload='window.__cover='+JSON.stringify(tile)+';window.__art='+JSON.stringify(art)+';';
  srcdoc=page.replace('<script>','<script>'+preload);
  launch();
}
boot();
mountFinder(media,trial,startPair);
// Mirrors the *caution* outcomes of installer/AdapterCheck.cs. No USB or Bluetooth API access.
const radio=$('#usb'),verdict=$('#verdict');
$('#adapter-link').addEventListener('click',event=>{
  event.preventDefault();
  const adapter=$('#adapter');
  adapter.open=true;
  adapter.querySelector('summary').focus({preventScroll:true});
  adapter.scrollIntoView({behavior:reduced.matches?'instant':'smooth',block:'center'});
});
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
