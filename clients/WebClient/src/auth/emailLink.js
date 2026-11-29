// Called once before React mounts: StrictMode must not read an already erased fragment.
export function readEmailLink(browser) {
  const kind = { '/auth/verify': 'verify', '/auth/reset': 'reset' }[browser.location.pathname];
  if (!kind) return null;
  const values = new URLSearchParams(browser.location.hash.slice(1));
  const raw = values.get('token');
  const valid = [...values.keys()].length === 1 && values.getAll('token').length === 1
    && /^[A-Za-z0-9_-]{20,512}$/.test(raw || '') && !browser.location.search;
  browser.history.replaceState(null, '', browser.location.pathname);
  return { kind, token: valid ? raw : null };
}

export function leaveEmailLink(browser, link) {
  link.token = null;
  browser.history.replaceState(null, '', '/');
}
