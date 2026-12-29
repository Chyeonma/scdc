import test from 'node:test';
import assert from 'node:assert/strict';
import { createChannelRealtime, isChannelMessageEvent, isChannelRevokedEvent, readChannelHubProblem } from '../src/community/channelRealtime.js';
import { mergeChannelMessages } from '../src/community/channelChatState.js';

class MockChatHub {
  state = 'Disconnected';
  handlers = new Map();
  calls = [];
  closeHandler = null;
  reconnectingHandler = null;
  reconnectedHandler = null;

  on(name, fn) {
    this.handlers.set(name, fn);
  }
  onclose(fn) {
    this.closeHandler = fn;
  }
  onreconnecting(fn) {
    this.reconnectingHandler = fn;
  }
  onreconnected(fn) {
    this.reconnectedHandler = fn;
  }
  async start() {
    this.calls.push(['start']);
    assert(this.handlers.has('ChannelMessageChanged'), 'ChannelMessageChanged handler must be registered before start()');
    assert(this.handlers.has('ChannelAccessRevoked'), 'ChannelAccessRevoked handler must be registered before start()');
    this.state = 'Connected';
  }
  async invoke(name, payload) {
    this.calls.push([name, payload.serverId, payload.channelId]);
    return {
      serverId: payload.serverId,
      channelId: payload.channelId,
      subscribed: name === 'SubscribeChannel',
    };
  }
  async stop() {
    this.state = 'Disconnected';
    this.closeHandler?.();
  }
  emitMessage(event) {
    this.handlers.get('ChannelMessageChanged')?.(event);
  }
  emitChannelRevoked(event) {
    this.handlers.get('ChannelAccessRevoked')?.(event);
  }
  emitSessionRevoked(event) {
    this.handlers.get('AccessRevoked')?.(event);
  }
}

const makeEvent = (version = '1', {
  serverId = 'srv-1',
  channelId = 'ch-1',
  messageId = 'msg-1',
  authorId = 'user-1',
  clientMessageId = 'op-1',
  sequence = '9007199254740993',
  content = `nội dung v${version}`,
} = {}) => ({
  eventId: `evt-${version}`,
  serverId,
  channelId,
  message: {
    id: messageId,
    channelId,
    author: { id: authorId, username: 'sang1', displayName: 'Sáng 1' },
    clientMessageId,
    sequence,
    version,
    content,
    createdAt: '2026-12-01T06:00:00Z',
    editedAt: version === '1' ? null : '2026-12-01T06:01:00Z',
    deletedAt: content === null ? '2026-12-01T06:02:00Z' : null,
  },
});

test('channel typing sends once while subscribed and ignores other rooms', async () => {
  const s = setup();
  const onTyping = [];
  const options = { onMessage: s.onMessage, loadHistory: async () => true, onTyping: event => onTyping.push(event.userId) };
  await s.rt.select({ serverId: 'srv-1', channelId: 'ch-1' }, options);
  s.rt.reportTyping('srv-1', 'other');
  s.rt.reportTyping('srv-1', 'ch-1');
  s.rt.reportTyping('srv-1', 'ch-1');
  const receive = s.hub.handlers.get('ChannelTyping');
  receive({ serverId: 'other', channelId: 'ch-1', userId: 'wrong-server' });
  receive({ serverId: 'srv-1', channelId: 'ch-1', userId: 'peer' });
  await s.rt.select({ serverId: 'srv-1', channelId: 'ch-2' }, options);
  receive({ serverId: 'srv-1', channelId: 'ch-1', userId: 'late' });
  assert.deepEqual(onTyping, ['peer']);
  assert.deepEqual(s.hub.calls.filter(call => call[0] === 'ReportChannelTyping'), [['ReportChannelTyping', 'srv-1', 'ch-1']]);
  await s.rt.stop();
});

