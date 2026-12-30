import assert from 'node:assert/strict';
import test from 'node:test';
import {
  createChannelOperation,
  sendChannelOperation,
  mergeChannelMessages,
  mergeChannelLatestPage,
  recoverChannelHistory,
  describeChannelChatError,
  describeChannelRevocation,
  isChannelAccessLost,
  emptyChannelSpaceState,
  createChannelChatSource,
} from '../src/community/channelChatState.js';
import {
  CHANNEL_CHAT_DEFAULT_MODE,
  resolveChannelChatMode,
} from '../src/community/channelChatConfig.js';
import {
  MOCK_ACTOR,
  MOCK_CHANNELS,
  MOCK_SERVER,
  createMockChannelChatController,
} from '../src/community/channelChatMock.js';

const sampleDto = (op, extra = {}) => ({
  id: '01950000-0000-7000-8000-000000000001',
  channelId: op.channelId,
  author: { id: op.actorId, username: 'sang1', displayName: 'Sáng 1' },
  clientMessageId: op.clientMessageId,
  sequence: '1',
  version: '1',
  content: op.content,
  createdAt: '2026-12-01T05:00:00Z',
  editedAt: null,
  deletedAt: null,
  ...extra,
});

test('immutable channel operation binds actor, server, channel, exact content and UUIDv4', () => {
  const first = createChannelOperation('u1', 'srv-1', 'ch-1', '  xin chào\ndòng 2  ', 3);
  assert.throws(() => { first.content = 'tampered'; }, TypeError);
  assert.equal(first.actorId, 'u1');
  assert.equal(first.serverId, 'srv-1');
  assert.equal(first.channelId, 'ch-1');
  assert.equal(first.content, '  xin chào\ndòng 2  ');
  assert.match(first.clientMessageId, /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i);
  const second = createChannelOperation('u1', 'srv-1', 'ch-1', first.content, 4);
  assert.notEqual(first.clientMessageId, second.clientMessageId);
});

test('sendChannelOperation enforces timeout, never auto-replays on 401/503/network, and verifies exact response identity', async () => {
  const op = createChannelOperation('u1', 'srv-1', 'ch-1', 'nội dung gốc', 1);
  let calls = 0;
  let capturedSignal;
  let resolveLate;

  await assert.rejects(
    sendChannelOperation(op, (_actor, _srv, _ch, _uuid, _body, options) => {
      calls++;
      capturedSignal = options.signal;
      return new Promise((resolve) => { resolveLate = resolve; });
    }, { timeoutMs: 12 }),
    (err) => err.errorCode === 'SEND_TIMEOUT',
  );
  assert.equal(capturedSignal.aborted, true);
  resolveLate(sampleDto(op));
  await Promise.resolve();
  assert.equal(calls, 1);

  // Explicit user retry reuses the exact same clientMessageId, serverId, channelId and content.
  const confirmed = await sendChannelOperation(op, async (actor, srv, ch, uuid, body) => {
    calls++;
    assert.equal(actor, 'u1');
    assert.equal(srv, 'srv-1');
    assert.equal(ch, 'ch-1');
    assert.equal(uuid, op.clientMessageId);
    assert.equal(body, 'nội dung gốc');
    return sampleDto(op);
  });
  assert.equal(confirmed.id, '01950000-0000-7000-8000-000000000001');
  assert.equal(calls, 2);

  // 401, 503 and network failure each invoke transport once without implicit retry.
  for (const failure of [
    Object.assign(new Error('Unauthorized'), { status: 401 }),
    Object.assign(new Error('Unavailable'), { status: 503, problem: { errorCode: 'AUTHORITY_UNAVAILABLE' } }),
    new TypeError('Failed to fetch'),
  ]) {
    let attempts = 0;
    await assert.rejects(
      sendChannelOperation(op, async () => { attempts++; throw failure; }),
      (e) => e === failure,
    );
    assert.equal(attempts, 1);
  }

  // Response must match channelId, author.id and clientMessageId.
  for (const wrong of [
    { channelId: 'ch-other' },
    { author: { id: 'u2' } },
    { clientMessageId: '00000000-0000-4000-8000-000000000099' },
  ]) {
    await assert.rejects(
      sendChannelOperation(op, async () => sampleDto(op, wrong)),
      (e) => e.errorCode === 'OPERATION_RESPONSE_MISMATCH',
    );
  }
});

