import { sidebarPages, orderedPages } from './sidebar';
import { revealSetting } from './components/revealSetting';
import { applyCommon } from './common';
import { createOverlayScroll } from './components/scrollbar';
import { createNavigationHints } from './components/navigationHints';
import { createToast } from './components/toast';
import { createQuickCustomizer } from './components/trayFeatures';
import { createSettingsSearch, type SearchTarget } from './components/settingsSearch';
import { createAnnouncer, createFrame, setAttr, setHidden, setText } from './dom';
import { isPairside, listen, post } from './host';
import { t, type LabelKey } from './i18n';
import { Glyph, Icon, type IconName } from './icons';
import { createCaseFinder } from './pages/caseFinder';
import { createAudioMotion } from './pages/audioMotion';
import { createPulse } from './pages/pulse';
import { createControls } from './pages/controls';
import { createEmpty } from './pages/empty';
import { createUnsupported } from './pages/unsupported';
import { createEnhancement } from './pages/enhancement';
import { createFirstRun } from './pages/firstRun';
import { createBatteryHistory } from './pages/batteryHistory';
import { createHome } from './pages/home';
import { createHotkeys } from './pages/hotkeys';
import { createLanguage } from './pages/language';
import { createLegal } from './pages/legal';
import { createMicSetup } from './pages/micSetup';
import { createMixer } from './pages/mixer';
import { type Ctx, type DevicePage, type Page, type PageName } from './pages/page';
import { createPairGuide } from './pages/pairGuide';
import { createRestartNeeded } from './pages/restartNeeded';
import { createAppearance } from './pages/appearance';
import { createAdvancedSettings } from './pages/advancedSettings';
import { createWindowsSettings } from './pages/windowsSettings';
import { createOwnerPreview } from './pages/ownerPreview';
import type { HostToMain } from './protocol';
import { apply, current, dirty, mark, type Section, store } from './state';

type Route = {
  create: (ctx: Ctx) => Page;
  title: LabelKey | null;
  parent: PageName | null;
};
type Built = { page: Page; renders: [() => void, Section[]][] };

const ROUTES: Record<PageName, Route> = {
  firstRun: { create: createFirstRun, title: null, parent: null },
  empty: { create: createEmpty, title: null, parent: null },
  unsupported: { create: createUnsupported, title: null, parent: null },
  restartNeeded: { create: createRestartNeeded, title: null, parent: null },
  home: { create: createHome, title: null, parent: null },
  battery: { create: createBatteryHistory, title: 'battery.history', parent: 'home' },
  pulse: { create: createPulse, title: 'nav.pulse', parent: 'home' },
  controls: { create: createControls, title: 'hub.gestures', parent: 'home' },
  audioMotion: { create: createAudioMotion, title: 'nav.sound', parent: 'home' },
  caseFinder: { create: createCaseFinder, title: 'finder.title', parent: 'windows' },
  windows: {
    create: createWindowsSettings,
    title: 'nav.preferences',
    parent: 'home',
  },
  ownerPreview: OWNER_PREVIEW
    ? { create: createOwnerPreview, title: 'nav.ownerPreview', parent: 'home' }
    : { create: createEmpty, title: null, parent: null },
  appearance: { create: createAppearance, title: 'windows.appearance', parent: 'windows' },
  advanced: { create: createAdvancedSettings, title: 'overview.advanced', parent: 'windows' },
  language: { create: createLanguage, title: 'lang.title', parent: 'windows' },
  pair: { create: createPairGuide, title: 'pair.title', parent: 'windows' },
  enhancement: {
    create: createEnhancement,
    title: 'mic.enhancement',
    parent: 'micSetup',
  },
  micSetup: { create: createMicSetup, title: 'nav.microphone', parent: 'home' },
  mixer: { create: createMixer, title: 'mixer.title', parent: 'advanced' },
  hotkeys: { create: createHotkeys, title: 'hotkeys.title', parent: 'controls' },
  legal: { create: createLegal, title: isPairside ? 'about.title' : 'legal.title', parent: 'windows' },
};

const built = new Map<PageName, Built>();
let requested: PageName = 'home';
let shown: PageName | null = null;
let navDir = 0;
let micSetupParent: PageName = 'home';
let batteryParent: 'home' | 'windows' = 'home';
let enhancementParent: PageName = 'home';
let advancedParent: 'home' | 'windows' = 'windows';
const scrollPositions = new Map<PageName, number>();
const appPages = new Set<PageName>(['windows', 'appearance', 'language', 'pair', 'legal', ...(isPairside ? ['advanced', 'mixer'] as const : [])]);
type ReturnPoint = { from: PageName; to: PageName; focus: HTMLElement | null; scroll: number };
const returnTrail: ReturnPoint[] = [];
let pendingOrigin: ReturnPoint | null = null;
let returning: ReturnPoint | null = null;
let pairingStarted: Set<string> | null = null;
const returnPoint = () => returnTrail.at(-1)?.to === shown ? returnTrail.at(-1) ?? null : null;