function setup(hub = new MockChatHub()) {
  let rows = [{ author: { id: 'user-1' }, clientMessageId: 'op-1', status: 'sending', content: 'nội dung v1' }];
  let actorCurrent = true;
  const states = [];
  const problems = [];
  const revocations = [];
  const sessionRevocations = [];

  const rt = createChannelRealtime({
    connection: hub,
    isCurrent: () => actorCurrent,
    getToken: async () => 'jwt-token',
    onState: (s) => states.push(s),
    onProblem: (p) => problems.push(p),
    onRevoked: (e) => revocations.push(e),
    onSessionRevoked: (e) => sessionRevocations.push(e),
  });

  return {
    rt,
    hub,
    states,
    problems,
    revocations,
    sessionRevocations,
    rows: () => rows,
    onMessage: (e) => { rows = mergeChannelMessages(rows, [e.message]); },
    changeActor: () => { actorCurrent = false; },
  };
}

test('isChannelMessageEvent, isChannelRevokedEvent and readChannelHubProblem validate wire payloads strictly', () => {
  const valid = makeEvent('1');
  assert.equal(isChannelMessageEvent(valid, 'srv-1', 'ch-1'), true);
  assert.equal(isChannelMessageEvent(valid, 'srv-other', 'ch-1'), false);
  assert.equal(isChannelMessageEvent(valid, 'srv-1', 'ch-other'), false);
  assert.equal(isChannelMessageEvent({ ...valid, message: { ...valid.message, version: 1 } }, 'srv-1', 'ch-1'), false);

  const rev = {
    eventId: 'rev-1',
    serverId: 'srv-1',
    channelId: 'ch-1',
    membershipId: 'mem-2',
    reason: 'permission_changed',
  };
  assert.equal(isChannelRevokedEvent(rev, 'srv-1', 'ch-1', 'mem-2'), true);
  assert.equal(isChannelRevokedEvent(rev, 'srv-1', 'ch-1', 'mem-3'), false); // Stale membershipId ignored!
  assert.equal(isChannelRevokedEvent({ ...rev, channelId: null }, 'srv-1', 'ch-1', 'mem-2'), true);

  const hubErr = new Error('An unexpected error occurred invoking \'SubscribeChannel\' on the server. HubException: {"type":"about:blank","title":"Not Found","status":404,"detail":"Denied","errorCode":"RESOURCE_NOT_FOUND"}');
  const problem = readChannelHubProblem(hubErr);
  assert.equal(problem?.status, 404);
  assert.equal(problem?.errorCode, 'RESOURCE_NOT_FOUND');
});

test('events arriving during history catch-up are buffered, keep newest BigInt version, correlate optimistic send, and deduplicate repeats', async () => {
  const s = setup();
  let finishHistory;
  const historyPromise = new Promise((resolve) => { finishHistory = resolve; });

  const selecting = s.rt.select(
    { serverId: 'srv-1', channelId: 'ch-1', membershipId: 'mem-1' },
    { onMessage: s.onMessage, loadHistory: () => historyPromise },
  );
  await new Promise((resolve) => setImmediate(resolve));

  // Emit v2 then stale v1 while history is still loading: buffer must hold v2 and not flush prematurely.
  s.hub.emitMessage(makeEvent('9007199254740993'));
  s.hub.emitMessage(makeEvent('9007199254740992'));
  assert.equal(s.rows()[0].status, 'sending');

  finishHistory(true);
  await selecting;
  assert.equal(s.states.at(-1), 'online');
  assert.equal(s.rows().length, 1);
  assert.equal(s.rows()[0].status, 'sent');
  assert.equal(s.rows()[0].version, '9007199254740993');

  // Duplicate and out-of-order live frames never create duplicates or regress version; tombstone updates cleanly.
  const deleted = makeEvent('9007199254740994', { content: null });
  s.hub.emitMessage(deleted);
  s.hub.emitMessage(makeEvent('9007199254740993'));
  s.hub.emitMessage(deleted);
  assert.equal(s.rows().length, 1);
  assert.equal(s.rows()[0].content, null);
  assert.equal(s.rows()[0].version, '9007199254740994');
  await s.rt.stop();
});