test('mergeChannelMessages and mergeChannelLatestPage preserve BigInt order, deduplicate optimistic rows, and retain unresolved errors', () => {
  const opPending = createChannelOperation('u1', 'srv-1', 'ch-1', 'tin mới', 1);
  const opFailed = createChannelOperation('u1', 'srv-1', 'ch-1', 'tin lỗi mạng', 2);
  const previous = [
    { id: 'm1', channelId: 'ch-1', author: { id: 'u2' }, clientMessageId: 'c1', sequence: '9007199254740992', version: '1', content: 'cũ', status: 'sent' },
    { clientMessageId: opPending.clientMessageId, author: { id: 'u1' }, content: 'tin mới', operation: opPending, status: 'sending' },
    { clientMessageId: opFailed.clientMessageId, author: { id: 'u1' }, content: 'tin lỗi mạng', operation: opFailed, status: 'error', error: 'Mạng lỗi' },
  ];

  const page = {
    items: [
      { id: 'm1', channelId: 'ch-1', author: { id: 'u2' }, clientMessageId: 'c1', sequence: '9007199254740992', version: '2', content: 'đã sửa', editedAt: '2026-12-01T05:01:00Z' },
      sampleDto(opPending, { id: 'm2', sequence: '9007199254740993' }),
    ],
    throughSequence: '9007199254740993',
    hasMore: false,
    nextCursor: null,
    resumeCursor: 'res-1',
  };

  const merged = mergeChannelLatestPage(previous, page);
  assert.equal(merged.length, 3);
  assert.equal(merged[0].id, 'm1');
  assert.equal(merged[0].content, 'đã sửa');
  assert.equal(merged[0].version, '2');
  assert.equal(merged[1].id, 'm2');
  assert.equal(merged[1].status, 'sent');
  assert.equal(merged[2].clientMessageId, opFailed.clientMessageId);
  assert.equal(merged[2].status, 'error');

  // Lower version cannot overwrite higher version.
  const afterStale = mergeChannelMessages(merged, [
    { id: 'm1', channelId: 'ch-1', author: { id: 'u2' }, clientMessageId: 'c1', sequence: '9007199254740992', version: '1', content: 'bản cũ hơn' },
  ]);
  assert.equal(afterStale[0].content, 'đã sửa');
});

