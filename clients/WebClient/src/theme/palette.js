// One source for all ten PDF colour concepts. Page 2 = concept 01.
// Colours are sampled from the supplied raster designs; layouts and feature availability stay shared.
const common = Object.freeze({
  text: '#f1f4f9', success: '#46d58c', warning: '#edbd6a',
  danger: '#f193a4', dangerBackground: '#9d3550',
});
function preset(id, number, title, description, swatches, colours) {
  return Object.freeze({ id, number, title, name: `${number} · ${title}`, description,
    pdfPage: Number(number) + 1, swatches: Object.freeze(swatches), colours: Object.freeze({ ...common, ...colours }) });
}
export const THEME_PRESETS = Object.freeze([
  preset('midnight-community', '01', 'Midnight Community', 'Xanh đêm với điểm nhấn xanh dương và tím nhạt.',
    ['#101630', '#273576', '#3982fb', '#9ba8fb'], {
      canvas: '#0e1228', sidebar: '#0d1128', panel: '#151a38', surface: '#202a55',
      surfaceHover: '#2a3567', input: '#1b2144', selected: '#263765', navigationActive: '#273576',
      border: '#293153', borderStrong: '#535d8e', muted: '#b3bddb', accent: '#3982fb',
      accentHover: '#6fa6ff', outgoing: '#2c4283', avatar: '#344981',
    }),
  preset('graphite-inbox', '02', 'Graphite Inbox', 'Nền graphite, sắc xám trung tính và xanh mint.',
    ['#18191d', '#5c5d61', '#b2b2b2', '#94f2bd'], {
      canvas: '#1b1d20', sidebar: '#1c1e21', panel: '#222427', surface: '#34373c',
      surfaceHover: '#41464a', input: '#292d31', selected: '#293d35', navigationActive: '#29483a',
      border: '#353a3e', borderStrong: '#626d69', muted: '#b4beb9', accent: '#94f2bd',
      accentHover: '#bcffda', outgoing: '#2d4d40', avatar: '#3e6050',
    }),
  preset('neon-workspace', '03', 'Neon Workspace', 'Nền tím đậm, tím neon và cyan sáng.',
    ['#992dfc', '#2af7fc', '#be60fc', '#1e1041'], {
      canvas: '#131024', sidebar: '#170f2c', panel: '#201735', surface: '#2b1c44',
      surfaceHover: '#3e285c', input: '#241a3e', selected: '#43255e', navigationActive: '#532582',
      border: '#3a2853', borderStrong: '#715089', muted: '#c1b0d8', accent: '#be60fc',
      accentHover: '#d594ff', outgoing: '#572591', avatar: '#63318b',
    }),
  preset('carbon-discover', '04', 'Carbon Discover', 'Nền carbon, điểm nhấn cam và sắc kem ấm.',
    ['#24242c', '#504f60', '#fc943d', '#fce3cc'], {
      canvas: '#1b1a20', sidebar: '#201e25', panel: '#27242d', surface: '#38313b',
      surfaceHover: '#49404a', input: '#302a33', selected: '#4c382c', navigationActive: '#60402a',
      border: '#3b3440', borderStrong: '#776151', muted: '#c9b9b0', accent: '#fc943d',
      accentHover: '#ffb877', outgoing: '#68432d', avatar: '#795035', text: '#fff2e8',
    }),
  preset('obsidian-minimal', '05', 'Obsidian Minimal', 'Nền đen obsidian, xám lạnh và xanh dương rõ nét.',
    ['#060910', '#282e3c', '#636b80', '#0d5ffe'], {
      canvas: '#0c1017', sidebar: '#090d15', panel: '#11151e', surface: '#252d3b',
      surfaceHover: '#313b4d', input: '#1c222d', selected: '#1e3459', navigationActive: '#1b3769',
      border: '#293140', borderStrong: '#4d5f7a', muted: '#afb8c9', accent: '#0d5ffe',
      accentHover: '#6198ff', outgoing: '#1646a1', avatar: '#294d85',
    }),
  preset('aurora-social', '06', 'Aurora Social', 'Nền xanh tím, cyan, hồng và tím aurora.',
    ['#26cad4', '#ee55a6', '#8d56e8', '#c5a4f0'], {
      canvas: '#101527', sidebar: '#11142a', panel: '#161a32', surface: '#2f304d',
      surfaceHover: '#3e3b60', input: '#22243e', selected: '#263d50', navigationActive: '#1d4d5b',
      border: '#32364f', borderStrong: '#596780', muted: '#c0bbd9', accent: '#26cad4',
      accentHover: '#77eaf1', outgoing: '#674087', avatar: '#6a488d',
    }),
  preset('slate-focus', '07', 'Slate Focus', 'Nền xanh đen, bề mặt slate và điểm nhấn xanh sáng.',
    ['#171c21', '#2b4661', '#677f9b', '#79c6fc'], {
      canvas: '#121923', sidebar: '#111822', panel: '#171f2b', surface: '#2f3a49',
      surfaceHover: '#344456', input: '#202b3a', selected: '#2d3c4e', navigationActive: '#2b4661',
      border: '#2a3543', borderStrong: '#445569', muted: '#adb8c8', accent: '#78c5fb',
      accentHover: '#9cd6ff', outgoing: '#76c1f6', avatar: '#385b7a',
    }),
  preset('eclipse-call', '08', 'Eclipse Call', 'Nền tím eclipse, tím lavender và cyan nhạt.',
    ['#191230', '#874cda', '#c698fa', '#7ef1f8'], {
      canvas: '#110e21', sidebar: '#151027', panel: '#18112e', surface: '#35234f',
      surfaceHover: '#473163', input: '#241936', selected: '#422a60', navigationActive: '#51317c',
      border: '#37264f', borderStrong: '#73558e', muted: '#c5b5d9', accent: '#c698fa',
      accentHover: '#dfbdff', outgoing: '#7041af', avatar: '#694893',
    }),
  preset('matrix-threads', '09', 'Matrix Threads', 'Nền xanh đen matrix, xanh ngọc đậm và mint sáng.',
    ['#051a13', '#045043', '#3ff79b', '#a0fad4'], {
      canvas: '#071e1b', sidebar: '#061a16', panel: '#0a2822', surface: '#174438',
      surfaceHover: '#235749', input: '#10332b', selected: '#174e40', navigationActive: '#045043',
      border: '#1d4238', borderStrong: '#35735f', muted: '#a7c9bc', accent: '#3ff79b',
      accentHover: '#94ffd0', outgoing: '#176449', avatar: '#267157', text: '#e8fff4',
    }),
  preset('cosmos-home', '10', 'Cosmos Home', 'Nền xanh vũ trụ, tím bụi và turquoise.',
    ['#1c1e44', '#634470', '#b38de0', '#5ce0e4'], {
      canvas: '#121627', sidebar: '#12152a', panel: '#181c33', surface: '#32344f',
      surfaceHover: '#424464', input: '#232843', selected: '#393354', navigationActive: '#514067',
      border: '#333651', borderStrong: '#69607e', muted: '#c1b9d5', accent: '#5ce0e4',
      accentHover: '#9cf6f8', outgoing: '#634470', avatar: '#705987',
    }),
]);
export const DEFAULT_PRESET_ID = 'slate-focus';
export const THEME_PRESET = THEME_PRESETS.find(item => item.id === DEFAULT_PRESET_ID);
export const DEFAULT_PALETTE = THEME_PRESET.colours;
export function getPreset(id) { return THEME_PRESETS.find(item => item.id === id); }
export const EDITABLE_COLOURS = Object.freeze([
  { key: 'canvas', label: 'Nền chính' },
  { key: 'panel', label: 'Nền bảng và hộp thoại' },
  { key: 'surface', label: 'Tin nhắn nhận' },
  { key: 'outgoing', label: 'Tin nhắn gửi' },
  { key: 'accent', label: 'Màu nhấn' },
  { key: 'text', label: 'Chữ chính' },
  { key: 'muted', label: 'Chữ phụ' },
]);
export const THEME_STORAGE_KEY = 'scdc.appearance.v1';
const allowed = new Set(EDITABLE_COLOURS.map(field => field.key));
export function sanitizeColours(value) {
  if (!value || typeof value !== 'object' || Array.isArray(value)) return {};
  return Object.fromEntries(Object.entries(value).filter(([key, colour]) =>
    allowed.has(key) && typeof colour === 'string' && /^#[0-9a-f]{6}$/i.test(colour))
    .map(([key, colour]) => [key, colour.toLowerCase()]));
}
export function decodeAppearance(raw) {
  const fallback = () => ({ preset: DEFAULT_PRESET_ID, customizations: {}, motion: true });
  try {
    const value = JSON.parse(raw);
    if (!value || !getPreset(value.preset)) return fallback();
    // Keep the custom Slate palette from the first preview.
    if (value.version === 1 && value.preset === DEFAULT_PRESET_ID) {
      const colours = sanitizeColours(value.colours);
      return { preset: value.preset, customizations: Object.keys(colours).length ? { [value.preset]: colours } : {}, motion: true };
    }
    if (value.version !== 2) return fallback();
    const customizations = {};
    if (value.customizations && typeof value.customizations === 'object' && !Array.isArray(value.customizations)) {
      for (const item of THEME_PRESETS) {
        if (!Object.hasOwn(value.customizations, item.id)) continue;
        const colours = sanitizeColours(value.customizations[item.id]);
        if (Object.keys(colours).length) customizations[item.id] = colours;
      }
    }
    return { preset: value.preset, customizations, motion: value.motion !== false };
  } catch { return fallback(); }
}
export function readableInk(colour) {
  const linear = [1, 3, 5].map(index => {
    const channel = parseInt(colour.slice(index, index + 2), 16) / 255;
    return channel <= .04045 ? channel / 12.92 : ((channel + .055) / 1.055) ** 2.4;
  });
  const luminance = linear[0] * .2126 + linear[1] * .7152 + linear[2] * .0722;
  return luminance > .179 ? '#0b1725' : '#ffffff';
}
