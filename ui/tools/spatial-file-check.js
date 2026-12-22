async () => {
  const rate = 48000;
  async function check(channels, mask) {
    // Play an actual WAVEFORMATEXTENSIBLE file through the normal media-element
    // decoder. A synthetic AudioBuffer alone can't detect a stereo fold-down here.
    const slot = .42;
    const frames = Math.round(rate * channels * slot);
    const wav = new ArrayBuffer(68 + frames * channels * 2);
    const view = new DataView(wav);
    const u16 = (at, x) => view.setUint16(at, x, true);
    const u32 = (at, x) => view.setUint32(at, x, true);
    const id = (at, key) => [...key].forEach((char, i) => view.setUint8(at+i, char.charCodeAt(0)));
    id(0, 'RIFF'); u32(4, wav.byteLength - 8); id(8, 'WAVE');
    id(12, 'fmt '); u32(16, 40); u16(20, 0xfffe); u16(22, channels);
    u32(24, rate); u32(28, rate * channels * 2); u16(32, channels * 2); u16(34, 16);
    u16(36, 22); u16(38, 16); u32(40, mask);
    new Uint8Array(wav, 44, 16).set([1,0,0,0,0,0,16,0,128,0,0,170,0,56,155,113]);
    id(60, 'data'); u32(64, wav.byteLength - 68);
    let seed = 104;
    for (let i = 0; i < frames; i++) {
      const ch = Math.floor(i / Math.round(slot * rate));
      seed = (Math.imul(1664525, seed) + 1013904223) >>> 0;
      const sample = ch === 3 ? Math.sin(2 * Math.PI * 60 * i / rate) : seed / 2147483648 - 1;
      view.setInt16(68 + (i * channels + ch) * 2, sample * 3000, true);
    }

    const stage = new pairside.SpatialStage();
    const split = stage.spatialMix.connect(stage.context.createChannelSplitter(2));
    const meters = [0, 1].map(ear => {
      const meter = new AnalyserNode(stage.context, { fftSize: 2048 });
      split.connect(meter, ear);
      return meter;
    });
    await stage.context.resume();
    let ended = false;
    await stage.play(new File([wav], 'speakers.wav', {type:'audio/wav'}), () => { ended = true; },
      () => { throw Error('Edge could not decode the surround fixture'); });
    const levels = Array.from({length: channels}, () => [0, 0]);
    const samples = new Float32Array(2048);
    const start = performance.now();
    try {
      while (!ended) {
        if (performance.now() - start > 12000) throw Error('Multichannel playback stalled');
        const now = stage.player.currentTime, slotNumber = Math.floor(now / slot), phase = now % slot;
        if (slotNumber < channels && phase > .13 && phase < slot - .08) {
          meters.forEach((meter, ear) => {
            meter.getFloatTimeDomainData(samples);
            for (const sample of samples) levels[slotNumber][ear] += sample * sample;
          });
        }
        await new Promise(resolve => setTimeout(resolve, 16));
      }
    } finally { stage.close(); }
    if (levels.some(ears => ears.some(v => v < .05))) throw Error('Missing surround channel: ' + JSON.stringify(levels));
    const balances = levels.map(([left, right]) => 10 * Math.log10(left / right));
    const [fl, fr, center, sub, backL, backR] = balances;
    const [sl,sr] = balances.slice(-2);
    if (channels === 8 && !(backL > 1 && backR < -1 && sl > backL + 1 && sr < backR - 1))
      throw Error('Expected discrete side and rear images: ' + balances.join(', '));
    if (!(fl > 2 && fr < -2 && sl > 1 && sr < -1 && Math.abs(center) < .25 && Math.abs(sub) < .25))
      throw Error('Expected separate front, center, LFE and surround images. Ear balances: ' + balances.join(', '));
    if (mask === 0x60f && !(sl > fl + 1 && sr < fr - 1))
      throw Error('Lost side separation in the 5.1 mix');
    return (channels === 8 ? '7.1' : mask === 0x3f ? '5.1 rear' : '5.1 side') + ' decoded-file ear balances: ' + balances.map(v => v.toFixed(2)).join(', ') + ' dB';
  }
  const results = [await check(8, 0x63f), await check(6, 0x60f), await check(6, 0x3f)];
  // Exercise the actual eight-channel tour graph, including its stereo comparison.
  const RealContext = window.AudioContext;
  window.AudioContext = class extends OfflineAudioContext {
    constructor() { super(4, 48000 * 8, 48000); }
  };
  try {
    const tour = new pairside.SpatialStage();
    const ctx = tour.context;
    tour.master.disconnect();
    const lanes = ctx.createChannelMerger(4);
    for (const [path, offset] of [[tour.spatialMix, 0], [tour.referenceInput, 2]]) {
      const ears = path.connect(ctx.createChannelSplitter(2));
      for (const ear of [0,1]) ears.connect(lanes,ear,offset+ear);
    }
    lanes.connect(ctx.destination);
    await tour.play('tour', () => {}, () => {});
    const audio = await ctx.startRendering();
    tour.match.stop();
    function power(step, ch) {
      const data = audio.getChannelData(ch);
      let energy = 0;
      for (let i = step*rate; i < (step+1)*rate; i++) energy += data[i]**2;
      return energy;
    }
    for (const [step, sign] of [0,-1,-1,-1,1,1,1,0].entries()) {
      const l = power(step,0), r = power(step,1);
      if (!(l+r > .01 && power(step,2)+power(step,3) > .01))
        throw Error('Missing room tour step ' + step);
      const balance = 10*Math.log10(l/r);
      if (sign ? sign*balance < 1 : Math.abs(balance) > .25)
        throw Error('Misplaced tour speaker ' + step + ' balance ' + balance);
    }
    results.push('Speaker tour passed all 8 positions and dry comparison');
  } finally { window.AudioContext = RealContext; }
  return results;
}