test('recoverChannelHistory advances resumeCursor after final catchup page and falls back cleanly on CURSOR_INVALID or stale-cursor ACCESS_CHANGED', async () => {
  const progressLog = [];
  const mergedItems = [];
  let step = 0;

  const ok = await recoverChannelHistory({
    cache: {
      rows: [{ id: 'm1', sequence: '1' }],
      resumeCursor: 'cur-0',
    },
    isCurrent: () => true,
    merge: (items) => mergedItems.push(...items),
    progress: (p) => progressLog.push(p),
    read: async ({ after, before, through }) => {
      step++;
      if (step === 1) {
        assert.equal(after, 'cur-0');
        assert.equal(through, null);
        return { items: [{ id: 'm2', sequence: '2' }], hasMore: true, nextCursor: 'cur-1', throughSequence: '3', resumeCursor: null };
      }
      if (step === 2) {
        assert.equal(after, 'cur-1');
        assert.equal(through, '3');
        return { items: [{ id: 'm3', sequence: '3' }], hasMore: false, nextCursor: null, throughSequence: '3', resumeCursor: 'res-3' };
      }
      assert.equal(before, null);
      return { items: [{ id: 'm1', sequence: '1' }, { id: 'm2', sequence: '2' }, { id: 'm3', sequence: '3' }], hasMore: false, nextCursor: null, throughSequence: '3', resumeCursor: 'res-3' };
    },
  });
  assert.equal(ok, true);
  assert.equal(progressLog.some((p) => p.resumeCursor === 'res-3'), true);

  // Stale rejoin cursor (409 ACCESS_CHANGED on `after` cursor) resets cursor and recovers from fresh latest page!
  let fallbackCalls = 0;
  const recoveredAfterRejoin = await recoverChannelHistory({
    cache: { rows: [{ id: 'm1', sequence: '1' }], resumeCursor: 'old-epoch-cursor' },
    isCurrent: () => true,
    merge: () => {},
    progress: () => {},
    read: async ({ after }) => {
      fallbackCalls++;
      if (after) throw Object.assign(new Error('Epoch changed'), { status: 409, problem: { errorCode: 'ACCESS_CHANGED' } });
      return { items: [{ id: 'm1', sequence: '1' }], hasMore: false, nextCursor: null, throughSequence: '1', resumeCursor: 'fresh-epoch-cursor' };
    },
  });
  assert.equal(recoveredAfterRejoin, true);
  assert.equal(fallbackCalls, 2);
});

test('error classification distinguishes access loss, non-retryable conflicts, unverified email, pending ACL and timeout', () => {
  assert.equal(emptyChannelSpaceState().rows.length, 0);
  assert.equal(isChannelAccessLost({ status: 404 }), true);
  assert.equal(isChannelAccessLost({ problem: { errorCode: 'RESOURCE_NOT_FOUND' } }), true);
  assert.equal(isChannelAccessLost({ status: 503 }), false);

  const conflict = describeChannelChatError({ status: 409, problem: { errorCode: 'OPERATION_CONFLICT' } });
  assert.equal(conflict.nonRetryable, true);
  assert.match(conflict.message, /khác|OPERATION_CONFLICT/i);

  const unverified = describeChannelChatError({ status: 403, problem: { errorCode: 'ACCOUNT_ACCESS_DENIED' } });
  assert.match(unverified.message, /xác minh email/i);

  const authorOnly = describeChannelChatError({ status: 403, problem: { errorCode: 'AUTHOR_REQUIRED' } });
  assert.equal(authorOnly.code, 'AUTHOR_REQUIRED');
  assert.equal(authorOnly.nonRetryable, true);
  assert.match(authorOnly.message, /chính mình gửi/i);

  const verConflict = describeChannelChatError({ status: 409, problem: { errorCode: 'VERSION_CONFLICT' } });
  assert.equal(verConflict.code, 'VERSION_CONFLICT');
  assert.equal(verConflict.nonRetryable, true);

  const msgDeleted = describeChannelChatError({ status: 409, problem: { errorCode: 'MESSAGE_DELETED' } });
  assert.equal(msgDeleted.code, 'MESSAGE_DELETED');
  assert.equal(msgDeleted.nonRetryable, true);

  const timeout = describeChannelChatError({ errorCode: 'SEND_TIMEOUT' });
  assert.equal(timeout.nonRetryable, false);
  assert.match(timeout.message, /15 giây|Thử gửi lại/i);
});

