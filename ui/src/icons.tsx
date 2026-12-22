type ShapeTag = 'path' | 'circle' | 'ellipse' | 'rect' | 'g';
type Shape = string | [ShapeTag, Record<string, string | number>, Shape[]?];

const SVG = 'http://www.w3.org/2000/svg';

const circle = (
  cx: number,
  cy: number,
  r: number,
  extra?: Record<string, string>,
): Shape => ['circle', { cx, cy, r, ...extra }];
const rect = (
  x: number,
  y: number,
  width: number,
  height: number,
  rx: number,
  cls?: string,
): Shape => [
  'rect',
  cls ? { class: cls, x, y, width, height, rx } : { x, y, width, height, rx },
];
const group = (transform: string, children: Shape[]): Shape => [
  'g',
  { transform },
  children,
];
const FILL = { fill: 'currentColor' };
const solid = (d: string): Shape => ['path', { d, fill: 'currentColor', stroke: 'none' }];
const ink = { fill: 'currentColor', stroke: 'none' };
const listener: Shape[] = [
  circle(8, 6.45, 2.25, ink),
  solid('M3.65 13.45a4.35 3.7 0 0 1 8.7 0v.3a.55.55 0 0 1-.55.55H4.2a.55.55 0 0 1-.55-.55z'),
];
const earbud = 'M4.7 7.15v5.25a1.2 1.2 0 0 1-2.4 0V8.2a2.9 2.9 0 1 1 3.95-2.66c0 .9-.54 1.41-1.55 1.61Z';
const microphone: Shape[] = [
  rect(5.7, 1.35, 4.6, 8.15, 2.3),
  'M3.35 7.35a4.65 4.65 0 0 0 9.3 0M8 12v2.65M6 14.65h4',
];
const display: Shape[] = [rect(1.5, 2.5, 13, 8.75, 1.55), 'M5.65 13.75h4.7M8 11.25v2.5'];
const sliders: Shape[] = [
  'M1.65 4.55h3.2m3.15 0h6.35M1.65 11.45h6.35m3.15 0h3.2',
  circle(6.4, 4.55, 1.55), circle(9.6, 11.45, 1.55),
];

