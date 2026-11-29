export function cloudConnectionUrl(value) {
  const url = new URL(value);
  if (url.protocol !== 'wss:' || !url.hostname.endsWith('.livekit.cloud')
      || url.username || url.password || url.search || url.hash || url.pathname !== '/') {
    throw new Error('Máy chủ chưa cung cấp địa chỉ LiveKit Cloud hợp lệ.');
  }
  return url.toString();
}
