import { readCssTimeMs, setAttr, setHidden, setText } from '../dom';
import { t } from '../i18n';
import { Icon, Spinner } from '../icons';
import { deviceArtwork, finishArtworkKey } from '../hardwareArt';
import type { Offer } from '../protocol';
import { createPopupBatteries } from './batteries';
import { createPopupMotion } from './modelMotion';

type OfferView = {
  el: HTMLDivElement;
  connect: HTMLButtonElement;
  secondary: HTMLButtonElement;
  render: (offer: Offer, visible: boolean, separateBatteries: boolean, bundledOnly?: boolean, finish?: string) => void;
  stopMotion: () => void;
};

const SECONDARY_COPY = {
  offer: 'popup.notNow',
  connecting: 'popup.cancel',
  autoConnecting: 'popup.close',
  connected: 'popup.close',
  failed: 'popup.notNow',
} as const;

export const createOfferView = (o: {
  onConnect: (id: Offer['id'], state: Offer['state']) => void;
  onSecondary: (id: Offer['id'], state: Offer['state']) => void;
}): OfferView => {
  let name!: HTMLHeadingElement;
  let actionStatus!: HTMLParagraphElement;
  let subtitle!: HTMLSpanElement;
  let success!: HTMLSpanElement;
  let spinner!: HTMLSpanElement;
  let failure!: HTMLDivElement;
  let connect!: HTMLButtonElement;
  let secondary!: HTMLButtonElement;
  let artwork!: HTMLDivElement;
  let art: Element = document.createElement('div');
  let artModel = '';
  let stillCase: HTMLImageElement | undefined;
  const reducedMotion = matchMedia('(prefers-reduced-motion: reduce)');
  let previousState: Offer['state'] | null = null;
  let previousDevice: Offer['id'] | null = null;
  let incoming: Animation | undefined;
  const clearActionMotion = () => {
    incoming?.cancel();
    incoming = undefined;
  };
  reducedMotion.addEventListener('change', () => {
    if (reducedMotion.matches) {
      clearActionMotion();
    }
  });
  const motion = createPopupMotion();
  const batteries = createPopupBatteries();
  const guard = (button: HTMLButtonElement, action: (id: Offer['id'], state: Offer['state']) => void) => {
    let pressed: string | null | undefined;
    const key = () => previousDevice && previousState ? `${previousDevice}/${previousState}` : null;
    button.addEventListener('pointerdown', () => { pressed = key(); });
    button.addEventListener('pointercancel', () => { pressed = undefined; });
    button.addEventListener('keydown', event => {
      if (!event.repeat && (event.key === 'Enter' || event.key === ' ')) pressed = key();
    });
    button.addEventListener('click', () => {
      const origin = pressed === undefined ? key() : pressed;
      pressed = undefined;
      if (origin && origin === key() && previousDevice && previousState && !button.hidden) action(previousDevice, previousState);
    });
  };
  const el = (
    <div class="wp-popup__view wp-popup__offer">
      <div class="wp-popup__id wp-popup__offer-id">
        <h2 class="wp-popup__name" ref={name} />
      </div>
      <div class="wp-popup__device">
        <div class="wp-popup__artwork" ref={artwork}>
          {art}
        </div>
        <div class="wp-popup__reading-slot">{batteries.el}</div>
      </div>
      <div class="wp-popup__retry-note" hidden ref={failure} role="status">
        <Icon name="warning" />
        <div><p class="wp-popup__failure-title" l:text="popup.failedTitle" />
          <p class="wp-popup__sub" l:text="popup.failedBody" /></div>
      </div>
      <div class="wp-popup__actions wp-popup__actions--offer">
        <p class="wp-popup__action-status" role="status" hidden ref={actionStatus}>
          <span class="wp-popup__progress" ref={spinner} hidden aria-hidden="true"><Spinner /></span>
          <span class="wp-popup__done" aria-hidden="true" hidden ref={success}><Icon name="check" /></span>
          <span ref={subtitle} />
        </p>
        <button
          type="button"
          class="wp-btn wp-btn--primary wp-btn--lg wp-btn--block"
          ref={connect}
        />
        <button
          type="button"
          class="wp-btn wp-btn--subtle wp-btn--block"
          ref={secondary}
        />
      </div>
    </div>
  ) as HTMLDivElement;
  guard(connect, o.onConnect);
  guard(secondary, o.onSecondary);

  return {
    el,
    connect,
    secondary,
    stopMotion: () => {
      motion?.show(null);
      clearActionMotion();
      previousState = null;
      previousDevice = null;
    },
    render: (offer, visible, separateBatteries, bundledOnly = false, finish) => {
      const { state } = offer;
      const failed = state === 'failed';
      const changing = state !== previousState || offer.id !== previousDevice;
      const animate = changing && visible && !reducedMotion.matches && offer.id === previousDevice;
      if (changing) clearActionMotion();
      const showConnect = state === 'offer' || failed;
      const connecting = state === 'connecting' || state === 'autoConnecting';
      const key = finishArtworkKey(offer.model ?? '', finish);
      const model = bundledOnly ? null : motion?.forModel(key) ?? null;
      const rotating = model ? motion : null;
      const pro3 = offer.model === 'AirPods Pro 3';
      const hardware = deviceArtwork(offer, bundledOnly, finish);
      const nextModel = rotating ? 'motion' : hardware.headphone ?? hardware.left ?? '';
      setHidden(artwork, !nextModel);
      if (nextModel !== artModel) {
        artModel = nextModel;
        stillCase = undefined;
        let next: Element;
        if (rotating) {
          next = rotating.el;
        } else if (hardware.headphone) {
          const image = new Image();
          image.src = hardware.headphone;
          image.className = 'wp-popup__art wp-popup__art--headphone';
          next = image;
        } else if (hardware.left && hardware.right) {
          const left = new Image();
          setAttr(left, 'src', hardware.left ?? null);
          left.alt = '';
          const right = new Image();
          setAttr(right, 'src', hardware.right ?? null);
          right.alt = '';
          stillCase = new Image();
          stillCase.alt = '';
          stillCase.className = 'wp-popup__hardware-case';
          next = (
            <div class="wp-popup__art wp-popup__art--hardware" role="img">
              <div class="wp-popup__hardware-buds">{left}{right}</div>
              {stillCase}
            </div>
          );
        } else {
          next = document.createElement('div');
        }
        art.replaceWith(next);
        art = next;
      }
      if (stillCase) setAttr(stillCase, 'src',
        (offer.batteries.case?.charging ? hardware.caseCharging : null) ?? hardware.case ?? null);
      if (art instanceof HTMLImageElement) setAttr(art, 'alt', t(`art.${offer.art}`));
      else if (!rotating) setAttr(art, 'aria-label', t(`art.${offer.art}`));
      motion?.show(rotating ? offer.id : null, model, offer.batteries.case?.charging === true, visible,
        state === 'connected' || failed);
      setAttr(el, 'data-state', state);
      setAttr(art, 'aria-hidden', rotating ? 'true' : null);
      setHidden(failure, !failed);
      setHidden(success, state !== 'connected');
      setHidden(spinner, !connecting);
      setHidden(actionStatus, showConnect);
      const modelLabel = offer.model?.trim() ?? '';
      const deviceName = offer.name.trim() || modelLabel || t('home.yourAirPods');
      setText(name, deviceName);
      const focus = document.hasFocus() ? document.activeElement : null;
      batteries.update(offer.batteries, separateBatteries, (pro3 && !!rotating) || (!rotating && !!hardware.case));
      const caption = connecting ? t('popup.connecting') : state === 'connected' ? t('popup.connected') : '';
      setText(subtitle, caption);
      const wasConnecting = !connect.hidden && !showConnect && focus === connect;
      const retryFocused = failed && connect.hidden && focus === secondary;
      setHidden(connect, !showConnect);
      setText(connect, t(failed ? 'popup.tryAgain' : 'popup.connect'));
      setText(secondary, t(SECONDARY_COPY[state]));
      if (animate) {
        incoming = (showConnect ? connect : actionStatus).animate([
          { opacity: .55, transform: 'translateY(2px)' },
          { opacity: 1, transform: 'none' },
        ], { duration: readCssTimeMs(el, '--dur-base', 180), easing: 'ease-out' });
      }
      if (changing) {
        previousState = state;
        previousDevice = offer.id;
      }
      if (wasConnecting) secondary.focus();
      if (retryFocused) connect.focus();
    },
  };
};