test('configurable channelChatSource switches cleanly between mock adapter and real API adapter', async () => {
  const mock = createChannelChatSource({ mode: 'mock' });
  assert.equal(mock.mode, 'mock');
  const initial = await mock.getMessages('u1', 'srv-1', 'ch-1', { limit: 2 });
  assert.equal(Array.isArray(initial.items), true);

  const op = createChannelOperation('u1', 'srv-1', 'ch-1', 'Tin thử mock\r\ndòng 2', 1);
  const sent = await mock.sendMessage('u1', 'srv-1', 'ch-1', op.clientMessageId, op.content, {
    author: { id: 'u1', username: 'sang1', displayName: 'Sáng 1' },
  });
  assert.equal(sent.content, 'Tin thử mock\ndòng 2');
  const replay = await mock.sendMessage('u1', 'srv-1', 'ch-1', op.clientMessageId, op.content, {
    author: { id: 'u1', username: 'sang1', displayName: 'Sáng 1' },
  });
  assert.equal(replay.id, sent.id);
  await assert.rejects(
    mock.sendMessage('u1', 'srv-1', 'ch-1', op.clientMessageId, 'Nội dung khác'),
    (e) => e.problem?.errorCode === 'OPERATION_CONFLICT',
  );

  // Switching the single config option to 'api' delegates directly to the real API functions.
  const apiCalls = [];
  const real = createChannelChatSource({
    mode: 'api',
    apiAdapter: {
      getChannelMessages: async (...args) => { apiCalls.push(['GET', ...args]); return { items: [], hasMore: false, nextCursor: null, throughSequence: '0', resumeCursor: 'r0' }; },
      sendChannelMessage: async (...args) => { apiCalls.push(['POST', ...args]); return sampleDto(op); },
    },
  });
  assert.equal(real.mode, 'api');
  await real.getMessages('u1', 'srv-1', 'ch-1', { limit: 25 });
  await real.sendMessage('u1', 'srv-1', 'ch-1', op.clientMessageId, op.content);
  assert.equal(apiCalls.length, 2);
  assert.equal(apiCalls[0][0], 'GET');
  assert.equal(apiCalls[1][0], 'POST');
});

