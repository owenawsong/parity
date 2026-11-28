import { PairSteps } from '../components/common';
import { createConnectionDisclosure } from '../components/connectionCheck';
import { setText } from '../dom';
import { bindAttr, t } from '../i18n';
import { Art, Icon } from '../icons';
import { isPairside, post } from '../host';
import { store } from '../state';
import { LegalFoot } from './legal';
import { PairingCard } from './pairGuide';
import type { Ctx, Page } from './page';

export const createEmpty = (ctx: Ctx): Page => {
  const legal = LegalFoot(ctx);
  const check = createConnectionDisclosure();
  if (isPairside) {
    const pairing = PairingCard(ctx);
    let body!: HTMLParagraphElement;
    const prefs = <button class="wp-link" type="button" l:text="nav.preferences" onclick={() => ctx.go('windows')} /> as HTMLButtonElement;
    return {
      el: (<div class="wp-page wp-pair-page wp-pair-page--empty">
        <header class="wp-pair-heading">
          <h1 class="wp-detail-heading" l:text="pair.welcome" />
          <p ref={body} />
        </header>
        {pairing.el}
        {check.el}
        <div class="wp-pair-links">{prefs}{legal.el}</div>
      </div>) as HTMLDivElement,
      leave: () => { check.leave(); pairing.reset(); },
      returnFocus: from => from === 'windows' ? prefs : legal.link,
      sections: { connectionCheck: check.paint, title: () => setText(body, t(store.desktopOnly ? 'setup.desktopOnly' : 'pair.welcomeHint')) },
    };
  }
  const art = Art({ model: 'empty', class: 'wp-empty__art' });
  bindAttr(art, 'aria-label', 'art.empty');
  let body!: HTMLParagraphElement;
  const el = (
    <div class="wp-page">
      <div class="wp-empty">
        {art}
        <h1 class="wp-empty__title" l:text="empty.title" />
        <p class="wp-empty__body" ref={body} />
        <div class="wp-empty__actions">
          <button
            type="button"
            class="wp-btn wp-btn--primary wp-btn--lg wp-btn--block"
            onclick={() => {
              post({ type: 'openBluetoothSettings' });
            }}
          >
            <Icon name="bluetooth" />
            <span l:text="empty.openBluetooth" />
          </button>
        </div>
        <PairSteps />
        {check.el}
      </div>
      {legal.el}
    </div>
  ) as HTMLDivElement;

  return {
    el, leave: check.leave, returnFocus: () => legal.link,
    sections: {
      connectionCheck: check.paint,
      title: () => setText(body, t(store.desktopOnly ? 'setup.desktopOnly' : 'empty.body')),
    },
  };
};