const schedule = createFrame(() => {
  render();
});
const ctx: Ctx = {
  beginPairing() {
    pairingStarted = new Set(store.devices.map(device => device.id));
  },
  go: (page, anchor) => {
    pendingSearch = anchor ? { page, anchor } : null;
    pendingOrigin = null;
    returning = null;
    if (page === shown) {
      requested = page;
      fromNavigation = false;
      navDir = 0;
      if (pendingSearch) schedule();
      return;
    }
    if (page === 'enhancement') enhancementParent = shown ?? 'home';
    if (page === 'micSetup') micSetupParent = shown ?? 'home';
    if (page === 'battery') batteryParent = shown === 'windows' ? 'windows' : 'home';
    if (page === 'advanced') advancedParent = shown === 'home' ? 'home' : 'windows';
    if (isPairside && shown && !fromNavigation) {
      pendingOrigin = { from: shown, to: page, scroll: body.scrollTop,
        focus: document.activeElement instanceof HTMLElement ? document.activeElement : null };
    }
    requested = page;
    navDir = 1;
    if (page !== 'home' && document.documentElement.dataset.presentation === 'tray') {
      post({ type: 'openFullWindow' });
    }
    ctx.update('page');
  },
  update: (...sections) => {
    mark(...sections);
    schedule();
  },
};
const parentOf = (page: PageName): PageName | null =>
  (page === shown ? returnPoint()?.from : null) ?? (page === 'micSetup' ? micSetupParent : page === 'battery' ? batteryParent :
  page === 'enhancement' ? enhancementParent : page === 'advanced' ? advancedParent : ROUTES[page].parent);
const back = (): void => {
  if (!shown || returning) {
    return;
  }
  pendingSearch = pendingOrigin = null;
  fromNavigation = false;
  returning = returnPoint();
  if (returning) returnTrail.pop();
  const parent = returning?.from ?? parentOf(shown);
  requested = parent === 'empty' || !parent ? 'home' : parent;
  navDir = -1;
  ctx.update('page');
};

let titlebar!: HTMLDivElement;
let compactBar!: HTMLDivElement;
let expandBtn!: HTMLButtonElement;
let customizeBtn!: HTMLButtonElement;
let compactBtn!: HTMLButtonElement;
let fitted = 0;
let backBtn!: HTMLButtonElement;
let pageTitle!: HTMLSpanElement;
let backLabel!: HTMLSpanElement;
let appTitle!: HTMLDivElement;
let body!: HTMLDivElement;
let announce!: HTMLDivElement;
const toast = createToast((action, id) => {
  if (action === 'openSettings') {
    post({ type: 'openBluetoothSettings' });
  } else if (id === 'bluetoothNative') {
    post({ type: 'retryBluetooth' });
  } else {
    const id = store.toastDevice ?? store.selected;
    if (id !== null) {
      post({ type: action === 'tryAgain' ? 'connect' : 'reconnect', id });
    }
  }
});
const noDrag = (e: MouseEvent): void => {
  e.stopPropagation();
};
document.title = isPairside ? 'Parity' : 'WPods';
type Destination = DevicePage | 'home' | 'windows' | 'ownerPreview';
const destinations: { page: Destination; label: LabelKey; icon: IconName }[] = [
  { page: 'home', label: 'nav.overview', icon: 'overview' },
  ...sidebarPages,
  ...(OWNER_PREVIEW ? [{ page: 'ownerPreview', label: 'nav.ownerPreview', icon: 'preview-wave' } as const] : []),
  { page: 'windows', label: 'nav.preferences', icon: 'preferences' },
];
let fromNavigation = false;
let pendingSearch: SearchTarget | null = null;
let stopReveal: (() => void) | undefined;
let searchButton!: HTMLButtonElement;
const finder = createSettingsSearch(target => {
  if (target.page === shown && !target.anchor) {
    body.scrollTo({ top: 0, behavior: quietMotion.matches || store.reduceMotion ? 'instant' : 'smooth' });
    (detailHeading.isConnected ? detailHeading : body).focus({ preventScroll: true });
    return;
  }
  ctx.go(target.page, target.anchor);
}, () => ctx.update('nc'));
const openSearch = () => {
  if (canSearch()) finder.open();
};
const destinationButtons = destinations.map(({ page, label, icon }) => {
  let plate!: HTMLSpanElement;
  const button = (
    <button type="button" class="wp-destination" l:aria-label={label} onclick={() => {
      if (page === requested) {
        if (page === shown) body.scrollTo({ top: 0, behavior: quietMotion.matches || store.reduceMotion ? 'instant' : 'smooth' });
        return;
      }
      if (page === shown) {
        // The user returned before the pending navigation's animation frame.
        requested = page;
        fromNavigation = false;
        pendingSearch = null;
        pendingOrigin = returning = null;
        navDir = 0;
        ctx.update('page');
        return;
      }
      fromNavigation = true;
      ctx.go(page);
      if (page === 'micSetup') micSetupParent = 'home';
    }}>
      <span class="wp-nav-plate" aria-hidden="true" ref={plate} /><Icon name={icon} />
      <span class="wp-destination__label" l:text={label} />
    </button>
  ) as HTMLButtonElement;
  button.dataset.destination = page;
  return { page, button, plate };
});
const navigation = (
  <nav class="wp-destinations" hidden l:aria-label="nav.workspace" />
) as HTMLElement;
const hints = createNavigationHints(navigation);
for (const { button } of destinationButtons) hints.attach(button);
const isWorkspace = (): boolean => isPairside && (OWNER_PREVIEW || !!current() || !!shown && appPages.has(shown)) && !store.firstRun &&
  !store.restartPending && !store.adapterUnsupported;
