import test from 'node:test';
import assert from 'node:assert/strict';
import {
  MEDIA_PROTOTYPE_DEFAULT_MODE,
  resolveMediaPrototypeMode,
} from '../src/media/mediaPrototypeConfig.js';
import {
  MAX_GLOBAL_PARTICIPANTS,
  MAX_ROOM_PARTICIPANTS,
  MAX_SCREENS_PER_ROOM,
  createMediaPrototypeController,
} from '../src/media/mediaPrototypeState.js';

test('media prototype mode defaults to off and supports mock switch', () => {
  assert.equal(MEDIA_PROTOTYPE_DEFAULT_MODE, 'off');
  assert.equal(resolveMediaPrototypeMode({}), 'off');
  assert.equal(resolveMediaPrototypeMode({ VITE_MEDIA_PROTOTYPE_MODE: 'api' }), 'off');
  assert.equal(resolveMediaPrototypeMode({ VITE_MEDIA_PROTOTYPE_MODE: 'mock' }), 'mock');
});

test('voice room enforces empty state, DEC-101 defaults off, room cap 10, and global cap 20', () => {
  const ctrl = createMediaPrototypeController({ clientInstanceId: '11111111-1111-4111-8111-111111111111' });

  const fullRoomRes = ctrl.joinVoiceRoom('voice-full');
  assert.equal(fullRoomRes.ok, false);
  assert.equal(fullRoomRes.error.code, 'Media.RoomFull');
  assert.equal(fullRoomRes.state.activeRoom, null);

  ctrl.setGlobalOccupiedBaseline(MAX_GLOBAL_PARTICIPANTS);
  const sysFullRes = ctrl.joinVoiceRoom('voice-empty');
  assert.equal(sysFullRes.ok, false);
  assert.equal(sysFullRes.error.code, 'Media.SystemFull');

  ctrl.setGlobalOccupiedBaseline(4);
  const emptyRes = ctrl.joinVoiceRoom('voice-empty');
  assert.equal(emptyRes.ok, true);
  assert.equal(emptyRes.state.activeRoom.participants.length, 1);
  assert.equal(emptyRes.state.sources.microphone, null);
  assert.equal(emptyRes.state.sources.camera, null);
  assert.equal(emptyRes.state.sources.screen, null);
  assert.equal(emptyRes.state.isOwningInstance, true);
  assert.equal(MAX_ROOM_PARTICIPANTS, 10);
  assert.equal(MAX_SCREENS_PER_ROOM, 2);
});

test('direct call reserves 2 slots atomically, enforces first-accept-wins CAS, and handles busy/offline', () => {
  const ctrl = createMediaPrototypeController({
    clientInstanceId: '11111111-1111-4111-8111-111111111111',
    now: () => 1_000_000,
  });
  const contacts = ctrl.getState().contacts;
  const busyPeer = contacts.find((c) => c.presence === 'busy');
  const offlinePeer = contacts.find((c) => c.presence === 'offline');

  assert.equal(ctrl.startDirectCall(busyPeer.id).error.code, 'Media.PeerBusy');
  assert.equal(ctrl.startDirectCall(offlinePeer.id).error.code, 'Media.PeerUnavailable');

  const incoming = ctrl.triggerIncomingCall(contacts[0], { callId: 'call-1', now: 1_000_000 });
  assert.equal(incoming.ok, true);

  // 19/20 global occupied leaves only 1 slot -> direct accept must keep ringing and return SystemFull.
  ctrl.setGlobalOccupiedBaseline(19);
  const denyRes = ctrl.acceptIncomingCall('call-1', { expectedVersion: '1', now: 1_001_000 });
  assert.equal(denyRes.ok, false);
  assert.equal(denyRes.error.code, 'Media.SystemFull');
  assert.equal(denyRes.state.incomingCall.state, 'ringing');

  // Stale version fails with VersionConflict (DEC-100).
  ctrl.setGlobalOccupiedBaseline(10);
  const staleRes = ctrl.acceptIncomingCall('call-1', { expectedVersion: '99', now: 1_002_000 });
  assert.equal(staleRes.ok, false);
  assert.equal(staleRes.error.code, 'Media.VersionConflict');

  const winRes = ctrl.acceptIncomingCall('call-1', { expectedVersion: '1', now: 1_003_000 });
  assert.equal(winRes.ok, true);
  assert.equal(winRes.state.participation.state, 'connected');
  assert.equal(winRes.state.incomingCall, null);
  assert.equal(winRes.state.globalOccupied, 12);
});

