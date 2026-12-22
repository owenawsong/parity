/* Legal page and the one-line footer that links to it. The host opens the license and notices from the exe folder in
   the default text viewer. */
import { setDisabled, setHidden, setText } from '../dom';
import { store } from '../state';
import { isPairside, post } from '../host';
import { t, type LabelKey } from '../i18n';
import { Glyph, Icon } from '../icons';
import type { Ctx, Page } from './page';

type LegalFoot = { el: HTMLParagraphElement; link: HTMLButtonElement };

export const LegalFoot = (ctx: Ctx, label: LabelKey = 'legal.link'): LegalFoot => {
  let link!: HTMLButtonElement;
  const el = (
    <p class="wp-group__foot wp-legal-foot">
      <span l:text="legal.footer" />{' '}
      <button
        type="button"
        class="wp-link wp-focusable"
        l:text={label}
        ref={link}
        onclick={() => {
          ctx.go('legal');
        }}
      />
    </p>
  ) as HTMLParagraphElement;

  return { el, link };
};

const Section = (props: { title: LabelKey; body: LabelKey }) => (
  <section class="wp-legal-paragraph">
    <h2 l:text={props.title} />
    <p l:text={props.body} />
  </section>
);

const BundledFile = (props: { label: LabelKey; name: 'license' | 'notices' }) => (
  <button type="button" class="wp-row wp-row--nav"
    onclick={() => post({ type: 'openLegal', name: props.name })}>
    <span class="wp-row__title" l:text={props.label} />
    <span class="wp-row__end"><Icon name="external" /></span>
  </button>
);