const canSearch = (): boolean => (isWorkspace() || isPairside && shown === 'empty') &&
  document.documentElement.dataset.presentation !== 'tray';
const destinationOf = (page: PageName | null): Destination => {
  switch (page) {
    case 'battery': return batteryParent;
    case 'pulse': case 'controls': case 'audioMotion': case 'micSetup': case 'windows': case 'ownerPreview': return page;
    case 'pair': case 'caseFinder': case 'legal': case 'language': return 'windows';
    case 'hotkeys': return 'controls';
    case 'advanced': return advancedParent;
    case 'appearance': case 'mixer': return 'windows';
    case 'enhancement': return 'micSetup';
    default: return 'home';
  }
};
let appliedOrder: string | undefined;
let activeDestination: HTMLButtonElement | null = null;
let navAnimation: Animation | undefined;
let activePlate: HTMLElement | undefined;
const quietMotion = matchMedia('(prefers-reduced-motion: reduce)');
const arriving = new Set<Animation>();
const stopArrival = () => {
  for (const animation of arriving) animation.cancel();
  arriving.clear();
};
quietMotion.addEventListener('change', () => { if (quietMotion.matches) { navAnimation?.cancel(); stopArrival(); } });
const showArrival = (page: HTMLElement, heading: HTMLElement | null, depth: number) => {
  if (quietMotion.matches || store.reduceMotion || !store.windowVisible ||
      document.documentElement.dataset.presentation === 'tray') return;
  // Never snapshot or retain the previous media surface. Keep the first
  // frame readable and move title and content together on the same clock.
  const from = depth ? `translateX(${depth * (document.documentElement.dir === 'rtl' ? -10 : 10)}px)` : 'translateY(5px)';
  for (const node of [heading, page]) {
    if (!node) continue;
    const motion = node.animate([{ opacity: depth ? .58 : .74, transform: from }, { opacity: 1, transform: 'none' }],
      { duration: depth ? 210 : 185, easing: 'cubic-bezier(.18,.76,.26,1)' });
    arriving.add(motion);
    motion.onfinish = motion.oncancel = () => { arriving.delete(motion); };
  }
};
const renderNavigation = (): void => {
  const device = current();
  setHidden(navigation, !isWorkspace() || !shown);
  setHidden(searchButton, !canSearch());
  if (!canSearch() && finder.dialog.open) finder.dialog.close();
  setAttr(searchButton, 'title', t('search.title') + ' (Ctrl+K)');
  if (navigation.hidden) {
    hints.hide();
    navAnimation?.cancel();
    activeDestination = null;
    activePlate = undefined;
    return;
  }
  const selected = destinationOf(shown);
  const orderKey = store.sidebarOrder.join('/');
  if (appliedOrder !== orderKey) {
    appliedOrder = orderKey;
    const order = ['home', ...orderedPages(store.sidebarOrder).map(item => item.page),
      ...(OWNER_PREVIEW ? ['ownerPreview'] : []), 'windows'];
    for (const page of order) {
      const destination = destinationButtons.find(item => item.page === page);
      if (destination) navigation.append(destination.button);
    }
  }
  const next = destinationButtons.find(item => item.page === selected);
  const changingDestination = !!next && next.button !== activeDestination;
  // Read the visible position before changing selection, including during a rapid reversal.
  const previous = changingDestination && !quietMotion.matches && !store.reduceMotion && activePlate?.checkVisibility()
    ? activePlate.getBoundingClientRect() : null;
  for (const { page, button } of destinationButtons) {
    const supported = page === 'home' || page === 'windows' || page === 'ownerPreview' ||
      (!!device && (page !== 'pulse' || device.capSet.has('heartRate') || selected === 'pulse'));
    setHidden(button, !supported);
    setAttr(button, 'aria-current', selected === page ? (shown === page ? 'page' : 'location') : null);
  }
  let shortcut = 0;
  for (const button of Array.from(navigation.children) as HTMLButtonElement[]) {
    if (button.hidden) continue;
    const n = ++shortcut;
    const key = button.dataset.destination === 'windows' ? ',' : String(n);
    setAttr(button, 'aria-keyshortcuts', 'Control+' + key);
  }
  if (next && changingDestination) {
    navAnimation?.cancel();
    if (previous && next.plate.checkVisibility()) {
      const target = next.plate.getBoundingClientRect();
      const dx = previous.left + (previous.width - target.width) / 2 - target.left;
      const dy = previous.top + (previous.height - target.height) / 2 - target.top;
      const travel = Math.hypot(dx, dy);
      if (travel > 1 && travel < 170 && target.width > 0 && previous.width > 0) {
        const scale = previous.width / target.width;
        navAnimation = next.plate.animate([
          { transform: `translate(${dx}px, ${dy}px) scaleX(${scale})` },
          { transform: 'none' },
        ], { duration: Math.min(235, 158 + travel * .5), easing: 'cubic-bezier(.22,.82,.22,1)' });
      } else if (travel >= 170) {
        navAnimation = next.plate.animate([{ opacity: .45, transform: 'scale(.96)' }, {opacity: 1, transform: 'none'}],
          { duration: 160, easing: 'ease-out' });
      }
    }
    activeDestination = next.button;
    activePlate = next.plate;
  }
};
const shell = (
  <div class="wp-window">
    <div
      class="wp-titlebar"
      ref={titlebar}
      onmousedown={(e) => {
        if (e.button === 0) {
          e.preventDefault();
          post({ type: 'beginDrag' });
        }
      }}
    >
      <button
        type="button"
        class="wp-iconbtn wp-back"
        l:aria-label="common.back"
        hidden
        ref={backBtn}
        onmousedown={noDrag}
        onclick={back}
      >
        <Icon name="chevron-left" />
        <span class="wp-back__label" ref={backLabel} l:text="common.back" />
      </button>
      <span class="wp-titlebar__title" aria-hidden={isPairside ? 'true' : undefined} hidden ref={pageTitle} />
      <div class="wp-titlebar__app" ref={appTitle}>
        {isPairside
          ? <Glyph name="parity" class="wp-brand" />
          : <Glyph name="pair" />}
        <span class="t-caption-strong" l:text="app.name" />
      </div>
      <div class="wp-titlebar__caps">
        <button
          type="button"
          class="wp-iconbtn"
          l:aria-label="window.quickControls"
          hidden
          ref={compactBtn}
          onmousedown={noDrag}
          onclick={() => post({ type: 'openCompactWindow' })}
        >
          <Icon name="compact" />
        </button>
        <button type="button" class="wp-iconbtn wp-title-search" l:aria-label="search.title" aria-keyshortcuts="Control+K"
          hidden ref={searchButton} onmousedown={noDrag} onclick={openSearch}><Icon name="search" /></button>
        <button
          type="button"
          class="wp-iconbtn"
          l:aria-label="window.minimize"
          onmousedown={noDrag}
          onclick={() => {
            post({ type: 'minimize' });
          }}
        >
          <Icon name="minimize" />
        </button>
        <button
          type="button"
          class="wp-iconbtn wp-iconbtn--close"
          l:aria-label="window.close"
          onmousedown={noDrag}
          onclick={() => {
            post({ type: 'close' });
          }}
        >
          <Icon name="close" />
        </button>
      </div>
    </div>
    <div class="wp-quickbar" hidden ref={compactBar}>
      <span class="wp-quickbar__label" l:text="window.quickControls" />
      <button type="button" class="wp-iconbtn" l:aria-label="quick.customize" aria-expanded="false"
        ref={customizeBtn} onclick={() => {
          if (shown === 'home') quickCustomizer.toggle(pageOf('home').page.el);
          else ctx.go('appearance', 'quickControls');
        }}>
        <Icon name="adjustments" />
      </button>
      <button type="button" class="wp-iconbtn" l:aria-label="window.fullView"
        ref={expandBtn} onclick={() => post({ type: 'openFullWindow' })}>
        <Icon name="external" />
      </button>
      <button type="button" class="wp-iconbtn wp-iconbtn--close" l:aria-label="window.close"
        onclick={() => post({ type: 'close' })}>
        <Icon name="close" />
      </button>
    </div>
    <div class="wp-workspace">
      {navigation}
      <div class="wp-body" ref={body} tabindex="0" />
    </div>
    {toast.el}
    <div class="wp-sr" role="status" ref={announce} />
  </div>
);
document.body.append(shell);
const quickCustomizer = createQuickCustomizer(ctx, customizeBtn, () => {
  const sections = pageOf('home').page.sections;
  sections.features?.();
  sections.nowPlaying?.();
  sections.nc?.();
});
shell.append(finder.dialog);
shell.append(hints.panel);
shell.append(createOverlayScroll(body));
const announcer = createAnnouncer(announce);
let contentBack!: HTMLButtonElement;
const contentHeader = (
  <header class="wp-content-heading">
    <button type="button" class="wp-iconbtn wp-content-back" l:aria-label="common.back" hidden ref={contentBack} onclick={back}>
      <Icon name="chevron-left" />
    </button>
  </header>
) as HTMLElement;
const detailHeading = document.createElement('h1');
contentHeader.append(detailHeading);
detailHeading.className = 'wp-detail-heading';
detailHeading.tabIndex = -1;
const narrowStrip = matchMedia('(max-width: 459px)');
// Move the page name and Back action to the drag bar once the heading leaves
// the pane. The narrow icon strip always needs a visible page name.
const syncTitleContext = () => {
  const hasTitle = !!shown && !!ROUTES[shown].title;
  const primary = isWorkspace() && !!shown && destinationOf(shown) === shown;
  const inStrip = isPairside && hasTitle && narrowStrip.matches && primary && !!contentBack.hidden;
  contentHeader.classList.toggle('wp-sr', inStrip);
  const context = isPairside && hasTitle && (titlebar.classList.contains('wp-titlebar--scrolled') || inStrip);
  titlebar.classList.toggle('wp-titlebar--context', context);
  const pinnedFocus = document.activeElement === backBtn;
  setHidden(backBtn, isPairside ? !context || !!contentBack.hidden : !hasTitle || primary);
  // Keep exactly one Back control in the tab order and accessibility tree.
  const floatingBack = context && !contentBack.hidden;
  if (floatingBack && document.activeElement === contentBack) backBtn.focus({ preventScroll: true });
  if (pinnedFocus && !floatingBack && !contentBack.hidden && contentBack.isConnected)
    contentBack.focus({ preventScroll: true });
  if (contentBack.tabIndex !== (floatingBack ? -1 : 0)) contentBack.tabIndex = floatingBack ? -1 : 0;
  setAttr(contentBack, 'aria-hidden', floatingBack ? 'true' : null);
  setHidden(pageTitle, isPairside ? !context : !hasTitle || primary);
  setHidden(appTitle, isPairside ? floatingBack : hasTitle && !primary);
};
narrowStrip.addEventListener('change', syncTitleContext);
const headingVisibility = new IntersectionObserver(entries => {
  const entry = entries.at(-1);
  if (entry?.target === contentHeader && contentHeader.isConnected) {
    titlebar.classList.toggle('wp-titlebar--scrolled', !entry.isIntersecting && body.scrollTop > 0);
    syncTitleContext();
  }
}, { root: body });