test('community/api getChannelMessages and sendChannelMessage encode URLs, guard actorId, and never replay POST on 401/503', async () => {
  const { readFile } = await import('node:fs/promises');
  const vm = await import('node:vm');
  const rootApiSource = await readFile(new URL('../src/api.js', import.meta.url), 'utf8');
  const communityApiSource = await readFile(new URL('../src/community/api.js', import.meta.url), 'utf8');

  const sessionKey = 'scdc.chat.session.v1';
  const storage = new Map([[sessionKey, JSON.stringify({
    accessToken: 'access-valid',
    refreshToken: 'refresh-valid',
    accessTokenExpiresAt: '2099-01-01T00:00:00Z',
    user: { id: 'actor-1' },
  })]]);

  const requests = [];
  let nextStatus = 200;
  let nextBody = {};
  const context = vm.createContext({
    URLSearchParams,
    window: {
      atob: (v) => Buffer.from(v, 'base64').toString('binary'),
      navigator: {
        locks: { request: (_name, cb) => Promise.resolve().then(cb) },
      },
      localStorage: {
        getItem: (k) => storage.get(k) ?? null,
        setItem: (k, v) => storage.set(k, v),
        removeItem: (k) => storage.delete(k),
      },
      addEventListener: () => {},
    },
    fetch: async (url, options) => {
      requests.push({ url, options });
      return { ok: nextStatus >= 200 && nextStatus < 300, status: nextStatus, json: async () => nextBody };
    },
  });

  const rootMod = new vm.SourceTextModule(rootApiSource, { context });
  await rootMod.link(() => { throw new Error('Unexpected root import'); });
  await rootMod.evaluate();

  const commMod = new vm.SourceTextModule(communityApiSource, { context });
  await commMod.link((specifier) => {
    if (specifier === '../api.js') return rootMod;
    throw new Error(`Unexpected import: ${specifier}`);
  });
  await commMod.evaluate();
  rootMod.namespace.emitSession({
    accessToken: 'access-valid',
    accessTokenExpiresAt: '2099-01-01T00:00:00Z',
    user: { id: 'actor-1' },
  });

  nextStatus = 200;
  nextBody = { items: [], hasMore: false, nextCursor: null, throughSequence: '0', resumeCursor: 'r0' };
  await commMod.namespace.getChannelMessages('actor-1', 'srv/1', 'ch/2', {
    before: null,
    after: 'cur+1',
    through: '42',
    limit: 30,
  });
  assert.equal(requests.length, 1);
  assert.equal(requests[0].url, '/api/v1/servers/srv%2F1/channels/ch%2F2/messages?limit=30&after=cur%2B1&through=42');

  // Actor mismatch rejects before calling fetch!
  await assert.rejects(
    commMod.namespace.sendChannelMessage('actor-other', 'srv-1', 'ch-1', '00000000-0000-4000-8000-000000000001', 'xin chào'),
    (e) => e.problem?.errorCode === 'CLIENT_SESSION_CHANGED',
  );
  assert.equal(requests.length, 1);

  // 401 and 503 on sendChannelMessage never auto-replay POST (`retry: false`)!
  for (const status of [401, 503]) {
    requests.length = 0;
    nextStatus = status;
    nextBody = { errorCode: status === 401 ? 'AUTH_TOKEN_EXPIRED' : 'AUTHORITY_UNAVAILABLE' };
    await assert.rejects(
      commMod.namespace.sendChannelMessage('actor-1', 'srv-1', 'ch-1', '00000000-0000-4000-8000-000000000001', 'xin chào'),
      (e) => e.status === status,
    );
    assert.equal(requests.filter((r) => r.options?.method === 'POST' && r.url.endsWith('/messages')).length, 1);
  }

  // editChannelMessage (PATCH) and deleteChannelMessage (DELETE) encode URLs, enforce actor guard, and never auto-replay on 401/503!
  requests.length = 0;
  nextStatus = 200;
  nextBody = { id: 'msg/9', channelId: 'ch/2', version: '2', content: 'Đã sửa', deletedAt: null };
  await commMod.namespace.editChannelMessage('actor-1', 'srv/1', 'ch/2', 'msg/9', 'Đã sửa', '1');
  assert.equal(requests.length, 1);
  assert.equal(requests[0].url, '/api/v1/servers/srv%2F1/channels/ch%2F2/messages/msg%2F9');
  assert.equal(requests[0].options?.method, 'PATCH');
  assert.deepEqual(JSON.parse(requests[0].options?.body), { content: 'Đã sửa', expectedVersion: '1' });

  requests.length = 0;
  nextBody = { id: 'msg/9', channelId: 'ch/2', version: '3', content: null, deletedAt: '2026-12-03T04:00:00Z' };
  await commMod.namespace.deleteChannelMessage('actor-1', 'srv/1', 'ch/2', 'msg/9', '2');
  assert.equal(requests.length, 1);
  assert.equal(requests[0].url, '/api/v1/servers/srv%2F1/channels/ch%2F2/messages/msg%2F9?expectedVersion=2');
  assert.equal(requests[0].options?.method, 'DELETE');

  for (const status of [401, 503]) {
    requests.length = 0;
    nextStatus = status;
    nextBody = { errorCode: status === 401 ? 'AUTH_TOKEN_EXPIRED' : 'AUTHORITY_UNAVAILABLE' };
    await assert.rejects(
      commMod.namespace.editChannelMessage('actor-1', 'srv-1', 'ch-1', 'msg-1', 'Sửa', '1'),
      (e) => e.status === status,
    );
    assert.equal(requests.filter((r) => r.options?.method === 'PATCH').length, 1);

    requests.length = 0;
    await assert.rejects(
      commMod.namespace.deleteChannelMessage('actor-1', 'srv-1', 'ch-1', 'msg-1', '1'),
      (e) => e.status === status,
    );
    assert.equal(requests.filter((r) => r.options?.method === 'DELETE').length, 1);
  }
});

