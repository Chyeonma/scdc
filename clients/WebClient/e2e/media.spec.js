import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';
import { THEME_PRESETS } from '../src/theme/palette.js';
import { cookieTransport, enterBrowserSession } from './browserSession.js';

const password = 'MediaCall!Test123';
async function account(request) {
  const username = `m${randomUUID().replaceAll('-', '').slice(0, 18)}`;
  const registered = await request.post('/api/v1/auth/register', { data: { username, displayName: username, email: `${username}@example.test`, password } });
  expect(registered.status()).toBe(201);
  const { developmentVerificationToken } = await registered.json();
  expect((await request.post('/api/v1/auth/verify-email', { data: { token: developmentVerificationToken } })).status()).toBe(204);
  const login = await request.post('/api/v1/auth/login', { data: { login: username, password } });
  expect(login.status()).toBe(200); return login.json();
}
async function tab(browser, session, { blockAudio = false } = {}) {
  const context = await browser.newContext({ baseURL: test.info().project.use.baseURL, permissions: ['microphone', 'camera'] });
  if (blockAudio) await context.addInitScript(() => {
    // Deterministic autoplay denial, including browsers otherwise allowing test media.
    window.__mediaBlockAudio = true;
    const play = HTMLMediaElement.prototype.play;
    HTMLMediaElement.prototype.play = function (...args) {
      if (this.tagName === 'AUDIO' && window.__mediaBlockAudio)
        return Promise.reject(new DOMException('Playback requires permission', 'NotAllowedError'));
      return play.apply(this, args);
    };
  });
  await context.addInitScript(() => {
    // Observe real Chromium transports without exposing SDK internals in production code.
    window.__mediaTestPeers = [];
    const Native = window.RTCPeerConnection;
    window.RTCPeerConnection = class extends Native {
      constructor(...args) { super(...args); window.__mediaTestPeers.push(this); }
    };
  });
  const page = await context.newPage(); let instance; let authorization; const cloudSockets = [];
  page.on('websocket', socket => {
    if (new URL(socket.url()).hostname.endsWith('.livekit.cloud')) cloudSockets.push(true);
  });
  page.on('request', request => {
    if (request.url().includes('/api/v1/media/state?')) {
      instance = new URL(request.url()).searchParams.get('clientInstanceId');
      authorization = request.headers().authorization;
    }
  });
  await enterBrowserSession(page, session, '/#home');
  await expect.poll(() => instance, { timeout: 20000 }).toBeTruthy();
  const api = async (path, body, method = 'POST') => {
    const result = await context.request.fetch(`/api/v1/media${path}`, {
      method, headers: { Authorization: authorization }, data: body ?? undefined,
    });
    return { status: result.status(), body: await result.json().catch(() => null) };
  };
  await expect.poll(async () => (await api(`/state?clientInstanceId=${instance}`, null, 'GET')).status, { timeout: 20000 }).toBe(200);
  return { context, page, get instance() { return instance; }, session, api, cloudSockets, close: () => context.close(), state: async () => (await api(`/state?clientInstanceId=${instance}`, null, 'GET')).body.call };
}
async function pair(browser, request, { blockAudio = false } = {}) {
  const first = await account(request), second = await account(request);
  // Warm read-only permit paths before the one-shot mutation on a freshly started stack.
  for (const session of [first, second]) await expect.poll(async () =>
    (await request.get('/api/v1/direct-conversations?limit=1', { headers: { Authorization: `Bearer ${session.accessToken}` } })).status(),
  { timeout: 20000 }).toBe(200);
  const a = await tab(browser, first, { blockAudio }), b = await tab(browser, second);
  try {
    const headers = { Authorization: `Bearer ${first.accessToken}` };
    const open = () => request.post('/api/v1/direct-conversations', { headers, data: { peerUserId: second.user.id } });
    let created = await open();
    if (created.status() === 503) {
      // Main's first EF write can exceed its 1s transaction budget on a cold host.
      // Reconcile this fixture's inbox before one explicit recovery. DM open is
      // idempotent by its canonical user pair; Media mutations are never retried here.
      expect((await created.json()).code).toBe('AUTHORITY_UNAVAILABLE');
      const inbox = await request.get('/api/v1/direct-conversations?limit=20', { headers });
      expect(inbox.status()).toBe(200);
      const existing = (await inbox.json()).items.find(item => item.participants.some(user => user.id === second.user.id));
      if (!existing) { console.log('Cold Messaging DM fixture reconciled; opening the same user pair once more'); created = await open(); }
      else created = { status: () => 200 };
    }
    expect(created.status()).toBe(200);
    const previous = [a.instance, b.instance];
    await Promise.all([a.page.reload(), b.page.reload()]);
    for (const [index, side] of [a, b].entries()) {
      await expect.poll(() => side.instance !== previous[index], { timeout: 20000 }).toBeTruthy();
      await expect.poll(async () => (await side.api(`/state?clientInstanceId=${side.instance}`, null, 'GET')).status, { timeout: 20000 }).toBe(200);
    }
    return { a, b };
  } catch (error) { await a.close(); await b.close(); throw error; }
}
const dialog = tab => tab.page.getByRole('dialog', { name: 'Cuộc gọi', exact: true });
async function start(a, b) {
  await expect(a.page.getByRole('button', { name: 'Gọi thoại / video' })).toBeEnabled();
  await a.page.getByRole('button', { name: 'Gọi thoại / video' }).click();
  await expect(dialog(b).getByText('Cuộc gọi đến', { exact: true })).toBeVisible();
}
async function accept(a, b) {
  await dialog(b).getByRole('button', { name: 'Nhận cuộc gọi', exact: true }).click();
  for (const side of [a, b]) await expect(side.page.getByTestId('media-connection')).toHaveText('Đã kết nối', { timeout: 25000 });
}
async function action(side, call, name, operation = randomUUID()) {
  return side.api(`/calls/${call.id}/${name}`, { expectedVersion: call.version, clientInstanceId: side.instance, clientOperationId: operation });
}
async function received(page, kind) {
  return page.evaluate(async kind => {
    let bytes = 0;
    for (const peer of window.__mediaTestPeers) for (const report of (await peer.getStats()).values())
      if (report.type === 'inbound-rtp' && report.kind === kind) bytes += report.bytesReceived || 0;
    return bytes;
  }, kind);
}

