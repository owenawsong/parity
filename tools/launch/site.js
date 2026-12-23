'use strict';
const $ = s=>document.querySelector(s);
const payload = $('#payload');
const {art,page,media,poseSeconds,grids,revision} = JSON.parse(payload.textContent);
payload.remove();
// Initial deep links should land on their target before a visitor can start
// scrolling. Native smooth scrolling is reserved for intentional navigation.
document.addEventListener('click',event=>{
  if (event.target.closest('a[href^="#"]'))document.documentElement.classList.add('in-page');
});
const reduced = matchMedia('(prefers-reduced-motion: reduce)');
const frameTemplate=$('#demo-frame').content.firstElementChild, stage=$('#stage'), shell=$('#screen');
const loading=$('#loading'), loadStatus=$('#load-status'), retry=$('#retry-demo');
$('#loading-mark').src=$('.wordmark img').src;
let frame=frameTemplate.cloneNode(false);
const query=new URLSearchParams(location.search);
let trial=selectedPair(query.get('model'),query.get('finish'));
for(const img of document.querySelectorAll('img[data-art]'))img.src=art[img.dataset.art];
// Reserve the preview's measured English layout until the preview host can
// report its exact size. This keeps the first click on the same battery.
const trayBaselines={pro3:486,pro2:486,pro1:447,airpods5:499,'airpods4-anc':499,max1:521,max2:573};
const traySize=()=>trayBaselines[trial.model]??378;
let mode='home', trayHeight=traySize(), demoReady=false, popupTimer, readyTimer, pendingBattery=false;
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
// Only a known failed request gets one automatic retry. Slow documents
// and scripts keep loading even when a manual retry becomes available.
// The frame is sandboxed, so use its own boot signal rather than inspecting it.
let visibleStage=false,opening=null;
function loadingMessage(message,canRetry=false){
  loadStatus.textContent=message;
  retry.hidden=!canRetry;
  loading.toggleAttribute('data-busy',!canRetry);
}
function watchFirstPaint(){
  clearTimeout(readyTimer);
  const state=opening;
  if(!state||demoReady||!visibleStage||document.hidden)return;
  const after=(ms,fn)=>{readyTimer=setTimeout(()=>{
    if(opening===state&&!demoReady&&visibleStage&&!document.hidden)fn();
  },ms);};
  if(state.failed){
    if(state.retried)loadingMessage('The preview couldn’t load.',true);
    else after(350,()=>launch(mode,pendingBattery,true));
  }else if(state.loaded&&!state.boot){
    // Let the postMessage queue drain before treating load-without-boot
    // as a failed document. Ignore load events from discarded frames.
    after(750,()=>{state.failed=true;watchFirstPaint();});
  }else{
    after(9500,()=>loadingMessage('Still opening Parity…',true));
  }
}
new IntersectionObserver(entries=>{
  visibleStage=entries.at(-1).isIntersecting;
  watchFirstPaint();
}).observe(stage);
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
  // The narrow app uses a top tab bar. Give it room for the complete final
  // row at phone sizes, and leave extra height for over-ear batteries.
  const headphones=trial.model.startsWith('max');
  const w=tray?344:available>=441?520:Math.min(440,Math.max(376,available));
  const h=tray?trayHeight:w<441?(headphones?692:660):headphones?700:Math.min(650,Math.max(630,height));
  const scale=Math.min(1,available/w,height/h);
  // CSS zoom in WebKit scales both the embedded viewport and its content.
  // Fit the completed UI once so taps and the painted edges agree.
  Object.assign(frame.style,{width:w+'px',height:h+'px',
    transform:scale===1?'none':'scale('+scale+')'});
  const dimensions={width:Math.ceil(w*scale)+'px',height:Math.ceil(h*scale)+'px'};
  Object.assign(shell.style,dimensions);
  Object.assign(loading.style,dimensions);
}
new ResizeObserver(size).observe(stage);
function markTab(){
  if(!manual.hidden && $('#demo-url').value!==shareURL())closeShare();
  for(const b of document.querySelectorAll('[data-tab]')) b.setAttribute('aria-pressed',String(mode===b.dataset.tab));
}
const post = msg=>frame.contentWindow.postMessage(msg,'*');
function revealDemo(direct=false){
  const demo=$('#experience');
  if(!direct)demo.focus({preventScroll:true});
  // Keep the tabs in view on a short or landscape screen. Center only
  // when the preview, including the selected pair, fits completely.
  demo.scrollIntoView({behavior:direct||reduced.matches?'instant':'smooth',
    block:demo.offsetHeight<=innerHeight-16?'center':'start'});
}
function view(name,scroll=false,battery=false) {
  pendingBattery=battery;
  if(name==='pulse'&&trial.model!=='pro3')name='home';
  if(deferredDemo)launch(name,battery);
  const wasTray=mode==='tray';mode=name;markTab();size();
  if(demoReady) {
    if(wasTray || mode==='tray') post({pairsidePreview:true,presentation:mode==='tray'?'tray':'full'});
    if(mode!=='tray')post({parityTour:true,go:name,battery});
    pendingBattery=false;
  }
  if(scroll)revealDemo();
}
window.addEventListener('message',event=>{
  if(!frame.isConnected || event.source!==frame.contentWindow || !event.data) return;
  const d=event.data;
  if(d.parityTour){
    if(opening&&(d.boot||d.scriptFailed)){
      if(d.boot)opening.boot=true;
      if(d.scriptFailed)opening.failed=true;
      watchFirstPaint();
    }
    if(d.pcOnly) notice('This action needs the Windows app. The preview stays on this page.');
    if(d.ready){
      clearTimeout(readyTimer);
      opening=null;
      if(!demoReady&&!performance.getEntriesByName('parity-demo-ready','mark').length)performance.mark('parity-demo-ready');
      demoReady=true;
      if(mode!=='home'||pendingBattery)view(mode,false,pendingBattery);
      else {markTab();size();}
      if(document.activeElement===retry)$('#experience').focus({preventScroll:true});
      loading.hidden=true;shell.classList.add('ready');shell.inert=false;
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
  // Every earbud model can open a charge alert. The host only simulates
  // onboard EQ for Pro 3 and Max has no right earbud.
  const battery=b.dataset.battery==='right';
  if(b.dataset.example==='pro3')startPair(selectedPair('pro3'),b.dataset.tour,battery);
  else view(b.dataset.tour,true,battery);
});
function markPair(){
  $('#demo-pair').hidden=!trial.fromPicker && trial.model==='pro3';
  $('#demo-name').textContent=trial.name+(trial.shade?' · '+trial.shade:'');
  const battery=$('[data-battery=right]'),eq=$('[data-tour=audioMotion]');
  battery.dataset.example=trial.model.startsWith('max')?'pro3':'';
  battery.firstChild.textContent=battery.dataset.example?'Try a Pro 3 alert ':'Try a charge alert ';
  eq.dataset.example=trial.model==='pro3'?'':'pro3';
  eq.firstChild.textContent=eq.dataset.example?'Try the Pro 3 EQ ':'Adjust the EQ ';
}
$('#start-demo').addEventListener('click',e=>{e.preventDefault();view('tray',true);});
$('[data-focus-preview]').addEventListener('click',e=>{e.preventDefault();view('home',true);});
const hosted=page==='./preview.html';
let deferredDemo;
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
async function launch(requested,battery=false,retried=false,refetch=retried){
  const request=++loadId;
  const state=opening={retried,boot:!hosted,loaded:false,failed:false};
  deferredDemo?.disconnect();deferredDemo=null;
  markPair();
  pendingBattery=battery;
  clearTimeout(readyTimer);demoReady=false;shell.classList.remove('ready');
  // Reserve the requested layout before any offline clip load can yield.
  mode=requested||(innerWidth<=480?'tray':'home');trayHeight=traySize();markTab();size();
  shell.inert=true;
  loading.hidden=false;
  loadingMessage(retried?'Reopening Parity…':'Opening Parity…');
  // A parser-created blank frame can restore its old history entry when
  // returning from Credits in Edge. Mount one complete document per visit.
  frame=frameTemplate.cloneNode(false);
  shell.replaceChildren();
  const frames=!HTMLVideoElement.prototype.requestVideoFrameCallback ||
    !document.createElement('video').canPlayType('video/webm; codecs="vp9"') ||
    ['mp4','frames'].includes($('#viewer').dataset.format);
  let loadMotion='';
  if(location.protocol==='file:'&&art['local-pro3-loop.webm'].startsWith('./web/')){
    const clips=await localMotion(trial.art+(frames?'-frames':''));
    if(request!==loadId)return;
    loadMotion=(frames?'window.__sheets=':'window.__motion=')+JSON.stringify(clips)+';';
  }
  const sample={model:trial.model,finish:trial.finish,listening:trial.listening||'',frames};
  if(hosted){
    // Just the whitelisted model, finish and mode. Fragments stay in the
    // browser and allow the preview document to be reused across models.
    frame.src=page+'?v='+revision+(refetch?'&retry='+request:'')+'#'+new URLSearchParams(sample);
  }else{
    const preload=loadMotion+'window.__pair='+JSON.stringify(sample)+';window.__art='+JSON.stringify(art)+';';
    frame.srcdoc=page.replace('<script>',()=>'<script>'+preload);
  }
  frame.addEventListener('load',()=>{
    if(opening!==state)return;
    state.loaded=true;watchFirstPaint();
  },{once:true});
  shell.replaceChildren(frame);size();
  if(!requested && firstLaunch && sections.has(initial)){
    mode=initial==='pulse'&&trial.model!=='pro3'?'home':initial;markTab();size();
    if(location.hash==='#experience')revealDemo(true);
  }
  firstLaunch=false;
  watchFirstPaint();
}
function startPair(pair,section='home',battery=false){
  if(!pair.fromPicker && trial.model===pair.model&&trial.finish===pair.finish){view(section,true,battery);return;}
  trial=pair;
  clearTimeout(popupTimer);closeShare();$('#toast').classList.remove('visible');
  launch(section,battery);revealDemo();
}
function restart(){
  const refresh=demoReady;
  const demo=$('#experience'),bounds=demo.getBoundingClientRect();
  const wasFitted=bounds.top>=-1&&bounds.bottom<=innerHeight+1;
  clearTimeout(popupTimer);closeShare();$('#toast').classList.remove('visible');
  if(document.activeElement===retry)demo.focus({preventScroll:true});
  if(refresh)launch();
  else launch(mode,pendingBattery,false,true);
  // Keep the whole panel in view after switching between tray and desktop.
  if(wasFitted&&demo.getBoundingClientRect().bottom>innerHeight)revealDemo(true);
}
retry.addEventListener('click',restart);
$('#reset').addEventListener('click',restart);
function boot(){
  // Don't download a desktop app that isn't on screen when someone follows
  // a direct product or setup link. Reserve its space before native navigation.
  if(hosted&&['#models','#install','#adapter'].includes(location.hash)){
    mode=sections.has(initial)?initial:'home';markPair();markTab();size();
    deferredDemo=new IntersectionObserver(entries=>{
      if(deferredDemo&&entries.at(-1).isIntersecting)launch();
    },{rootMargin:'160px'});
    // Chromium can report the top of the page before its native fragment jump.
    // Attach after that jump so a gallery visit never boots a hidden desktop.
    window.addEventListener('load',()=>{
      requestAnimationFrame(()=>requestAnimationFrame(()=>deferredDemo?.observe(stage)));
    },{once:true});
    return;
  }
  launch();
}
boot();
mountFinder(media,trial,startPair,poseSeconds,grids);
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
