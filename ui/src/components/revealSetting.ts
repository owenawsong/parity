// A destination can still be changing height when a host reply populates a
// disclosure above it. Follow only that opening layout, never a user's scroll.
export function revealSetting(pane: HTMLElement, page: HTMLElement, target: HTMLElement, reduced: boolean) {
  const opened: HTMLDetailsElement[] = [];
  for (let el: HTMLElement | null = target; el && el !== pane; el = el.parentElement) {
    if (el instanceof HTMLDetailsElement && !el.open) {
      el.classList.add('wp-jump-open');
      el.open = true;
      opened.push(el);
    }
  }
  const summary = target instanceof HTMLDetailsElement ? target.firstElementChild : null;
  const focus = summary instanceof HTMLElement && summary.localName === 'summary' ? summary : target;
  if (focus.tabIndex < 0) focus.tabIndex = -1;
  focus.focus({ preventScroll: true });

  let requested: number | undefined;
  const position = () => {
    if (!page.isConnected || !target.checkVisibility()) return;
    const bounds = pane.getBoundingClientRect();
    const rect = target.getBoundingClientRect();
    const space = pane.clientHeight - rect.height;
    const inset = Math.min(112, Math.max(16, space / 3));
    const top = Math.max(0, Math.min(pane.scrollHeight - pane.clientHeight,
      Math.round(rect.top - bounds.top + pane.scrollTop - inset)));
    if (requested !== undefined && Math.abs(top - requested) <= 2) return;
    // Keep an already legible row in place. Align long sections at the
    // start, never at their last row or underneath the bottom scroll cue.
    if (requested === undefined && rect.top >= bounds.top + 12 && rect.bottom <= bounds.bottom - 36) {
      requested = top;
      return;
    }
    pane.scrollTo({ top, behavior: reduced || requested !== undefined ? 'instant' : 'smooth' });
    requested = top;
  };
  position();
  if (opened.length) requestAnimationFrame(() => requestAnimationFrame(() => {
    for (const section of opened) section.classList.remove('wp-jump-open');
  }));
  const observer = new ResizeObserver(position);
  observer.observe(page);
  observer.observe(target);
  const events = new AbortController();
  const stop = () => {
    events.abort();
    observer.disconnect();
    clearTimeout(timeout);
  };
  const timeout = window.setTimeout(stop, 900);
  const options = { signal: events.signal, capture: true, passive: true };
  for (const event of ['wheel', 'pointerdown', 'keydown', 'touchstart']) document.addEventListener(event, stop, options);
  if (!reduced) focus.animate(
    [{ boxShadow: 'inset 0 0 0 2px var(--accent-text)' }, { boxShadow: 'inset 0 0 0 2px transparent' }],
    { duration: 880, easing: 'ease-in-out' },
  );
  return stop;
}