const pageOf = (name: PageName): Built => {
  let b = built.get(name);
  if (!b) {
    const page = ROUTES[name].create(ctx);
    // One device message can dirty several sections that share a painter.
    // Group once at construction rather than allocating sets on every tick.
    const groups = new Map<() => void, Section[]>();
    for (const key of Object.keys(page.sections) as Section[]) {
      const draw = page.sections[key]!;
      const keys = groups.get(draw);
      if (keys) keys.push(key);
      else groups.set(draw, [key]);
    }
    b = { page, renders: [...groups] };
    built.set(name, b);
  }

  return b;
};

const renderTitle = (): void => {
  const key = shown ? ROUTES[shown].title : null;
  const primary = isWorkspace() && !!shown && destinationOf(shown) === shown;
  setHidden(contentBack, !key || (primary && !returnPoint()));
  syncTitleContext();
  setHidden(compactBtn, !isPairside || shown !== 'home');
  setAttr(compactBtn, 'title', t('window.quickControls'));
  setAttr(expandBtn, 'title', t('window.fullView'));
  setAttr(customizeBtn, 'title', t('quick.customize'));
  if (key) {
    setText(pageTitle, t(key));
    setText(detailHeading, t(key));
    const parent = parentOf(shown!);
    const parentTitle = parent === 'home' ? 'nav.overview' : parent === 'empty' ? 'pair.welcome' : parent && ROUTES[parent].title;
    setText(backLabel, t(parentTitle || 'common.back'));
    const backTitle = parentTitle ? t('navigation.backTo', { page: t(parentTitle) }) : t('common.back');
    setAttr(contentBack, 'title', backTitle);
    setAttr(contentBack, 'aria-label', backTitle);
    setAttr(backBtn, 'aria-label', backTitle);
    setAttr(backBtn, 'title', backTitle);
  }
};

