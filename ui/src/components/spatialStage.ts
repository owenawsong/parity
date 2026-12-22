import { SpatialLevelMatch } from './spatialLevelMatch';
import type { SpatialLevel, SpatialImmersion } from '../protocol';

const bearings = { left: -90, front: 0, right: 90, rear: 180 } as const;
export type ReferencePosition = keyof typeof bearings;
export type ReferenceSound = 'voice' | 'tap' | 'tour';

// Clockwise from the center, then a non-directional low frequency pulse.
// Every directional speaker receives the same two notes so timbre is a cue
// to position rather than an accidental property of the recording.
const tourChannels = [2, 1, 7, 5, 4, 6, 0, 3];
const stageRate = 48000;
function roomTour(ctx: AudioContext): AudioBuffer {
  const rate = 24000;
  const buffer = ctx.createBuffer(8, rate * tourChannels.length, rate);
  const note = new Float32Array(rate);
  let seed = 42;
  for (let i = 0; i < rate * .44; i++) {
    const time = i / rate;
    seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
    const click = (seed / 2147483648 - 1) * Math.exp(-time * 68);
    const env = Math.min(time / .004, 1) * Math.exp(-time * 17);
    const body = Math.sin(2 * Math.PI * 660 * time) + .28 * Math.sin(2 * Math.PI * 1554 * time);
    note[i] = env * (.21 * body + .19 * click);
  }
  tourChannels.forEach((channel, slot) => {
    const lane = buffer.getChannelData(channel);
    const start = rate * slot + 2400;
    for (let i = 0; i < rate * .44; i++) {
      if (channel === 3) {
        lane[start+i] = .31 * Math.sin(2 * Math.PI * 75 * i / rate) * Math.sin(Math.PI * i / (rate * .44)) ** 2;
      } else {
        lane[start+i] += note[i];
        lane[start+i+6000] += note[i] * .6;
      }
    }
  });
  return buffer;
}

type StageMode = 'stereo' | 'fixed' | 'tracked';
const frontDelays = new Map<number, Promise<number>>();

// An eight-channel count alone is ambiguous. Only route side and back pairs
// separately for a WAV that declares those positions explicitly.
export async function channelLayout(file: File): Promise<'7.1' | '5.1 rear' | '5.1' | null> {
  const data = new DataView(await file.slice(0, 65536).arrayBuffer());
  if (data.byteLength < 20 || data.getUint32(0) !== 0x52494646 || data.getUint32(8) !== 0x57415645) return null;
  const limit = Math.min(data.byteLength, data.getUint32(4, true) + 8);
  for (let offset = 12; offset + 8 <= limit;) {
    const length = data.getUint32(offset + 4, true);
    const start = offset + 8;
    if (start + length > limit) return null;
    if (data.getUint32(offset) === 0x666d7420) {
      if (length < 40 || data.getUint16(start, true) !== 0xfffe || data.getUint16(start + 16, true) < 22) return null;
      const channels = data.getUint16(start + 2, true), mask = data.getUint32(start + 20, true);
      if (channels === 8 && mask === 0x63f) return '7.1';
      if (channels === 6 && mask === 0x3f) return '5.1 rear';
      if (channels === 6 && mask === 0x60f) return '5.1';
      return null;
    }
    offset = start + length + (length & 1);
  }
  return null;
}

// Edge's HRTF convolution delays the spatial path by several milliseconds.
// Measure the center impulse once per output rate so crossfading never mixes
// a syllable with a second, late copy. This delay is shared by both dry ears.
function frontDelay(rate: number): Promise<number> {
  const cached = frontDelays.get(rate);
  if (cached) return cached;
  // Edge occasionally leaves the offline HRTF render pending indefinitely,
  // even with a running output clock. Fall back to its measured 48 kHz peak
  // for this audition. A late result can still calibrate subsequent plays.
  const fallback = 305 / stageRate;
  const measured = (async () => {
    const test = new OfflineAudioContext(2, Math.ceil(rate * .05), rate);
    const pulse = test.createBufferSource();
    pulse.buffer = test.createBuffer(1, 128, rate);
    pulse.buffer.getChannelData(0)[64] = 1;
    pulse.connect(new PannerNode(test, { panningModel: 'HRTF', positionZ: -1, rolloffFactor: 0 }))
      .connect(test.destination);
    pulse.start();
    const impulse = (await test.startRendering()).getChannelData(0);
    let peak = 64;
    for (let i = 64; i < impulse.length; i++)
      if (Math.abs(impulse[i]) > Math.abs(impulse[peak])) peak = i;
    return (peak - 64) / rate;
  })().catch(() => fallback);
  const bounded = new Promise<number>(resolve => {
    const timeout = window.setTimeout(() => resolve(fallback), 750);
    void measured.then(delay => {
      clearTimeout(timeout);
      frontDelays.set(rate, measured);
      resolve(delay);
    });
  });
  frontDelays.set(rate, bounded);
  return bounded;
}

