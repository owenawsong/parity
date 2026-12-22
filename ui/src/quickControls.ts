export const traySwitches = [
  { name: 'conversationAwareness', bit: 1, title: 'features.conversation', desc: 'features.conversationDesc', icon: 'conversation' },
  { name: 'personalizedVolume', bit: 2, title: 'features.personalizedVolume', desc: 'features.personalizedVolumeDesc', icon: 'speaker' },
  { name: 'earDetection', bit: 4, title: 'features.ear', desc: 'features.earDesc', icon: 'ear' },
] as const;
export const playerBit = 8;
export const spatialBit = 16;
export const volumeBit = 32;
export const defaultQuickControls = 1 | playerBit | spatialBit | volumeBit;

/** Ordered in the same sequence as the actual quick-control surface. */
export const quickControlChoices = [
  { bit: spatialBit, title: 'nav.spatialAudio', icon: 'spatial-room' },
  ...traySwitches,
  { bit: playerBit, title: 'media.title', icon: 'play' },
  { bit: volumeBit, title: 'quick.volume', icon: 'speaker' },
] as const;
