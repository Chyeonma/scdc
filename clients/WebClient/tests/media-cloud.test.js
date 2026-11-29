import test from 'node:test';
import assert from 'node:assert/strict';
import { cloudConnectionUrl } from '../src/media/cloudConnectionUrl.js';

test('Cloud signaling preserves wss and never downgrades an already secure WebSocket URL', () => {
  assert.equal(cloudConnectionUrl('wss://scdc-dev.livekit.cloud'), 'wss://scdc-dev.livekit.cloud/');
});

for (const url of ['ws://scdc-dev.livekit.cloud', 'https://scdc-dev.livekit.cloud',
  '/livekit', 'wss://scdc-dev.livekit.cloud.evil.test', 'wss://user:secret@scdc-dev.livekit.cloud',
  'wss://scdc-dev.livekit.cloud?access_token=old']) {
  test(`Cloud signaling rejects untrusted or credential-bearing endpoint ${url.split('?')[0]}`, () => {
    assert.throws(() => cloudConnectionUrl(url));
  });
}
