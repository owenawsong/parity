/* Shown instead of every AirPods page when the PC's only Bluetooth adapters aren't connected over USB (UART, SDIO;
   error B3), which WPods can't work with. */
import { setText } from '../dom';
import { createConnectionDisclosure } from '../components/connectionCheck';
import { post } from '../host';
import { t } from '../i18n';
import { Icon } from '../icons';
import { LegalFoot } from './legal';
import type { Ctx, Page } from './page';

export const createUnsupported = (ctx: Ctx): Page => {
  const legal = LegalFoot(ctx);
  const check = createConnectionDisclosure();
  let heading!: HTMLHeadingElement;
  let body!: HTMLParagraphElement;
  let toLanguage!: HTMLButtonElement;
  const el = (
    <div class="wp-page wp-setup-recovery-page">
      <div class="wp-setup-recovery wp-setup-recovery--unsupported">
        <Icon name="bluetooth" class="wp-adapter-status" />
        <h1 class="wp-setup-recovery__title" tabindex="-1" ref={heading} l:text="adapter.title" />
        <p class="wp-setup-recovery__body" role="alert" ref={body} />
        <div class="wp-empty__actions">
          <button
            type="button"
            class="wp-btn wp-btn--primary wp-btn--block"
            onclick={() => {
              post({ type: 'openBluetoothSettings' });
            }}
          >
            <Icon name="bluetooth" />
            <span l:text="empty.openBluetooth" />
          </button>
        </div>
        {check.el}
        <button type="button" class="wp-btn wp-btn--subtle wp-setup-recovery__language" ref={toLanguage}
          onclick={() => ctx.go('language')}>
          <Icon name="globe" /><span l:text="lang.title" />
        </button>
      </div>
      {legal.el}
    </div>
  ) as HTMLDivElement;

  return {
    el, initialFocus: heading,
    // Hooked to the title section because every section reruns on a language change.
    sections: {
      connectionCheck: check.paint,
      title: () => {
        setText(body, t('adapter.body', { code: 'B3' }));
      },
    },
    leave: check.leave,
    returnFocus: (from) => (from === 'language' ? toLanguage : legal.link),
  };
};
