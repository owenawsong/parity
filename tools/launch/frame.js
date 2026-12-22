// Runs in an opaque, sandboxed frame, before the production UI enters.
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
let cover=null;
try{cover=recordSleeve();}catch{}

(() => {
  // The standalone file passes just the selected model's clips. Each
  // document owns its URLs, which the browser releases on frame reset.
  if (window.__motion) {
    for (const [name, encoded] of Object.entries(window.__motion)) {
      const bytes = atob(encoded);
      const data = new Uint8Array(bytes.length);
      for(let n=0;n<bytes.length;n++) data[n]=bytes.charCodeAt(n);
      ART[name]=URL.createObjectURL(new Blob([data],{type:'video/webm'}));
    }
    delete window.__motion;
  }
  const reply = payload => window.parent.postMessage({ parityTour: true, ...payload }, '*');
  const routes = ['home', 'audioMotion', 'micSetup', 'controls', 'pulse', 'windows'];
  const onlyPC = () => reply({ pcOnly: true });
  const desktopActions = /^(?:open(?!CompactWindow|FullWindow)|launch|install|export|import|pick|browse|copy|restart|showPopup|pairNew|activate|resetAdapter)/;
  const pcCommands = new Set([
    'checkForUpdates','checkUpdate','updateNow','setReleasePreviews','setStartup','restoreWindowSize','retryBluetooth',
    'startListenMonitor','recordMicCheck','playMicCheck','setMicSamplePlayback','testSpatialSpeakers','usePairOutput'
  ]);
  window.previewHandles = command => {
    if (desktopActions.test(command.type) || pcCommands.has(command.type)) {
      onlyPC();
      return true;
    }
    return false;
  };
  window.addEventListener('message',e=>{
    const d=e.data;
    if(e.source!==window.parent || !d) return;
    const navigate=d.parityTour && routes.includes(d.go);
    if(!navigate && !(d.pairsidePreview && d.presentation)) return;
    for(const dialog of document.querySelectorAll('dialog[open]')) dialog.close();
    if(!navigate) return;
    requestAnimationFrame(()=>{
      document.querySelector('[data-destination="'+d.go+'"]')?.click();
      // The app restores each section's previous scroll position on its render frame.
      requestAnimationFrame(()=>{
        document.querySelector('.wp-body')?.scrollTo({top:0,behavior:'instant'});
        if(d.go==='home' && d.battery===true){
          document.querySelector('button.wp-battery[data-part="right"]')?.click();
        }
      });
    });
  });
  // Some actions change local UI state before posting to Windows. Intercept
  // their clicks first so the demo never looks like it is recording or listening.
  const pcControls=[
    'a','input[type="file"]','.wp-spatial button','.wp-local-spatial > summary',
    '.wp-mic-check__actions button[aria-describedby~="micSamplePrivacy"]','.wp-mic-replay',
    '.wp-practice-start','input[aria-labelledby="gesture-shortcuts"]',
    'input[aria-labelledby="startupTitle"]','.wp-about__identity button',
    'input[aria-labelledby="room-remember-sound"]','input[aria-labelledby="room-follow-playback"]'
  ].join(',');
  document.addEventListener('click',e=>{
    if(e.target.closest(pcControls)){
      e.preventDefault();e.stopImmediatePropagation();onlyPC();
    }
  },true);
  // The preview host starts on its preview channel and never changes channels.
  document.addEventListener('change',e=>{
    if(e.target.matches('.wp-about__updates select')) e.target.value='preview';
  },true);
  async function settleOverview(){
    // The outer page fades the entire panel in together. Edge throttles paint
    // callbacks and animation promises while the sandbox is still transparent.
    // Decode only the four visible images. Never await hidden animation frames.
    const art=document.querySelectorAll('img.wp-battery__art[src],.wp-now-playing__art img[src]');
    await Promise.allSettled(Array.from(art,img=>img.decode()));
    for (const animation of document.getAnimations()) {
      if (animation.animationName==='wp-home-settle'||animation.animationName==='wp-cover-in') animation.finish();
    }
  }
  document.addEventListener('DOMContentLoaded',()=>{
    const check = async () => {
      const body=document.querySelector('.wp-body[data-page="home"]');
      if (!body || !document.querySelector('[data-destination="home"]')) return;
      observer.disconnect();
      // Allow touch and wheel scrolling to continue on the landing page at the edges.
      body.style.overscrollBehavior='auto';
      // A slow or missing image should not make the rest of the UI inaccessible.
      await Promise.race([settleOverview(),new Promise(resolve=>setTimeout(resolve,2500))]);
      reply({ ready: true });
      const update = () => {
        const active=document.querySelector('[data-destination][aria-current="page"]');
        if (active) reply({active:active.dataset.destination});
      };
      new MutationObserver(update).observe(document.body,{attributes:true,subtree:true,attributeFilter:['aria-current']});
    };
    const observer = new MutationObserver(check);
    observer.observe(document.body,{childList:true,subtree:true});check();
  });
})();