const ICONS = {
  play: [solid('M4.5 2.65c0-.5.55-.8.97-.54l8 5.35c.4.26.4.82 0 1.08l-8 5.35c-.42.26-.97-.05-.97-.54Z')],
  pause: [solid('M4 2.5h2.1q.55 0 .55.55v9.9q0 .55-.55.55H4q-.55 0-.55-.55v-9.9q0-.55.55-.55Zm6.05 0h2.1q.55 0 .55.55v9.9q0 .55-.55.55h-2.1q-.55 0-.55-.55v-9.9q0-.55.55-.55Z')],
  previous: [solid('M12.5 3.1c.45-.28 1.02.05 1.02.57v8.66c0 .52-.57.85-1.02.57L5.75 8.55a.65.65 0 0 1 0-1.1ZM3 3.15h1.1q.5 0 .5.5v8.7q0 .5-.5.5H3q-.5 0-.5-.5v-8.7q0-.5.5-.5Z')],
  next: [solid('M3.5 3.1c-.45-.28-1.02.05-1.02.57v8.66c0 .52.57.85 1.02.57l6.75-4.35a.65.65 0 0 0 0-1.1ZM13 3.15h-1.1q-.5 0-.5.5v8.7q0 .5.5.5H13q.5 0 .5-.5v-8.7q0-.5-.5-.5Z')],
  locator: [circle(8, 8, 4.8), circle(8, 8, 1.3, ink), 'M8 1.4v2.4m0 8.4v2.4M1.4 8h2.4m8.4 0h2.4'],
  overview: [earbud, group('translate(16 0) scale(-1 1)', [earbud])],
  'spatial-room': ['M3.1 6.3c-1.05.7-1.65 1.53-1.65 2.42 0 2.15 2.93 3.9 6.55 3.9s6.55-1.75 6.55-3.9c0-.89-.6-1.72-1.65-2.42M8 8.45V5.9', circle(8, 3.7, 2)],
  nod: ['M5 4.45 8 1.6l3 2.85M5 11.55l3 2.85 3-2.85',circle(8,8,1.65,ink)],
  shake: ['M4.45 5 1.6 8l2.85 3M11.55 5l2.85 3-2.85 3',circle(8,8,1.65,ink)],
  pulse: ['M2.35 6.8C1.15 2 5.9.38 8 3.95c2.4-3.7 7.75-1.39 5.75 3.7M3.92 10.8 8 14l4.05-3.2',
    'M1.1 8.9h4.15l1.6-3L9 10.75l1.27-2.8 1.04.95h3.55'],
  'head-gesture': ['M7.7 14H4.9v-2.8H2.75l1.35-2.8V7.2a4.3 4.3 0 1 1 8.6 0c0 2.55-1.8 3.6-1.8 5.1V14', 'M12.6 2.1c1.14.8 1.9 2 2.1 3.45'],
  sound: ['M1.7 6.65v2.7M4.85 3.7v8.6M8 5.3v5.4M11.15 1.9v12.2M14.3 6v4'],
  controls: ['M1.6 4.7h3.1M8.6 4.7h5.8M1.6 11.3h5.8M11.3 11.3h3.1',
    circle(6.6,4.7,1.85),circle(9.4,11.3,1.85)],
  microphone,
  windows: display,
  preferences: [
    'm6.4 3.35.48-1.5h2.24l.48 1.5 1.55.9 1.6-.32 1.12 1.93-1.09 1.19v1.9l1.09 1.19-1.12 1.93-1.6-.32-1.55.9-.48 1.5H6.88l-.48-1.5-1.55-.9-1.6.32-1.12-1.93 1.09-1.19v-1.9L2.13 5.86l1.12-1.93 1.6.32z',
    circle(8, 8, 2.05),
  ],
  'chevron-down': ['m4.65 6.45 3.35 3.35 3.35-3.35'],
  'chevron-right': ['m6.45 4.65 3.35 3.35-3.35 3.35'],
  'chevron-left': ['m9.55 4.65-3.35 3.35 3.35 3.35'],
  close: ['M4 4l8 8M12 4l-8 8'],
  minimize: ['M3.5 8h9'],
  adjustments: sliders,
  compact: [rect(1.5, 2.75, 13, 10.5, 1.55), rect(8.15, 7.4, 3.7, 3.2, .65)],
  appearance: [circle(8, 8, 5.75), solid('M8 2.25a5.75 5.75 0 0 1 0 11.5Z')],
  check: ['M3.5 8.5l3 3 6-7'],
  plus: ['M8 3v10M3 8h10'],
  download: ['M8 2.25v8M4.75 7.25L8 10.5l3.25-3.25M3 13.25h10'],
  bolt: ['M9.2 1L3.4 9h4.1l-.9 6 5.9-8.1H8.4z'],
  heart: [
    'M8 14S2.25 10.6 2.25 6.6A3.1 3.1 0 0 1 8 4.9a3.1 3.1 0 0 1 5.75 1.7C13.75 10.6 8 14 8 14z',
  ],
  info: [circle(8, 8, 6.25), 'M8 7.25v4M8 4.9v.1'],
  warning: [
    'M7.13 2.6a1 1 0 0 1 1.74 0l5.4 9.4a1 1 0 0 1-.87 1.5H2.6a1 1 0 0 1-.87-1.5z',
    'M8 6.25v3M8 11.25v.1',
  ],
  error: [circle(8, 8, 6.25), 'M5.9 5.9l4.2 4.2M10.1 5.9l-4.2 4.2'],
  mic: microphone,
  speaker: ['M2 6h3l4-3v10l-4-3H2z', 'M11 5.5a3.5 3.5 0 0 1 0 5M13 3.5a6 6 0 0 1 0 9'],
  'speaker-muted': ['M1.5 6h3l4-3v10l-4-3h-3z', 'M11 6l4 4m-4 0 4-4'],
  pc: display,
  press: [
    rect(5.75, 6.75, 4.5, 7.5, 2.25),
    'M8 1.75v2.5M4.25 3.25l1.25 1.25M11.75 3.25L10.5 4.5',
  ],
  external: [
    'M9.5 2.25h4.25V6.5M13.75 2.25L8 8M12 9.75V12.5a1.25 1.25 0 0 1-1.25 1.25H3.5a1.25 1.25 0 0 1-1.25-1.25V5.25A1.25 1.25 0 0 1 3.5 4h2.75',
  ],
  bluetooth: ['M4.5 5.25l7 5.5L8 13.75V2.25l3.5 3-7 5.5'],
  power: ['M8 1.75v5.5', 'M4.6 4.1a5.25 5.25 0 1 0 6.8 0'],
  double: [circle(5, 8, 1.65), circle(11, 8, 1.65), 'M2 5.3a4 4 0 0 1 6 0m0 5.4a4 4 0 0 0 6 0'],
  'mic-muted': ['M6 5V4a2 2 0 0 1 4 0v4m-4 .25A2 2 0 0 0 8 10m-4-2a4 4 0 0 0 7 2.65M8 12v2m-2 0h4M2 2l12 12'],
  hold: [circle(8, 8, 2.25), 'M8 1.75a6.25 6.25 0 1 1-6.25 6.25'],
  search: [circle(6.9, 6.9, 4.55), 'm10.15 10.15 3.75 3.75'],
  globe: [
    circle(8, 8, 6.25),
    'M1.75 8h12.5M8 1.75c1.9 1.7 2.85 3.8 2.85 6.25S9.9 12.55 8 14.25C6.1 12.55 5.15 10.45 5.15 8S6.1 3.45 8 1.75z',
  ],
  'preview-wave': [rect(1.35, 2.4, 13.3, 11.2, 2.35), 'M4 8h1.45l1.2-2.75 2.05 5.5L10 8h2'],
  tone: [
    'M5.25 12V3.5l7-1.5V10.5',
    circle(3.75, 12, 1.75),
    circle(10.75, 10.5, 1.75),
  ],
  'nc-off': ['M8 2.15v3.9M4.25 3.85a5.45 5.45 0 1 0 7.5 0'],
  'nc-transparency': [
    ...listener,
    ...[[2.7, 8.3], [2.55, 5.8], [3.65, 3.5], [5.6, 1.95], [8, 1.45],
        [10.4, 1.95], [12.35, 3.5], [13.45, 5.8], [13.3, 8.3]]
      .map(([x, y]) => circle(x, y, .67, ink)),
  ],
  'nc-adaptive': [
    group('translate(-1.1 0)', listener),
    solid('M12.05 1.2Q12.58 3.73 14.95 4.36 12.58 4.98 12.05 7.52 11.5 4.98 9.15 4.36 11.5 3.73 12.05 1.2Z'),
    circle(13.7, 8.2, .68, ink),
  ],
  'nc-anc': [
    ...listener,
    ['path', { d: 'M4 9.05a4.75 4.75 0 1 1 8 0', 'stroke-width': 1.36 }],
  ],
  cycle: [
    'M12.9 6.1A5.25 5.25 0 0 0 3.3 5.4',
    'M2.9 2.75v2.9h2.9',
    'M3.1 9.9a5.25 5.25 0 0 0 9.6.7',
    'M13.1 13.25v-2.9h-2.9',
  ],
  'mic-standard': microphone,
  'mic-voice': [
    'M8 3.5v9',
    'M5.5 5.75v4.5',
    'M10.5 5.75v4.5',
    'M3 7.5v1',
    'M13 7.5v1',
  ],
  'mic-wide': [
    'M2.5 5v6',
    'M5.25 3.25v9.5',
    'M8 5v6',
    'M10.75 3.25v9.5',
    'M13.5 5v6',
  ],
  mixer: [
    'M4 2.5v11M8 2.5v11M12 2.5v11',
    circle(4, 10, 1.75, FILL),
    circle(8, 5.5, 1.75, FILL),
    circle(12, 8.75, 1.75, FILL),
  ],
  latency: [circle(8, 9, 5.25), 'M8 9V6.25M6.5 1.75h3M12.1 4.6l1.15-1.15'],
  'hands-free': [
    'M5.6 2.25H3.9a1.6 1.6 0 0 0-1.6 1.75c.45 5.1 4.6 9.25 9.7 9.7a1.6 1.6 0 0 0 1.75-1.6v-1.7l-2.8-1.15-1.5 1.5a8.1 8.1 0 0 1-3.6-3.6l1.5-1.5z',
  ],
  conversation: [
    'M2.25 4.25a1.5 1.5 0 0 1 1.5-1.5h8.5a1.5 1.5 0 0 1 1.5 1.5v5a1.5 1.5 0 0 1-1.5 1.5H7.25L4.5 13v-2.25h-.75a1.5 1.5 0 0 1-1.5-1.5z',
  ],
  ear: [
    'M4.25 6.25a3.75 3.75 0 1 1 7.5 0c0 2.25-2.25 3-2.25 5a2.25 2.25 0 0 1-4 1.4',
    'M6.5 6.5a1.5 1.5 0 1 1 2.5 1.1',
  ],
  'media-assist': [
    'M5.25 12V3.5l7-1.5V10.5',
    circle(3.75, 12, 1.75),
    circle(10.75, 10.5, 1.75),
  ],
  window: [rect(1.75, 2.75, 12.5, 10.5, 1.5), 'M1.75 5.75h12.5'],
  battery: [rect(1.5, 4.5, 11.4, 7, 1.7), 'M14.7 6.8v2.4M4 7v2M6.4 7v2M8.8 7v2'],
  keyboard: [
    rect(1.75, 3.75, 12.5, 8.5, 1.5),
    'M4.5 6.5h.5M7.25 6.5h.5M10 6.5h.5M5 9.5h6',
  ],
  trash: [
    'M2.75 4.25h10.5M6.25 4.25V2.75h3.5v1.5',
    'M4 4.25l.6 8.6a1 1 0 0 0 1 .9h4.8a1 1 0 0 0 1-.9l.6-8.6M6.75 6.75v4.5M9.25 6.75v4.5',
  ],
  win: [
    rect(2.25, 2.25, 5.25, 5.25, 0.75),
    rect(8.5, 2.25, 5.25, 5.25, 0.75),
    rect(2.25, 8.5, 5.25, 5.25, 0.75),
    rect(8.5, 8.5, 5.25, 5.25, 0.75),
  ],
  shift: ['M8 2.5L2.75 8.25H5.5v5h5v-5h2.75z'],
  enter: ['M13 3.25v5a1.5 1.5 0 0 1-1.5 1.5H3.5M6.25 7L3.5 9.75l2.75 2.75'],
  backspace: [
    'M5.5 3.75h7.25a1 1 0 0 1 1 1v6.5a1 1 0 0 1-1 1H5.5L1.75 8z',
    'M7.5 6.25l3.25 3.5M10.75 6.25L7.5 9.75',
  ],
  'arrow-up': ['M8 13V3M4 7l4-4 4 4'],
  'arrow-down': ['M8 3v10M4 9l4 4 4-4'],
  'arrow-left': ['M13 8H3M7 4L3 8l4 4'],
  'arrow-right': ['M3 8h10M9 4l4 4-4 4'],
} satisfies Record<string, Shape[]>;
export type IconName = keyof typeof ICONS;

