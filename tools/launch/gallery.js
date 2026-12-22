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
function mountFinder(media,initialPair,onTry) {
  const root=document.querySelector('#models');
  const find=s=>root.querySelector(s);
  const picker=find('#picker'),trigger=find('#pair'),popup=find('#model-menu'),list=find('#model-list');
  const search=find('#model-search'),swatches=find('#finishes'),turn=find('#turn-media');
  const control=find('#motion'),viewer=find('#viewer'),matchNote=find('#not-found');
  const reducedMotion=matchMedia('(prefers-reduced-motion: reduce)');
  let pair=initialPair,highlighted,visible=false,paused=reducedMotion.matches;
  let active,drag=null;
  const knownFinishes=new Map();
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
    icon.src=media['local-'+item.id+'-poster.webp'];
    const name=document.createElement('span');name.textContent=item.name;
    row.append(icon,name);
    row.addEventListener('pointermove',e=>{if(e.pointerType==='mouse')highlight(row,false);});
    row.addEventListener('mousedown',e=>e.preventDefault());
    row.addEventListener('click',()=>{menu(false);pick(selectedPair(item.id,knownFinishes.get(item.id)));});
    list.append(row);
  }
  trigger.addEventListener('click',event=>menu(popup.hidden,true,event.pointerType==='touch'));
  trigger.addEventListener('keydown',e=>{
    if(['ArrowDown','ArrowUp'].includes(e.key)){e.preventDefault();menu(true);}
    if(e.key==='Escape'&&!popup.hidden){e.preventDefault();menu(false);}
  });
  search.addEventListener('input',filter);
  search.addEventListener('keydown',e=>{
    if (e.key==='Escape'){e.preventDefault();menu(false);}
    else if (e.key==='Enter'){e.preventDefault();highlighted?.click();}
    else if (e.key==='Tab')menu(false);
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
  let listening;
  const preferences={
    transparency:['Transparency','Hear what’s around you while your music plays.'],
    adaptive:['Adaptive','Let AirPods adjust how much outside sound you hear.'],
    noiseCancellation:['Noise Cancellation','Reduce background noise to focus on what’s playing.'],
    off:['Off','Use the natural seal with noise control turned off.']
  };
  const modeList=find('#modes'),info=find('#mode-info');
  function setMode(key){
    listening=key;
    for (const button of modeList.children){
      button.setAttribute('aria-pressed',String(button.dataset.choice===key));
    }
    info.textContent=preferences[key][1];
  }
  function renderModes(id){
    const plain=/^airpods[1-4]$/.test(id);
    const basic=['pro1','max1'].includes(id);
    const optional=['pro2','pro3'].includes(id);
    modeList.replaceChildren();
    modeList.hidden=plain;
    find('#mode-title').textContent=plain?'Playback controls':'Listening modes';
    if(plain){
      listening=undefined;
      info.textContent='Pause music when you remove an earbud. This model has no active noise control.';
    }else{
      // Same glyphs and capability order as the desktop controls in ui/src/icons.tsx.
      const icons=find('#listening-controls').content;
      const modes=['transparency',...basic?[]:['adaptive'],'noiseCancellation',...optional?[]:['off']];
      for(const key of modes){
        const button=document.createElement('button');
        button.type='button';button.dataset.choice=key;
        const glyph=icons.querySelector('[data-mode-icon="'+key+'"]').cloneNode(true);
        if(key!=='off'){
          const head=icons.querySelector('#ear-listener').cloneNode(true);head.removeAttribute('id');
          if(key==='adaptive')head.setAttribute('transform','translate(-1.1 0)');
          glyph.append(head);
        }
        const label=document.createElement('span');label.textContent=preferences[key][0];
        button.append(glyph,label);button.addEventListener('click',()=>setMode(key));
        modeList.append(button);
      }
      setMode(basic?'transparency':'adaptive');
    }
    find('#proof').textContent=(optional?'Off is available in Advanced settings. ':'')+
      (id==='pro3'?'Tested on AirPods Pro 3.':'This preview is simulated. Hardware tests are pending.');
  }
  find('#try-pair').addEventListener('click',()=>onTry({...pair,fromPicker:true,listening}));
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
  let useMP4=!canWebM&&canMP4;
  let alphaChecked=false;
  function hasAlpha(frame){
    if(useMP4||alphaChecked||!canMP4)return true;
    // Some WebKit builds decode VP9 but paint an opaque black rectangle.
    // A transparent source corner decides this, with no browser sniffing.
    try{
      const test=document.createElement('canvas');test.width=test.height=1;
      const c=test.getContext('2d');
      c.drawImage(frame,0,0,1,1,0,0,1,1);
      const alpha=c.getImageData(0,0,1,1).data[3];alphaChecked=true;
      return alpha<240;
    }catch{return true;} // local files can disallow pixel reads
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
    bundle.abort?.abort();
    for(const clip of [bundle.intro,bundle.loop]){
      clip.pause();clip.removeAttribute('src');clip.load();
    }
    if(bundle.objectURL)URL.revokeObjectURL(bundle.objectURL);
  }
  function fallback(bundle){
    if(bundle!==active||bundle.broken)return;
    if(!useMP4&&canMP4){useMP4=true;replaceMedia();return;}
    bundle.broken=true;
    bundle.cover?.remove();
    bundle.el.dataset.view='still';dispose(bundle);reflect();
  }
  function reveal(bundle,clip){
    if(bundle!==active||bundle.broken||bundle.current!==clip||clip.readyState<2)return;
    if(!hasAlpha(clip)){fallback(bundle);return;}
    if(bundle.cover && clip.seeking)return;
    bundle.el.dataset.view=clip===bundle.loop?'loop':'intro';
    if(bundle.cover){
      const cover=bundle.cover;bundle.cover=null;
      cover.classList.add('leaving');
      setTimeout(()=>cover.remove(),220);
    }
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
    if(!canRun()){group.current.pause();return;}
    if(!group.loaded)loadClips(group);
    const clip=group.current;
    if(!clip.hasAttribute('src')||!clip.paused)return;
    const attempt=clip.play();
    attempt?.catch(err=>{
      if(group!==active||clip!==group.current||err.name==='AbortError')return;
      if(err.name==='NotAllowedError'){paused=true;reflect();}
      else fallback(group);
    });
  }
  function loadClips(group){
    if(group.loaded)return;
    group.loaded=true;
    const ext=useMP4?'.mp4':'.webm',base='local-'+pair.art+'-';
    if(group.current===group.intro)group.intro.src=media[base+'intro'+ext];
    group.loop.preload='auto';
    const url=media[base+'loop'+ext];
    group.loop.dataset.source=url;
    if(location.protocol==='file:'){group.loop.src=url;return;}
    // Some static hosts expose a fully buffered video but no seekable range.
    // Keep this small turn in a per-selection Blob so dragging always works.
    // The matching intro starts immediately while those bytes arrive.
    group.abort=new AbortController();
    fetch(url,{signal:group.abort.signal,credentials:'omit',mode:'same-origin',redirect:'error'})
      .then(response=>{
        if(!response.ok)throw Error('Turn unavailable');
        return response.blob();
      }).then(data=>{
        if(group!==active||group.broken)return;
        group.objectURL=URL.createObjectURL(data);
        group.loop.src=group.objectURL;
        if(group.current===group.loop)sync();
      }).catch(err=>{if(err.name!=='AbortError')fallback(group);});
  }
  function replaceMedia(keepAngle=null){
    const old=active;
    const el=document.createElement('div');el.className='product';
    el.dataset.view='still';el.dataset.art=pair.art;
    const still=document.createElement('img');still.alt='';still.id='still';still.draggable=false;
    still.src=media['local-'+pair.art+'-poster.webp'];
    const video=(id,loop)=>{
      const clip=document.createElement('video');
      clip.preload='none';clip.muted=true;clip.defaultMuted=true;clip.loop=loop;clip.playsInline=true;
      clip.setAttribute('aria-hidden','true');clip.disablePictureInPicture=true;
      clip.id=id;return clip;
    };
    const intro=video('opening',false),loop=video('spin',true);
    const group=active={el,still,intro,loop,current:intro,loaded:false,broken:false};
    viewer.dataset.format=useMP4?'mp4':'webm';
    viewer.dataset.dark=String(['space-gray','midnight'].includes(pair.finish));
    // A detached clip may still receive queued events after fast model changes.
    for(const clip of [intro,loop]){
      clip.addEventListener('error',()=>{if(clip.hasAttribute('src'))fallback(group);});
      clip.addEventListener('playing',()=>reveal(group,clip));
    }
    intro.addEventListener('ended',()=>{
      if(active!==group||group.current!==intro||group.broken)return;
      group.current=loop;sync();
    });
    loop.addEventListener('seeked',()=>reveal(group,loop));
    loop.addEventListener('timeupdate',()=>{
      if(group!==active||group.current!==loop||!loop.duration)return;
      turn.setAttribute('aria-valuenow',String(Math.min(359,Math.round(loop.currentTime/loop.duration*360))));
    });
    drag=null;turn.classList.remove('dragging');
    el.append(still,intro,loop);
    if(keepAngle!==null && old.loop.videoWidth){
      // Do not flash the front-facing poster during an in-place recolor.
      const cover=document.createElement('canvas');
      cover.className='finish-cover';cover.width=old.loop.videoWidth;cover.height=old.loop.videoHeight;
      const ctx=cover.getContext('2d');
      if(ctx){ctx.drawImage(old.loop,0,0);group.cover=cover;el.append(cover);}
    }
    turn.replaceChildren(el);
    dispose(old);
    turn.setAttribute('aria-valuenow','0');
    turn.setAttribute('aria-label','Rotate '+pair.name);
    if(keepAngle!==null)rotate(keepAngle);
    if(!reducedMotion.matches&&old&&keepAngle===null){
      el.animate([{opacity:.25,transform:'translateY(4px)'},{opacity:1,transform:'none'}],
        {duration:230,easing:'cubic-bezier(.2,.65,.2,1)'});
    }
    sync();
  }
  function pick(next){
    if(next.art===pair.art&&next.model===pair.model)return;
    const changed=pair.model!==next.model;
    // A different finish should show the same side, even after a manual turn.
    const angle=!changed && active.current===active.loop && active.loop.readyState>=2 ? position() : null;
    pair=next;updateSelection(changed);replaceMedia(angle);
  }
  function rotate(to){
    const group=active;
    if(group.broken)return;
    group.intro.pause();group.current=group.loop;group.loop.pause();
    if(!group.loaded)loadClips(group);
    const fraction=((to%1)+1)%1;
    group.requested=fraction;
    function seek(){
      if(group!==active||group.broken)return;
      const v=group.loop;
      if(!Number.isFinite(v.duration))return;
      const time=Math.min(v.duration-1/60,group.requested*v.duration);
      v.currentTime=time;
      turn.setAttribute('aria-valuenow',String(Math.round(360*group.requested)%360));
    }
    if(group.loop.readyState)seek();
    else if(!group.waiting){
      group.waiting=true;
      group.loop.addEventListener('loadedmetadata',seek,{once:true});
    }
  }
  function position(){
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
  new IntersectionObserver(([entry])=>{visible=entry.isIntersecting;sync();},{threshold:0}).observe(turn);
  updateSelection(true);replaceMedia();
  return {choose:pick,selection:()=>pair};
}
