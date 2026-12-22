// Selected-pair simulation. This fragment runs only inside the browser demo host,
// before the host connects its initial device. Baselines mirror Core/Models.cs.
const baseEarbuds = ['earDetection', 'micSide'];
const pressControls = ['pressSpeed', 'holdDuration', 'toneVolume'];
const thirdGen = [...baseEarbuds, ...pressControls];
const fourthGen = [...thirdGen, 'personalizedVolume', 'sleepDetection'];
const fourthGenAnc = [...fourthGen, 'listeningMode', 'adaptive', 'conversationAwareness', 'oneBudAnc'];
const proSecondGen = [...fourthGenAnc, 'allowOff', 'hearingAid', 'mediaAssist'];
const maxFirstGen = ['earDetection', ...pressControls, 'listeningMode', 'singleBattery'];
const demoPairs = {
  pro3: ['AirPods Pro 3', 'pro', [...proSecondGen, 'heartRate'], true],
  pro2: ['AirPods Pro 2', 'pro', proSecondGen, true],
  pro1: ['AirPods Pro 1', 'pro', [...thirdGen, 'listeningMode', 'oneBudAnc'], false],
  airpods5: ['AirPods 5', 'airpods4', fourthGenAnc, true],
  'airpods4-anc': ['AirPods 4 (ANC)', 'airpods4', fourthGenAnc, true],
  airpods4: ['AirPods 4', 'airpods4', fourthGen, true],
  airpods3: ['AirPods 3', 'airpods3', thirdGen, false],
  airpods2: ['AirPods 2', 'airpods', baseEarbuds, false],
  airpods1: ['AirPods 1', 'airpods', baseEarbuds, false],
  max1: ['AirPods Max 1', 'max', maxFirstGen, false],
  max2: ['AirPods Max 2', 'max', [...maxFirstGen, 'adaptive', 'conversationAwareness', 'personalizedVolume', 'sleepDetection'], true],
};
const maxUsbFinishes = ['starlight', 'midnight', 'blue', 'purple', 'orange'];
const maxOriginalFinishes = ['silver', 'space-gray', 'sky-blue', 'green', 'pink', ...maxUsbFinishes];
const requestedPair = window.__pair;
const selectedPair = Object.hasOwn(demoPairs, requestedPair?.model) ? requestedPair.model : 'pro3';
const validFinishes = selectedPair === 'max1' ? maxOriginalFinishes : selectedPair === 'max2' ? maxUsbFinishes : [];
const selectedFinish = validFinishes.includes(requestedPair?.finish) ? requestedPair.finish : validFinishes[0];

if (selectedPair !== 'pro3') {
  const [model, art, capabilities, stereoMicSupported] = demoPairs[selectedPair];
  const single = capabilities.includes('singleBattery');
  // The demo uses fixed sample charges for reproducibility. Max reports only one
  // battery, and its model and finish pick the shipped local artwork catalog.
  const battery = single
    ? { left: null, right: null, case: null, headphone: { pct: 78, charging: false } }
    : { ...deviceList[0].battery };
  const selected = { name: model, model, art, caps: capabilities, battery, stereoMicSupported };
  Object.assign(deviceList[0], selected);
  Object.assign(devices[0], selected, {
    saved: {
      ...settings,
      listeningMode: capabilities.includes('adaptive') ? 'adaptive' :
        capabilities.includes('listeningMode') ? 'transparency' : 'off',
    },
    stemModes: capabilities.includes('listeningMode') ? ['noiseCancellation', 'transparency'] : [],
  });
  devices[0].host.disableHandsFree = stereoMicSupported;
  // The default sample has two remembered pairs. A deliberately selected model
  // has exactly one, so the UI doesn't imply the visitor owns another pair.
  deviceList.splice(1);
  devices.splice(1);
  if (selectedFinish) prefs.maxFinishes = { pro: selectedFinish };
}

// Only the on-page mode control sets an initial listening mode. Never let a
// stale selection switch on Adaptive or Off for an incompatible profile.
const pickedMode=requestedPair?.listening;
const supported=devices[0].caps;
if (supported.includes('listeningMode') && (
    ['transparency','noiseCancellation'].includes(pickedMode) ||
    pickedMode==='adaptive' && supported.includes('adaptive') ||
    pickedMode==='off' && !supported.includes('allowOff'))) {
  devices[0].saved.listeningMode=pickedMode;
}

const modelCommandBlocked = command => {
  if (selectedPair === 'pro3') return false;
  const device = devices.find(entry => entry.id === (command.id ?? attached));
  const has = capability => device?.caps.includes(capability) === true;
  const supportsMode = mode => has('listeningMode') && (
    mode === 'noiseCancellation' || mode === 'transparency' ||
    (mode === 'adaptive' && has('adaptive')) ||
    (mode === 'off' && (!has('allowOff') || state?.allowOff === true))
  );
  switch (command.type) {
    case 'setListeningMode':
      return !supportsMode(command.mode);
    case 'setAdaptiveStrength':
      return !has('adaptive');
    case 'setStemModes':
      return !Array.isArray(command.modes) || !command.modes.every(supportsMode);
    case 'setMicSide':
      return !has('micSide');
    case 'setPressSpeed':
      return !has('pressSpeed');
    case 'setHoldDuration':
      return !has('holdDuration');
    case 'setToneVolume':
      return !has('toneVolume');
    case 'setToggle':
      return !has(command.name);
    case 'setHeartRate':
    case 'watchPulse':
    case 'startPulse':
    case 'endPulse':
    case 'setAutomaticPulse':
    case 'setPulseChart':
    case 'readPulse':
    case 'readPulseWindow':
    case 'deletePulse':
      return !has('heartRate');
    case 'watchCaseFinder':
      return has('singleBattery');
    case 'setMaxFinish':
      return !has('singleBattery') || !validFinishes.includes(command.value);
    default:
      return false;
  }
};
