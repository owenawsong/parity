import { setAttr, setHidden, setText } from '../dom';
import { headphoneFinishes } from '../hardwareArt';
import { labelsVersion, t, type LabelKey } from '../i18n';
import { Icon, type IconName } from '../icons';
import { isPairside, post } from '../host';
import { listeningLimits } from './adaptiveBalance';
import type { ListeningMode, MediaCommand } from '../protocol';
import type { PageName } from '../pages/page';
import { orderedPages } from '../sidebar';
import { capsOf, current, live, requestListeningMode, store } from '../state';

export type SearchTarget = { page: PageName; anchor?: string };
type Entry = SearchTarget & { title: LabelKey; group: LabelKey; icon: IconName; keywords: string;
  target?: string; run?: () => void };
const entries = (): Entry[] => {
  const d = current();
  const items: Entry[] = [];
  const add = (page: PageName, anchor: string | undefined, title: LabelKey, group: LabelKey, icon: IconName, keywords: string) =>
    items.push({ page, anchor, title, group, icon, keywords });
  add('windows', undefined, 'nav.preferences', 'search.page', 'preferences', 'preferences');
  add('legal', undefined, isPairside ? 'about.title' : 'legal.title', 'nav.preferences', 'info', 'about parity version license third party notices service');
  add('appearance', undefined, 'windows.appearance', 'nav.preferences', 'appearance', 'light dark theme color colour accent');
  add('pair', undefined, 'pair.title', 'nav.preferences', 'bluetooth', 'add pair new airpods bluetooth device');
  add('appearance', 'motion', 'appearance.reduceMotion', 'windows.appearance', 'window', 'animation transitions reduce motion rotation');
  if (isPairside) {
    add('appearance', 'overviewPlayer', 'appearance.overviewPlayer', 'windows.appearance', 'play', 'now playing hide show music song media player overview dashboard');
    add('appearance', 'quickControls', 'window.quickControls', 'windows.appearance', 'adjustments', 'tray shortcuts customize now playing media player output volume');
    add('appearance', 'artwork', 'artwork.title', 'windows.appearance', 'window', 'images animations import pack');
    if (OWNER_PREVIEW) add('ownerPreview', undefined, 'nav.ownerPreview', 'search.page', 'preview-wave', 'debug preview model');
  }
  if (isPairside) add('legal', 'updates', 'update.title', 'nav.preferences', 'download', 'check upgrade version beta preview channel github');
  else if (!store.update.managedExternally) add('windows', 'updates', 'update.title', 'nav.preferences', 'download', 'upgrade version');
  add('appearance', 'size', 'layout.restoreSize', 'windows.appearance', 'window', 'window default size reset');
  add('appearance', 'order', 'layout.sidebar', 'nav.preferences', 'adjustments', 'sidebar order navigation arrange');
  add('windows', 'popupBatteries', 'prefs.popupSeparateBatteries', 'nav.preferences', 'battery', 'nearby popup left right charge levels');
  add('windows', 'startup', 'windows.startup', 'nav.preferences', 'power', 'startup login launch automatically');
  add('language', undefined, 'lang.title', 'nav.preferences', 'globe', 'language regional settings');
  if (isPairside) {
    add('advanced', undefined, 'overview.advanced', 'nav.preferences', 'adjustments', 'advanced device settings');
    add('advanced', 'deviceFeed', 'deviceFeed.title', 'pulse.feed.title', 'preview-wave', 'api developer integration json status windows named pipe powershell');
    add('advanced', 'heartFeed', 'pulse.feed.summary', 'pulse.feed.title', 'pulse', 'heart rate api overlay obs bpm stream local');
    add('advanced', 'diagnostics', 'diagnostics.title', 'overview.advanced', 'preview-wave', 'connection check diagnostics support report failed connect audio route troubleshoot controls service repair');
  }
  if (!d) return items;
  if (d.modelNumber || d.firmwareBuild)
    add('windows', 'deviceInformation', 'settings.deviceInformation', 'nav.preferences', 'info', 'firmware build model number hardware version');
  const caps = capsOf(d);
  const state = live(d);
  add('home', undefined, 'nav.overview', 'search.page', 'overview', 'home dashboard');
  add('audioMotion', undefined, 'nav.sound', 'search.page', 'sound', 'audio');
  add('controls', undefined, 'hub.gestures', 'search.page', 'controls', 'controls');
  add('micSetup', undefined, 'nav.microphone', 'search.page', 'microphone', 'mic');
  // Only offer commands that apply to the currently attached pair. Bind the
  // action to that exact connection so a reconnect cannot redirect Enter.
  if (isPairside && d.conn === 'connected' && d.id === store.attached && state?.ready) {
    const target = JSON.stringify([d.id, state.connectionId]);
    const { outOfEar, oneIn } = listeningLimits(state, caps.has('singleBattery'));
    const mode = (value: ListeningMode, icon: IconName, keywords: string) => {
      if (state.listeningMode === value) return;
      items.push({page:'home', title:`nc.${value}`, icon, group:'search.switch', keywords,
        target, run: () => requestListeningMode(value)});
    };
    if (caps.has('listeningMode') && !outOfEar && !state.checking) {
      mode('transparency','nc-transparency','ambient hear through');
      if (!oneIn && caps.has('adaptive')) mode('adaptive','nc-adaptive','adaptive audio');
      if (!oneIn) mode('noiseCancellation','nc-anc','anc noise cancel');
      if (!caps.has('allowOff') || state.allowOff !== false) mode('off','nc-off','listening mode off');
    }
    const player = store.nowPlaying;
    if (player) {
      const media = (name: MediaCommand) => items.push({page:'home', title:`media.${name}` as const,
        icon:name, group:'search.media', keywords:'music playback player',
        target:JSON.stringify([target,player.id,player.trackId]),
        run: () => post({type:'mediaCommand',id:player.id,name})});
      if (player.canPlayPause) media(player.playing ? 'pause' : 'play');
      if (player.canPrevious) media('previous');
      if (player.canNext) media('next');
    }
  }
  const tracking = caps.has('sleepDetection');
  const stereoMic = d.stereoMicSupported !== false;
  if (headphoneFinishes(d.model).length)
    add('appearance', 'finish', 'appearance.maxFinish', 'windows.appearance', 'window', 'airpods max headphones color colour finish');
  if (isPairside) add('battery', undefined, 'battery.history', 'nav.overview', 'battery', 'battery charge alert runtime history left right case last reported percentage');
  if (typeof live(d)?.optimizedCharging === 'boolean')
    add('windows', 'optimizedCharging', 'prefs.optimizedCharging', 'nav.preferences', 'battery', 'optimized battery charging limit');
  if (d.model === 'AirPods Pro 3' || live(d)?.onboardEq)
    add('audioMotion', 'equalizer', 'audioMotion.eq', 'nav.sound', 'sound', 'eq bass midrange treble compare');
  if (isPairside)
    add('advanced', 'pcEq', 'pcEq.title', 'overview.advanced', 'sound', 'pc eq graphic equalizer 10 band computer software presets');
  add('audioMotion', 'spatial', 'nav.spatialAudio', 'nav.sound', 'spatial-room',
    'spotify vlc windows media player desktop spatial stereo fixed music' + (tracking ? ' head tracking' : ''));
  add('audioMotion', 'immersion', 'room.immersion', 'nav.spatialAudio', 'speaker', 'speaker setup room reflections subtle natural spacious');
  if (isPairside) add('audioMotion', 'routing', 'room.routing', 'nav.spatialAudio', 'adjustments', 'audio source app output spotify windows playback follow automatic saved settings');
  add('audioMotion', 'soundCheck', 'room.audition', 'nav.sound', 'speaker', 'sound check sample speaker audio file 7.1 surround demo tour 5.1');
  if (live(d)?.callMutePresses)
    add('controls', 'callMute', 'controls.callMute', 'hub.gestures', 'microphone', 'squeeze mute unmute call end stem');
  if (d.conn === 'connected' && state?.ready && caps.has('listeningMode'))
    add('home', 'listening', 'nc.title', 'nav.overview', 'nc-adaptive', 'anc noise cancellation transparency adaptive audio');
  add('micSetup', 'check', 'mic.sourceLabel', 'nav.microphone', 'mic', 'microphone recording input test audio');
  add('hotkeys', undefined, 'hotkeys.title', 'hub.gestures', 'keyboard', 'keyboard shortcuts hotkeys');
  if (isPairside) add('hotkeys', 'playback', 'hotkeys.movePlayback', 'hotkeys.title', 'keyboard', 'connect here transfer switch computer windows playback shortcut');
  if (caps.has('conversationAwareness'))
    add('audioMotion', 'conversationAwareness', 'features.conversation', 'nav.sound', 'conversation', 'conversation awareness talk voices');
  if (caps.has('personalizedVolume'))
    add('audioMotion', 'personalizedVolume', 'features.personalizedVolume', 'nav.sound', 'speaker', 'personalised volume automatic loudness');
  if (caps.has('sleepDetection'))
    add('audioMotion', 'sleep', 'audioMotion.sleep', 'nav.sound', 'pause', 'automatic pause playback sleep detection');
  if (caps.has('earDetection')) {
    add('windows', 'earDetection', 'features.ear', 'nav.preferences', 'ear', 'automatic ear detection pause wear');
    if (isPairside) add('windows', 'earResume', 'features.earResume', 'nav.preferences', 'ear', 'resume playback pause only manual put back autoplay play again');
  }
  if (caps.has('heartRate')) {
    add('pulse', undefined, 'nav.pulse', 'search.page', 'pulse', 'heart rate pulse bpm session history chart');
    add('pulse', 'options', 'pulse.options', 'nav.pulse', 'pulse', 'automatic record when worn heart rate options');
  }
  if (caps.has('oneBudAnc'))
    add('advanced', 'oneBudAnc', 'features.oneBud', 'nav.preferences', 'nc-anc', 'one earbud noise cancellation');
  if (caps.has('allowOff'))
    add('advanced', 'allowOff', 'features.allowOff', 'nav.preferences', 'nc-off', 'allow off listening modes');
  const hasBalance = caps.has('listeningMode') && caps.has('adaptive');
  if (hasBalance && live(d))
    add('advanced', 'balance', 'nc.strength', 'nav.preferences', 'adjustments', 'adaptive audio balance transparency cancellation');
  if (!isPairside) add('advanced', undefined, 'overview.advanced', 'nav.preferences', 'adjustments', 'advanced device settings');
  if (caps.has('listeningMode'))
    add('controls', 'stemModes', d.art === 'max' ? 'controls.modeButton' : 'controls.holdStem', 'hub.gestures', 'hold', 'stem hold listening mode cycle');
  if (caps.has('pressSpeed') || caps.has('holdDuration'))
    add('controls', 'stem', 'controls.pressTitle', 'hub.gestures', 'press', 'double press hold duration speed');
  if (tracking)
    add('controls', 'gestures', 'audioMotion.head', 'hub.gestures', 'controls', 'nod shake head gestures shortcuts sensitivity practice playback motion switch transparency noise cancellation hands free');
  if (stereoMic || caps.has('micSide'))
    add('micSetup', 'options', 'mic.inputOptions', 'nav.microphone', 'microphone',
      stereoMic ? 'voice enhancement microphone side input models' : 'microphone side input left right');
  add('micSetup', 'listen', 'mic.listen', 'nav.microphone', 'speaker', 'live listen monitor microphone');
  if (stereoMic)
    add('advanced', 'latencyMic', 'windows.latencyMic', 'overview.advanced', 'mic', 'mic microphone wake startup delay calls');
  add('advanced', 'latency', 'windows.latency', 'overview.advanced', 'latency', 'low latency audio sound delay games bluetooth');
  add('advanced', 'audio', 'windows.handsFree', 'overview.advanced', 'speaker', 'hands free stereo audio routing bluetooth');
  if (live(d)?.ready)
    add('advanced', 'windowsSpatial', 'spatial.windowsTitle', 'overview.advanced', 'speaker', 'windows spatial sound sonic headphones dolby atmos provider');
  add('mixer', undefined, 'mixer.title', 'overview.advanced', 'mixer', 'mix microphone input monitoring outputs volume');
  if (stereoMic)
    add('micSetup', 'models', 'mic.modelsTitle', 'nav.microphone', 'adjustments', 'voice isolation wide spectrum mic modes');
  if (d.model === 'AirPods Pro 3' && d.hasKeys)
    add('caseFinder', undefined, 'finder.title', 'nav.preferences', 'locator', 'case find nearby signal battery');
  if (caps.has('conversationAwareness') || caps.has('sleepDetection') || caps.has('personalizedVolume'))
    add('audioMotion', 'playbackBehavior', 'soundWorkspace.autoPlayback', 'nav.sound', 'adjustments', 'automatic playback behavior behaviour');
  add('audioMotion', 'playbackLevels', 'hearing.levelTitle', 'nav.sound', 'sound', 'playback headphone loudness decibels meter dbfs audio');
  add('advanced', 'appleHistory', 'appleHistory.title', 'overview.advanced', 'heart', 'apple health import headphone dba history');
  add('windows', 'nearby', 'layout.autoConnect', 'nav.preferences', 'bluetooth', 'connect automatically manual nearby case open');
  return items;
};
const quickTitles: LabelKey[] = ['battery.history', 'nav.spatialAudio', 'mic.sourceLabel', 'pair.title', 'windows.appearance', 'diagnostics.title'];
// Browse and search use the same capability-filtered list. Browsing only
// navigates, so exploring a new pair cannot send a live device command.
const sectionOf = (item: Entry): LabelKey => {
  if (item.group === 'pulse.feed.title') return item.group;
  if (item.page === 'advanced' && item.anchor) return 'overview.advanced';
  if (item.page === 'appearance' && item.anchor) return 'windows.appearance';
  if (item.page === 'audioMotion') return 'nav.sound';
  return item.group;
};
const normalize = (text: string) => text.toLocaleLowerCase().normalize('NFKD').replace(/\p{M}|\u00ad/gu, '')
  .replace(/[^\p{L}\p{N}]+/gu, ' ').trim();