test('channel switch awaits UnsubscribeChannel before SubscribeChannel and drops wrong server/channel/actor frames', async () => {
  const s = setup();
  const handlers = { onMessage: s.onMessage, loadHistory: async () => true };

  await s.rt.select({ serverId: 'srv-1', channelId: 'ch-1', membershipId: 'mem-1' }, handlers);
  await s.rt.select({ serverId: 'srv-1', channelId: 'ch-2', membershipId: 'mem-1' }, handlers);

  assert.deepEqual(s.hub.calls, [
    ['start'],
    ['SubscribeChannel', 'srv-1', 'ch-1'],
    ['UnsubscribeChannel', 'srv-1', 'ch-1'],
    ['SubscribeChannel', 'srv-1', 'ch-2'],
  ]);

  // Frame for previous ch-1 or wrong server must be ignored.
  s.hub.emitMessage(makeEvent('1', { serverId: 'srv-1', channelId: 'ch-1' }));
  s.hub.emitMessage(makeEvent('1', { serverId: 'srv-other', channelId: 'ch-2' }));
  assert.equal(s.rows()[0].status, 'sending');

  // Actor switch immediately invalidates incoming frames.
  s.changeActor();
  s.hub.emitMessage(makeEvent('1', { serverId: 'srv-1', channelId: 'ch-2' }));
  assert.equal(s.rows()[0].status, 'sending');
  await s.rt.stop();
});

test('denied SubscribeChannel (404 RESOURCE_NOT_FOUND) does not call loadHistory, surfaces problem, and never auto-loops', async () => {
  const s = setup();
  let historyCalls = 0;
  s.hub.invoke = async () => {
    throw new Error('HubException: {"status":404,"errorCode":"RESOURCE_NOT_FOUND"}');
  };

  await s.rt.select(
    { serverId: 'srv-1', channelId: 'ch-hidden', membershipId: 'mem-1' },
    { onMessage: s.onMessage, loadHistory: async () => { historyCalls++; return true; } },
  );
  assert.equal(historyCalls, 0);
  assert.equal(s.states.at(-1), 'offline');
  assert.equal(s.problems.length, 1);
  assert.equal(s.problems[0].errorCode, 'RESOURCE_NOT_FOUND');
  assert.equal(s.problems[0].channelId, 'ch-hidden');
  await s.rt.stop();
});

test('reconnect re-subscribes and runs REST history catch-up before resuming live stream', async () => {
  const s = setup();
  let catchupRuns = 0;
  await s.rt.select(
    { serverId: 'srv-1', channelId: 'ch-1', membershipId: 'mem-1' },
    { onMessage: s.onMessage, loadHistory: async () => { catchupRuns++; return true; } },
  );
  assert.equal(catchupRuns, 1);
  assert.equal(s.states.at(-1), 'online');

  s.hub.reconnectingHandler?.();
  assert.equal(s.states.at(-1), 'offline');

  s.hub.reconnectedHandler?.();
  await new Promise((resolve) => setTimeout(resolve, 20));
  assert.equal(catchupRuns, 2);
  assert.equal(s.states.at(-1), 'online');
  assert.equal(
    s.hub.calls.filter((c) => c[0] === 'SubscribeChannel' && c[2] === 'ch-1').length,
    2,
  );
  await s.rt.stop();
});

test('ChannelAccessRevoked ignores old membershipId epoch, revokes current channel, and stops hub on session revocation', async () => {
  const s = setup();
  await s.rt.select(
    { serverId: 'srv-1', channelId: 'ch-1', membershipId: 'mem-current' },
    { onMessage: s.onMessage, loadHistory: async () => true },
  );

  // Old membershipId from prior join must NOT wipe current subscription!
  s.hub.emitChannelRevoked({
    eventId: 'rev-old',
    serverId: 'srv-1',
    channelId: 'ch-1',
    membershipId: 'mem-old',
    reason: 'membership_left',
  });
  assert.equal(s.revocations.length, 0);
  assert.equal(s.states.at(-1), 'online');

  // Matching membershipId revokes the channel subscription immediately while keeping Hub open for other rooms/DMs.
  s.hub.emitChannelRevoked({
    eventId: 'rev-now',
    serverId: 'srv-1',
    channelId: 'ch-1',
    membershipId: 'mem-current',
    reason: 'permission_changed',
  });
  assert.equal(s.revocations.length, 1);
  assert.equal(s.states.at(-1), 'offline');
  assert.equal(s.hub.state, 'Connected');

  // Session revocation stops the Hub transport completely.
  s.hub.emitSessionRevoked({ scope: 'session', conversationId: null, reason: 'session_revoked' });
  assert.equal(s.sessionRevocations.length, 1);
  assert.equal(s.hub.state, 'Disconnected');
  await s.rt.stop();
});

