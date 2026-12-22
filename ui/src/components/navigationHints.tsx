import { setHidden, setText } from '../dom';

// Only the compact rail needs names. Keep the hit area, accessible name and
// keyboard shortcut on the real button. A single label floats outside the
// nav's scroll clip, so it also works at 200% scaling and on the bottom row.
export function createNavigationHints(nav: HTMLElement) {
  let name!: HTMLSpanElement, shortcut!: HTMLElement;
  const panel = (<div class="wp-nav-hint" hidden aria-hidden="true">
    <span ref={name} /><kbd ref={shortcut} />
  </div>) as HTMLDivElement;
  const expanded = matchMedia('(min-width: 760px)');
  const horizontal = matchMedia('(max-width: 459px)');
  let timer = 0;
  let active: HTMLButtonElement | null = null;
  const hide = () => {
    clearTimeout(timer);
    active = null;
    setHidden(panel, true);
  };
  const show = (button: HTMLButtonElement, immediate: boolean) => {
    if (expanded.matches || active === button) return;
    const switching = !panel.hidden;
    hide();
    active = button;
    timer = setTimeout(() => {
      if (!button.checkVisibility() || expanded.matches || active !== button) { hide(); return; }
      setText(name, button.getAttribute('aria-label') ?? '');
      setText(shortcut, (button.getAttribute('aria-keyshortcuts') ?? '').replace('Control+', 'Ctrl '));
      setHidden(panel, false);
      const r = button.getBoundingClientRect();
      const { width, height } = panel.getBoundingClientRect();
      const x = horizontal.matches ? (r.left + r.right - width) / 2 :
        document.documentElement.dir === 'rtl' ? r.left - width - 8 : r.right + 8;
      const y = horizontal.matches ? r.bottom + 6 : (r.top + r.bottom - height) / 2;
      panel.style.left = Math.max(6, Math.min(innerWidth - width - 6, x)) + 'px';
      panel.style.top = Math.max(6, Math.min(innerHeight - height - 6, y)) + 'px';
    }, immediate ? 0 : switching ? 70 : 390);
  };
  nav.addEventListener('scroll', hide, { passive: true });
  window.addEventListener('blur', hide);
  window.addEventListener('resize', hide);
  nav.addEventListener('pointerleave', hide);
  nav.addEventListener('pointerdown', hide);
  nav.addEventListener('focusout', hide);
  nav.addEventListener('keydown', e => {
    if (e.altKey || e.ctrlKey || e.metaKey || e.shiftKey) return;
    if (e.key === 'Escape' && !panel.hidden) { e.preventDefault(); hide(); return; }
    const rtl = document.documentElement.dir === 'rtl';
    const prev = horizontal.matches ? (rtl ? 'ArrowRight' : 'ArrowLeft') : 'ArrowUp';
    const next = horizontal.matches ? (rtl ? 'ArrowLeft' : 'ArrowRight') : 'ArrowDown';
    if (e.key !== prev && e.key !== next && e.key !== 'Home' && e.key !== 'End') return;
    const items = Array.from(nav.children).filter((item): item is HTMLButtonElement =>
      item instanceof HTMLButtonElement && !item.hidden && !item.disabled);
    const i = items.findIndex(item => item === e.target);
    if (i < 0) return;
    e.preventDefault();
    const pos = e.key === 'Home' ? 0 : e.key === 'End' ? items.length - 1 :
      (i + (e.key === next ? 1 : -1) + items.length) % items.length;
    items[pos].focus();
  });
  return {
    panel, hide,
    attach(button: HTMLButtonElement) {
      button.addEventListener('pointerenter', e => {
        if (e.pointerType === 'mouse' && !e.buttons) show(button, false);
      });
      button.addEventListener('focus', () => { if (button.matches(':focus-visible')) show(button, true); });
      button.addEventListener('click', hide);
    },
  };
}