test('screen share enforces 2-per-room cap and strips screen audio per DEC-102', () => {
  const ctrl = createMediaPrototypeController({ clientInstanceId: '11111111-1111-4111-8111-111111111111' });
  assert.equal(ctrl.joinVoiceRoom('voice-screens-2').ok, true);

  const blocked = ctrl.reserveAndStartSource('screen', { hasScreenAudio: false });
  assert.equal(blocked.ok, false);
  assert.equal(blocked.error.code, 'Media.ScreenLimit');

  assert.equal(ctrl.releaseOneRemoteScreen().ok, true);

  const started = ctrl.reserveAndStartSource('screen', { hasScreenAudio: true });
  assert.equal(started.ok, true);
  assert.equal(started.strippedScreenAudio, true);
  assert.equal(started.state.lastNotice.code, 'Screen.AudioStripped');

  // Duplicate camera/screen rejected
  assert.equal(ctrl.reserveAndStartSource('screen').error.code, 'Media.SourceLimit');

  // Microphone desiredMuted/confirmedMuted toggle works independently
  assert.equal(ctrl.reserveAndStartSource('microphone').ok, true);
  const muted = ctrl.toggleSourceMute('microphone', true);
  assert.equal(muted.ok, true);
  assert.equal(muted.source.desiredMuted, true);
  assert.equal(muted.source.confirmedMuted, true);
  assert.equal(ctrl.toggleSourceMute('screen', true).error.code, 'Common.ValidationFailed');
});

test('reconnect keeps fixed 30s deadline across heartbeats and clears screen share on resume', () => {
  let clock = 500_000;
  const ctrl = createMediaPrototypeController({
    clientInstanceId: '11111111-1111-4111-8111-111111111111',
    now: () => clock,
  });
  ctrl.joinVoiceRoom('voice-empty');
  const partId = ctrl.getState().participation.id;
  ctrl.reserveAndStartSource('screen');

  const rec = ctrl.startReconnect({ now: clock });
  assert.equal(rec.ok, true);
  const deadline = rec.reconnectDeadlineMs;
  assert.equal(deadline, 530_000);

  // Heartbeat at 29s must not extend reconnect deadline (L05).
  const hb = ctrl.sendHeartbeat({ now: 529_000 });
  assert.equal(hb.ok, true);
  assert.equal(hb.deadlineUnchanged, true);
  assert.equal(ctrl.getState().participation.reconnectDeadlineMs, 530_000);

  // Resume at 29s keeps same participationId and clears screen share.
  const resumeOk = ctrl.attemptResume({ now: 529_000 });
  assert.equal(resumeOk.ok, true);
  assert.equal(resumeOk.participation.id, partId);
  assert.equal(resumeOk.participation.connectionEpoch, '2');
  assert.equal(resumeOk.screenCleared, true);
  assert.equal(resumeOk.state.sources.screen, null);

  // Second disconnect expiring at exactly 30s ends participation (A02).
  ctrl.startReconnect({ now: 600_000 });
  const expired = ctrl.attemptResume({ now: 630_000 });
  assert.equal(expired.ok, false);
  assert.equal(expired.error.code, 'Media.Expired');
  assert.equal(expired.state.participation.state, 'ended');
  assert.equal(expired.state.participation.reason, 'reconnect_timeout');
  assert.equal(expired.state.lastNotice.code, 'Media.Expired');
});

test('revocation stops all active sources within 5s SLA and multi-tab event blocks takeover', () => {
  const tabA = createMediaPrototypeController({ clientInstanceId: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa' });
  const tabB = createMediaPrototypeController({ clientInstanceId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb' });

  const incoming = tabA.triggerIncomingCall(null, { callId: 'call-race' });
  tabB.applyRemoteTabEvent({ type: 'incoming_call', call: incoming.call, originInstanceId: tabA.clientInstanceId });

  const win = tabA.acceptIncomingCall('call-race', { expectedVersion: '1' });
  assert.equal(win.ok, true);

  tabB.applyRemoteTabEvent({
    type: 'call_claimed',
    callId: 'call-race',
    winnerInstanceId: tabA.clientInstanceId,
    version: '2',
    label: 'Gọi riêng với Vg',
  });
  assert.equal(tabB.getState().incomingCall, null);
  assert.equal(tabB.joinVoiceRoom('voice-empty').error.code, 'Media.Busy');

  tabA.reserveAndStartSource('microphone');
  tabA.reserveAndStartSource('camera');
  const revoked = tabA.triggerRevocation('access_revoked');
  assert.equal(revoked.ok, true);
  assert.equal(revoked.cutoff.withinSla, true);
  assert.deepEqual(revoked.cutoff.stoppedSources.sort(), ['camera', 'microphone']);
  assert.equal(tabA.getState().participation.state, 'ended');

  tabB.applyRemoteTabEvent({ type: 'revoked', ownerInstanceId: tabA.clientInstanceId, reason: 'access_revoked' });
  assert.equal(tabB.getState().externalClaim, null);
});

