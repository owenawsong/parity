/* Shown instead of every AirPods page after a first install, since usbip-win2 works only after a Windows restart.
   "Restart now" asks for confirmation first because open work would be lost. */
import { setHidden } from '../dom';
import { post } from '../host';
import { Icon } from '../icons';
import type { Page } from './page';

export const createRestartNeeded = (): Page => {
  let body!: HTMLParagraphElement;
  let heading!: HTMLHeadingElement;
  let question!: HTMLParagraphElement;
  let actions!: HTMLDivElement;
  let confirm!: HTMLDivElement;
  let restart!: HTMLButtonElement;
  let cancel!: HTMLButtonElement;
  const asking = (on: boolean, focus = true): void => {
    setHidden(body, on);
    setHidden(actions, on);
    setHidden(question, !on);
    setHidden(confirm, !on);
    if (focus) (on ? cancel : restart).focus();
  };
  const el = (
    <div class="wp-page wp-setup-recovery-page">
      <div class="wp-setup-recovery wp-setup-recovery--restart" onkeydown={(event: KeyboardEvent) => {
        if (event.key === 'Escape' && !confirm.hidden) {
          event.stopPropagation();
          asking(false);
        }
      }}>
        <Icon name="power" class="wp-setup-recovery__icon" />
        <h1 class="wp-setup-recovery__title" tabindex="-1" ref={heading} l:text="restart.title" />
        <p class="wp-setup-recovery__body" l:text="restart.body" ref={body} />
        <p
          class="wp-setup-recovery__body"
          role="alert"
          hidden
          l:text="restart.confirm"
          ref={question}
        />
        <div class="wp-empty__actions" ref={actions}>
          <button
            type="button"
            class="wp-btn wp-btn--primary wp-btn--lg wp-btn--block"
            ref={restart}
            onclick={() => {
              asking(true);
            }}
          >
            <Icon name="power" />
            <span l:text="restart.now" />
          </button>
          <button
            type="button"
            class="wp-btn wp-btn--subtle"
            l:text="restart.later"
            onclick={() => {
              post({ type: 'close' });
            }}
          />
        </div>
        <div class="wp-empty__actions" hidden ref={confirm}>
          <button
            type="button"
            class="wp-btn wp-btn--primary wp-btn--lg wp-btn--block"
            l:text="restart.confirmRestart"
            onclick={() => {
              post({ type: 'restartWindows' });
            }}
          />
          <button
            type="button"
            class="wp-btn wp-btn--subtle"
            l:text="restart.cancel"
            ref={cancel}
            onclick={() => {
              asking(false);
            }}
          />
        </div>
      </div>
    </div>
  ) as HTMLDivElement;

  return { el, initialFocus: heading, sections: {}, leave: () => asking(false, false) };
};