const BUD_L = 'M12 12.03A4.5 4.5 0 1 1 14.5 8V19a1.25 1.25 0 0 1-2.5 0Z';
const BUD_R = 'M12 12.03A4.5 4.5 0 1 0 9.5 8V19a1.25 1.25 0 0 0 2.5 0Z';
const PARITY_CRESCENT = 'M8.9 4.8C10.7 2.7 12.7 1.8 15.2 1.8C19.8 1.8 23 5.5 23 10C23 14.4 19.5 18.3 15.1 18.3C12.1 18.3 9.8 16.7 8.7 14.3H12C15.2 14.3 17.4 12.1 17.4 9.4C17.4 6.7 15.2 4.8 12.3 4.8Z';
const GLYPHS = {
  pair: [
    group('translate(-4.5 0)', [BUD_L]),
    group('translate(4.5 0)', [BUD_R]),
  ],
  parity: [PARITY_CRESCENT, group('rotate(180 12 12)', [PARITY_CRESCENT])],
} satisfies Record<string, Shape[]>;
type GlyphName = keyof typeof GLYPHS;

const draw = (parent: Element, shapes: Shape[]): void => {
  for (const shape of shapes) {
    const [tag, attrs, children] =
      typeof shape === 'string'
        ? ['path' as const, { d: shape }, undefined]
        : shape;
    const el = document.createElementNS(SVG, tag);
    for (const [name, value] of Object.entries(attrs)) {
      el.setAttribute(name, String(value));
    }
    if (children) {
      draw(el, children);
    }
    parent.append(el);
  }
};

