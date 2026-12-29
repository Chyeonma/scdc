export const CHANNEL_CHAT_DEFAULT_MODE = 'api';

export function resolveChannelChatMode(env = typeof import.meta !== 'undefined' ? import.meta.env : undefined) {
  const configured = env?.VITE_CHANNEL_CHAT_MODE;
  if (configured === 'mock' || configured === 'api') return configured;
  return CHANNEL_CHAT_DEFAULT_MODE;
}

export const CHANNEL_CHAT_MODE = resolveChannelChatMode();
export const IS_CHANNEL_CHAT_MOCK = CHANNEL_CHAT_MODE === 'mock';