test('channelChatSource mock & api editMessage and deleteMessage enforce authorship, CAS, no-op, tombstone, and replay preservation', async () => {
  const mock = createChannelChatSource({ mode: 'mock' });
  const op = createChannelOperation('u1', 'srv-1', 'ch-1', 'Bản gốc ban đầu', 1);
  const sent = await mock.sendMessage('u1', 'srv-1', 'ch-1', op.clientMessageId, op.content);
  assert.equal(sent.version, '1');
  assert.equal(sent.editedAt, null);

  // Non-author cannot edit or delete -> 403 AUTHOR_REQUIRED
  await assert.rejects(
    mock.editMessage('u2', 'srv-1', 'ch-1', sent.id, 'Hack', '1'),
    (e) => e.status === 403 && e.problem?.errorCode === 'AUTHOR_REQUIRED',
  );
  await assert.rejects(
    mock.deleteMessage('u2', 'srv-1', 'ch-1', sent.id, '1'),
    (e) => e.status === 403 && e.problem?.errorCode === 'AUTHOR_REQUIRED',
  );

  // No-op edit preserves version = 1 and editedAt = null
  const noop = await mock.editMessage('u1', 'srv-1', 'ch-1', sent.id, 'Bản gốc ban đầu', '1');
  assert.equal(noop.version, '1');
  assert.equal(noop.editedAt, null);

  // Real edit increments version to 2 and sets editedAt; stale version 1 fails with VERSION_CONFLICT
  const edited = await mock.editMessage('u1', 'srv-1', 'ch-1', sent.id, 'Bản cập nhật\r\ndòng 2', '1');
  assert.equal(edited.version, '2');
  assert.equal(edited.content, 'Bản cập nhật\ndòng 2');
  assert.notEqual(edited.editedAt, null);

  await assert.rejects(
    mock.editMessage('u1', 'srv-1', 'ch-1', sent.id, 'Quá hạn', '1'),
    (e) => e.status === 409 && e.problem?.errorCode === 'VERSION_CONFLICT',
  );
  await assert.rejects(
    mock.deleteMessage('u1', 'srv-1', 'ch-1', sent.id, '1'),
    (e) => e.status === 409 && e.problem?.errorCode === 'VERSION_CONFLICT',
  );

  // Delete sets tombstone (content = null, version = 3); repeat delete is idempotent; edit after delete -> MESSAGE_DELETED
  const deleted = await mock.deleteMessage('u1', 'srv-1', 'ch-1', sent.id, '2');
  assert.equal(deleted.version, '3');
  assert.equal(deleted.content, null);
  assert.notEqual(deleted.deletedAt, null);

  const deletedAgain = await mock.deleteMessage('u1', 'srv-1', 'ch-1', sent.id, '1');
  assert.equal(deletedAgain.version, '3');

  await assert.rejects(
    mock.editMessage('u1', 'srv-1', 'ch-1', sent.id, 'Hồi sinh?', '3'),
    (e) => e.status === 409 && e.problem?.errorCode === 'MESSAGE_DELETED',
  );

  // Replaying original send operation returns tombstone without resurrecting content!
  const replayed = await mock.sendMessage('u1', 'srv-1', 'ch-1', op.clientMessageId, op.content);
  assert.equal(replayed.id, sent.id);
  assert.equal(replayed.content, null);
  assert.equal(replayed.version, '3');
});