const svg = (cls: string, viewBox: string, shapes: Shape[]): SVGSVGElement => {
  const el = document.createElementNS(SVG, 'svg');
  el.setAttribute('class', cls);
  el.setAttribute('viewBox', viewBox);
  el.setAttribute('aria-hidden', 'true');
  draw(el, shapes);

  return el;
};

export const Icon = (p: { name: IconName; class?: string }): SVGSVGElement =>
  svg(
    `wp-icon${p.name === 'bolt' || p.name === 'heart' || p.name === 'win' ? ' wp-icon--fill' : ''}${p.class ? ` ${p.class}` : ''}`,
    '0 0 16 16',
    ICONS[p.name],
  );

export const Glyph = (p: { name: GlyphName; class?: string }): SVGSVGElement =>
  svg(p.class ? `wp-icon ${p.class}` : 'wp-icon', '0 0 24 24', GLYPHS[p.name]);

export const Spinner = (p: { class?: string }) => (
  <svg
    class={p.class ? `wp-spinner ${p.class}` : 'wp-spinner'}
    viewBox="0 0 16 16"
    aria-hidden="true"
  >
    <circle class="wp-spinner__track" cx="8" cy="8" r="6" />
    <circle cx="8" cy="8" r="6" stroke-dasharray="12 40" />
  </svg>
);
