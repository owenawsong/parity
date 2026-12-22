// The real Windows UI uses WebView2's video frame callbacks for the opening,
// handoff and lift. For browsers without that decoder use only the frames of
// the selected product. No globals on HTMLMediaElement are patched.
function createPreviewClip(){
  if(!window.__pair.frames)return document.createElement('video');
  const el=document.createElement('canvas');
  const context=el.getContext('2d');
  el.setAttribute('aria-hidden','true');
  const callbacks=new Map();
  const keyFor=new Map(Object.entries(ART).filter(([k])=>k.endsWith('.webm')).map(([key,url])=>[url,key]));
  let sequence=null,count=0,request=0,counter=0,clock=0,previous=null,index=-1;
  let waiting=null;
  el.paused=true;el.ended=false;el.readyState=0;el.seeking=false;
  const fire=type=>el.dispatchEvent(new Event(type));
  function draw(){
    if(!el.readyState)return;
    const i=Math.min(count-1,Math.floor(clock*30));
    if(i===index)return;
    const {width,height}=el;
    context.globalCompositeOperation='copy';
    context.drawImage(sequence,i%12*width,Math.floor(i/12)*height,width,height,0,0,width,height);
    index=i;
  }
  function queue(){
    if(!request&&!el.paused&&el.readyState)request=requestAnimationFrame(tick);
  }
  function tick(time){
    request=0;
    if(el.paused)return;
    const was=index;
    if(previous!==null)clock+=Math.min(.1,(time-previous)/1000);
    previous=time;
    if(el.loop)clock%=el.duration;
    else clock=Math.min(clock,el.duration);
    draw();
    if(was!==index||clock===0){
      for(const [key,listener] of [...callbacks]){
        if(callbacks.delete(key))listener(time,{mediaTime:index/30});
      }
    }
    if(!el.loop&&clock>=el.duration){
      el.ended=true;el.pause();fire('ended');
    }else queue();
  }
  function begin(){
    if(!waiting||el.paused||!el.readyState)return;
    const job=waiting;waiting=null;
    fire('playing');job.resolve();queue();
  }
  function fail(){
    if(waiting)waiting.reject(new Error('Motion unavailable'));
    waiting=null;el.error=true;el.paused=true;fire('error');
  }
  el.play=()=>{
    if(el.error)return Promise.reject(new Error('Motion unavailable'));
    if(waiting)return waiting.promise;
    if(!el.paused)return Promise.resolve();
    if(el.ended)el.currentTime=0;
    el.paused=false;previous=null;
    const promise=new Promise((resolve,reject)=>{waiting={resolve,reject};});
    if(waiting)waiting.promise=promise;
    begin();return promise;
  };
  el.pause=()=>{
    if(el.paused)return;
    el.paused=true;cancelAnimationFrame(request);request=0;
    if(waiting)waiting.reject(new DOMException('Paused','AbortError'));
    waiting=null;fire('pause');
  };
  el.requestVideoFrameCallback=fn=>{callbacks.set(++counter,fn);return counter;};
  el.cancelVideoFrameCallback=key=>callbacks.delete(key);
  Object.defineProperties(el,{
    currentTime:{get:()=>clock,set:t=>{
      clock=Number.isFinite(t)?Math.min(Math.max(0,t),el.duration||0):0;
      previous=null;el.ended=false;index=-1;draw();
    }},
    src:{get:()=>el.getAttribute('src'),set:url=>{
      el.pause();el.readyState=0;el.error=null;el.ended=false;index=-1;clock=0;
      if(sequence){sequence.onload=sequence.onerror=null;sequence.removeAttribute('src');sequence=null;}
      el.setAttribute('src',url);
      const name=keyFor.get(url);
      const clip=name?.match(/^local-([a-z0-9-]+)-(intro|success|loop)\.webm$/);
      const grid=clip&&window.__grids[clip[1]];
      const path=name?.replace(/\.webm$/,'-grid.webp');
      const sheet=window.__sheets?.[path]||(!window.__sheets && clip && './art/'+path);
      if(!context||!grid||!grid[clip[2]]||!sheet){queueMicrotask(fail);return;}
      el.dataset.phase=clip[2];
      count=grid[clip[2]];el.duration=count/30;
      el.width=el.videoWidth=grid.width;
      el.height=el.videoHeight=grid.height;
      const image=sequence=new Image();
      image.onload=()=>{
        if(image!==sequence)return;
        if(image.naturalWidth!==el.width*12||image.naturalHeight!==el.height*Math.ceil(count/12)){fail();return;}
        el.readyState=4;
        draw();fire('loadeddata');begin();
      };
      image.onerror=()=>{if(image===sequence)fail();};
      image.src=sheet;
    }}
  });
  return el;
}
