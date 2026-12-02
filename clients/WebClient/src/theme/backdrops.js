// Scene assets and lighting live here; palette.js remains the colour registry.
// Seven code-native SVGs and three generated scenic WebP assets interpret the supplied PDF.
export const THEME_BACKDROPS = Object.freeze({
  'midnight-community': Object.freeze({ image: new URL('./backgrounds/midnight-community.svg', import.meta.url).href, light: '#4c8dff', secondary: '#9ba8fb', name: 'Quỹ đạo xanh đêm' }),
  'graphite-inbox': Object.freeze({ image: new URL('./backgrounds/graphite-inbox.svg', import.meta.url).href, light: '#88bca6', secondary: '#626f72', name: 'Nếp graphite' }),
  'neon-workspace': Object.freeze({ image: new URL('./backgrounds/neon-workspace.svg', import.meta.url).href, light: '#a336ff', secondary: '#2af7fc', name: 'Dải sáng neon' }),
  'carbon-discover': Object.freeze({ image: new URL('./backgrounds/carbon-discover.svg', import.meta.url).href, light: '#fc943d', secondary: '#9a6549', name: 'Nếp carbon và đồng' }),
  'obsidian-minimal': Object.freeze({ image: new URL('./backgrounds/obsidian-minimal.svg', import.meta.url).href, light: '#42628c', secondary: '#1b2944', name: 'Khối obsidian' }),
  'aurora-social': Object.freeze({ image: new URL('./backgrounds/aurora-social.webp', import.meta.url).href, light: '#26cad4', secondary: '#ee55a6', name: 'Dải cực quang' }),
  'slate-focus': Object.freeze({ image: new URL('./backgrounds/slate-focus.svg', import.meta.url).href, light: '#496c87', secondary: '#2b4661', name: 'Các lớp đá slate' }),
  'eclipse-call': Object.freeze({ image: new URL('./backgrounds/eclipse-call.webp', import.meta.url).href, light: '#a661ed', secondary: '#7c50bd', name: 'Nhật thực tím' }),
  'matrix-threads': Object.freeze({ image: new URL('./backgrounds/matrix-threads.svg', import.meta.url).href, light: '#21db87', secondary: '#095c48', name: 'Dòng mã matrix' }),
  'cosmos-home': Object.freeze({ image: new URL('./backgrounds/cosmos-home.webp', import.meta.url).href, light: '#a682cf', secondary: '#5ce0e4', name: 'Tinh vân và hành tinh' }),
});