let fittedCompact = 0;
const compactLayout = new ResizeObserver(() => {
  if (document.documentElement.dataset.presentation !== 'tray' || shown !== 'home') return;
  const page = pageOf(shown).page.el;
  const padding = getComputedStyle(body);
  const height = Math.ceil(compactBar.offsetHeight + page.offsetHeight +
    parseFloat(padding.paddingTop) + parseFloat(padding.paddingBottom));
  if (height !== fittedCompact) {
    fittedCompact = height;
    post({ type: 'fitCompactHeight', height });
  }
});
const observeCompact = (): void => {
  compactLayout.disconnect();
  if (document.documentElement.dataset.presentation === 'tray' && shown === 'home') {
    compactLayout.observe(compactBar);
    compactLayout.observe(pageOf(shown).page.el);
  }
};

const renderPage = (): void => {
  const pairingPage = shown === 'empty' || shown === 'pair';
  if (isPairside && pairingPage && !navDir && !store.restartPending && !store.adapterUnsupported && !store.firstRun) {
    const known = shown === 'empty' ? new Set<string>() : pairingStarted;
    const additions = known ? store.devices.filter(device => !known.has(device.id)) : [];
    if (additions.length === 1) {
      store.newPair = store.selected = additions[0].id;
      requested = 'home';
      returnTrail.length = 0;
    }
  }
  // An adapter WPods can't use leaves only its own page, the language page and the legal page.
  const top: PageName =
    requested === 'legal'
      ? 'legal'
      : store.firstRun
        ? 'firstRun'
        : store.restartPending
          ? 'restartNeeded'
          : store.adapterUnsupported
            ? requested === 'language'
              ? 'language'
              : 'unsupported'
            : store.devices.length === 0 && !appPages.has(requested) && !(OWNER_PREVIEW && requested === 'ownerPreview')
              ? 'empty'
              : requested;
  if (
    top === 'firstRun' ||
    top === 'empty' ||
    top === 'unsupported' ||
    top === 'restartNeeded'
  ) {
    requested = 'home';
  }
  if (top === shown) {
    renderNavigation();
    fromNavigation = false;
    navDir = 0;
    pendingOrigin = returning = null;
    return;
  }
  const left = shown;
  if (left === 'home') quickCustomizer.close(false);
  const origin = pendingOrigin;
  const restore = returning;
  pendingOrigin = returning = null;
  if (fromNavigation || (!navDir && left)) returnTrail.length = 0;
  if (origin && origin.from === left && origin.to === top) {
    returnTrail.push(origin);
    if (returnTrail.length > 16) returnTrail.shift();
  }
  // Not only Back leaves a page: it is also replaced when the app state changes (no devices, restart needed).
  const outgoingScroll = left ? body.scrollTop : 0;
  if (left) {
    if (pairingPage) pairingStarted = null;
    scrollPositions.set(left, outgoingScroll);
    built.get(left)?.page.leave?.();
  }
  const b = pageOf(top);
  const el = b.page.el;
  // Sample the moving selection and its destination while the old pane
  // still has a settled layout. Measuring the rail after replacing content
  // synchronously lays out the whole incoming page inside the click.
  shown = top;
  renderNavigation();
  stopArrival();
  stopReveal?.();
  stopReveal = undefined;
  headingVisibility.disconnect();
  titlebar.classList.remove('wp-titlebar--scrolled');
  const detail = isPairside && !!ROUTES[top].title;
  body.replaceChildren(...(detail ? [contentHeader, el] : [el]));
  body.dataset.page = top;
  if (detail) headingVisibility.observe(contentHeader);
  b.page.enter?.();
  observeCompact();
  renderTitle();
  b.page.renderAll?.();
  for (const [run, sections] of b.renders) {
    if (!b.page.renderAll) run();
    for (const key of sections) dirty.delete(key);
  }
  // Writing scrollTop straight after mounting forces layout with every
  // optional control visible, then again when the first render hides them.
  // Restore only after painting the destination and before moving focus.
  if (!fromNavigation && navDir >= 0 && outgoingScroll) body.scrollTop = 0;
  if (fromNavigation) {
    const target = scrollPositions.get(top) ?? 0;
    if (outgoingScroll || target) body.scrollTop = target;
  } else if (left === 'firstRun' && !navDir) {
    (b.page.initialFocus ?? body).focus({ preventScroll: true });
  } else if (pairingPage && top === 'home' && store.newPair) {
    body.focus({ preventScroll: true });
  } else if (navDir > 0 && ROUTES[top].title) {
    (detail ? detailHeading : backBtn).focus({ preventScroll: true });
  } else if (navDir < 0 && left) {
    const savedFocus = restore?.focus ?? null;
    const preferred = b.page.returnFocus?.(left, savedFocus);
    body.scrollTop = (restore && (restore.from === top || restore.from === 'empty' && top === 'home')
      ? restore.scroll : scrollPositions.get(top)) ?? 0;
    const closedDisclosure = savedFocus?.closest('details:not([open])');
    const trigger = savedFocus?.isConnected && savedFocus.checkVisibility() && !savedFocus.closest('[inert]') &&
      (!closedDisclosure || closedDisclosure.firstElementChild?.contains(savedFocus)) &&
      !savedFocus.matches(':disabled') && (body.contains(savedFocus) || savedFocus === searchButton)
      ? savedFocus : preferred;
    const navButton = destinationButtons.find(({ page, button }) => page === left && !button.hidden)?.button ??
      destinationButtons.find(({ page }) => page === destinationOf(top))?.button;
    (trigger?.checkVisibility() ? trigger : isWorkspace() ? navButton : body)?.focus({ preventScroll: true });
  }
  if (left && (navDir || fromNavigation)) showArrival(el, detail ? contentHeader : null, fromNavigation ? 0 : navDir);
  fromNavigation = false;
  navDir = 0;
};

