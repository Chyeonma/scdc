export function readInvitationLink(browser) {
  if (browser.location.pathname !== '/invite') return null;
  const values = new URLSearchParams(browser.location.hash.slice(1));
  const token = values.get('token');
  const valid = !browser.location.search && values.size === 1 && values.getAll('token').length === 1 && /^[A-Za-z0-9_-]{43}$/.test(token || '');
  browser.history.replaceState(null, '', '/invite');
  return { token: valid ? token : null };
}