// A short broadband tap gives the HRTF spectral detail to work with. The same
// tap repeats from one place, so a change in the music cannot imitate a turn.
function referenceTap(context: AudioContext): AudioBuffer {
  const rate = context.sampleRate;
  const buffer = context.createBuffer(1, Math.round(rate * .75), rate);
  const data = buffer.getChannelData(0);
  let seed = 107, low = 0;
  for (let n = 0; n < rate * .14; n++) {
    seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
    const noise = seed / 2147483648 - 1;
    low += .12 * (noise - low);
    const time = n / rate;
    const envelope = Math.min(time / .003, 1) * Math.exp(-time * 52);
    const wood = Math.sin(2 * Math.PI * 880 * time) + .25 * Math.sin(2 * Math.PI * 1800 * time);
    data[n] = envelope * (.22 * (noise - low) + .21 * wood);
  }
  return buffer;
}

export class SpatialStage {
  // Selecting the tour can start both cold loads without opening an output.
  // Playback awaits the same cached measurement and bundled module.
  static prepareTour(): void {
    void frontDelay(stageRate);
    void import('../assets/fixed-room.bin').catch(() => { /* Report at Play. */ });
  }

  readonly context = new AudioContext({ latencyHint: 'interactive', sampleRate: stageRate });
  private readonly dry = this.context.createGain();
  private readonly wet = this.context.createGain();
  private readonly master = this.context.createGain();
  private readonly referenceInput = new GainNode(this.context, { channelCount: 2, channelCountMode: 'explicit' });
  private readonly alignedDry = this.context.createDelay(.05);
  private readonly spatialMix = this.context.createGain();
  private readonly spatialTrim = this.context.createGain();
  private readonly match = new SpatialLevelMatch(this.context, this.alignedDry, this.spatialMix, this.spatialTrim);
  private readonly speakers: { angle: number; elevation: number; front: boolean; node: PannerNode }[] = [];
  private yaw = 0;
  private pitch = 0;
  private roll = 0;
  private reference: ReferencePosition = 'front';
  private readonly referenceGains = new Map<ReferencePosition, GainNode>();
  private sample?: AudioBufferSourceNode;
  private tourStart?: number;
  tourStep() {
    if (this.tourStart == null || this.closing) return null;
    // Read the clock once so a step boundary cannot separate the label from
    // the next wakeup. Delayed frames catch up to the audio automatically.
    const elapsed = Math.max(0, this.context.currentTime - this.tourStart);
    return {
      index: Math.floor(elapsed) % tourChannels.length,
      nextMs: 12 + 1000 * (1 - elapsed % 1),
    };
  }
  private player?: HTMLAudioElement;
  private url?: string;
  private closing = false;

  private mode: StageMode = 'fixed';
  private readonly fixedFront = new GainNode(this.context, { gain: 1 });
  private readonly trackedFront = new GainNode(this.context, { gain: 0 });

  private readonly reflections = this.context.createGain();
  private fileInput?: { split: ChannelSplitterNode; samples: Float32Array };
  private currentRoom?: { gain: GainNode; filters: ConvolverNode[] };

  constructor(private angle: 20 | 30 | 55 = 30, private level: SpatialLevel = 'boost',
              private immersion: SpatialImmersion = 'natural') {
    this.dry.gain.value = 0;
    this.wet.gain.value = this.trim();
    this.referenceInput.connect(this.alignedDry).connect(this.dry);
    this.spatialMix.connect(this.spatialTrim).connect(this.wet);
    this.dry.connect(this.master);
    this.wet.connect(this.master);
    this.master.gain.value = 0;
    // Trigger only above the loudest unprocessed stereo sample (master = .67).
    // Web Audio links its compressor across both ears. Undo its automatic
    // makeup gain so ordinary passages keep the level we just matched.
    const threshold = -2.6, ratio = 20;
    const guard = new DynamicsCompressorNode(this.context, { threshold, ratio, knee: 0, attack: 0, release: .075 });
    const makeupTrim = new GainNode(this.context, { gain: 10 ** (threshold * (1 - 1 / ratio) * .6 / 20) });
    this.master.connect(guard).connect(makeupTrim).connect(this.context.destination);
  }

