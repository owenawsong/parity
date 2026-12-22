import { PairSteps } from '../components/common';
import { isPairside, post } from '../host';
import { Icon } from '../icons';
import { store } from '../state';
import type { Ctx, Page } from './page';
import front from '../assets/guide/pro3-front.webp';
import rear from '../assets/guide/pro2-rear.webp';
import max from '../assets/guide/max2-angle.webp';

export const guideImage = (src?: string) => {
  const image = new Image();
  image.alt = '';
  image.draggable = false;
  if (src) image.src = src;
  return image;
};

export const PairingCard = (ctx: Ctx, action: 'openAddDevice' | 'openBluetoothSettings' = 'openAddDevice') => {
  let after!: HTMLDivElement;
  const el = (
    <div class="wp-pair-card">
      <div class="wp-pair-art" aria-hidden="true">
        <span class="wp-pair-art__front">
          {guideImage(front)}
        </span>
        <span class="wp-pair-art__rear">
          {guideImage(rear)}
        </span>
        <span class="wp-pair-art__max">
          {guideImage(max)}
        </span>
      </div>
      {PairSteps()}
      <div class="wp-pair-card__footer">
        <button type="button" class="wp-btn wp-btn--primary" onclick={() => {
          if (isPairside) ctx.beginPairing();
          if (!after.firstChild) {
            after.append(<p l:text="pair.afterWindows" />, <p l:text="pair.retryHint" />);
            after.scrollIntoView({ block: 'nearest' });
          }
          post({ type: action });
        }}>
          <Icon name="bluetooth" /><span l:text={action === 'openAddDevice' ? 'pair.addDevice' : 'empty.openBluetooth'} />
        </button>
        <div class="wp-pair-card__after" role="status" ref={after} />
      </div>
    </div>
  ) as HTMLDivElement;
  el.classList.toggle('wp-pair-card--quiet', store.reduceMotion);
  return {
    el,
    reset: () => after.replaceChildren(),
    motion: () => el.classList.toggle('wp-pair-card--quiet', store.reduceMotion),
  };
};

export const createPairGuide = (ctx: Ctx): Page => {
  const pairing = PairingCard(ctx);
  const help = <button type="button" class="wp-link" l:text="pair.help"
    onclick={() => ctx.go('advanced', 'diagnostics')} /> as HTMLButtonElement;
  return {
    el: (<div class="wp-page wp-pair-page">
      {pairing.el}
      {isPairside ? <div class="wp-pair-links">{help}</div> : document.createDocumentFragment()}
    </div>) as HTMLDivElement,
    sections: { title: pairing.motion, firstRun: pairing.motion },
    leave: pairing.reset,
    returnFocus: from => from === 'advanced' ? help : null,
  };
};
