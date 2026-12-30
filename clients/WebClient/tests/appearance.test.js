import test from 'node:test';
import assert from 'node:assert/strict';
import { THEME_PRESET, THEME_PRESETS, DEFAULT_PRESET_ID, THEME_STORAGE_KEY, decodeAppearance, readableInk, sanitizeColours } from '../src/theme/palette.js';
import { initializeAppearance, themeStore } from '../src/theme/themeStore.js';
import { THEME_BACKDROPS } from '../src/theme/backdrops.js';
import { readFileSync } from 'node:fs';

const defaults = { preset: DEFAULT_PRESET_ID, customizations: {}, motion: true };
test('stored appearance accepts only editable, complete hex colours', () => {
  assert.deepEqual(sanitizeColours({ accent: '#AABBCC', canvas: 'url(https://example.test)',
    text: '#abc', sidebar: '#000000', style: 'display:none', outgoing: '#102030' }),
  { accent: '#aabbcc', outgoing: '#102030' });
  assert.deepEqual(sanitizeColours(['#123456']), {});
});
test('corrupt, unknown and unsupported appearance preferences recover to Slate Focus', () => {
  for (const raw of [null, '', '{', 'null', '[]', JSON.stringify({ version: 99, preset: DEFAULT_PRESET_ID }),
    JSON.stringify({ version: 2, preset: 'another-design', customizations: { accent: '#abcdef' } })])
    assert.deepEqual(decodeAppearance(raw), defaults);
});
test('first-preview custom Slate colours migrate without losing edits', () => {
  assert.deepEqual(decodeAppearance(JSON.stringify({ version: 1, preset: THEME_PRESET.id,
    colours: { accent: '#ABCDEF', text: '#ffffff' } })),
  { preset: DEFAULT_PRESET_ID, customizations: { [DEFAULT_PRESET_ID]: { accent: '#abcdef', text: '#ffffff' } }, motion: true });
});
test('multi-preset preferences accept known presets and sanitize each custom palette', () => {
  assert.deepEqual(decodeAppearance(JSON.stringify({ version: 2, preset: 'matrix-threads', customizations: {
    'matrix-threads': { outgoing: '#AABBCC', sidebar: '#000000' },
    'slate-focus': { accent: '#102030' }, unknown: { accent: '#ffffff' },
  } })), { preset: 'matrix-threads', motion: true, customizations: {
    'slate-focus': { accent: '#102030' }, 'matrix-threads': { outgoing: '#aabbcc' },
  } });
});
test('every preset has its own local SVG or WebP background without executable or remote content', () => {
  assert.deepEqual(Object.keys(THEME_BACKDROPS).sort(), THEME_PRESETS.map(item => item.id).sort());
  const images = new Set();
  for (const backdrop of Object.values(THEME_BACKDROPS)) {
    images.add(backdrop.image);
    const file = readFileSync(new URL(backdrop.image));
    if (backdrop.image.endsWith('.svg')) {
      const source = file.toString('utf8');
      assert.match(source, /viewBox="0 0 1920 1080"/);
      assert.doesNotMatch(source, /<script|<foreignObject|href=|onload=|<animate/i);
    } else {
      assert.equal(file.subarray(0, 4).toString(), 'RIFF');
      assert.equal(file.subarray(8, 12).toString(), 'WEBP');
    }
    assert.match(backdrop.light, /^#[a-f0-9]{6}$/);
  }
  assert.equal(images.size, 10);
});
test('existing version-2 colours migrate with motion on; disabling motion round trips independently', () => {
  for (const value of [undefined, null, 'false', {}, true])
    assert.equal(decodeAppearance(JSON.stringify({ version: 2, preset: 'cosmos-home', motion: value })).motion, true);
  assert.equal(decodeAppearance(JSON.stringify({ version: 2, preset: 'cosmos-home', motion: false })).motion, false);
});
test('custom colour data cannot add arbitrary CSS properties or prototype keys', () => {
  const raw = '{"__proto__":{"polluted":true},"accent":"#123456","constructor":"#654321"}';
  assert.deepEqual(sanitizeColours(JSON.parse(raw)), { accent: '#123456' });
  assert.equal({}.polluted, undefined);
});
test('all ten PDF presets have unique identities and complete valid palettes', () => {
  assert.equal(THEME_PRESETS.length, 10);
  assert.equal(new Set(THEME_PRESETS.map(item => item.id)).size, 10);
  assert.deepEqual(THEME_PRESETS.map(item => item.number), ['01','02','03','04','05','06','07','08','09','10']);
  for (const item of THEME_PRESETS) {
    assert.deepEqual(Object.keys(item.colours).sort(), Object.keys(THEME_PRESET.colours).sort());
    for (const value of Object.values(item.colours)) assert.match(value, /^#[a-f0-9]{6}$/);
    assert.equal(item.pdfPage, Number(item.number) + 1);
  }
});
function luminance(colour) {
  const channels = [1, 3, 5].map(i => parseInt(colour.slice(i, i + 2), 16) / 255)
    .map(c => c <= .04045 ? c / 12.92 : ((c + .055) / 1.055) ** 2.4);
  return channels[0] * .2126 + channels[1] * .7152 + channels[2] * .0722;
}
function contrast(a, b) { const values = [luminance(a), luminance(b)].sort((x,y) => y-x); return (values[0]+.05)/(values[1]+.05); }
test('default text, secondary text and button/bubble ink stay readable in every PDF palette', () => {
  for (const { id, colours: c } of THEME_PRESETS) {
    for (const surface of ['canvas', 'sidebar', 'panel', 'surface', 'input', 'selected', 'navigationActive'])
      for (const text of ['text', 'muted']) assert.ok(contrast(c[surface], c[text]) >= 4.5, `${id}: ${surface}/${text}`);
    for (const background of ['accent', 'outgoing'])
      assert.ok(contrast(c[background], readableInk(c[background])) >= 4.5, `${id}: ${background} ink`);
  }
});
test('outgoing text remains legible with light and dark user-selected bubbles', () => {
  assert.equal(readableInk('#76c1f6'), '#0b1725');
  assert.equal(readableInk('#ffffff'), '#0b1725');
  assert.equal(readableInk('#000000'), '#ffffff');
  assert.equal(readableInk('#111822'), '#ffffff');
});
test('switching, per-preset reset, reload, blocked storage and cross-tab sync preserve independent palettes', () => {
  const previous = Object.fromEntries(['window', 'document', 'localStorage'].map(key => [key, Object.getOwnPropertyDescriptor(globalThis, key)]));
  const values = new Map(), css = new Map(), events = new Map(), writes = [];
  let denied = false;
  const storage = { getItem: key => values.get(key) ?? null, setItem: (key, value) => {
    if (denied) throw new Error('blocked');
    writes.push(key); values.set(key, value);
  } };
  try {
    globalThis.document = { documentElement: { dataset: {}, style: { setProperty: (key,value) => css.set(key,value) } } };
    globalThis.window = { addEventListener: (key, fn) => events.set(key, fn) };
    Object.defineProperty(globalThis, 'localStorage', { configurable: true, value: storage });
    initializeAppearance();
    assert.equal(document.documentElement.dataset.motion, 'on');
    let notices = 0; const unsubscribe = themeStore.subscribe(() => notices++);
    themeStore.update('outgoing', '#abcdef');
    for (const item of THEME_PRESETS) {
      themeStore.selectPreset(item.id);
      assert.equal(document.documentElement.dataset.theme, item.id);
      assert.equal(css.get('--theme-canvas'), item.colours.canvas);
      assert.equal(css.get('--theme-scene-image'), `url("${THEME_BACKDROPS[item.id].image}")`);
    }
    themeStore.update('outgoing', '#fedcba'); // Cosmos only.
    themeStore.selectPreset(DEFAULT_PRESET_ID);
    assert.equal(themeStore.getSnapshot().colours.outgoing, '#abcdef');
    themeStore.reset();
    assert.equal(themeStore.getSnapshot().colours.outgoing, THEME_PRESET.colours.outgoing);
    themeStore.selectPreset('cosmos-home');
    assert.equal(themeStore.getSnapshot().colours.outgoing, '#fedcba');
    themeStore.setMotion(false);
    assert.equal(document.documentElement.dataset.motion, 'off');
    initializeAppearance();
    assert.equal(themeStore.getSnapshot().motion, false);
    themeStore.selectPreset('eclipse-call');
    assert.equal(themeStore.getSnapshot().motion, false);
    themeStore.selectPreset('cosmos-home');
    assert.equal(themeStore.getSnapshot().preset.id, 'cosmos-home');
    assert.equal(themeStore.getSnapshot().colours.outgoing, '#fedcba');
    const snapshot = themeStore.getSnapshot(); themeStore.selectPreset('__proto__');
    assert.equal(themeStore.getSnapshot(), snapshot);
    themeStore.update('sidebar', '#000000'); assert.equal(themeStore.getSnapshot(), snapshot);
    denied = true; themeStore.selectPreset('matrix-threads');
    assert.equal(themeStore.getSnapshot().saved, false);
    assert.equal(css.get('--theme-accent'), '#3ff79b');
    denied = false;
    events.get('storage')({ key: THEME_STORAGE_KEY, storageArea: {}, newValue: JSON.stringify({ version: 2, preset: 'carbon-discover' }) });
    assert.equal(themeStore.getSnapshot().preset.id, 'matrix-threads'); // Ignore sessionStorage.
    events.get('storage')({ key: THEME_STORAGE_KEY, storageArea: storage, newValue: JSON.stringify({ version: 2, preset: 'carbon-discover' }) });
    assert.equal(themeStore.getSnapshot().preset.id, 'carbon-discover');
    events.get('storage')({ key: null, storageArea: storage, newValue: null });
    assert.equal(themeStore.getSnapshot().preset.id, DEFAULT_PRESET_ID);
    assert.ok(notices > 10); unsubscribe();
    assert.ok(writes.every(key => key === THEME_STORAGE_KEY));
  } finally {
    for (const [key, descriptor] of Object.entries(previous)) {
      if (descriptor) Object.defineProperty(globalThis, key, descriptor); else delete globalThis[key];
    }
  }
});
