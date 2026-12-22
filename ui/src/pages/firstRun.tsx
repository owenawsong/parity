import { createSwitch } from '../components/common';
import { setAttr, setChecked, setHidden, setText } from '../dom';
import { deviceArtwork, overviewMotion, setArtworkVideo } from '../hardwareArt';
import { isPairside, post } from '../host';
import { t } from '../i18n';
import { Icon } from '../icons';
import { current, store } from '../state';
import type { Ctx, Page } from './page';
import { guideImage } from './pairGuide';
import openCase from '../assets/guide/pro3-angle.webp';

// Play just the opening of the real case reveal, then hold the first open pose.
// The welcome screen never starts a discovery loop or an audio session.
function welcomeCase() {
  const still = guideImage(), left = guideImage(), right = guideImage();
  const pair = <div class="wp-welcome__buds">{left}{right}</div> as HTMLDivElement;
  const scene = <div class="wp-welcome__product" aria-hidden="true">{still}</div> as HTMLDivElement;
  const motion = overviewMotion('AirPods Pro 3').waiting;
  const reduce = matchMedia('(prefers-reduced-motion: reduce)');
  let movie: HTMLVideoElement | undefined;
  let shown = false;
  const leave = () => {
    if (!movie) return;
    const previous = movie;
    movie = undefined;
    previous.pause();
    previous.remove();
    previous.removeAttribute('src');
    previous.load();
    still.src = openCase;
    still.hidden = false;
    reduce.removeEventListener('change', leave);
    document.removeEventListener('visibilitychange', leave);
  };
  const render = () => {
    // Show the Windows pair, never a Pro 3 case in place of someone's Max.
    const device = current();
    const art = device && device.model !== 'AirPods Pro 3'
      ? deviceArtwork(device, false, store.maxFinishes[device.id]) : null;
    if (art?.left && art.right && !art.headphone) {
      leave();
      setAttr(left, 'src', art.left);
      setAttr(right, 'src', art.right);
      if (!pair.parentElement) scene.replaceChildren(pair);
      return;
    }
    if (!still.parentElement) scene.replaceChildren(still);
    if (art?.headphone || art?.case) {
      leave();
      setAttr(still, 'src', art.headphone ?? art.case!);
      return;
    }
    if (movie && (store.reduceMotion || !store.windowVisible)) leave();
    if (movie) return;
    setHidden(still, false);
    setAttr(still, 'src', openCase);
    if (shown || !motion || store.reduceMotion || reduce.matches || document.hidden || !store.windowVisible) return;
    shown = true;
    const v = document.createElement('video');
    if (!v.requestVideoFrameCallback) return;
    movie = v;
    v.muted = true;
    v.playsInline = true;
    v.disablePictureInPicture = true;
    v.disableRemotePlayback = true;
    v.poster = motion.poster;
    setArtworkVideo(v, motion.intro);
    v.onerror = () => { if (movie === v) leave(); };
    still.src = motion.poster;
    scene.append(v);
    still.hidden = true;
    reduce.addEventListener('change', leave);
    document.addEventListener('visibilitychange', leave);
    const frame: VideoFrameRequestCallback = (_, { mediaTime }) => {
      if (movie !== v) return;
      if (mediaTime >= .94) { v.pause(); return; }
      if (mediaTime > .74) v.playbackRate = Math.max(.28, 1 - (mediaTime - .74) * 3.6);
      v.requestVideoFrameCallback(frame);
    };
    v.requestVideoFrameCallback(frame);
    void v.play().catch(() => { if (movie === v) leave(); });
  };
  return { scene, render, leave };
}

export const createFirstRun = (ctx: Ctx): Page => {
  // Reviewing the terms or abandoning setup must not alter Windows sign-in.
  let startupDraft: boolean | undefined;
  const startup = createSwitch('frStartupTitle', value => { startupDraft = value; });
  startup.input.id = 'frStartup';
  startup.input.setAttribute('aria-describedby', 'frStartupInfo');
  const product = welcomeCase();
  let readTerms!: HTMLButtonElement, intro!: HTMLParagraphElement;
  let deviceName!: HTMLElement, start!: HTMLButtonElement;
  const describe = () => {
    const device = current();
    const known = isPairside && !store.desktopOnly && !store.adapterUnsupported && !store.restartPending && device;
    setHidden(deviceName, !known);
    setText(deviceName, known ? device.name : '');
    deviceName.title = known ? device.name : '';
    setText(intro, t(isPairside && store.desktopOnly ? 'firstRun.desktopOnly'
      : store.adapterUnsupported ? 'adapter.title'
      : store.restartPending ? 'restart.body'
      : known ? device.conn === 'connected' ? 'status.connected' : 'pair.detected' : 'firstRun.body'));
    setText(start, t(known ? 'firstRun.open' : 'firstRun.agree'));
  };
  const el = (
    <div class="wp-page wp-welcome">
      <div class="wp-welcome__content">
        {product.scene}
        <div class="wp-welcome__setup">
          <header class="wp-welcome__intro">
            <h1 class="wp-welcome__heading" l:text="firstRun.title" />
            <div class="wp-welcome__description" role="status">
              <strong ref={deviceName} hidden />
              <p ref={intro} />
            </div>
          </header>
          <div class="wp-welcome__startup">
            <label for="frStartup" class="wp-welcome__choice">
              <span id="frStartupTitle" class="wp-row__title" l:text="windows.startup" />
              <span id="frStartupInfo" l:text={isPairside ? 'firstRun.quietStart' : 'firstRun.trayDesc'} />
            </label>
            {startup.el}
          </div>
          <button type="button" class="wp-welcome__start wp-btn wp-btn--primary wp-btn--block"
            ref={start} onclick={() => {
              if (!store.firstRun) return;
              store.firstRun = false;
              if (startupDraft !== undefined && startupDraft !== store.startup) {
                store.startup = startupDraft;
                post({ type: 'setStartup', value: startupDraft });
              }
              startupDraft = undefined;
              post({ type: 'getStarted' });
              ctx.update('page');
            }} />
          <section class="wp-disclaimer" aria-labelledby="frLegalTitle">
            <details>
              <summary id="frLegalTitle"><span l:text="legal.firstRunTitle" /><Icon name="chevron-down" /></summary>
              <p l:text="legal.firstRunBody" />
            </details>
            <button type="button" class="wp-link" l:text="legal.readTerms" ref={readTerms} onclick={() => ctx.go('legal')} />
          </section>
        </div>
      </div>
    </div>
  ) as HTMLDivElement;
  deviceName.dir = 'auto';
  return {
    el, leave: product.leave,
    sections: {
      title: describe,
      hero: () => { product.render(); describe(); },
      firstRun: () => {
        setChecked(startup.input, startupDraft ?? store.startup);
        if (store.reduceMotion) product.leave();
      },
    },
    returnFocus: () => readTerms,
  };
};