// The welcome card is a vertical stack, a side-by-side grid or a compact
// grid depending on the available space. Its children need not generate
// their own layout boxes (display: contents) or share the same row.
const fitFirstRun = (page: HTMLElement): void => {
  const box = page.firstElementChild as HTMLElement;
  const bodyStyle = getComputedStyle(body);
  const height = Math.ceil(
    titlebar.offsetHeight +
      parseFloat(bodyStyle.paddingTop) +
      Math.max(box.getBoundingClientRect().height, box.scrollHeight) +
      parseFloat(bodyStyle.paddingBottom),
  );
  if (height !== fitted) {
    fitted = height;
    post({ type: 'fitHeight', height });
  }
};

const render = (): void => {
  if (store.announce) {
    const text = store.announce;
    store.announce = '';
    announcer(text);
  }
  if (store.toast) {
    toast.show(store.toast, store.toastCode);
    shell.insertBefore(toast.el, announce);
    store.toast = null;
  }
  if (store.relabel) {
    store.relabel = false;
    toast.relabel();
  }
  if (!store.ready) {
    return;
  }
  const updateNavigation = dirty.has('page') || dirty.has('menu') || dirty.has('langs') || dirty.has('firstRun');
  if (dirty.has('page')) {
    renderPage();
  } else if (updateNavigation) {
    renderNavigation();
  }
  if (dirty.has('title')) {
    renderTitle();
  }
  if (
    shown &&
    (current() ||
      appPages.has(shown) ||
      shown === 'firstRun' ||
      shown === 'empty' ||
      shown === 'unsupported' ||
      shown === 'language')
  ) {
    for (const [run, sections] of pageOf(shown).renders) {
      for (const section of sections) {
        if (!dirty.has(section)) continue;
        run();
        break;
      }
    }
  }
  if (updateNavigation || dirty.has('features') || dirty.has('mic') || dirty.has('windows') || dirty.has('update') ||
      dirty.has('nc') || dirty.has('nowPlaying')) finder.refresh();
  // A tray click can render the destination before WebView2 has expanded.
  // Wait for the full window or its resize will reset the anchor to the top.
  if (pendingSearch && document.documentElement.dataset.presentation !== 'tray') {
    const { page, anchor } = pendingSearch;
    pendingSearch = null;
    if (shown === page) {
      const target = anchor && pageOf(page).page.anchors?.[anchor];
      if (target && !target.closest('[hidden]')) {
        stopReveal?.();
        stopReveal = revealSetting(body, pageOf(page).page.el, target, store.reduceMotion || quietMotion.matches);
      } else if (detailHeading.isConnected) {
        body.scrollTop = 0;
        detailHeading.focus({ preventScroll: true });
      }
    }
  }
  quickCustomizer.render();
  dirty.clear();
  if (shown === 'firstRun') {
    fitFirstRun(pageOf('firstRun').page.el);
  }
};

