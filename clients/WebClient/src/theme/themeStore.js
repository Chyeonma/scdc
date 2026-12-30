import { DEFAULT_PRESET_ID, THEME_PRESET, THEME_STORAGE_KEY, decodeAppearance, getPreset, readableInk, sanitizeColours } from './palette.js';
import { THEME_BACKDROPS } from './backdrops.js';

let preference = { preset: DEFAULT_PRESET_ID, customizations: {}, motion: true };
let snapshot = { preset: THEME_PRESET, colours: THEME_PRESET.colours, customized: false, saved: true, motion: true };
const listeners = new Set();
function publish(saved = true) {
  const preset = getPreset(preference.preset);
  const overrides = preference.customizations[preset.id] || {};
  const colours = Object.freeze({ ...preset.colours, ...overrides });
  snapshot = Object.freeze({ preset, colours, customized: Object.keys(overrides).length > 0, saved, motion: preference.motion });
  const root = document.documentElement;
  root.dataset.theme = preset.id;
  root.dataset.motion = preference.motion ? 'on' : 'off';
  const backdrop = THEME_BACKDROPS[preset.id];
  root.style.setProperty('--theme-scene-image', `url("${backdrop.image}")`);
  root.style.setProperty('--theme-scene-light', backdrop.light);
  root.style.setProperty('--theme-scene-secondary', backdrop.secondary);
  for (const [key, value] of Object.entries(colours))
    root.style.setProperty('--theme-' + key.replace(/[A-Z]/g, letter => '-' + letter.toLowerCase()), value);
  root.style.setProperty('--theme-accent-ink', readableInk(colours.accent));
  root.style.setProperty('--theme-outgoing-ink', readableInk(colours.outgoing));
  listeners.forEach(listener => listener());
}
function save() {
  let saved = true;
  try { localStorage.setItem(THEME_STORAGE_KEY, JSON.stringify({ version: 2, ...preference })); }
  catch { saved = false; }
  publish(saved);
}
export function initializeAppearance() {
  let saved = true;
  try { preference = decodeAppearance(localStorage.getItem(THEME_STORAGE_KEY)); }
  catch { saved = false; }
  publish(saved);
  window.addEventListener('storage', event => {
    if (event.key !== THEME_STORAGE_KEY && event.key !== null) return;
    // A sessionStorage event must never change an appearance stored in localStorage.
    if (event.storageArea && event.storageArea !== localStorage) return;
    preference = decodeAppearance(event.key === null ? null : event.newValue);
    publish();
  });
}
export const themeStore = {
  subscribe(listener) { listeners.add(listener); return () => listeners.delete(listener); },
  getSnapshot: () => snapshot,
  setMotion(enabled) {
    if (typeof enabled !== 'boolean') return;
    preference = { ...preference, motion: enabled };
    save();
  },
  selectPreset(id) {
    if (!getPreset(id)) return;
    preference = { ...preference, preset: id };
    save();
  },
  update(key, value) {
    const clean = sanitizeColours({ [key]: value });
    if (!Object.hasOwn(clean, key)) return;
    const previous = preference.customizations[preference.preset] || {};
    preference = { ...preference, customizations: { ...preference.customizations, [preference.preset]: { ...previous, ...clean } } };
    save();
  },
  reset() {
    const customizations = { ...preference.customizations };
    delete customizations[preference.preset];
    preference = { ...preference, customizations };
    save();
  },
};