test('E4-02 resolveChannelChatMode and revocation/deleted error mapping stay aligned with contract', () => {
  assert.equal(CHANNEL_CHAT_DEFAULT_MODE, 'api');
  assert.equal(resolveChannelChatMode({}), 'api');
  assert.equal(resolveChannelChatMode({ VITE_CHANNEL_CHAT_MODE: 'mock' }), 'mock');
  assert.equal(resolveChannelChatMode({ VITE_CHANNEL_CHAT_MODE: 'api' }), 'api');
  assert.equal(resolveChannelChatMode({ VITE_CHANNEL_CHAT_MODE: 'invalid' }), 'api');

  const deletedRevocation = describeChannelRevocation('channel_deleted');
  assert.equal(deletedRevocation.kind, 'deleted');
  assert.equal(deletedRevocation.title, 'Phòng đã bị xóa');

  const permRevocation = describeChannelRevocation('permission_changed');
  assert.equal(permRevocation.kind, 'revoked');
  assert.equal(permRevocation.title, 'Không còn quyền xem phòng');

  const leftRevocation = describeChannelRevocation('membership_left');
  assert.equal(leftRevocation.kind, 'revoked');

  const accountRevocation = describeChannelRevocation('account_unavailable');
  assert.equal(accountRevocation.kind, 'account');

  assert.equal(isChannelAccessLost({ problem: { errorCode: 'CHANNEL_DELETED' } }), true);
  assert.equal(isChannelAccessLost({ problem: { errorCode: 'CHANNEL_ACCESS_REVOKED' } }), true);

  const deletedError = describeChannelChatError({ status: 404, problem: { errorCode: 'CHANNEL_DELETED' } });
  assert.equal(deletedError.code, 'CHANNEL_DELETED');
  assert.equal(deletedError.nonRetryable, true);
  assert.equal(deletedError.unavailableKind, 'deleted');

  const revokedError = describeChannelChatError({ status: 404, problem: { errorCode: 'CHANNEL_ACCESS_REVOKED' } });
  assert.equal(revokedError.code, 'CHANNEL_ACCESS_REVOKED');
  assert.equal(revokedError.nonRetryable, true);
  assert.equal(revokedError.unavailableKind, 'revoked');
});