  private speaker(angle: number, output: AudioNode, elevation = 0): PannerNode {
    const node = new PannerNode(this.context, { panningModel: 'HRTF', rolloffFactor: 0 });
    const [x, y, z] = this.direction(angle, elevation);
    node.positionX.value = x;
    node.positionY.value = y;
    node.positionZ.value = z;
    node.connect(output);
    this.speakers.push({ node, angle, elevation, front: output === this.trackedFront });
    return node;
  }

  private direction(angle: number, elevation: number): [number, number, number] {
    const a = (angle - this.yaw) * Math.PI / 180;
    const p = this.pitch * Math.PI / 180;
    const r = this.roll * Math.PI / 180;
    const e = elevation * Math.PI / 180;
    const forward = Math.cos(a) * Math.cos(e);
    const x = Math.sin(a) * Math.cos(e);
    const up = Math.sin(e) * Math.cos(p) - forward * Math.sin(p);
    return [x * Math.cos(r) - up * Math.sin(r), x * Math.sin(r) + up * Math.cos(r),
      -forward * Math.cos(p) - Math.sin(e) * Math.sin(p)];
  }

  private trim(): number {
    const db = this.level === 'matched' ? 0 : this.level === 'soft' ? -1.5 : 1.35;
    return 10 ** (db / 20);
  }

  setMode(mode: StageMode): void {
    this.mode = mode;
    const time = this.context.currentTime;
    this.dry.gain.setTargetAtTime(mode === 'stereo' ? 1 : 0, time, .015);
    this.wet.gain.setTargetAtTime(mode === 'stereo' ? 0 : this.trim(), time, .015);
    // Keep the last spatial path warm while comparing with the dry signal.
    if (mode === 'stereo') return;
    this.fixedFront.gain.setTargetAtTime(mode === 'fixed' ? 1 : 0, time, .012);
    this.trackedFront.gain.setTargetAtTime(mode === 'tracked' ? 1 : 0, time, .012);
  }

  configure(angle: 20 | 30 | 55 = 30, level: SpatialLevel = 'boost', immersion: SpatialImmersion = 'natural'): void {
    if (this.closing) return;
    if (level !== this.level) {
      this.level = level;
      if (this.mode !== 'stereo') this.wet.gain.setTargetAtTime(this.trim(), this.context.currentTime, .015);
    }
    if (this.angle === angle && this.immersion === immersion) return;
    this.angle = angle;
    this.immersion = immersion;
    if (!this.fileInput) return;
    this.updateRoom(this.fileInput.split, this.fileInput.samples);
    this.reflections.gain.setTargetAtTime(this.strength(), this.context.currentTime, .015);
    for (const source of this.speakers) {
      if (source.front) source.angle = Math.sign(source.angle) * angle;
    }
    this.pose(this.yaw, this.pitch, this.roll);
  }

  private strength(): number {
    return this.immersion === 'subtle' ? .4 : this.immersion === 'spacious' ? 1.6 : 1;
  }

  // Live Fixed captures, generated by tools/tests/spatial-render --export-fixed.
  // A stereo response per source preserves the path to the opposite ear. Never
  // normalize them separately or apply the room to discrete center/LFE/surrounds.
  private async frontPair(split: ChannelSplitterNode): Promise<void> {
    const bytes = (await import('../assets/fixed-room.bin')).default;
    if (this.closing) return;
    const samples = new Float32Array(bytes.buffer, bytes.byteOffset, bytes.byteLength / 4);
    this.fileInput = { split, samples };
    this.updateRoom(split, samples);
    this.fixedFront.connect(this.spatialMix);
    this.trackedFront.connect(this.spatialMix);
    this.reflections.gain.value = this.strength();
    this.reflections.connect(this.trackedFront);
    for (const channel of [0, 1])
      split.connect(this.speaker(channel ? this.angle : -this.angle, this.trackedFront), channel);
    this.connectReflections(split);
  }