const onMessage = (msg: HostToMain): void => {
  if (msg.type === 'presentation') {
    const previous = document.documentElement.dataset.presentation;
    const focusWasExpand = document.activeElement === expandBtn;
    const focusWasCompact = document.activeElement === compactBtn;
    const focusWasCustomizer = msg.mode !== 'tray' && quickCustomizer.close(false);
    document.documentElement.dataset.presentation = msg.mode;
    setHidden(compactBar, msg.mode !== 'tray');
    if (previous === 'tray' && msg.mode === 'full' && (focusWasExpand || focusWasCustomizer)) {
      compactBtn.focus({ preventScroll: true });
    } else if (msg.mode === 'tray' && focusWasCompact) {
      expandBtn.focus({ preventScroll: true });
    }
    if (previous !== msg.mode) {
      body.scrollTop = 0;
      fittedCompact = 0;
      observeCompact();
      ctx.update('hero', 'menu');
    }
    if (msg.mode === 'tray' && requested !== 'home') {
      requested = 'home';
      pendingSearch = pendingOrigin = returning = null;
      returnTrail.length = 0;
      navDir = 0;
      ctx.update('page');
      expandBtn.focus({ preventScroll: true });
    }
    return;
  }
  applyCommon(msg, onMessage);
  apply(msg);
  if (msg.type === 'init' || msg.type === 'prefs' && msg.reduceMotion !== undefined) {
    if (store.reduceMotion) {
      stopArrival();
      navAnimation?.cancel();
    }
    document.documentElement.toggleAttribute('data-reduce-motion', store.reduceMotion);
  }
  if (msg.type === 'visibility' && !msg.visible) {
    stopArrival();
    navAnimation?.cancel();
    quickCustomizer.close(false);
    hints.hide();
  }
  if (dirty.size || store.toast || store.announce || store.relabel) schedule();
};
listen<HostToMain>(onMessage);