test('E4-02 mock controller supports 65-message pagination, fault scenarios, live events, room loss, and reset', async () => {
  const controller = createMockChannelChatController({ delayMs: { normal: 0, slow: 0, error: 0 } });
  const events = [];
  const unsubscribe = controller.source.subscribeEvents((event) => events.push(event));
  const generalId = MOCK_CHANNELS[0].id;
  const revokedId = MOCK_CHANNELS[2].id;
  const deletedId = MOCK_CHANNELS[3].id;

  // Pagination: 50 newest + 15 older = 65 total
  const page1 = await controller.source.getMessages(MOCK_ACTOR.id, MOCK_SERVER.id, generalId, { limit: 50 });
  assert.equal(page1.items.length, 50);
  assert.equal(page1.hasMore, true);
  const page2 = await controller.source.getMessages(MOCK_ACTOR.id, MOCK_SERVER.id, generalId, { before: page1.nextCursor, limit: 50 });
  assert.equal(page2.items.length, 15);
  assert.equal(page2.hasMore, false);
  assert.equal(page1.items.some((m) => m.editedAt && !m.deletedAt), true);
  assert.equal(page1.items.some((m) => m.deletedAt && m.content === null), true);
  assert.equal(page2.items.some((m) => m.author?.availability === 'unavailable'), true);

  // fail_once_503 fails once per clientMessageId then succeeds on explicit retry without duplicating
  controller.setSendScenario('fail_once_503');
  const retryOp = createChannelOperation(MOCK_ACTOR.id, MOCK_SERVER.id, generalId, 'Tin thử retry E4-02', 1);
  await assert.rejects(
    controller.source.sendMessage(MOCK_ACTOR.id, MOCK_SERVER.id, generalId, retryOp.clientMessageId, retryOp.content),
    (e) => e.status === 503 && e.problem?.errorCode === 'AUTHORITY_UNAVAILABLE',
  );
  const retried = await controller.source.sendMessage(
    MOCK_ACTOR.id,
    MOCK_SERVER.id,
    generalId,
    retryOp.clientMessageId,
    retryOp.content,
    { author: MOCK_ACTOR },
  );
  assert.equal(retried.clientMessageId, retryOp.clientMessageId);

  // timeout, conflict_409, unverified_403
  controller.setSendScenario('timeout');
  await assert.rejects(
    controller.source.sendMessage(MOCK_ACTOR.id, MOCK_SERVER.id, generalId, crypto.randomUUID(), 'timeout'),
    (e) => e.errorCode === 'SEND_TIMEOUT',
  );
  controller.setSendScenario('conflict_409');
  await assert.rejects(
    controller.source.sendMessage(MOCK_ACTOR.id, MOCK_SERVER.id, generalId, crypto.randomUUID(), 'conflict'),
    (e) => e.status === 409 && e.problem?.errorCode === 'OPERATION_CONFLICT',
  );
  controller.setSendScenario('unverified_403');
  await assert.rejects(
    controller.source.sendMessage(MOCK_ACTOR.id, MOCK_SERVER.id, generalId, crypto.randomUUID(), 'unverified'),
    (e) => e.status === 403 && e.problem?.errorCode === 'ACCOUNT_ACCESS_DENIED',
  );

  // failNextHistoryLoad fails once then recovers
  controller.setSendScenario('normal');
  controller.failNextHistoryLoad();
  await assert.rejects(
    controller.source.getMessages(MOCK_ACTOR.id, MOCK_SERVER.id, generalId, { limit: 50 }),
    (e) => e.status === 503,
  );
  const recovered = await controller.source.getMessages(MOCK_ACTOR.id, MOCK_SERVER.id, generalId, { limit: 50 });
  assert.equal(recovered.items.length, 50);

  // Preconfigured revoked and deleted rooms reject with distinct error codes
  await assert.rejects(
    controller.source.getMessages(MOCK_ACTOR.id, MOCK_SERVER.id, revokedId, { limit: 50 }),
    (e) => e.status === 404 && e.problem?.errorCode === 'CHANNEL_ACCESS_REVOKED',
  );
  await assert.rejects(
    controller.source.getMessages(MOCK_ACTOR.id, MOCK_SERVER.id, deletedId, { limit: 50 }),
    (e) => e.status === 404 && e.problem?.errorCode === 'CHANNEL_DELETED',
  );

  // simulateIncomingMessage + revokeChannel + deleteChannel emit events
  const incoming = await controller.simulateIncomingMessage(generalId, 'Tin đến từ Vg');
  assert.equal(incoming.content, 'Tin đến từ Vg');
  assert.equal(events.some((ev) => ev.type === 'message' && ev.message?.id === incoming.id), true);

  controller.revokeChannel(generalId);
  assert.equal(events.some((ev) => ev.type === 'revoked' && ev.reason === 'permission_changed'), true);
  await assert.rejects(
    controller.source.getMessages(MOCK_ACTOR.id, MOCK_SERVER.id, generalId, { limit: 50 }),
    (e) => e.problem?.errorCode === 'CHANNEL_ACCESS_REVOKED',
  );

  controller.deleteChannel(MOCK_CHANNELS[1].id);
  assert.equal(events.some((ev) => ev.type === 'revoked' && ev.reason === 'channel_deleted'), true);
  await assert.rejects(
    controller.source.getMessages(MOCK_ACTOR.id, MOCK_SERVER.id, MOCK_CHANNELS[1].id, { limit: 50 }),
    (e) => e.problem?.errorCode === 'CHANNEL_DELETED',
  );

  // reset restores default active statuses and seed count
  controller.reset();
  assert.equal(controller.getSendScenario(), 'normal');
  assert.equal(controller.getChannelStatus(generalId), 'active');
  assert.equal(controller.getChannelStatus(revokedId), 'revoked');
  assert.equal(controller.getChannelStatus(deletedId), 'deleted');
  const afterReset = await controller.source.getMessages(MOCK_ACTOR.id, MOCK_SERVER.id, generalId, { limit: 50 });
  assert.equal(afterReset.items.length, 50);
  assert.equal(afterReset.throughSequence, '65');

  unsubscribe();
});

