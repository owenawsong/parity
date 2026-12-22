'use strict';
// The model numbers are the earbud/headphone IDs recognized by Models.cs.
// They stay on this page. The demo receives only a whitelisted model and finish.
const catalog = [
  ['pro3','AirPods Pro 3','A3063 A3064 A3065'],
  ['pro2','AirPods Pro 2','A2931 A2699 A2698 A3047 A3048 A3049'],
  ['pro1','AirPods Pro 1','A2084 A2083'],
  ['airpods5','AirPods 5','A3531 A3532 A3533 A3439 A3440 A3441'],
  ['airpods4-anc','AirPods 4 with ANC','A3056 A3055 A3057'],
  ['airpods4','AirPods 4','A3053 A3050 A3054'],
  ['airpods3','AirPods 3','A2565 A2564'],
  ['airpods2','AirPods 2','A2032 A2031'],
  ['airpods1','AirPods 1','A1523 A1722'],
  ['max2','AirPods Max 2','A3454'],
  ['max1','AirPods Max 1','A2096 A3184']
].map(([id,name,numbers])=>({id,name,numbers:numbers.split(' ')}));
const finishes = [
  ['silver','Silver','#e2e3e4','max1'],['space-gray','Space Gray','#5a5a60'],
  ['sky-blue','Sky Blue','#a9c3d2'],['green','Green','#c1d5bd'],['pink','Pink','#e3a4a1'],
  ['starlight','Starlight','#eddfcd','max2'],['midnight','Midnight','#39434f'],
  ['blue','Blue','#9ab4ca'],['purple','Purple','#b6b3d5'],['orange','Orange','#efa679']
].map(([id,label,color,art])=>({id,label,color,art:art||'max-'+id}));
const colorsFor = id=>id==='max2'?finishes.slice(5):id==='max1'?finishes:[];
function selectedPair(id,finish){
  const item=catalog.find(entry=>entry.id===id) || catalog[0];
  const colors=colorsFor(item.id);
  const swatch=colors.find(color=>color.id===finish)||colors[0];
  return {model:item.id,finish:swatch?.id??'',name:item.name,shade:swatch?.label,art:swatch?.art||item.id};
}
// A few embedded browsers advertise VP9 and H.264 yet reject both video
// decoders. Use the same capture, packed at 30 fps, only on that path.
// One surface and one clock handle the intro, loop, scrubbing and pause.
function framePlayer(art,media,grid,angle,onFrame,onError){
  const canvas=document.createElement('canvas');
  canvas.className='turn-frames';
  const {width,height}=grid;
  canvas.width=width;canvas.height=height;
  const ctx=canvas.getContext('2d');
  let phase=angle==null?'intro':'loop', cursor=(angle??0)*grid.loop;
  let current=-1,playing=false,request=0,previous=null,disposed=false;
  const sheets={};
  function draw(){
    if(disposed||!sheets[phase]?.ready)return;
    const i=Math.min(grid[phase]-1,Math.floor(cursor));
    if(i===current)return;
    ctx.clearRect(0,0,width,height);
    ctx.drawImage(sheets[phase],(i%12)*width,Math.floor(i/12)*height,width,height,0,0,width,height);
    current=i;onFrame(phase,i);
  }
  function queue(){
    if(!request&&playing&&!disposed&&sheets[phase]?.ready)request=requestAnimationFrame(tick);
  }
  function tick(now){
    request=0;
    // Never jump through an entire opening after a suspended tab resumes.
    const step=previous==null?0:Math.min(100,now-previous)*.03;
    previous=now;cursor+=step;
    if(cursor>=grid[phase]){
      if(phase==='intro'){
        if(!sheets.loop?.ready){cursor=grid.intro-1;previous=null;draw();return;}
        cursor-=grid.intro;phase='loop';current=-1;release('intro');
      }else cursor%=grid.loop;
    }
    draw();queue();
  }
  function load(key){
    const img=sheets[key]=new Image();
    img.fetchPriority=key===phase?'high':'low';
    img.onload=()=>{
      if(disposed||img!==sheets[key])return;
      if(!ctx||img.naturalWidth!==12*width||img.naturalHeight!==Math.ceil(grid[key]/12)*height){
        onError();return;
      }
      img.ready=true;
      draw();queue();
    };
    img.onerror=()=>{if(!disposed&&img===sheets[key])onError();};
    img.src=media['local-'+art+'-'+key+'-grid.webp'];
  }
  function release(key){
    const img=sheets[key];if(!img)return;
    img.onload=img.onerror=null;img.removeAttribute('src');delete sheets[key];
  }
  if(phase==='intro')load('intro');
  load('loop');
  return {
    canvas,
    position:()=>phase==='loop'?cursor/grid.loop:0,
    run(value){
      if(value===playing)return;
      playing=value;previous=null;
      if(playing)queue();
      else{cancelAnimationFrame(request);request=0;}
    },
    seek(fraction){
      phase='loop';release('intro');cursor=fraction*grid.loop;current=-1;previous=null;
      draw();queue();
    },
    dispose(){
      disposed=true;cancelAnimationFrame(request);release('intro');release('loop');canvas.remove();
    }
  };
}
function mountFinder(media,initialPair,onTry,poseSeconds,grids) {
  const root=document.querySelector('#models');
  const find=s=>root.querySelector(s);
  const picker=find('#picker'),trigger=find('#pair'),popup=find('#model-menu'),list=find('#model-list');
  const search=find('#model-search'),swatches=find('#finishes'),turn=find('#turn-media');
  const control=find('#motion'),viewer=find('#viewer'),matchNote=find('#not-found');
  const reducedMotion=matchMedia('(prefers-reduced-motion: reduce)');
  let pair=initialPair,highlighted,visible=false,paused=reducedMotion.matches;
  let active,drag=null;
  const knownFinishes=new Map();
  const openStill=art=>media['local-'+art+'-open.webp']||media['local-'+art+'-poster.webp'];
  function highlight(row,scroll=true){
    highlighted?.classList.remove('highlight');
    highlighted=row;
    if (!row){search.removeAttribute('aria-activedescendant');return;}
    row.classList.add('highlight');
    search.setAttribute('aria-activedescendant',row.id);
    if(scroll) {
      const top=row.offsetTop, bottom=top+row.offsetHeight;
      if(top<list.scrollTop)list.scrollTop=top;
      else if(bottom>list.scrollTop+list.clientHeight)list.scrollTop=bottom-list.clientHeight;
    }
  }
  // Keep names, short forms and printed earbud numbers independently searchable.
  const normalize=value=>value.toLowerCase().replace(/[^a-z0-9]/g,'');
  function filter(){
    const query=normalize(search.value);
    for(const row of list.children){
      row.hidden=!!query && !row.dataset.terms.includes(query);
    }
    const selected=list.querySelector('[aria-selected=true]:not([hidden])');
    const first=list.querySelector('[role=option]:not([hidden])');
    matchNote.hidden=!!first;
    highlight(query?first:selected||first);
  }
  function menu(show,restore=true,touch=false){
    popup.hidden=!show;
    trigger.setAttribute('aria-expanded',String(show));
    if(show){
      search.value='';filter();
      if(!touch)search.focus({preventScroll:true});
      // Keep the options on screen on short displays and above a phone keyboard.
      const bounds=popup.getBoundingClientRect();
      if(bounds.bottom>innerHeight-12)picker.scrollIntoView({block:'start',behavior:reducedMotion.matches?'instant':'smooth'});
    } else if(restore) trigger.focus({preventScroll:true});
  }
  for (const item of catalog) {
    const row=document.createElement('div');
    row.id='option-'+item.id;row.setAttribute('role','option');row.dataset.model=item.id;
    row.dataset.terms=[item.name,item.id,item.name.replace(' with ',''),...item.numbers].map(normalize).join(' ');
    const icon=document.createElement('img');icon.alt='';icon.loading='lazy';
    icon.src=openStill(item.id);
    const name=document.createElement('span');name.textContent=item.name;
    row.append(icon,name);
    row.addEventListener('pointermove',e=>{if(e.pointerType==='mouse')highlight(row,false);});
    row.addEventListener('mousedown',e=>e.preventDefault());
    row.addEventListener('click',()=>{menu(false);pick(selectedPair(item.id,knownFinishes.get(item.id)));});
    list.append(row);
  }
  // Some touch browsers report an ordinary MouseEvent for click. Remember the
  // initiating pointer so opening the list doesn't also open a phone keyboard.
  let touchTrigger=false;
  trigger.addEventListener('pointerdown',e=>{touchTrigger=e.pointerType==='touch';});
  trigger.addEventListener('pointercancel',()=>{touchTrigger=false;});
  trigger.addEventListener('click',e=>{
    menu(popup.hidden,true,e.pointerType==='touch'||(touchTrigger&&e.detail!==0));
    touchTrigger=false;
  });
  trigger.addEventListener('keydown',e=>{
    if(['ArrowDown','ArrowUp'].includes(e.key)){e.preventDefault();menu(true);}
    if(e.key==='Escape'&&!popup.hidden){e.preventDefault();menu(false);}
  });
  search.addEventListener('input',filter);
  search.addEventListener('keydown',e=>{
    if (e.key==='Escape'){e.preventDefault();menu(false);}
    else if (e.key==='Enter'){e.preventDefault();highlighted?.click();}
    else if (e.key==='Tab'&&e.shiftKey){e.preventDefault();menu(false);}
    else if(['ArrowDown','ArrowUp'].includes(e.key)){
      e.preventDefault();
      const rows=[...list.children].filter(r=>!r.hidden);
      if(rows.length)highlight(rows[(rows.indexOf(highlighted)+(e.key==='ArrowUp'?-1:1)+rows.length)%rows.length]);
    }
  });
  document.addEventListener('pointerdown',e=>{if(!popup.hidden&&!picker.contains(e.target))menu(false,false);});
  document.addEventListener('focusin',e=>{if(!popup.hidden&&!picker.contains(e.target))menu(false,false);});
  function step(delta){
    const index=catalog.findIndex(item=>item.id===pair.model);
    const next=catalog[(index+catalog.length+delta)%catalog.length].id;
    pick(selectedPair(next,knownFinishes.get(next)));
  }
  find('#previous').addEventListener('click',()=>step(-1));
  find('#next').addEventListener('click',()=>step(1));
  let listening,destination='home';
  const preferences={
    home:['Batteries','Check each earbud and the case.'],
    tray:['Quick controls','Control music from the Windows tray.'],
    micSetup:['Microphone','Pick which earbud handles calls.'],
    transparency:['Transparency','Hear your surroundings as you listen.'],
    adaptive:['Adaptive','Let AirPods filter noise as it changes.'],
    noiseCancellation:['Noise Cancellation','Block out more background noise.'],
    off:['Off','Listen without active noise control.']
  };
  const modeList=find('#modes'),info=find('#mode-info');
  const plate=document.createElement('i');
  plate.className='mode-plate';plate.setAttribute('aria-hidden','true');
  let slide,caption;
  function setMode(key,plain){
    const buttons=Array.from(modeList.querySelectorAll('button'));
    const index=buttons.findIndex(b=>(b.dataset.choice||b.dataset.panel)===key);
    if(index<0||buttons[index].getAttribute('aria-pressed')==='true')return;
    const previous=plate.isConnected&&!reducedMotion.matches?plate.getBoundingClientRect():null;
    slide?.cancel();caption?.cancel();
    destination=plain?key:'home';
    listening=plain?undefined:key;
    buttons.forEach((b,i)=>b.setAttribute('aria-pressed',String(i===index)));
    // Use the actual grid cell, including the narrow Off slot. Only the
    // transition needs measuring. After a resize CSS still owns the fit.
    plate.style.gridColumn=(index+1)+' / span 1';
    if(!plate.isConnected)modeList.append(plate);
    info.textContent=preferences[key][1];
    if(!previous?.width)return;
    const next=plate.getBoundingClientRect();
    if(!next.width)return;
    const dx=previous.x+previous.width/2-next.x-next.width/2;
    slide=plate.animate([
      {transform:'translateX('+dx+'px) scaleX('+previous.width/next.width+')'},
      {transform:'none'}
    ],{duration:235,easing:'cubic-bezier(.21,.72,.2,1)'});
    caption=info.animate([{opacity:.55},{opacity:1}],{duration:155,easing:'ease-out'});
  }
  function renderModes(id){
    const plain=/^airpods[1-4]$/.test(id);
    const basic=['pro1','max1'].includes(id);
    const optional=['pro2','pro3'].includes(id);
    modeList.replaceChildren();
    find('#mode-title').textContent=plain?'Explore in Parity':'Listening modes';
    // Give standard models useful destinations without inventing noise control.
    const icons=find('#listening-controls').content;
    const modes=plain?['home','tray','micSetup']:
      ['transparency',...basic?[]:['adaptive'],'noiseCancellation',...optional?[]:['off']];
    for(const key of modes){
      const button=document.createElement('button');
      button.type='button';button.dataset[plain?'panel':'choice']=key;
      const glyph=icons.querySelector('[data-mode-icon="'+key+'"]').cloneNode(true);
      if(!plain&&key!=='off'){
        const head=icons.querySelector('#ear-listener').cloneNode(true);head.removeAttribute('id');
        if(key==='adaptive')head.setAttribute('transform','translate(-1.1 0)');
        glyph.append(head);
      }
      const label=document.createElement('span');label.textContent=preferences[key][0];
      button.append(glyph,label);button.addEventListener('click',()=>setMode(key,plain));
      modeList.append(button);
    }
    setMode(plain?'home':basic?'transparency':'adaptive',plain);
    find('#proof').textContent=(optional?'Off is in Advanced settings. ':'')+
      (id==='pro3'?'Tested on Pro 3.':'Controls are simulated. Device tests pending.');
  }
  find('#try-pair').addEventListener('click',()=>onTry({...pair,fromPicker:true,listening},destination));
  function updateSelection(changed) {
    const id=pair.model, colors=colorsFor(id);
    const fullName=pair.name+(pair.shade?' · '+pair.shade:'');
    viewer.setAttribute('aria-label',fullName+' product view');
    find('#pair-label').textContent=pair.name;
    find('#product-name').textContent=fullName;
    find('#view-label').textContent=pair.shade||'360° view';
    for(const row of list.children)row.setAttribute('aria-selected',String(row.dataset.model===id));
    if(changed){
      swatches.replaceChildren();
      swatches.hidden=!colors.length;
      for(const shade of colors){
        const button=document.createElement('button'); button.type='button';
        button.title=shade.label;button.dataset.color=shade.id;button.style.setProperty('--finish',shade.color);
        button.setAttribute('aria-label',shade.label);
        button.addEventListener('click',()=>pick(selectedPair(id,shade.id)));
        swatches.append(button);
      }
    }
    if(pair.finish)knownFinishes.set(id,pair.finish);
    for(const button of swatches.children)button.setAttribute('aria-pressed',String(button.dataset.color===pair.finish));
    if(changed)renderModes(id);
    find('#try-pair').firstChild.textContent='Try '+pair.name+' in the demo ';
  }
  // The still is the *opening* frame. Its pose differs from the first frame
  // of the turn. Keep it underneath until a real frame is ready. Preload just
  // this model's turn while the lid opens, then cut at the matching pose.
  const probe=document.createElement('video');
  const canWebM=!!probe.canPlayType('video/webm; codecs="vp9"');
  const canMP4=!!probe.canPlayType('video/mp4; codecs="avc1.640029"');
  let preferMP4=!canWebM&&canMP4;
  let preferFrames=!canWebM&&!canMP4;
  function hasAlpha(group,frame){
    if(group.mp4||group.alphaChecked||!canMP4)return true;
    // Some WebKit builds decode VP9 but paint an opaque black rectangle.
    // A transparent source corner decides this, with no browser sniffing.
    try{
      const test=document.createElement('canvas');test.width=test.height=1;
      const c=test.getContext('2d');
      c.drawImage(frame,0,0,1,1,0,0,1,1);
      const alpha=c.getImageData(0,0,1,1).data[3];group.alphaChecked=true;
      return alpha<240;
    }catch{return location.protocol!=='file:';} // an opaque local origin can block canvas reads
  }
  const canRun=()=>visible&&!document.hidden&&!paused&&!drag;
  function reflect(){
    control.hidden=active.broken;
    control.setAttribute('aria-label',paused?'Play animation':'Pause animation');
    control.dataset.paused=String(paused);
    turn.tabIndex=active.broken?-1:0;
    turn.setAttribute('aria-disabled',String(active.broken));
    find('#rotate-text').textContent=active.broken?'Still preview':drag?'Rotating':'Drag to rotate';
  }
  function dispose(bundle){
    if(!bundle)return;
    bundle.frames?.dispose();
    clearTimeout(bundle.deadline);
    bundle.abort?.abort();
    for(const clip of [bundle.intro,bundle.loop]){
      clip.pause();clip.removeAttribute('src');clip.load();
    }
    if(bundle.objectURL)URL.revokeObjectURL(bundle.objectURL);
  }
  function finishCover(bundle){
    const cover=bundle.cover;
    if(!cover)return;
    bundle.cover=null;cover.classList.add('leaving');
    setTimeout(()=>cover.remove(),220);
  }
  function useFrames(bundle){
    const angle=bundle.current===bundle.loop?position():null;
    // Stop all network and decoder work for this selection before starting
    // the image path. Late abort/error callbacks must not trigger it twice.
    dispose(bundle);
    viewer.dataset.format='frames';
    bundle.frames=framePlayer(pair.art,media,grids[pair.art],angle,(phase,i)=>{
      if(bundle!==active||bundle.broken)return;
      bundle.el.dataset.view='frames';
      bundle.current=phase==='loop'?bundle.loop:bundle.intro;
      finishCover(bundle);
      if(phase==='loop'&&(paused||drag||i%10===0))turn.setAttribute('aria-valuenow',String(i*2));
    },()=>fallback(bundle));
    bundle.el.append(bundle.frames.canvas);
    bundle.frames.run(canRun());
  }
  function fallback(bundle,unsupported=false){
    if(bundle!==active||bundle.broken)return;
    // A missing or corrupt clip affects this pair only. Actual missing
    // transparency is a decoder limitation, so that choice can be reused.
    if(!bundle.frames&&!bundle.mp4&&canMP4){
      replaceMedia(bundle.current===bundle.loop?position():null,true,unsupported);
      return;
    }
    if(!bundle.frames){
      if(unsupported&&(bundle.unsupportedVP9||!canWebM))preferFrames=true;
      useFrames(bundle);
      return;
    }
    bundle.broken=true;
    bundle.cover?.remove();
    bundle.still.src=openStill(pair.art);
    bundle.el.dataset.view='still';dispose(bundle);reflect();
  }
  function reveal(bundle,clip){
    if(bundle!==active||bundle.broken||bundle.frames||bundle.current!==clip||clip.readyState<2)return;
    if(clip.seeking)return;
    if(!hasAlpha(bundle,clip)){preferMP4=true;fallback(bundle);return;}
    bundle.el.dataset.view=clip===bundle.loop?'loop':'intro';
    if(clip===bundle.loop)bundle.requested=null;
    finishCover(bundle);
    if(clip===bundle.loop){
      bundle.intro.pause();
      if(bundle.intro.hasAttribute('src')){
        bundle.intro.removeAttribute('src');bundle.intro.load();
      }
    }
  }
  function sync(){
    const group=active;if(!group)return;
    reflect();
    if(group.broken)return;
    if(group.frames){group.frames.run(canRun());return;}
    if(!canRun()){group.current.pause();return;}
    if(group.parked)rotate(group.start);
    if(!group.loaded)loadClips(group);
    if(group.frames)return;
    const clip=group.current;
    if(!clip.hasAttribute('src')||!clip.paused)return;
    const attempt=clip.play();
    attempt?.catch(err=>{
      if(group!==active||group.frames||clip!==group.current||err.name==='AbortError')return;
      if(err.name==='NotAllowedError'){
        paused=true;
        if(group.el.dataset.view==='still'){
          group.still.src=openStill(pair.art);
          group.parked=group.start!=null;
        }
        reflect();
      }
      else fallback(group,err.name==='NotSupportedError');
    });
  }
  function loadClips(group){
    if(group.loaded)return;
    group.loaded=true;
    if(preferFrames){useFrames(group);return;}
    const ext=group.mp4?'.mp4':'.webm',base='local-'+pair.art+'-';
    if(group.current===group.intro)group.intro.src=media[base+'intro'+ext];
    group.loop.preload='auto';
    const url=media[base+'loop'+ext];
    group.loop.dataset.source=url;
    if(location.protocol==='file:'){group.loop.src=url;return;}
    // Some static hosts expose a fully buffered video but no seekable range.
    // Keep this small turn in a per-selection Blob so dragging always works.
    // The matching intro starts immediately while those bytes arrive.
    group.abort=new AbortController();
    group.deadline=setTimeout(()=>group.abort.abort(),15000);
    fetch(url,{signal:group.abort.signal,credentials:'omit',mode:'same-origin',redirect:'error'})
      .then(response=>{
        if(!response.ok)throw Error('Turn unavailable');
        return response.blob();
      }).then(data=>{
        if(group!==active||group.broken||group.frames)return;
        group.objectURL=URL.createObjectURL(data);
        group.loop.src=group.objectURL;
        if(group.current===group.loop)sync();
      }).catch(()=>{if(!group.frames)fallback(group);}).finally(()=>clearTimeout(group.deadline));
  }
  function replaceMedia(keepAngle=null,mp4=preferMP4,unsupportedVP9=false){
    const old=active;
    const el=document.createElement('div');el.className='product';
    el.dataset.view='still';el.dataset.art=pair.art;
    const still=document.createElement('img');still.alt='';still.id='still';still.draggable=false;
    const start=poseSeconds[pair.art]/6;
    const parked=paused && Number.isFinite(start) && keepAngle===null;
    still.src=parked?openStill(pair.art):media['local-'+pair.art+'-poster.webp'];
    const video=(id,loop)=>{
      const clip=document.createElement('video');
      clip.preload='none';clip.muted=true;clip.defaultMuted=true;clip.loop=loop;clip.playsInline=true;
      clip.setAttribute('aria-hidden','true');clip.disablePictureInPicture=true;
      clip.id=id;return clip;
    };
    const intro=video('opening',false),loop=video('spin',true);
    const group=active={el,still,intro,loop,current:intro,loaded:false,broken:false,mp4,parked,unsupportedVP9,start:Number.isFinite(start)?start:null};
    viewer.dataset.format=mp4?'mp4':'webm';
    viewer.dataset.dark=String(['space-gray','midnight'].includes(pair.finish));
    // A detached clip may still receive queued events after fast model changes.
    for(const clip of [intro,loop]){
      clip.addEventListener('error',()=>{if(!group.frames&&clip.hasAttribute('src'))fallback(group,clip.error?.code===4);});
      clip.addEventListener('playing',()=>reveal(group,clip));
    }
    intro.addEventListener('ended',()=>{
      if(active!==group||group.current!==intro||group.broken)return;
      group.current=loop;sync();
    });
    loop.addEventListener('seeked',()=>reveal(group,loop));
    loop.addEventListener('loadeddata',()=>reveal(group,loop));
    loop.addEventListener('timeupdate',()=>{
      if(group!==active||group.frames||group.current!==loop||!loop.duration)return;
      turn.setAttribute('aria-valuenow',String(Math.min(359,Math.round(loop.currentTime/loop.duration*360))));
    });
    drag=null;turn.classList.remove('dragging');
    el.append(still,intro,loop);
    if(keepAngle!==null && (old.loop.videoWidth||old.el.dataset.view==='frames')){
      // Do not flash the front-facing poster during an in-place recolor.
      const cover=document.createElement('canvas');
      const previous=old.frames?.canvas||old.loop;
      cover.className='finish-cover';cover.width=previous.videoWidth||previous.width;cover.height=previous.videoHeight||previous.height;
      const ctx=cover.getContext('2d');
      if(ctx){ctx.drawImage(previous,0,0);group.cover=cover;el.append(cover);}
    }
    turn.replaceChildren(el);
    dispose(old);
    turn.setAttribute('aria-valuenow',parked?String(Math.round(start*360)):'0');
    turn.setAttribute('aria-label','Rotate '+pair.name);
    if(keepAngle!==null)rotate(keepAngle);
    if(!reducedMotion.matches&&old&&keepAngle===null){
      el.animate([{opacity:.25,translate:'0 4px'},{opacity:1,translate:'none'}],
        {duration:230,easing:'cubic-bezier(.2,.65,.2,1)'});
    }
    sync();
  }
  function pick(next){
    if(next.art===pair.art&&next.model===pair.model)return;
    const changed=pair.model!==next.model;
    // A different finish should show the same side, even after a manual turn.
    const angle=!changed && active.current===active.loop && (active.frames||active.loop.readyState>=2) ? position() : null;
    pair=next;updateSelection(changed);replaceMedia(angle);
    if(location.protocol!=='file:'&&location.hash==='#models'){
      const url=new URL(location.href);
      url.searchParams.set('model',pair.model);
      if(pair.finish)url.searchParams.set('finish',pair.finish);
      else url.searchParams.delete('finish');
      history.replaceState(history.state,'',url);
    }
  }
  function rotate(to){
    const group=active;
    if(group.broken)return;
    group.parked=false;
    group.intro.pause();group.current=group.loop;group.loop.pause();
    const fraction=((to%1)+1)%1;
    group.requested=fraction;
    if(!group.loaded)loadClips(group);
    turn.setAttribute('aria-valuenow',String(Math.round(360*fraction)%360));
    if(group.frames){group.frames.run(canRun());group.frames.seek(fraction);return;}
    function seek(){
      if(group!==active||group.broken||group.frames)return;
      const v=group.loop;
      if(!Number.isFinite(v.duration)||group.requested==null)return;
      const time=Math.min(v.duration-1/60,group.requested*v.duration);
      v.currentTime=time;
      if(!v.seeking)reveal(group,v);
    }
    if(group.loop.readyState)seek();
    else if(!group.waiting){
      group.waiting=true;
      group.loop.addEventListener('loadedmetadata',seek,{once:true});
    }
  }
  function position(){
    if(active.frames)return active.frames.position();
    if(active.parked)return active.start;
    if(active.requested!=null)return active.requested;
    const v=active.loop;
    return v.duration&&active.current===v ? v.currentTime/v.duration : 0;
  }
  turn.setAttribute('role','slider');
  turn.setAttribute('aria-valuemin','0');turn.setAttribute('aria-valuemax','359');
  turn.setAttribute('aria-description','Drag left or right, or use the arrow keys. A full turn is 360 degrees.');
  turn.addEventListener('keydown',event=>{
    if(active.broken)return;
    let amount={ArrowLeft:-1,ArrowRight:1,ArrowUp:1,ArrowDown:-1}[event.key];
    if(event.key===' '){event.preventDefault();control.click();return;}
    if(!amount&&event.key!=='Home'&&event.key!=='End')return;
    event.preventDefault();paused=true;
    rotate(amount?position()+amount/24:event.key==='Home'?0:359/360);
    reflect();
  });
  turn.addEventListener('pointerdown',e=>{
    if(!e.isPrimary||e.button!==0||active.broken)return;
    turn.setPointerCapture(e.pointerId);
    drag={x:e.clientX,id:e.pointerId,base:position(),moved:false};
  });
  turn.addEventListener('pointermove',e=>{
    if(!drag||e.pointerId!==drag.id)return;
    const delta=e.clientX-drag.x;
    if(!drag.moved&&Math.abs(delta)<4)return;
    if(!drag.moved){drag.moved=true;turn.classList.add('dragging');reflect();}
    rotate(drag.base+delta/Math.max(200,turn.clientWidth*.86));
  });
  function endDrag(e){
    if(!drag||drag.id!==e.pointerId)return;
    drag=null;turn.classList.remove('dragging');sync();
  }
  for(const event of ['pointerup','pointercancel','lostpointercapture'])turn.addEventListener(event,endDrag);
  control.addEventListener('click',()=>{paused=!paused;sync();});
  document.addEventListener('visibilitychange',sync);
  reducedMotion.addEventListener('change',()=>{paused=reducedMotion.matches;sync();});
  // Initial fragment navigation can enqueue both the original, offscreen
  // layout and the final, visible layout in one callback (notably Firefox).
  new IntersectionObserver(entries=>{visible=entries.at(-1).isIntersecting;sync();}).observe(turn);
  updateSelection(true);replaceMedia();
  return {choose:pick,selection:()=>pair};
}