test('real two-browser voice/video, devices initially off, tracks stop after end', async ({ browser, request }) => {
  const { a, b } = await pair(browser, request);
  try {
    await start(a, b); await accept(a, b);
    for (const side of [a, b]) {
      expect(side.cloudSockets.length).toBeGreaterThan(0);
      await expect(dialog(side).getByRole('button', { name: 'Bật micro', exact: true })).toHaveAttribute('aria-pressed', 'false');
      await expect(dialog(side).getByTestId('local-track')).toHaveCount(0);
      await dialog(side).getByRole('button', { name: 'Bật micro', exact: true }).click();
      await expect(dialog(side).getByRole('button', { name: 'Tắt micro', exact: true })).toBeEnabled({ timeout: 15000 });
      await dialog(side).getByRole('button', { name: 'Bật camera', exact: true }).click();
      await expect(dialog(side).getByRole('button', { name: 'Tắt camera', exact: true })).toBeEnabled({ timeout: 15000 });
    }
    for (const side of [a, b]) {
      await expect(dialog(side).locator('[data-testid=remote-track][data-kind=video] video')).toBeVisible({ timeout: 15000 });
      await expect.poll(() => received(side.page, 'video'), { timeout: 20000 }).toBeGreaterThan(0);
      await expect.poll(() => received(side.page, 'audio'), { timeout: 20000 }).toBeGreaterThan(0);
      console.log(`RTP ${side === a ? 'caller' : 'recipient'} received: audio=${await received(side.page, 'audio')} video=${await received(side.page, 'video')} bytes`);
    }
    for (const side of [a, b]) {
      await dialog(side).getByRole('button', { name: 'Tắt micro', exact: true }).click();
      await expect(dialog(side).getByRole('button', { name: 'Bật micro', exact: true })).toHaveAttribute('aria-pressed', 'false');
      await expect.poll(() => side.page.evaluate(() => window.__mediaTestPeers.flatMap(p => p.getSenders())
        .filter(s => s.track?.kind === 'audio').every(s => !s.track.enabled || s.track.readyState === 'ended'))).toBeTruthy();
      await dialog(side).getByRole('button', { name: 'Tắt camera', exact: true }).click();
      await expect(dialog(side).getByRole('button', { name: 'Bật camera', exact: true })).toHaveAttribute('aria-pressed', 'false');
      await expect.poll(() => side.page.locator('[data-testid=local-track] video').evaluateAll(elements =>
        elements.every(element => (element.srcObject?.getVideoTracks() || []).every(track => !track.enabled || track.readyState === 'ended')))).toBeTruthy();
      await dialog(side).getByRole('button', { name: 'Bật micro', exact: true }).click();
      await expect(dialog(side).getByRole('button', { name: 'Tắt micro', exact: true })).toBeEnabled();
      await dialog(side).getByRole('button', { name: 'Bật camera', exact: true }).click();
      await expect.poll(() => side.page.locator('[data-testid=local-track] video').evaluateAll(elements =>
        elements.some(element => (element.srcObject?.getVideoTracks() || []).some(track => track.enabled && track.readyState === 'live')))).toBeTruthy();
    }
    await a.page.screenshot({ path: '../../artifacts/media-cloud/two-browser-call.png' });
    await dialog(a).getByRole('button', { name: 'Kết thúc', exact: true }).click();
    for (const side of [a, b]) {
      await expect(dialog(side).getByText('Cuộc gọi đã kết thúc.', { exact: true })).toBeVisible();
      await expect(side.page.getByTestId('local-track')).toHaveCount(0);
      await expect(side.page.getByTestId('remote-track')).toHaveCount(0);
      await expect.poll(() => side.page.evaluate(() => window.__mediaTestPeers.every(p => p.connectionState === 'closed'))).toBeTruthy();
    }
  } finally { await a.close(); await b.close(); }
});