document.addEventListener('keydown', (e) => {
  if (finder.dialog.open) return;
  if (!e.defaultPrevented && e.ctrlKey && !e.altKey && !e.shiftKey && !e.metaKey &&
      e.key === ',' && !compactBar.hidden && shown === 'home') {
    e.preventDefault();
    quickCustomizer.close();
    ctx.go('appearance', 'quickControls');
    return;
  }
  if (e.ctrlKey && !e.shiftKey && !e.altKey && !e.metaKey && !e.defaultPrevented &&
      !navigation.hidden && canSearch() && /^[1-9,]$/.test(e.key)) {
    const pages = (Array.from(navigation.children) as HTMLButtonElement[]).filter(item => !item.hidden);
    const button = e.key === ',' ? pages.find(item => item.dataset.destination === 'windows') : pages[Number(e.key)-1];
    if (button) { e.preventDefault(); button.click(); return; }
  }
  // A customizable select's option receives keyboard events inside its open picker.
  // Let the browser close that layer before Escape navigates away from the page.
  if (e.key === 'Escape' && e.target instanceof Element &&
      (e.target instanceof HTMLOptionElement ||
        (CSS.supports('selector(:open)') && e.target.closest('select')?.matches(':open')))) return;
  if (e.key === 'Escape' && !e.defaultPrevented && quickCustomizer.close()) {
    e.preventDefault();
    return;
  }
  if (e.ctrlKey && !e.altKey && !e.shiftKey && e.key.toLowerCase() === 'k' && !e.defaultPrevented && canSearch()) {
    e.preventDefault();
    openSearch();
    return;
  }
  const canGoBack = shown && (isPairside ? !contentBack.hidden || !!returnPoint() : !!ROUTES[shown].parent);
  if ((e.key === 'Escape' || (e.altKey && e.key === 'ArrowLeft')) && !e.defaultPrevented && canGoBack) {
    e.preventDefault();
    back();
  } else if (e.key === 'Escape' && !e.defaultPrevented &&
      document.documentElement.dataset.presentation === 'tray') {
    e.preventDefault();
    post({ type: 'close' });
  }
});

post({ type: 'ready', page: 'main' });
