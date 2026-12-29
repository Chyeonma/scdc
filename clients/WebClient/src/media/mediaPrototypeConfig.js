export const MEDIA_PROTOTYPE_DEFAULT_MODE = 'off';

export function resolveMediaPrototypeMode(env = typeof import.meta !== 'undefined' ? import.meta.env : undefined) {
  const configured = env?.VITE_MEDIA_PROTOTYPE_MODE;
  if (configured === 'mock') return 'mock';
  return MEDIA_PROTOTYPE_DEFAULT_MODE;
}

export const MEDIA_PROTOTYPE_MODE = resolveMediaPrototypeMode();
export const IS_MEDIA_PROTOTYPE_MOCK = MEDIA_PROTOTYPE_MODE === 'mock';