  private updateRoom(split: ChannelSplitterNode, samples: Float32Array): void {
    const ctx = this.context;
    const frames = 2048;
    const room = this.immersion === 'subtle' ? 0 : this.immersion === 'spacious' ? 2 : 1;
    const slot = room * 3 + (this.angle === 20 ? 0 : this.angle === 55 ? 2 : 1);
    const peak = this.angle === 20 ? 20 : this.angle === 55 ? 15 : 18;
    const delay = Math.max(0, this.alignedDry.delayTime.value - peak / ctx.sampleRate);
    const previous = this.currentRoom;
    const gain = new GainNode(ctx, { gain: previous ? 0 : 1 });
    const filters: ConvolverNode[] = [];
    const align = new DelayNode(ctx, { maxDelayTime: .05, delayTime: delay });
    align.connect(gain).connect(this.fixedFront);
    for (const channel of [0, 1]) {
      const response = ctx.createBuffer(2, frames, ctx.sampleRate);
      const offset = (2 * slot + channel) * frames * 2;
      for (let ear = 0; ear < 2; ear++) {
        const data = response.getChannelData(ear);
        for (let i = 0; i < frames; i++) data[i] = samples[offset + i * 2 + ear];
      }
      const filter = new ConvolverNode(ctx, { buffer: response, disableNormalization: true });
      split.connect(filter, channel).connect(align);
      filters.push(filter);
    }
    this.currentRoom = { gain, filters };
    if (!previous) return;
    // Warm the new delay line before fading. Replacing an active convolver's
    // buffer directly would erase the current tail and interrupt the file.
    const start = ctx.currentTime + delay + .03;
    gain.gain.setTargetAtTime(1, start, .012);
    previous.gain.gain.setTargetAtTime(0, start, .012);
    window.setTimeout(() => {
      previous.gain.disconnect();
      for (const filter of previous.filters) split.disconnect(filter);
    }, 200);
  }

  private connectReflections(split: ChannelSplitterNode): void {
    const ctx = this.context;
    // File previews have a separate Web Audio graph. Feed only the front
    // channels to the moving reflections, never the 5.1 center, LFE or surrounds.
    const filtered = [0, 1].map(channel => split
      .connect(new BiquadFilterNode(ctx, { type: 'highpass', frequency: 230, Q: -3 }), channel)
      .connect(new BiquadFilterNode(ctx, { type: 'lowpass', frequency: 6300, Q: -3 })));
    for (const channel of [0, 1]) {
      const sign = channel ? 1 : -1;
      const side = this.speaker(sign * 75, this.reflections, 10);
      const rear = this.speaker(sign * 130, this.reflections);
      const reflect = (output: PannerNode, frames: number, mid: number, difference: number) => {
        const delay = new DelayNode(ctx, { maxDelayTime: .05, delayTime: frames / 48000 });
        filtered[channel].connect(new GainNode(ctx, { gain: (mid + difference) / 2 })).connect(delay);
        filtered[1 - channel].connect(new GainNode(ctx, { gain: (mid - difference) / 2 })).connect(delay);
        delay.connect(output);
      };
      reflect(side, channel ? 409 : 337, .08, .24);
      reflect(rear, channel ? 787 : 669, .055, -.16);
      reflect(rear, channel ? 1171 : 1061, .032, .09);
    }
  }

  pose(yaw: number, pitch: number, roll = 0): void {
    if (!Number.isFinite(yaw) || !Number.isFinite(pitch) || !Number.isFinite(roll)) return;
    this.yaw = yaw;
    this.pitch = pitch;
    this.roll = roll;
    const time = this.context.currentTime;
    // Smooth Cartesian directions. Signed headings on either side of 180°
    // describe neighboring positions, including after a manual recenter.
    for (const { node, angle, elevation } of this.speakers) {
      const [x, y, z] = this.direction(angle, elevation);
      node.positionX.setTargetAtTime(x, time, .014);
      node.positionY.setTargetAtTime(y, time, .014);
      node.positionZ.setTargetAtTime(z, time, .014);
    }
  }

  placeReference(position: ReferencePosition): void {
    this.reference = position;
    const time = this.context.currentTime;
    for (const [direction, gain] of this.referenceGains)
      gain.gain.setTargetAtTime(position === direction ? 1 : 0, time, .02);
  }

