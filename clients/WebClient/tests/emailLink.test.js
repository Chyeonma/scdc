import assert from 'node:assert/strict';
import test from 'node:test';
import { readEmailLink, leaveEmailLink } from '../src/auth/emailLink.js';

const token = 'synthetic_verification_token_for_browser_tests_only';
function browser(path) {
  const b = { location: new URL(path, 'https://scdc.example'), history: { replaceState(_state, _title, url) {
    b.location = new URL(url, b.location);
  } } };
  return b;
}

test('verification fragment is erased immediately and retained only for the current flow', () => {
  const b = browser(`/auth/verify#token=${token}`);
  const link = readEmailLink(b);
  assert.equal(b.location.href, 'https://scdc.example/auth/verify');
  assert.deepEqual(link, { kind: 'verify', token });
  leaveEmailLink(b, link);
  assert.equal(link.token, null);
  assert.equal(b.location.pathname, '/');
});

test('reload without a fragment cannot restore an erased token', () => {
  const b = browser(`/auth/verify#token=${token}`);
  readEmailLink(b);
  assert.equal(readEmailLink(b).token, null);
});

test('ambiguous or malformed link input is erased without being accepted', () => {
  for (const suffix of ['', '#token=short', `#token=${token}&token=${token}`, `#token=${token}&other=1`,
    `?token=${token}`, `?next=https://other.example#token=${token}`, '#token=%00bad', '#token=' + 'a'.repeat(513)]) {
    const b = browser('/auth/verify' + suffix);
    assert.equal(readEmailLink(b).token, null);
    assert.equal(b.location.href, 'https://scdc.example/auth/verify');
  }
});

test('unrelated application hash routes are preserved', () => {
  const b = browser('/#community/server/channels');
  assert.equal(readEmailLink(b), null);
  assert.equal(b.location.hash, '#community/server/channels');
});

test('reset links use the same fragment lifecycle without crossing purposes', () => {
  const b = browser(`/auth/reset#token=${token}`);
  assert.deepEqual(readEmailLink(b), { kind: 'reset', token });
  assert.equal(b.location.href, 'https://scdc.example/auth/reset');
});