test('speaker toggle silences only incoming audio, including tracks arriving after mute', async ({ browser, request }) => {
  const { a, b } = await pair(browser, request);
  const audio = side => dialog(side).locator('[data-testid=remote-track][data-kind=audio] audio');
  const volume = async (side, expected) => {
    await expect(audio(side)).toHaveCount(1);
    await expect.poll(() => audio(side).evaluate(element => element.volume)).toBe(expected);
  };
  try {
    await start(a, b); await accept(a, b);
    for (const side of [a, b]) await expect(dialog(side).getByRole('button', { name: 'Tắt loa', exact: true }))
      .toHaveAttribute('aria-pressed', 'true');
    // Mute before the other participant publishes any audio.
    await dialog(a).getByRole('button', { name: 'Tắt loa', exact: true }).click();
    await expect(dialog(a).getByRole('button', { name: 'Bật loa', exact: true })).toHaveAttribute('aria-pressed', 'false');
    await dialog(b).getByRole('button', { name: 'Bật micro', exact: true }).click();
    await volume(a, 0);
    await dialog(b).getByRole('button', { name: 'Bật camera', exact: true }).click();
    await expect(dialog(a).locator('[data-testid=remote-track][data-kind=video] video')).toBeVisible();
    await expect.poll(() => received(a.page, 'video'), { timeout: 20000 }).toBeGreaterThan(0);
    // Muting speakers must not mute this user's microphone or stop Cloud transport.
    await dialog(a).getByRole('button', { name: 'Bật micro', exact: true }).click();
    await volume(a, 0); await volume(b, 1);
    await expect.poll(() => received(b.page, 'audio'), { timeout: 20000 }).toBeGreaterThan(0);
    await dialog(b).getByRole('button', { name: 'Tắt loa', exact: true }).click();
    await volume(b, 0);
    await dialog(a).getByRole('button', { name: 'Bật loa', exact: true }).click();
    await expect(dialog(a).getByRole('button', { name: 'Tắt loa', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await volume(a, 1); await volume(b, 0);
    await expect.poll(() => audio(a).evaluate(element => element.paused)).toBe(false);
    await expect(dialog(a).getByRole('button', { name: 'Tắt micro', exact: true })).toHaveAttribute('aria-pressed', 'true');
    // A later microphone mute/unmute must preserve the listener's speaker setting.
    await dialog(a).getByRole('button', { name: 'Tắt loa', exact: true }).click();
    await dialog(b).getByRole('button', { name: 'Tắt micro', exact: true }).click();
    await expect(dialog(b).getByRole('button', { name: 'Bật micro', exact: true })).toBeEnabled();
    await dialog(b).getByRole('button', { name: 'Bật micro', exact: true }).click();
    await volume(a, 0);
    await dialog(a).getByRole('button', { name: 'Bật loa', exact: true }).click();
    await dialog(b).getByRole('button', { name: 'Bật loa', exact: true }).click();
    await volume(a, 1); await volume(b, 1);
    await dialog(b).getByRole('button', { name: 'Kết thúc', exact: true }).click();
    for (const side of [a, b]) {
      await expect(dialog(side).getByText('Cuộc gọi đã kết thúc.', { exact: true })).toBeVisible();
      await expect(audio(side)).toHaveCount(0);
    }
  } finally { await a.close(); await b.close(); }
});

test('blocked audio playback can be permitted again using the speaker controls', async ({ browser, request }) => {
  const { a, b } = await pair(browser, request, { blockAudio: true });
  try {
    await start(a, b); await accept(a, b);
    await dialog(b).getByRole('button', { name: 'Bật micro', exact: true }).click();
    const permission = dialog(a).getByRole('button', { name: 'Cho phép âm thanh', exact: true });
    await expect(permission).toBeVisible();
    await permission.click();
    await expect(dialog(a).getByRole('alert')).toContainText('Trình duyệt chưa cho phát âm thanh');
    await dialog(a).getByRole('button', { name: 'Tắt loa', exact: true }).click();
    await expect(permission).toHaveCount(0);
    await a.page.evaluate(() => { window.__mediaBlockAudio = false; });
    await dialog(a).getByRole('button', { name: 'Bật loa', exact: true }).click();
    await expect(dialog(a).getByRole('button', { name: 'Tắt loa', exact: true })).toHaveAttribute('aria-pressed', 'true');
    const audio = dialog(a).locator('[data-testid=remote-track][data-kind=audio] audio');
    await expect(audio).toHaveCount(1);
    await expect.poll(() => audio.evaluate(element => !element.paused && element.volume === 1)).toBeTruthy();
    await expect(dialog(a).getByRole('alert')).toHaveCount(0);
    await expect(permission).toHaveCount(0);
    await dialog(a).getByRole('button', { name: 'Kết thúc', exact: true }).click();
    await expect(dialog(b).getByText('Cuộc gọi đã kết thúc.', { exact: true })).toBeVisible();
  } finally { await a.close(); await b.close(); }
});

test('cancel, reject, idempotent replay and payload conflict do not create duplicate calls', async ({ browser, request }) => {
  const { a, b } = await pair(browser, request);
  try {
    const body = { peerUserId: b.session.user.id, clientInstanceId: a.instance, clientOperationId: randomUUID() };
    const created = await a.api('/calls', body); expect(created.status).toBe(200);
    const replay = await a.api('/calls', body); expect(replay.body.call.id).toBe(created.body.call.id);
    const conflict = await a.api('/calls', { ...body, peerUserId: a.session.user.id }); expect(conflict.status).toBe(400);
    const changed = await a.api('/calls', { ...body, clientInstanceId: randomUUID() }); expect(changed.status).toBe(409);
    await expect(dialog(b).getByText('Cuộc gọi đến', { exact: true })).toBeVisible();
    const op = randomUUID(); expect((await action(a, created.body.call, 'cancel', op)).status).toBe(200);
    expect((await action(a, created.body.call, 'cancel', op)).body.call.status).toBe('ended');
    const reused = await action(a, created.body.call, 'end', op);
    expect(reused.status).toBe(409); expect(reused.body.code).toBe('Media.OperationConflict');
    await expect(dialog(b).getByText('Đã hủy cuộc gọi.', { exact: true })).toBeVisible();
    await dialog(a).getByRole('button', { name: 'Đóng', exact: true }).click();
    await dialog(b).getByRole('button', { name: 'Đóng', exact: true }).click();
    await start(a, b);
    await dialog(b).getByRole('button', { name: 'Từ chối', exact: true }).click();
    await expect(dialog(a).getByText('Người nhận đã từ chối.', { exact: true })).toBeVisible();
  } finally { await a.close(); await b.close(); }
});

test('ring times out at 30 seconds and releases both participants', async ({ browser, request }) => {
  const { a, b } = await pair(browser, request);
  try {
    await start(a, b);
    await expect(dialog(a).getByText('Không có trả lời.', { exact: true })).toBeVisible({ timeout: 35000 });
    await expect(dialog(b).getByText('Không có trả lời.', { exact: true })).toBeVisible();
    expect((await action(b, await b.state(), 'accept')).status).toBe(409);
    await dialog(a).getByRole('button', { name: 'Đóng', exact: true }).click();
    await start(a, b); await dialog(a).getByRole('button', { name: 'Hủy gọi', exact: true }).click();
  } finally { await a.close(); await b.close(); }
});

test('group video: simultaneous answers and departure of the initiator', async ({ browser, request }) => {
  test.setTimeout(240000);
  const tabs = [];
  try {
    for (let i = 0; i < 3; ++i) tabs.push(await tab(browser, await account(request)));
    const [a, b, c] = tabs;
    const headers = { Authorization: `Bearer ${a.session.accessToken}` };
    const data = { id: randomUUID(), name: 'Group video', memberIds: [b.session.user.id, c.session.user.id] };
    // Group creation is idempotent by ID. A cold authority may briefly return 503.
    await expect.poll(async () => {
      const result = await request.post('/api/v1/group-conversations', { headers, data });
      if (result.status() !== 503) expect(result.status()).toBe(200);
      return result.status();
    }, { timeout: 30000, intervals: [1000, 2000, 4000] }).toBe(200);
    await a.page.getByRole('button', { name: 'Chat nhóm', exact: true }).click();
    await a.page.getByRole('button', { name: 'Gọi nhóm', exact: true }).click();
    await Promise.all([b, c].map(side => dialog(side).getByRole('button', { name: 'Nhận cuộc gọi' }).click()));
    for (const side of [a, b, c]) {
      await expect(side.page.getByTestId('media-connection')).toHaveText('Đã kết nối', { timeout: 25000 });
      await expect(dialog(side).locator('[data-state=joined]')).toHaveCount(3);
    }
    for (const side of [b, c]) await dialog(side).getByRole('button', { name: 'Bật camera' }).click();
    const videos = side => dialog(side).locator('[data-testid=remote-track][data-kind=video] video');
    await expect(videos(a)).toHaveCount(2, { timeout: 15000 });
    await dialog(a).getByRole('button', { name: 'Rời cuộc gọi' }).click();
    for (const side of [b, c]) {
      await expect(dialog(side).locator('[data-state=joined]')).toHaveCount(2);
      await expect(videos(side)).toHaveCount(1, { timeout: 15000 });
      await expect(side.page.getByTestId('media-connection')).toHaveText('Đã kết nối');
    }
    await dialog(b).getByRole('button', { name: 'Rời cuộc gọi' }).click();
    await expect(dialog(c).getByText('Cuộc gọi đã kết thúc.')).toBeVisible();
  } finally { await Promise.all(tabs.map(side => side.close())); }
});

test('main DM and group messaging remain usable and group headers do not expose direct-call controls', async ({ browser, request }) => {
  const { a, b } = await pair(browser, request);
  try {
    const content = `DM preserved ${randomUUID()}`;
    const composer = a.page.getByRole('textbox', { name: 'Nội dung tin nhắn', exact: true });
    await expect(composer).toBeEnabled(); await composer.fill(content); await composer.press('Enter');
    await expect(b.page.locator('[data-message-id]').filter({ hasText: content })).toHaveCount(1);
    await start(a, b); await dialog(a).getByRole('button', { name: 'Hủy gọi', exact: true }).click();
    await expect(dialog(b).getByText('Đã hủy cuộc gọi.', { exact: true })).toBeVisible();
    const third = await account(request);
    const headers = { Authorization: `Bearer ${a.session.accessToken}` };
    const created = await request.post('/api/v1/group-conversations', { headers, data: {
      id: randomUUID(), name: 'Main group integration', memberIds: [b.session.user.id, third.user.id],
    } });
    expect(created.status()).toBe(200); const group = await created.json();
    await a.page.getByRole('button', { name: 'Chat nhóm', exact: true }).click();
    await expect(a.page.getByRole('heading', { name: group.name, exact: true, level: 1 })).toBeVisible();
    await expect(a.page.getByRole('button', { name: 'Gọi thoại / video' })).toHaveCount(0);
    const text = `Group preserved ${randomUUID()}`;
    await expect(composer).toBeEnabled(); await composer.fill(text); await composer.press('Enter');
    await expect(a.page.locator('[data-message-id]').filter({ hasText: text })).toHaveCount(1);
    const history = await request.get(`/api/v1/group-conversations/${group.id}/messages`, { headers });
    expect(history.ok()).toBeTruthy();
    expect(JSON.stringify(await history.json()).includes(text)).toBeTruthy();
  } finally { await a.close(); await b.close(); }
});

test('two recipient tabs race: exactly one owner; outsider, other tab and forged grants denied', async ({ browser, request }) => {
  const { a, b } = await pair(browser, request);
  const login = await request.post('/api/v1/auth/login', { data: { login: b.session.user.username, password } });
  expect(login.status()).toBe(200);
  const other = await tab(browser, await login.json());
  const outsider = await tab(browser, await account(request));
  try {
    await start(a, b); const call = await b.state();
    expect((await action(outsider, call, 'accept')).status).toBe(404);
    const raced = await Promise.all([action(b, call, 'accept'), action(other, call, 'accept')]);
    expect(raced.map(r => r.status).sort()).toEqual([200, 409]);
    const winner = raced[0].status === 200 ? b : other, loser = winner === b ? other : b;
    await expect(winner.page.getByTestId('media-connection')).toHaveText('Đã kết nối', { timeout: 25000 });
    await expect(dialog(loser).getByText('Cuộc gọi đang mở ở tab hoặc thiết bị khác.', { exact: true })).toBeVisible();
    expect((await loser.api(`/calls/${call.id}/connection`, { clientInstanceId: loser.instance })).status).toBe(409);
    expect((await outsider.api(`/calls/${call.id}?clientInstanceId=${outsider.instance}`, null, 'GET')).status).toBe(404);
    expect((await outsider.api(`/calls/${call.id}/connection`, { clientInstanceId: outsider.instance })).status).toBe(404);
    expect((await outsider.api('/calls', { peerUserId: a.session.user.id, clientInstanceId: outsider.instance, clientOperationId: randomUUID() })).body.code).toBe('Media.PeerBusy');
    expect((await action(loser, await loser.state(), 'end')).status).toBe(409);
    expect((await action(winner, await winner.state(), 'end')).status).toBe(200);
  } finally { await a.close(); await b.close(); await other.close(); await outsider.close(); }
});

test('revoking the real session ends the call and Cloud rejects the stale participant grant', async ({ browser, request }) => {
  const { a, b } = await pair(browser, request);
  try {
    await start(a, b); await accept(a, b); const call = await a.state();
    const grant = await a.api(`/calls/${call.id}/connection`, { clientInstanceId: a.instance }); expect(grant.status).toBe(200);
    const revokedAt = Date.now();
    expect((await b.context.request.post('/api/v1/auth/logout', { headers: cookieTransport, data: {} })).ok()).toBeTruthy();
    await expect(dialog(a).getByText(/Phiên đăng nhập của một người đã kết thúc|Quyền truy cập đang thay đổi/)).toBeVisible({ timeout: 10000 });
    console.log(`Session revocation reached the caller UI after ${Date.now() - revokedAt}ms`);
    expect(Date.now() - revokedAt).toBeLessThan(10000);
    // Assert production call transports close before the separate rejected-join probe.
    await expect.poll(() => a.page.evaluate(() => window.__mediaTestPeers.every(p => p.connectionState === 'closed')),
      { timeout: 10000 }).toBeTruthy();
    await a.page.addScriptTag({ path: 'node_modules/livekit-client/dist/livekit-client.umd.js' });
    await expect.poll(async () => a.page.evaluate(async ({ url, token }) => {
      const room = new window.LivekitClient.Room();
      try {
        await room.connect(url, token, { maxRetries: 0, websocketTimeout: 5000, peerConnectionTimeout: 5000 });
        return false;
      } catch (error) { return error.status === 401 || error.status === 403; }
      finally { await room.disconnect(true); }
    }, { url: grant.body.serverUrl, token: grant.body.token }), { timeout: 15000 }).toBeTruthy();
  } finally { await a.close(); await b.close(); }
});

test('switching all ten PDF palettes during a Cloud call keeps the call, video, microphone and speaker state', async ({ browser, request }) => {
  test.setTimeout(180000);
  const { a, b } = await pair(browser, request);
  try {
    await start(a, b); await accept(a, b);
    const callId = (await a.state()).id;
    await dialog(b).getByRole('button', { name: 'Bật micro', exact: true }).click();
    await expect(dialog(b).getByRole('button', { name: 'Tắt micro', exact: true })).toBeEnabled();
    await dialog(b).getByRole('button', { name: 'Bật camera', exact: true }).click();
    await expect(dialog(a).locator('[data-testid=remote-track][data-kind=video] video')).toBeVisible({ timeout: 15000 });
    await expect.poll(() => received(a.page, 'video'), { timeout: 20000 }).toBeGreaterThan(0);
    await dialog(a).getByRole('button', { name: 'Tắt loa', exact: true }).click();
    const before = await received(a.page, 'video');
    const sockets = a.cloudSockets.length;
    for (const preset of THEME_PRESETS) {
      await a.page.getByRole('button', { name: /^(Cài đặt|Cài đặt tài khoản)$/ }).click();
      const settings = a.page.getByRole('dialog', { name: 'Cài đặt tài khoản', exact: true });
      await settings.getByRole('button', { name: 'Giao diện' }).click();
      await settings.getByRole('radio', { name: preset.name, exact: true }).check();
      await settings.getByRole('button', { name: 'Đóng cài đặt', exact: true }).click();
      await expect(a.page.locator('html')).toHaveAttribute('data-theme', preset.id);
      await expect(a.page.getByTestId('media-connection')).toHaveText('Đã kết nối');
      await expect(dialog(a).getByRole('button', { name: 'Bật loa', exact: true })).toHaveAttribute('aria-pressed', 'false');
      await expect(dialog(a).locator('[data-testid=remote-track][data-kind=video] video')).toBeVisible();
      await expect(dialog(b).getByRole('button', { name: 'Tắt micro', exact: true })).toBeEnabled();
      expect((await a.state()).id).toBe(callId);
    }
    await expect.poll(() => received(a.page, 'video')).toBeGreaterThan(before);
    expect(a.cloudSockets.length).toBe(sockets);
    const audio = dialog(a).locator('[data-testid=remote-track][data-kind=audio] audio');
    await expect(audio).toHaveCount(1);
    expect(await audio.evaluate(element => element.volume)).toBe(0);
    await a.page.screenshot({ path: '../../artifacts/theme/ten-palettes-live-call.png' });
    await dialog(a).getByRole('button', { name: 'Bật loa', exact: true }).click();
    await expect.poll(() => audio.evaluate(element => element.volume)).toBe(1);
    await dialog(a).getByRole('button', { name: 'Kết thúc', exact: true }).click();
    await expect(dialog(b).getByText('Cuộc gọi đã kết thúc.', { exact: true })).toBeVisible();
  } finally { await a.close(); await b.close(); }
});
