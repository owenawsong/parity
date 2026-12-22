// Included inside the deterministic browser host. Reuse the same messages as Windows.
// Only the launch frame sees these labels. Its sample sessions live in memory.
Object.assign(previewLocales['en-US'].labels, {
  'battery.source.device': 'Sample earbud reading',
  'battery.source.case': 'Sample case reading',
  'battery.source.caseDirect': 'Sample case reading',
  'battery.alertHint': 'Try a target. Only the Windows app sends alerts.',
  'pulse.sensor': 'Sample heart rate',
  'pulse.live': 'Simulated heart rate',
  'pulse.saved': 'Sample average',
  'pulse.sessions': 'Sample sessions',
  'pulse.startHint': 'Try a simulated session of up to 15 minutes. No sensor is used.',
  'pulse.firstTitle': 'Sample heart rate',
  'pulse.firstReady': 'Start a simulated session. No sensor is used.',
  'pulse.localHistory': 'Sample sessions only',
  'pulse.reviewHistory': 'Reset the demo to restore the original samples.',
  'pulse.automaticHint': 'Simulate a session while the demo AirPods are in use.',
  'pulse.deleteAsk': 'Remove this sample from the demo?',
});

const handlePulse = (() => {
  const limit = 900;
  let id, active, timer, visible = false;
  let automatic = false, windowSeconds = 60, sessionScale = false;
  // Generate one fictional point per second from elapsed time. A hidden demo
  // needs no timer or backlog of events to resume at the correct position.
  function trace(first, seconds, base) {
    const points = Array.from({length: seconds + 1}, (_, i) => ({
      time: first + i * 1000,
      bpm: Math.round(base + 5 * Math.sin(i / 14 + base) + 3 * Math.sin(i / 4) + Math.sin(i * 1.3)),
    }));
    const values = points.map(p => p.bpm);
    return {key: first, first, last: points.at(-1).time, coveredMs: seconds * 1000,
      count: points.length, low: Math.min(...values), high: Math.max(...values),
      mean: Math.round(values.reduce((sum, v) => sum + v, 0) / values.length), points};
  }
  const now = Date.now();
  const sessions = [[3, 245, 72], [28, 490, 86], [47, 360, 69], [78, 635, 78]]
    .map(([hours, seconds, base]) => trace(now - hours * 3600000, seconds, base));
  const library = () => {
    if (id) send({type:'pulseLibrary', id, failed:false, sessions: id === 'pro'
      ? sessions.map(({key, first, last, count, mean}) => ({key, first, last, count, mean})) : []});
  };
  function refresh(finish = false) {
    clearTimeout(timer);
    const elapsed = active ? Math.max(0, Math.floor((Date.now() - active.first) / 1000)) : 0;
    let sample = active && trace(active.first, Math.min(limit, elapsed), 75);
    if (sample && (finish || elapsed >= limit || attached !== 'pro' || !state?.ready)) {
      sessions.unshift(sample);
      sample = active = null;
      library();
    }
    if (!id) return;
    const recording = id === 'pro' && !!active;
    send({type:'pulseLive', id, recording, automatic: id === 'pro' && automatic,
      windowSeconds, sessionScale, trace: recording ? sample : null, notice:null});
    if (recording && visible && !document.hidden) timer = setTimeout(refresh, 1000);
  }
  new IntersectionObserver(([entry]) => {
    visible = entry.isIntersecting;
    if (active && id) refresh();
  }).observe(document.documentElement);
  document.addEventListener('visibilitychange', () => { if (active && id) refresh(); });

  return c => {
    if (c.type === 'watchPulse') {
      id = c.id;
      refresh();
      library();
      return true;
    }
    if (['connect','reconnect','disconnect','cancel'].includes(c.type) && active) refresh(true);
    if (id !== 'pro' || c.id !== id) return false;
    const key = c.positionMs;
    const saved = () => sessions.find(s => s.key === key);
    switch (c.type) {
      case 'startPulse':
        if (!active && attached === id && state?.ready) active = {first:Date.now(), auto:false};
        refresh();
        break;
      case 'endPulse':
        refresh(true);
        break;
      case 'setAutomaticPulse':
        automatic = c.value;
        if (automatic && !active && attached === id && state?.ready && Object.values(state.ear).includes('inEar'))
          active = {first:Date.now(), auto:true};
        refresh(!automatic && active?.auto);
        break;
      case 'setPulseChart':
        if (c.name === 'window') windowSeconds = c.value;
        if (c.name === 'scale') sessionScale = c.value;
        refresh();
        break;
      case 'readPulse':
        send({type:'pulseDetail', id, key, request:c.request, trace:saved() ?? null});
        break;
      case 'readPulseWindow':
        send({type:'pulseWindow', id, key, request:c.request,
          points:saved()?.points.filter(p => p.time >= c.windowStartMs && p.time <= c.windowEndMs) ?? null});
        break;
      case 'deletePulse': {
        const index = sessions.findIndex(s => s.key === key);
        if (index !== -1) sessions.splice(index, 1);
        library();
        break;
      }
      default: return false;
    }
    return true;
  };
})();

let tourMode = 'stereo', yaw = 0, pitch = 0, lastPose = 0;
const pose = () => send({type:'spotifyPose',id:attached,yaw,pitch});
const center = () => {yaw=pitch=0;pose();};
document.addEventListener('pointermove',e=>{
  if(tourMode!=='tracked' || !attached || !state?.ready || performance.now()-lastPose<16)return;
  lastPose=performance.now();
  yaw=Math.round(115*(e.clientX/innerWidth-.5));
  pitch=Math.round(35*(.5-e.clientY/innerHeight));
  pose();
},{passive:true});
const tourCommand = c => {
  if (handlePulse(c)) return true;
  switch(c.type){
    case 'disconnect': case 'connect': case 'reconnect':
      tourMode='stereo';sendSpatial();return false;
    case 'spotifySpatialMode':
      if( !['stereo','fixed','tracked'].includes(c.name) || c.id!==attached )return true;
      tourMode=c.name;sendSpatial();center();
      if(c.name==='tracked') parent({hint:'pose'});
      return true;
    case 'spotifySpatialCenter':
      center();return true;
    case 'setTrayArtwork':
      prefs.largeTrayArtwork=c.value;
      send({type:'prefs',largeTrayArtwork:c.value});return true;
    case 'setOverviewPlayer':
      prefs.hideOverviewPlayer=!c.value;
      send({type:'prefs',hideOverviewPlayer:!c.value});return true;
    case 'setMaxFinish':
      prefs.maxFinishes={...prefs.maxFinishes,[c.id]:c.value};
      send({type:'prefs',maxFinishes:prefs.maxFinishes});return true;
    case 'setStemModes': {
      const entry=devices.find(d=>d.id===c.id);
      if(entry && c.modes?.length>=2){entry.stemModes=c.modes;publish();}
      return true;
    }
    case 'setPressSpeed':
    case 'setHoldDuration':
    case 'setToneVolume':{
      const key=c.type.charAt(3).toLowerCase()+c.type.slice(4);
      if(state && input()){
        state[key]=input().saved[key]=c.value;
        send({type:'settings',settings:{[key]:c.value}});
      }
      return true;
    }
  }
  return false;
};