export const createLegal = (): Page => {
  let version!: HTMLParagraphElement;
  let serviceCaption!: HTMLSpanElement, serviceName!: HTMLElement;
  const activeVersion = () => {
    const reported = store.update.serviceVersion;
    return reported && /^\d+(?:\.\d+){1,3}$/.test(reported) ? reported : '';
  };
  const serviceIdentity = () => [t('about.serviceName'), activeVersion()].filter(Boolean).join(' · ');
  let feedback!: HTMLSpanElement;
  let copy!: HTMLButtonElement;
  let updates!: HTMLElement, channel!: HTMLSelectElement, check!: HTMLButtonElement;
  let result!: HTMLParagraphElement, notes!: HTMLParagraphElement, release!: HTMLButtonElement;
  let guidance!: HTMLParagraphElement, browse!: HTMLButtonElement;
  let copiedTimer = 0;
  let revision = 0;
  const build = () => OWNER_PREVIEW ? ' · ' + t('nav.ownerPreview') : '';
  const resetCopy = () => {
    revision++;
    clearTimeout(copiedTimer);
    setText(copy, t('about.copy'));
    setText(feedback, '');
    setHidden(feedback, true);
  };
  const copyVersion = async () => {
    const step = ++revision;
    clearTimeout(copiedTimer);
    // Do not include a device name, account, track title or any other user data.
    const text = t('app.name') + ' ' + store.update.version + build() + ' · ' + serviceIdentity();
    try {
      await navigator.clipboard.writeText(text);
      if (step !== revision) return;
      setText(copy, t('diagnostics.copied'));
      setHidden(feedback, true);
      copiedTimer = window.setTimeout(resetCopy, 1800);
    } catch {
      if (step !== revision) return;
      setText(feedback, t('about.manual'));
      setHidden(feedback, false);
    }
  };
  const el = (
    <div class="wp-page wp-legal-page">
      <div class="wp-about">
        <div class="wp-about__identity">
          <Glyph name={isPairside ? 'parity' : 'pair'} class="wp-brand" />
          <div><h2 l:text="app.name" /><p ref={version} /></div>
          <button type="button" class="wp-btn wp-btn--secondary" aria-live="polite" ref={copy} onclick={copyVersion} />
        </div>
        <span class="wp-about__feedback" role="status" ref={feedback} hidden />
        <div class="wp-about__service">
          <span ref={serviceCaption} /><bdi ref={serviceName} />
        </div>
      </div>
      {isPairside && (
        <section class="wp-about wp-about__updates" ref={updates} l:aria-label="update.title">
          <div class="wp-about__update-row">
            <h2 class="wp-row__title" l:text="update.title" />
            <select class="wp-choice" l:aria-label="about.releaseChannel" ref={channel} onchange={() =>
              post({ type: 'setReleasePreviews', value: channel.value === 'preview' })}>
              <option value="preview" l:text="about.previews" />
              <option value="stable" l:text="about.stable" />
            </select>
          </div>
          <div role="status" aria-live="polite" aria-atomic="true">
            <p ref={result} />
            <p hidden ref={notes} />
            <p hidden ref={guidance} />
          </div>
          <div class="wp-about__update-actions">
            <button type="button" ref={release} class="wp-btn wp-btn--primary" hidden
              onclick={() => post({ type: 'openReleaseNotes' })}>
              <span l:text="about.viewRelease" /><Icon name="external" />
            </button>
            <button type="button" ref={browse} class="wp-btn wp-btn--secondary" hidden
              onclick={() => post({ type: 'openReleaseIndex' })}>
              <span l:text="about.browseReleases" /><Icon name="external" />
            </button>
            <button type="button" ref={check} class="wp-btn wp-btn--secondary"
              onclick={() => post({ type: 'checkUpdate' })} l:text="update.check" />
          </div>
        </section>
      )}
      <section class="wp-list wp-about__files" l:aria-label="about.files">
        {isPairside && <button type="button" class="wp-row wp-row--nav" onclick={() => post({ type: 'openIssueForm' })}>
          <span class="wp-row__title" l:text="about.reportIssue" />
          <span class="wp-row__end"><Icon name="external" /></span>
        </button>}
        <BundledFile label="legal.openLicense" name="license" />
        <BundledFile label="legal.openNotices" name="notices" />
      </section>
      <div class="wp-legal-notes">
        <Section title="legal.adapterTitle" body="legal.adapterBody" />
        <Section title="legal.notAppleTitle" body="legal.notAppleBody" />
        <Section title="legal.trademarksTitle" body="legal.trademarksBody" />
        <Section title="legal.ownFeaturesTitle" body="legal.ownFeaturesBody" />
        <Section title="legal.thirdPartyTitle" body="legal.thirdPartyBody" />
        <Section title="legal.licenseTitle" body={isPairside ? 'legal.parityLicenseBody' : 'legal.licenseBody'} />
        <Section title="legal.warrantyTitle" body="legal.warrantyBody" />
        {isPairside ? <Section title="legal.paritySupport" body="legal.paritySupportBody" /> :
          <Section title="legal.contactTitle" body="legal.contactBody" />}
      </div>
    </div>
  ) as HTMLDivElement;

  return {
    el,
    anchors: isPairside ? { updates } : {},
    sections: { update: () => {
      setText(version, t('windows.version', { version: store.update.version }) + build());
      setText(serviceCaption, t(activeVersion() ? 'about.service' : 'about.serviceTarget'));
      setText(serviceName, serviceIdentity());
      resetCopy();
      if (!isPairside) return;
      const u = store.update;
      const found = u.releaseState === 'available' && !!u.releaseVersion;
      const busy = u.releaseState === 'checking';
      channel.value = u.includePreviews === false ? 'stable' : 'preview';
      channel.disabled = busy;
      setDisabled(check, busy);
      setHidden(release, !found);
      setHidden(browse, u.releaseState !== 'failed');
      setText(result, found
        ? t(u.releasePreview ? 'about.newPreview' : 'about.newRelease', { version: u.releaseVersion ?? '' })
        : t(busy ? 'update.checking' : u.releaseState === 'failed' ? 'about.checkFailed' :
          u.releaseState === 'ahead' ? 'about.ahead' :
          u.releaseState === 'current' ? 'about.current' : u.releaseState === 'empty' ? 'about.noRelease' : 'about.manualCheck'));
      setHidden(notes, !found || !u.releaseSummary);
      setText(notes, found ? u.releaseSummary ?? '' : '');
      const stableHint = u.includePreviews === false && !busy && u.releaseState !== 'failed';
      setHidden(guidance, !found && !stableHint);
      setText(guidance, found ? t('about.install', { version: u.releaseVersion ?? '' }) :
        stableHint ? t('about.betaHint') : '');
    } },
    leave: resetCopy,
  };
};