  async play(source: ReferenceSound | File, ended: () => void, failed: () => void): Promise<void> {
    const ctx = this.context;
    this.alignedDry.delayTime.value = await frontDelay(ctx.sampleRate);
    if (this.closing) return;
    if (typeof source !== 'string' || source === 'tour') {
      const layout = source === 'tour' ? '7.1' : await channelLayout(source);
      if (this.closing) return;
      let input: MediaElementAudioSourceNode | AudioBufferSourceNode;
      if (source === 'tour') {
        const tour = ctx.createBufferSource();
        tour.buffer = roomTour(ctx);
        tour.loop = true;
        input = tour;
      } else {
        const media = new Audio();
        this.player = media;
        media.onended = ended;
        media.onerror = failed;
        this.url = URL.createObjectURL(source);
        media.src = this.url;
        input = ctx.createMediaElementSource(media);
      }
      const wide = layout === '7.1';
      if (!wide) input.connect(this.referenceInput);
      // Apply Web Audio's speaker interpretation before splitting. Stereo has
      // silent surrounds, quad maps to the surrounds, and decoded 5.1 keeps
      // L/R/C/LFE/SL/SR. Folding to the stereo reference first loses this layout.
      const channels = wide ? 8 : 6;
      const surround = new GainNode(ctx, { channelCount: channels, channelCountMode: 'explicit', channelInterpretation: wide ? 'discrete' : 'speakers' });
      const split = input.connect(surround).connect(ctx.createChannelSplitter(channels));
      if (wide) {
        // Default 8→2 Web Audio conversion discards channels. Build the
        // comparison downmix explicitly to retain dialogue and both surrounds.
        const dry = ctx.createChannelMerger(2);
        for (const ear of [0, 1]) {
          for (const [channel, gain] of [[ear, 1], [2, Math.SQRT1_2], [4+ear, .5], [6+ear, .5]])
            split.connect(new GainNode(ctx, { gain }), channel).connect(dry, 0, ear);
        }
        dry.connect(this.referenceInput);
      }
      await this.frontPair(split);
      if (this.closing) return;
      const rear = wide ? 145 : layout === '5.1 rear' ? 135 : 110;
      const speakers = [[2, 0], [4, -rear], [5, rear]];
      if (wide) speakers.push([6, -90], [7, 90]);
      for (const [channel, angle] of speakers)
        split.connect(this.speaker(angle, this.spatialMix), channel);
      // LFE is an effects channel without a direction. Include it equally in
      // both ears and the comparison mix; standard 5.1 -> stereo omits it.
      const low = new BiquadFilterNode(ctx, { type: 'lowpass', frequency: 120, Q: Math.SQRT1_2 });
      const bass = split.connect(low, 3).connect(new GainNode(ctx, { gain: .5 }));
      bass.connect(this.referenceInput);
      const bassDelay = new DelayNode(ctx, { maxDelayTime: .05, delayTime: this.alignedDry.delayTime.value });
      bass.connect(bassDelay).connect(this.spatialMix);
      this.match.start(this.mode === 'tracked' ? -5 : 0);
      if (input instanceof AudioBufferSourceNode) {
        this.sample = input;
        const start = ctx.currentTime;
        this.sample.start(start);
        this.tourStart = start;
      } else await this.player!.play();
    } else {
      // decodeAudioData takes ownership of its buffer. Keep the bundled original
      // intact for the next audition, and leave closed sessions silent.
      const buffer = source === 'voice'
        ? await ctx.decodeAudioData((await import('../assets/reference-count.ogg')).default.slice().buffer)
        : referenceTap(ctx);
      if (this.closing) return;
      const sample = ctx.createBufferSource();
      this.sample = sample;
      sample.buffer = buffer;
      sample.loop = true;
      sample.connect(this.referenceInput);
      // Crossfade between stationary sources. Interpolating a single source
      // from directly ahead to behind would move it through the listener.
      for (const direction of Object.keys(bearings) as ReferencePosition[]) {
        const gain = ctx.createGain();
        this.referenceGains.set(direction, gain);
        gain.gain.value = direction === this.reference ? 1 : 0;
        sample.connect(gain);
        gain.connect(this.speaker(bearings[direction], this.spatialMix));
      }
      this.match.start(source === 'tap' ? 3 : -2);
      sample.start();
    }
    if (!this.closing) this.master.gain.setTargetAtTime(.67, ctx.currentTime, .012);
  }

  close(): void {
    if (this.closing) return;
    this.closing = true;
    this.match.stop();
    const media = this.player;
    if (media) media.onended = media.onerror = null;
    const release = () => {
      if (media) {
        media.pause();
        media.removeAttribute('src');
        media.load();
      }
      if (this.url) URL.revokeObjectURL(this.url);
      this.sample?.stop();
      void this.context.close().catch(() => {});
    };
    if (this.context.state === 'running') {
      const now = this.context.currentTime;
      this.master.gain.cancelAndHoldAtTime(now);
      this.master.gain.linearRampToValueAtTime(0, now + .012);
      window.setTimeout(release, 24);
    } else release();
  }
}