test('multi-page recoverChannelHistory reconciles 105 missed messages across 3 pinned pages, recovers from expired CURSOR_INVALID, and deduplicates out-of-order/duplicate frames', async () => {
  const { recoverChannelHistory, mergeChannelMessages } = await import('../src/community/channelChatState.js');

  const allMessages = Array.from({ length: 106 }, (_, idx) => {
    const seq = idx + 1;
    return {
      id: `msg-${seq}`,
      channelId: 'ch-1',
      clientMessageId: `op-${seq}`,
      author: { id: 'owner-1', username: 'owner', displayName: 'Chủ phòng' },
      sequence: String(seq),
      version: '1',
      content: `Tin số ${seq}`,
      createdAt: '2026-12-02T01:00:00Z',
    };
  });

  let rows = [allMessages[0]];
  let state = {
    rows,
    resumeCursor: 'after:1',
    recoveryCursor: null,
    recoveryThrough: null,
    nextCursor: null,
    throughSequence: '1',
  };
  const afterCalls = [];

  const ok = await recoverChannelHistory({
    cache: state,
    isCurrent: () => true,
    read: async ({ after = null, before = null, through = null } = {}) => {
      if (after !== null) {
        afterCalls.push({ after, through });
        const from = Number(after.split(':')[1]);
        const slice = allMessages.slice(from, Math.min(from + 50, 106));
        const hasMore = from + 50 < 106;
        return {
          items: slice,
          hasMore,
          nextCursor: hasMore ? `after:${from + slice.length}` : null,
          throughSequence: '106',
          resumeCursor: hasMore ? null : 'after:106',
        };
      }
      const upper = before ? Number(before.split(':')[1]) : 107;
      const older = allMessages.filter((m) => Number(m.sequence) < upper);
      const slice = older.slice(Math.max(0, older.length - 50));
      const hasMore = older.length > 50;
      return {
        items: slice,
        hasMore,
        nextCursor: hasMore ? `before:${slice[0].sequence}` : null,
        throughSequence: '106',
        resumeCursor: before ? null : 'after:106',
      };
    },
    merge: (items) => {
      rows = mergeChannelMessages(rows, items);
      state = { ...state, rows };
    },
    progress: (patch) => {
      state = { ...state, ...patch };
    },
  });

  assert.equal(ok, true);
  assert.deepEqual(afterCalls, [
    { after: 'after:1', through: null },
    { after: 'after:51', through: '106' },
    { after: 'after:101', through: '106' },
  ]);
  assert.equal(state.resumeCursor, 'after:106');
  assert.equal(state.recoveryCursor, null);
  assert.equal(rows.length, 106);

  // Out-of-order + duplicate + higher-version live events merge deterministically without duplicates
  rows = mergeChannelMessages(rows, [
    { ...allMessages[105], version: '2', content: 'Tin số 106 đã sửa' },
    { id: 'msg-108', channelId: 'ch-1', clientMessageId: 'op-108', author: { id: 'u2' }, sequence: '108', version: '1', content: 'Tin 108 đến trước' },
    { id: 'msg-107', channelId: 'ch-1', clientMessageId: 'op-107', author: { id: 'u2' }, sequence: '107', version: '1', content: 'Tin 107 đến sau' },
    { ...allMessages[105], version: '1', content: 'Bản cũ v1 bị bỏ qua' },
  ]);
  assert.equal(rows.length, 108);
  assert.equal(rows[105].content, 'Tin số 106 đã sửa');
  assert.equal(rows[106].sequence, '107');
  assert.equal(rows[107].sequence, '108');

  // Expired cursor (`400 CURSOR_INVALID`) falls back to fresh snapshot without throwing or replaying sends
  let expiredRecovered = false;
  const okAfterExpiry = await recoverChannelHistory({
    cache: { rows: [allMessages[105]], resumeCursor: 'expired-cursor', recoveryCursor: null, recoveryThrough: null },
    isCurrent: () => true,
    read: async ({ after = null } = {}) => {
      if (after === 'expired-cursor') {
        throw Object.assign(new Error('Expired cursor'), { status: 400, problem: { errorCode: 'CURSOR_INVALID' } });
      }
      expiredRecovered = true;
      return {
        items: allMessages.slice(56, 106),
        hasMore: true,
        nextCursor: 'before:57',
        throughSequence: '106',
        resumeCursor: 'after:106',
      };
    },
    merge: (items) => { rows = mergeChannelMessages(rows, items); },
    progress: () => {},
  });
  assert.equal(okAfterExpiry, true);
  assert.equal(expiredRecovered, true);
});

