import { PairSteps } from '../components/common';
import { setHidden } from '../dom';
import { isPairside, post } from '../host';
import { Icon } from '../icons';
import type { Ctx, Page } from './page';

export const PairingCard = (ctx: Ctx) => {
  let after!: HTMLParagraphElement;
  const el = (
    <div class="wp-pair-card">
      {PairSteps()}
      <div class="wp-pair-card__footer">
        <p class="wp-pair-card__after" role="status" ref={after} l:text="pair.afterWindows" hidden />
        <button type="button" class="wp-btn wp-btn--primary" onclick={() => {
          ctx.beginPairing();
          setHidden(after, false);
          post({ type: 'openAddDevice' });
        }}>
          <Icon name="bluetooth" /><span l:text="pair.addDevice" />
        </button>
      </div>
    </div>
  ) as HTMLDivElement;
  return { el, reset: () => setHidden(after, true) };
};

export const createPairGuide = (ctx: Ctx): Page => {
  if (isPairside) {
    const pairing = PairingCard(ctx);
    const help = <button type="button" class="wp-link" l:text="pair.help"
      onclick={() => ctx.go('advanced', 'diagnostics')} /> as HTMLButtonElement;
    return {
      el: (<div class="wp-page wp-pair-page">
        {pairing.el}
        <div class="wp-pair-links">{help}</div>
      </div>) as HTMLDivElement,
      sections: {},
      leave: pairing.reset,
      returnFocus: from => from === 'advanced' ? help : null,
    };
  }
  const el = (
    <div class="wp-page wp-pair-page">
      <div class="wp-empty">
        <PairSteps />
        <div class="wp-empty__actions">
          <button
            type="button"
            class="wp-btn wp-btn--primary wp-btn--lg"
            onclick={() => {
              post({ type: 'openAddDevice' });
            }}
          >
            <Icon name="bluetooth" />
            <span l:text="pair.addDevice" />
          </button>
        </div>
      </div>
    </div>
  ) as HTMLDivElement;

  return { el, sections: {} };
};
