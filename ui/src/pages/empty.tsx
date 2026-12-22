import { createConnectionDisclosure } from '../components/connectionCheck';
import { setText } from '../dom';
import { t } from '../i18n';
import { isPairside } from '../host';
import { store } from '../state';
import { LegalFoot } from './legal';
import { PairingCard } from './pairGuide';
import type { Ctx, Page } from './page';

export const createEmpty = (ctx: Ctx): Page => {
  const legal = LegalFoot(ctx);
  if (isPairside) {
    const pairing = PairingCard(ctx);
    let heading!: HTMLHeadingElement;
    let body!: HTMLParagraphElement;
    const prefs = <button class="wp-link" type="button" l:text="nav.preferences" onclick={() => ctx.go('windows')} /> as HTMLButtonElement;
    const help = <button class="wp-link" type="button" l:text="diagnostics.title" onclick={() => ctx.go('advanced', 'diagnostics')} /> as HTMLButtonElement;
    return {
      el: (<div class="wp-page wp-pair-page wp-pair-page--empty">
        <header class="wp-pair-heading">
          <h1 class="wp-detail-heading" tabindex="-1" ref={heading} l:text="pair.welcome" />
          <p ref={body} />
        </header>
        {pairing.el}
        <div class="wp-pair-links">{prefs}{help}{legal.link}</div>
      </div>) as HTMLDivElement,
      initialFocus: heading,
      leave: pairing.reset,
      returnFocus: from => from === 'windows' ? prefs : from === 'advanced' ? help : legal.link,
      sections: { firstRun: pairing.motion, title: () => {
        pairing.motion();
        setText(body, t(store.desktopOnly ? 'setup.desktopOnly' : 'pair.welcomeHint'));
      } },
    };
  }
  const check = createConnectionDisclosure();
  const pairing = PairingCard(ctx, 'openBluetoothSettings');
  let heading!: HTMLHeadingElement;
  let body!: HTMLParagraphElement;
  const el = (
    <div class="wp-page wp-pair-page wp-pair-page--empty">
      <header class="wp-pair-heading">
        <h1 class="wp-detail-heading" tabindex="-1" ref={heading} l:text="empty.title" />
        <p ref={body} />
      </header>
      {pairing.el}
      {check.el}
      {legal.el}
    </div>
  ) as HTMLDivElement;

  return {
    el, initialFocus: heading,
    leave() { check.leave(); pairing.reset(); }, returnFocus: () => legal.link,
    sections: {
      connectionCheck: check.paint,
      firstRun: pairing.motion,
      title: () => {
        pairing.motion();
        setText(body, t(store.desktopOnly ? 'setup.desktopOnly' : 'empty.body'));
      },
    },
  };
};
