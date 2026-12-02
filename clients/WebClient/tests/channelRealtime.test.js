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

