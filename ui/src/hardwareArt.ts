import type { Art } from './protocol';

const imported = window.parityArtwork;
const localHardware = imported ? { ...AIRPODS_LOCAL_ART, ...imported.hardware } : AIRPODS_LOCAL_ART;
// A pack may cover just one pair. Retain the other catalog entries, but
// never cover a custom still with a different set's animation.
const mergedPopups = () => {
  if (!imported) return AIRPODS_LOCAL_POPUPS;
  const models = { ...AIRPODS_LOCAL_POPUPS };
  for (const key of Object.keys(imported.hardware)) delete models[key];
  return { ...models, ...imported.popups };
};
export const popupArtwork = mergedPopups();
export const hasImportedArtwork = !!imported;

export function setArtworkVideo(video: HTMLVideoElement, source: string) {
  if (video.getAttribute('src') === source && !video.error) return;
  if (source.startsWith('https://art.pairside/')) video.crossOrigin = 'anonymous';
  else video.removeAttribute('crossorigin');
  video.src = source;
}

const lightningFinishes = [
  { id: 'silver', label: 'Silver', key: 'AirPods Max 1' },
  { id: 'space-gray', label: 'Space Gray', key: 'max:space-gray' },
  { id: 'sky-blue', label: 'Sky Blue', key: 'max:sky-blue' },
  { id: 'green', label: 'Green', key: 'max:green' },
  { id: 'pink', label: 'Pink', key: 'max:pink' },
] as const;

const usbFinishes = [
  { id: 'starlight', label: 'Starlight', key: 'AirPods Max 2' },
  { id: 'midnight', label: 'Midnight', key: 'max:midnight' },
  { id: 'blue', label: 'Blue', key: 'max:blue' },
  { id: 'purple', label: 'Purple', key: 'max:purple' },
  { id: 'orange', label: 'Orange', key: 'max:orange' },
] as const;

const originalMaxFinishes = [...lightningFinishes, ...usbFinishes];

export const headphoneFinishes = (model?: string) => {
  const finishes = model === 'AirPods Max 1' ? originalMaxFinishes : model === 'AirPods Max 2' ? usbFinishes : [];
  return finishes.filter(finish => localHardware && Object.hasOwn(localHardware, finish.key));
};

export const finishArtworkKey = (model: string, finish?: string): string => {
  const key = model === 'AirPods Max' && !imported?.hardware[model] ? 'AirPods Max 1' : model;
  return finish ? headphoneFinishes(key).find(option => option.id === finish)?.key ?? key : key;
};

export const hardwareArt = (model?: string, bundledOnly = false, finish?: string): HardwareArtwork | null => {
  const key = model && finishArtworkKey(model, finish);
  if (key && !bundledOnly && localHardware && Object.hasOwn(localHardware, key)) return localHardware[key];
  if (model === 'AirPods Pro 3' && !bundledOnly && PRO3_HOME_ART) return PRO3_HOME_ART;
  return model && Object.hasOwn(AIRPODS_MODEL_ART, model) ? AIRPODS_MODEL_ART[model] : null;
};

const familyArtwork: Record<Art, string> = {
  airpods: 'AirPods 1',
  airpods3: 'AirPods 3',
  airpods4: 'AirPods 4',
  pro: 'AirPods Pro 2',
  max: 'AirPods Max 1',
};

// Fresh Windows pairings can lack a model number until the controls connect.
// Use the name only to pick representative artwork, never to assign features.
export function deviceArtwork(device: { model?: string; artModel?: string; art: Art; name: string }, bundledOnly = false,
  finish?: string): HardwareArtwork {
  const identified = hardwareArt(device.model, bundledOnly, finish) ?? hardwareArt(device.artModel, bundledOnly, finish);
  if (identified) return identified;

  const named = device.name.match(/\bAirPods\s+(?:(Pro|Max)\b(?:\s+\(?([1-3])(?:st|nd|rd)?\b)?|\(?([1-5])(?:st|nd|rd|th)?\b)/i);
  let representative = familyArtwork[device.art] ?? familyArtwork.airpods;
  if (named) {
    const [, family, generation, standard] = named;
    if (family?.toLowerCase() === 'max' && (device.art === 'airpods' || device.art === 'max')) {
      representative = generation === '2' ? 'AirPods Max 2' : familyArtwork.max;
    } else if (family?.toLowerCase() === 'pro' && (device.art === 'airpods' || device.art === 'pro')) {
      representative = `AirPods Pro ${generation ?? '2'}`;
    } else if (standard && (device.art === 'airpods' || (device.art === 'airpods4' && /[45]/.test(standard)))) {
      representative = standard === '4' && /\bANC\b|active noise cancellation/i.test(device.name)
        ? 'AirPods 4 (ANC)' : `AirPods ${standard}`;
    }
  }
  return hardwareArt(representative, bundledOnly, finish) ?? AIRPODS_MODEL_ART[familyArtwork.airpods];
}

export const overviewMotion = (key: string) => {
  const lookup = <T>(pack: Record<string, T> | undefined, catalog: Record<string, T> | null): T | null => {
    if (pack && Object.hasOwn(pack, key)) return pack[key];
    if (imported && Object.hasOwn(imported.hardware, key)) return null;
    return catalog && Object.hasOwn(catalog, key) ? catalog[key] : null;
  };
  return {
    waiting: lookup(imported?.waiting, AIRPODS_WAITING_MOTION),
    success: lookup(imported?.connections, AIRPODS_CONNECT_MOTION),
  };
};