test('account_unavailable, membership_left, session_revoked, and 403 ACCOUNT_ACCESS_DENIED fail closed without background retry loops', async () => {
  // 1) account_unavailable on ChannelAccessRevoked stops hub and notifies revocation without scheduling retries
  const s1 = setup();
  await s1.rt.select(
    { serverId: 'srv-1', channelId: 'ch-1', membershipId: 'mem-1' },
    { onMessage: s1.onMessage, loadHistory: async () => true },
  );
  s1.hub.emitChannelRevoked({
    eventId: 'rev-acc-1',
    serverId: 'srv-1',
    channelId: 'ch-1',
    membershipId: 'mem-1',
    reason: 'account_unavailable',
  });
  assert.equal(s1.revocations.length, 1);
  assert.equal(s1.revocations[0].reason, 'account_unavailable');
  assert.equal(s1.hub.state, 'Disconnected');
  await s1.rt.stop();

  // 2) membership_left revokes current membershipId epoch while ignoring stale membershipId from prior join
  const s2 = setup();
  await s2.rt.select(
    { serverId: 'srv-1', channelId: 'ch-1', membershipId: 'mem-new' },
    { onMessage: s2.onMessage, loadHistory: async () => true },
  );
  s2.hub.emitChannelRevoked({
    eventId: 'rev-stale-mem',
    serverId: 'srv-1',
    channelId: 'ch-1',
    membershipId: 'mem-old',
    reason: 'membership_left',
  });
  assert.equal(s2.revocations.length, 0);
  s2.hub.emitChannelRevoked({
    eventId: 'rev-cur-mem',
    serverId: 'srv-1',
    channelId: 'ch-1',
    membershipId: 'mem-new',
    reason: 'membership_left',
  });
  assert.equal(s2.revocations.length, 1);
  assert.equal(s2.revocations[0].reason, 'membership_left');
  await s2.rt.stop();

  // 3) 403 ACCOUNT_ACCESS_DENIED on SubscribeChannel reports problem and never loads history or retries
  const deniedHub = new MockChatHub();
  deniedHub.invoke = async (name, payload) => {
    deniedHub.calls.push([name, payload.serverId, payload.channelId]);
    throw new Error('HubException: {"type":"about:blank","title":"Forbidden","status":403,"detail":"Unverified email","errorCode":"ACCOUNT_ACCESS_DENIED"}');
  };
  const s3 = setup(deniedHub);
  let historyCalled = false;
  await s3.rt.select(
    { serverId: 'srv-1', channelId: 'ch-1', membershipId: 'mem-1' },
    { onMessage: s3.onMessage, loadHistory: async () => { historyCalled = true; return true; } },
  );
  assert.equal(historyCalled, false);
  assert.equal(s3.problems.length, 1);
  assert.equal(s3.problems[0].status, 403);
  assert.equal(s3.problems[0].errorCode, 'ACCOUNT_ACCESS_DENIED');
  await new Promise((resolve) => setTimeout(resolve, 60));
  assert.equal(deniedHub.calls.filter((c) => c[0] === 'SubscribeChannel').length, 1);
  await s3.rt.stop();
});