type IndexedEntry = { item: Entry; title: string; keywords: string[]; group: string[]; titleWords: string[] };
// Prefixes keep "ear" out of "heart" and "appearance". Scripts without
// spaces still need substring matching inside a single run of characters.
const matches = (terms: string[], word: string) => terms.some(term =>
  term.startsWith(word) || (/[\p{Script=Han}\p{Script=Hiragana}\p{Script=Katakana}\p{Script=Thai}]/u.test(word) && term.includes(word)));
const scoreMatch = (entry: IndexedEntry, query: string, words: string[]): number => {
  if (entry.title === query) return 1000;
  if (entry.title.startsWith(query)) return 500;
  let score = 0;
  for (const word of words) {
    if (entry.titleWords.includes(word)) score += 24;
    else if (matches(entry.titleWords, word)) score += 12;
    else if (matches(entry.keywords, word)) score += 5;
    else if (matches(entry.group, word)) score++;
    else return 0;
  }
  return score;
};
const sameEntry = (a: Entry, b: Entry) => a.page === b.page && a.anchor === b.anchor && a.target === b.target &&
  a.title === b.title && a.keywords === b.keywords && a.group === b.group && a.icon === b.icon;

export const createSettingsSearch = (go: (target: SearchTarget) => void, didRun: () => void) => {
  const dialog = document.createElement('dialog');
  dialog.className = 'wp-find';
  dialog.setAttribute('aria-labelledby', 'wp-find-title');
  let input!: HTMLInputElement;
  let list!: HTMLDivElement;
  let section!: HTMLSpanElement;
  let browse!: HTMLButtonElement;
  let dismiss!: HTMLButtonElement;
  let empty!: HTMLParagraphElement;
  let selected = 0;
  let browsing = false;
  let results: Entry[] = [];
  let options: HTMLButtonElement[] = [];
  let index: IndexedEntry[] = [];
  let language = -1;
  let displayDevice: string | undefined;
  let displayPlayer: string | undefined;
  let displayOrder = '';
  const updateIndex = (): boolean => {
    const catalog = entries();
    const deviceName = current()?.name;
    const playerName = store.nowPlaying?.app;
    const order = store.sidebarOrder.join('/');
    if (language === labelsVersion && displayDevice === deviceName && displayPlayer === playerName && displayOrder === order &&
        catalog.length === index.length &&
        catalog.every((item, position) => sameEntry(item, index[position].item))) return false;
    language = labelsVersion;
    displayDevice = deviceName;
    displayPlayer = playerName;
    displayOrder = order;
    index = catalog.map(item => {
      const title = normalize(t(item.title));
      const group = item.group === 'search.page' ? [] : normalize(t(item.group)).split(' ');
      return { item, title, keywords: normalize(item.keywords).split(' '), group, titleWords: title.split(' ') };
    });
    return true;
  };
  const choose = (entry: Entry) => {
    updateIndex();
    if (!index.some(({ item }) => sameEntry(item, entry))) { filter(true); return; }
    dialog.close();
    if (entry.run) { entry.run(); didRun(); }
    else go(entry);
  };
  const select = (index: number, scroll: boolean) => {
    selected = index < options.length ? index : -1;
    for (let i = 0; i < options.length; i++) setAttr(options[i], 'aria-selected', String(i === selected));
    const row = options[selected];
    if (row) {
      input.setAttribute('aria-activedescendant', row.id);
      if (scroll) row.scrollIntoView({ block: 'nearest' });
    } else input.removeAttribute('aria-activedescendant');
  };
  const filter = (keepSelection = false) => {
    const oldResults = results;
    const oldCatalog = list.hasAttribute('data-catalog');
    const previous = keepSelection ? results[selected] : undefined;
    const words = normalize(input.value).split(/\s+/u).filter(Boolean);
    const catalog = browsing && !words.length;
    list.toggleAttribute('data-catalog', catalog);
    setHidden(browse, !!words.length);
    setText(browse, t(catalog ? 'search.quick' : 'search.browse'));
    setAttr(dismiss, 'aria-label', t(input.value ? 'search.clear' : 'search.dismiss'));
    dismiss.classList.toggle('wp-find__clear', !!input.value);
    if (catalog) {
      const browseSections: LabelKey[] = ['nav.overview', ...orderedPages(store.sidebarOrder).map(d => d.label),
        'nav.preferences', 'windows.appearance', 'overview.advanced', 'pulse.feed.title'];
      results = index.map(entry => entry.item).filter(item => !item.run && item.group !== 'search.page')
        .sort((a, b) => browseSections.indexOf(sectionOf(a)) - browseSections.indexOf(sectionOf(b)));
    } else if (!words.length) {
      const commands = index.filter(({item}) => item.group === 'search.switch' ||
        item.title === 'media.play' || item.title === 'media.pause').map(x => x.item);
      const jumps = quickTitles.flatMap(title => {
        const match = index.find(({ item }) => item.title === title);
        return match ? [match.item] : [];
      });
      results = [...commands, ...jumps.slice(0, commands.length ? 3 : 5)];
    } else {
      const query = words.join(' ');
      results = index.flatMap(entry => {
        const score = scoreMatch(entry, query, words);
        return score ? [{ item: entry.item, score }] : [];
      }).sort((a, b) => b.score - a.score).map(result => result.item);
    }
    const d = current();
    const mode = d && live(d)?.listeningMode;
    const direct = !words.length && results.some(item => item.group === 'search.switch');
    setText(section, direct && mode && d ? t('search.current', {device: d.name, mode: t(`nc.${mode}`)}) :
      t(words.length ? 'search.matches' : catalog ? 'search.all' : 'search.quick'));
    setAttr(input, 'aria-expanded', String(results.length > 0));
    setHidden(section, !results.length);
    setHidden(empty, !!results.length);
    const changed = catalog !== oldCatalog || results.length !== oldResults.length || results.some((item, i) => item !== oldResults[i]);
    if (changed) {
      options = results.map((item, i) => {
        const group = item.group === 'search.media' && store.nowPlaying?.app ? store.nowPlaying.app : t(item.group);
        const row = (<button type="button" class="wp-find__option" role="option" tabindex="-1"
          onclick={() => choose(item)}>
          <Icon name={item.icon} /><span class="wp-find__name">{t(item.title)}</span>
          <span class="wp-find__group">{group}</span>
        </button>) as HTMLButtonElement;
        row.id = 'wp-find-option-' + i;
        if (item.run) row.dataset.command = 'true';
        else {
          row.append(<Icon name="chevron-right" />);
          if (!words.length && i > 0 && results[i - 1].run) row.dataset.jump = 'true';
        }
        row.addEventListener('pointermove', event => {
          if (i !== selected && event.pointerType === 'mouse' && (event.movementX || event.movementY)) select(i, false);
        });
        return row;
      });
      if (catalog) {
        const fragment = document.createDocumentFragment();
        let last: LabelKey | undefined;
        let group!: HTMLDivElement;
        for (const [i, option] of options.entries()) {
          const key = sectionOf(results[i]);
          if (key !== last) {
            last = key;
            group = (<div role="group" aria-label={t(key)}>
              <div aria-hidden="true" class="wp-find__category">{t(key)}</div>
            </div>) as HTMLDivElement;
            fragment.append(group);
          }
          group.append(option);
        }
        list.replaceChildren(fragment);
      } else list.replaceChildren(...options);
    }
    if (!keepSelection) list.scrollTop = 0;
    const target = previous ? results.findIndex(item => sameEntry(item, previous)) : -1;
    // An empty palette never arms a device command on its own. On a live
    // refresh leave Enter unbound if a selected command or setting disappeared.
    select(keepSelection ? target : words.length ? 0 : -1, target > 0);
  };
  dialog.append(
    <div class="wp-find__head">
      <Icon name="search" /><span id="wp-find-title" class="wp-sr" l:text="search.title" />
      <input type="text" role="combobox" aria-autocomplete="list" aria-expanded="true" aria-controls="wp-find-list"
        l:placeholder="search.placeholder" l:aria-label="search.title" ref={input} oninput={() => filter()}
        onkeydown={e => {
          if (e.isComposing || !results.length) return;
          if (e.key === 'Enter') { e.preventDefault(); if (selected >= 0) choose(results[selected]); }
          if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            const step = e.key === 'ArrowDown' ? 1 : -1;
            select(selected < 0 ? (step === 1 ? 0 : results.length - 1) :
              (selected + step + results.length) % results.length, true);
          }
        }} />
      <button type="button" class="wp-iconbtn" ref={dismiss} onclick={() => {
        if (!input.value) { dialog.close(); return; }
        input.value = '';
        filter();
        input.focus();
      }}><Icon name="close" /></button>
    </div>,
    <div class="wp-find__context">
      <span class="wp-find__section" ref={section} />
      <button type="button" class="wp-link" ref={browse} aria-controls="wp-find-list" onclick={() => {
        browsing = !browsing;
        filter();
        input.focus();
      }} />
    </div>,
    <div class="wp-find__results" role="listbox" id="wp-find-list" l:aria-label="search.matches" ref={list} />,
    <div class="wp-find__empty" role="status" ref={empty} hidden>
      <strong l:text="search.empty" /><p l:text="search.tryAgain" />
    </div>,
    <footer class="wp-find__foot" aria-hidden="true"><kbd>↑</kbd><kbd>↓</kbd><span l:text="search.move" />
      <kbd>Enter</kbd><span l:text="search.choose" /><kbd>Esc</kbd><span l:text="search.dismiss" /></footer>,
  );
  dialog.addEventListener('keydown', e => {
    if (e.ctrlKey && !e.altKey && !e.shiftKey && !e.metaKey && e.key.toLowerCase() === 'k') {
      e.preventDefault();
      dialog.close();
    }
  });
  dialog.addEventListener('click', e => {
    if (e.target !== dialog) return;
    const r = dialog.getBoundingClientRect();
    if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) dialog.close();
  });
  return { dialog, refresh: () => { if (dialog.open && updateIndex()) filter(true); }, open: () => {
    if (dialog.open) { input.focus(); return; }
    input.value = '';
    browsing = false;
    updateIndex();
    filter();
    dialog.showModal();
    input.focus();
  }};
};
