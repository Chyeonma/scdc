import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import vm from 'node:vm';

const source = await readFile(new URL('../src/api.js', import.meta.url), 'utf8');
const legacyKey = 'scdc.chat.session.v1';
const metaKey = 'scdc.chat.session.meta.v1';
const jwt = (sub, sid) => `e30.${Buffer.from(JSON.stringify({ sub, sid })).toString('base64url')}.sig`;
const expiredSession = {
  accessToken: jwt('user-1', 'sid-1'),
  accessTokenExpiresAt: '2000-01-01T00:00:00Z',
  user: { id: 'user-1' },
};
const rotatedSession = {
  accessToken: jwt('user-1', 'sid-1'),
  accessTokenExpiresAt: '2099-01-01T00:00:00Z',
  user: { id: 'user-1' },
};
const response = (status, body) => ({ ok: status >= 200 && status < 300, status, json: async () => body });
const deferred = () => {
  let resolve;
  const promise = new Promise((done) => { resolve = done; });
  return { promise, resolve };
};

function assertNoTokensInStorage(storage) {
  assert.equal(storage.has(legacyKey), false);
  for (const [, value] of storage.entries()) {
    assert.doesNotMatch(value, /accessToken|refreshToken|e30\./);
  }
}

function browser(initialSession = expiredSession) {
  const storage = new Map();
  if (initialSession) {
    storage.set(metaKey, JSON.stringify({
      active: true,
      userId: initialSession.user?.id ?? null,
      sid: initialSession.sessionId ?? (initialSession.accessToken ? JSON.parse(Buffer.from(initialSession.accessToken.split('.')[1], 'base64url').toString()).sid : null),
      revision: 1,
      ...(initialSession.refreshOutcomeUnknown ? { refreshOutcomeUnknown: true } : {}),
    }));
  }
  const tabs = new Set();
  const locks = new Map();
  const channels = new Set();

  class FakeBroadcastChannel {
    constructor(name) {
      this.name = name;
      this.listeners = [];
      channels.add(this);
    }
    addEventListener(type, fn) {
      if (type === 'message') this.listeners.push(fn);
    }
    postMessage(data) {
      for (const ch of channels) {
        if (ch !== this && ch.name === this.name) {
          for (const fn of ch.listeners) fn({ data });
        }
      }
    }
    close() {
      channels.delete(this);
    }
  }

  async function openTab(fetch, { deliverEvents = true, supportLocks = true, seedInMemory = true, useBroadcast = true } = {}) {
    const tab = { deliverEvents, storageListener: null };
    tabs.add(tab);
    const publish = (key) => {
      for (const other of tabs) {
        if (other !== tab && other.deliverEvents) {
          queueMicrotask(() => other.storageListener?.({ key }));
        }
      }
    };
    const window = {
      atob: value => Buffer.from(value, 'base64').toString('binary'),
      navigator: supportLocks ? {
        locks: {
          request(name, callback) {
            const result = (locks.get(name) || Promise.resolve()).then(callback);
            locks.set(name, result.catch(() => {}));
            return result;
          },
        },
      } : {},
      localStorage: {
        getItem: (key) => storage.get(key) ?? null,
        setItem(key, value) { storage.set(key, value); publish(key); },
        removeItem(key) { storage.delete(key); publish(key); },
      },
      addEventListener(event, listener) {
        if (event === 'storage') tab.storageListener = listener;
      },
    };
    const context = {
      window,
      fetch,
      URLSearchParams,
      ...(useBroadcast ? { BroadcastChannel: FakeBroadcastChannel } : {}),
    };
    const module = new vm.SourceTextModule(source, { context: vm.createContext(context) });
    await module.link(() => { throw new Error('Unexpected import'); });
    await module.evaluate();
    if (seedInMemory && initialSession && supportLocks) {
      module.namespace.emitSession(initialSession);
    }
    return module.namespace;
  }

  return { openTab, storage };
}

test('legacy localStorage session bundle is purged and tokens never persist to localStorage', async () => {
  const app = browser(null);
  app.storage.set(legacyKey, JSON.stringify({ accessToken: 'old-access', refreshToken: 'old-refresh' }));
  const tab = await app.openTab(async (url, options) => {
    assert.equal(url, '/api/v1/auth/login');
    assert.equal(options.credentials, 'same-origin');
    assert.equal(options.headers['X-SCDC-Token-Transport'], 'cookie');
    return response(200, { ...rotatedSession, refreshToken: '' });
  }, { seedInMemory: false });
  await tab.login({ login: 'sang', password: 'pw' });
  assert.equal(tab.sessionStore.getSnapshot().accessToken, rotatedSession.accessToken);
  assert.equal('refreshToken' in tab.sessionStore.getSnapshot(), false);
  assertNoTokensInStorage(app.storage);
});

test('bootstrapSession recovers accessToken from HttpOnly cookie on reload without storing tokens', async () => {
  const app = browser(rotatedSession);
  let calls = 0;
  const tab = await app.openTab(async (url, options) => {
    calls++;
    assert.equal(url, '/api/v1/auth/refresh');
    assert.equal(options.credentials, 'same-origin');
    assert.equal(options.headers['X-SCDC-Token-Transport'], 'cookie');
    assert.deepEqual(JSON.parse(options.body), {});
    return response(200, { ...rotatedSession, accessToken: jwt('user-1', 'sid-1') });
  }, { seedInMemory: false });
  assert.equal(tab.sessionStore.getSnapshot(), null);
  await tab.bootstrapSession();
  assert.equal(calls, 1);
  assert.equal(tab.sessionStore.getSnapshot().user.id, 'user-1');
  assertNoTokensInStorage(app.storage);
});

test('Redis 503 during refresh preserves metadata and prevents reusing the uncertain cookie, including after reload', async () => {
  const app = browser(); let requests = 0;
  const fetch = async () => { requests++; return response(503, { errorCode: 'ACCESS_CHECK_UNAVAILABLE' }); };
  const tab = await app.openTab(fetch);
  await assert.rejects(tab.getAccessToken(), error => error.status === 503);
  assert.equal(tab.sessionStore.getSnapshot().refreshOutcomeUnknown, true);
  await assert.rejects(tab.getAccessToken(), error => error.status === 503);
  const reloaded = await app.openTab(fetch, { seedInMemory: false });
  await reloaded.bootstrapSession();
  await assert.rejects(reloaded.getAccessToken(), error => error.status === 503);
  assert.equal(requests, 1);
  assertNoTokensInStorage(app.storage);
});

test('accepted revocation is surfaced as pending without reporting completion or replaying the mutation', async () => {
  let requests = 0;
  const tab = await browser(rotatedSession).openTab(async () => {
    requests++;
    return response(202, { operationId: 'pending-operation', phase: 'fencing', statusPath: '/api/v1/auth/revocations/pending-operation' });
  });
  await assert.rejects(tab.revokeSession('session'), error => error.status === 202 && error.problem.operationId === 'pending-operation');
  assert.equal(requests, 1);
});

test('cancellation during token preflight prevents a queued send after refresh completes', async () => {
  const started = deferred(), refresh = deferred(), controller = new AbortController(); let calls = 0;
  const tab = await browser().openTab(async url => {
    calls++; assert.equal(url, '/api/v1/auth/refresh'); started.resolve(); return refresh.promise;
  });
  const pending = tab.sendDirectMessage('AB', 'operation', 'hello', { signal: controller.signal });
  const rejected = assert.rejects(pending, error => error.name === 'AbortError');
  await started.promise; controller.abort(); refresh.resolve(response(200, rotatedSession));
  await rejected; assert.equal(calls, 1);
  await assert.rejects(tab.sendDirectMessage('AB', 'operation', 'hello', { signal: controller.signal }));
  assert.equal(calls, 1);
});

test('two tabs refreshing together rotate a shared refresh cookie only once via BroadcastChannel and Web Locks', async () => {
  const app = browser();
  let rotations = 0;
  const freshAccess = `${jwt('user-1', 'sid-1')}-rotated`;
  const fetch = async (url, options) => {
    assert.equal(url, '/api/v1/auth/refresh');
    assert.equal(options.credentials, 'same-origin');
    rotations++;
    return response(200, { ...rotatedSession, accessToken: freshAccess });
  };
  const first = await app.openTab(fetch);
  const second = await app.openTab(fetch);
  assert.deepEqual(await Promise.all([first.getAccessToken(), second.getAccessToken()]), [freshAccess, freshAccess]);
  assert.equal(rotations, 1);
  assertNoTokensInStorage(app.storage);
});

test('a delayed 401 uses the other tab\'s new access token without another rotation', async () => {
  const app = browser({ ...expiredSession, accessTokenExpiresAt: rotatedSession.accessTokenExpiresAt });
  const freshAccess = `${jwt('user-1', 'sid-1')}-v2`;
  const oldRequest = deferred();
  const requestStarted = deferred();
  let rotations = 0;
  const fetch = async (url, options) => {
    if (url.endsWith('/refresh')) {
      rotations++;
      return response(200, { ...rotatedSession, accessToken: freshAccess });
    }
    if (options.headers.Authorization === `Bearer ${expiredSession.accessToken}`) {
      if (url.endsWith('/users/me')) {
        requestStarted.resolve();
        return oldRequest.promise;
      }
      return response(401, {});
    }
    return response(200, { ok: true });
  };
  const first = await app.openTab(fetch);
  const second = await app.openTab(fetch);
  const pending = first.api('/users/me');
  await requestStarted.promise;
  await second.api('/auth/sessions');
  oldRequest.resolve(response(401, {}));
  await pending;
  assert.equal(rotations, 1);
});

test('logout in another tab is propagated and a pending refresh cannot restore it', async () => {
  const app = browser();
  const started = deferred();
  const refreshResponse = deferred();
  const first = await app.openTab(async () => { started.resolve(); return refreshResponse.promise; });
  const second = await app.openTab(async () => { throw new Error('Unexpected request'); });
  const pending = first.getAccessToken();
  await started.promise;
  second.emitSession(null);
  refreshResponse.resolve(response(200, rotatedSession));
  assert.equal(await pending, '');
  assert.equal(first.sessionStore.getSnapshot(), null);
  assert.equal(second.sessionStore.getSnapshot(), null);
  assert.equal(app.storage.has(metaKey), false);
});

test('a failed old refresh cannot clear a newer login', async () => {
  const app = browser();
  const started = deferred();
  const refreshResponse = deferred();
  const newer = { accessToken: jwt('user-2', 'sid-2'), accessTokenExpiresAt: rotatedSession.accessTokenExpiresAt, user: { id: 'user-2' } };
  const first = await app.openTab(async () => { started.resolve(); return refreshResponse.promise; });
  const second = await app.openTab(async () => { throw new Error('Unexpected request'); });
  const pending = first.getAccessToken();
  await started.promise;
  second.emitSession(newer);
  refreshResponse.resolve(response(401, {}));
  assert.equal(await pending, newer.accessToken);
  assert.equal(first.sessionStore.getSnapshot().user.id, 'user-2');
});

test('without Web Locks each tab keeps an independent in-memory session and deduplicates its own refresh', async () => {
  const app = browser(null);
  let calls = 0;
  const fetch = async (url) => {
    assert.equal(url, '/api/v1/auth/refresh');
    calls++;
    return response(200, rotatedSession);
  };
  const first = await app.openTab(fetch, { supportLocks: false });
  const second = await app.openTab(fetch, { supportLocks: false });
  assert.equal(first.sessionStore.getSnapshot(), null);
  assert.equal(second.sessionStore.getSnapshot(), null);
  first.emitSession({ ...expiredSession, accessToken: jwt('user-1', 'sid-a') });
  second.emitSession({ ...expiredSession, accessToken: jwt('user-1', 'sid-b') });
  await Promise.all([first.getAccessToken(), first.getAccessToken(), second.getAccessToken()]);
  assert.equal(calls, 2);
  assertNoTokensInStorage(app.storage);
});

test('search safely encodes literal wildcard/query/cursor and forwards abort signal', async () => {
  const abort = new AbortController();
  const app = browser(rotatedSession);
  const tab = await app.openTab(async (url, options) => {
    const parsed = new URL(url, 'http://localhost');
    assert.equal(parsed.pathname, '/api/v1/users/search');
    assert.equal(parsed.searchParams.get('q'), 'Bảo %_\\');
    assert.equal(parsed.searchParams.get('cursor'), 'a+b/c=');
    assert.equal(parsed.searchParams.get('limit'), '10');
    assert.equal(options.method, 'GET');
    assert.equal(options.credentials, 'same-origin');
    assert.equal(options.signal, abort.signal);
    assert.equal(options.headers.Authorization, `Bearer ${rotatedSession.accessToken}`);
    return response(200, { items: [], nextCursor: null });
  });
  await tab.searchUsers('Bảo %_\\', { cursor: 'a+b/c=', limit: 10, signal: abort.signal });
});

test('search 503 is surfaced without retry or mock fallback', async () => {
  let requests = 0;
  const app = browser(rotatedSession);
  const tab = await app.openTab(async () => { requests++; return response(503, { errorCode: 'AUTHORITY_UNAVAILABLE' }); });
  await assert.rejects(tab.searchUsers('Bảo'), error => error.status === 503 && error.problem.errorCode === 'AUTHORITY_UNAVAILABLE');
  assert.equal(requests, 1);
});

test('opening a DM never refreshes/replays a failed mutation and forwards cancellation', async () => {
  const abort = new AbortController(); let requests = 0;
  const tab = await browser(rotatedSession).openTab(async (url, options) => {
    requests++; assert.equal(url, '/api/v1/direct-conversations');
    assert.equal(options.method, 'POST'); assert.equal(options.signal, abort.signal);
    assert.equal(JSON.parse(options.body).peerUserId, 'peer-id');
    return response(401, { errorCode: 'Common.Unauthorized' });
  });
  await assert.rejects(tab.openDirectConversation('peer-id', { signal: abort.signal }), error => error.status === 401);
  assert.equal(requests, 1);
});

test('actor switch during preflight refresh cancels a queued DM before any POST', async () => {
  const app = browser(); const started = deferred(); const refresh = deferred();
  let requests = 0;
  const first = await app.openTab(async url => {
    requests++; assert.equal(url, '/api/v1/auth/refresh'); started.resolve(); return refresh.promise;
  });
  const second = await app.openTab(async () => { throw new Error('Unexpected request'); });
  const opening = first.openDirectConversation('peer-id');
  const rejected = assert.rejects(opening, error => error.status === 401);
  await started.promise;
  second.emitSession({ accessToken: jwt('user-2', 'sid-2'), accessTokenExpiresAt: rotatedSession.accessTokenExpiresAt, user: { id: 'user-2' } });
  refresh.resolve(response(200, rotatedSession));
  await rejected; assert.equal(requests, 1);
});

test('inbox encodes cursor/limit, forwards cancellation and exposes503', async () => {
  const signal = new AbortController().signal; let requests = 0;
  const tab = await browser(rotatedSession).openTab(async (url, options) => {
    requests++; const parsed = new URL(url, 'http://localhost');
    assert.equal(parsed.pathname, '/api/v1/direct-conversations');
    assert.equal(parsed.searchParams.get('cursor'), 'a+b/c='); assert.equal(parsed.searchParams.get('limit'), '20');
    assert.equal(options.signal, signal); assert.equal(options.method, 'GET');
    return response(503, { errorCode: 'AUTHORITY_UNAVAILABLE' });
  });
  await assert.rejects(tab.listDirectConversations({ cursor: 'a+b/c=', signal }), e => e.status === 503);
  assert.equal(requests, 1);
});

test('inbox cannot continue with another actor after a401 refresh', async () => {
  const tab = await browser(rotatedSession).openTab(async url => {
    if (url === '/api/v1/auth/refresh') return response(200, { ...rotatedSession, user: { id: 'other' } });
    assert.equal(url, '/api/v1/direct-conversations?limit=20'); return response(401, {});
  });
  await assert.rejects(tab.listDirectConversations(), e => e.status === 401);
});

test('group creation, inbox and all message operations select the group routes', async () => {
  const calls = [];
  const tab = await browser(rotatedSession).openTab(async (url, options) => {
    calls.push([options.method, url, options.body && JSON.parse(options.body)]);
    return response(200, {});
  });
  const group = { id: 'group', name: 'Release', memberIds: ['a', 'b'] };
  const options = { group: true, expectedActorId: 'user-1' };
  await tab.createGroupConversation(group, options);
  await tab.listGroupConversations({ cursor: 'next', ...options });
  await tab.getDirectMessages('group', options);
  await tab.sendDirectMessage('group', 'first', 'hello', options);
  await tab.editDirectMessage('group', 'message', 'updated', '1', options);
  await tab.deleteDirectMessage('group', 'message', '2', options);
  assert.deepEqual(calls, [
    ['POST', '/api/v1/group-conversations', group],
    ['GET', '/api/v1/group-conversations?limit=20&cursor=next', undefined],
    ['GET', '/api/v1/group-conversations/group/messages?limit=50', undefined],
    ['POST', '/api/v1/group-conversations/group/messages', { clientMessageId: 'first', content: 'hello' }],
    ['PATCH', '/api/v1/group-conversations/group/messages/message', { content: 'updated', expectedVersion: '1' }],
    ['DELETE', '/api/v1/group-conversations/group/messages/message?expectedVersion=2', undefined],
  ]);
});

test('text POST preserves original UUID/body and never replays on401 or503', async () => {
  for (const status of [401, 503]) {
    let requests = 0; const signal = new AbortController().signal;
    const tab = await browser(rotatedSession).openTab(async (url, options) => {
      requests++; assert.equal(url, '/api/v1/direct-conversations/space-id/messages');
      assert.equal(options.method, 'POST'); assert.equal(options.signal, signal);
      assert.deepEqual(JSON.parse(options.body), { clientMessageId: 'operation-id', content: '  a\nb  ' });
      return response(status, { errorCode: 'failure' });
    });
    await assert.rejects(tab.sendDirectMessage('space-id', 'operation-id', '  a\nb  ', { signal }), e => e.status === status);
    assert.equal(requests, 1);
  }
});

test('actor switch during text preflight prevents the queued mutation', async () => {
  const app = browser(); const started = deferred(); const refresh = deferred(); let requests = 0;
  const first = await app.openTab(async url => { requests++; assert.equal(url, '/api/v1/auth/refresh'); started.resolve(); return refresh.promise; });
  const second = await app.openTab(async () => { throw new Error('Unexpected request'); });
  const sending = first.sendDirectMessage('space-id', 'operation-id', 'hello');
  const rejected = assert.rejects(sending, e => e.status === 401);
  await started.promise; second.emitSession({ accessToken: jwt('user-2', 'sid-2'), accessTokenExpiresAt: rotatedSession.accessTokenExpiresAt, user: { id: 'user-2' } });
  refresh.resolve(response(200, rotatedSession)); await rejected; assert.equal(requests, 1);
});

test('history URL encodes protected cursors and frontier; cancellation and503 reach the caller', async () => {
  const signal = new AbortController().signal;
  const tab = await browser(rotatedSession).openTab(async (url, options) => {
    const parsed = new URL(url, 'http://localhost');
    assert.equal(parsed.pathname, '/api/v1/direct-conversations/space/messages');
    assert.equal(parsed.searchParams.get('after'), 'a+b/c=');
    assert.equal(parsed.searchParams.get('through'), '9007199254740993');
    assert.equal(parsed.searchParams.get('limit'), '50'); assert.equal(options.method, 'GET'); assert.equal(options.signal, signal);
    return response(503, { errorCode: 'AUTHORITY_UNAVAILABLE' });
  });
  await assert.rejects(tab.getDirectMessages('space', { after: 'a+b/c=', through: '9007199254740993', signal }), e => e.status === 503);
});

test('history request cannot replay as another actor after401 refresh', async () => {
  let gets = 0;
  const tab = await browser(rotatedSession).openTab(async url => {
    if (url === '/api/v1/auth/refresh') return response(200, { ...rotatedSession, user: { id: 'other' } });
    gets++; return response(401, {});
  });
  await assert.rejects(tab.getDirectMessages('space'), e => e.status === 401); assert.equal(gets, 1);
});

test('actor-bound request is rejected before sending when another account is signed in', async () => {
  let calls = 0;
  const app = browser(rotatedSession);
  const client = await app.openTab(async () => { calls++; return response(200, {}); });
  await assert.rejects(client.api('/servers', { actorId: 'user-2' }), (error) => error.problem.errorCode === 'CLIENT_SESSION_CHANGED');
  assert.equal(calls, 0);
});

test('account changed during proactive refresh cannot send an old actor operation with the new token', async () => {
  const started = deferred(), released = deferred();
  const app = browser();
  const sent = [];
  const client = await app.openTab(async (url) => { sent.push(url); started.resolve(); return released.promise; });
  const pending = client.api('/servers', { actorId: 'user-1', method: 'POST', body: {}, retry: false });
  await started.promise;
  client.emitSession({ accessToken: jwt('user-2', 'sid-2'), accessTokenExpiresAt: rotatedSession.accessTokenExpiresAt, user: { id: 'user-2' } });
  released.resolve(response(200, rotatedSession));
  await assert.rejects(pending, (error) => error.problem.errorCode === 'CLIENT_SESSION_CHANGED');
  assert.deepEqual(sent, ['/api/v1/auth/refresh']);
});

test('late private response is discarded after actor changes, including while parsing JSON', async () => {
  const started = deferred(), released = deferred();
  const app = browser(rotatedSession);
  const client = await app.openTab(async () => ({ ok: true, status: 200, json: () => { started.resolve(); return released.promise; } }));
  const pending = client.api('/servers/private', { actorId: 'user-1' });
  await started.promise;
  client.emitSession({ accessToken: jwt('user-2', 'sid-2'), accessTokenExpiresAt: rotatedSession.accessTokenExpiresAt, user: { id: 'user-2' } });
  released.resolve({ name: 'Private old account data' });
  await assert.rejects(pending, (error) => error.problem.errorCode === 'CLIENT_SESSION_CHANGED');
});

test('create-style POST does not refresh and replay automatically after a 401', async () => {
  const app = browser(rotatedSession);
  let calls = 0;
  const client = await app.openTab(async (url) => { calls++; assert.equal(url, '/api/v1/servers'); return response(401, {}); });
  await assert.rejects(client.api('/servers', { actorId: 'user-1', method: 'POST', body: {}, retry: false }), (error) => error.status === 401);
  assert.equal(calls, 1);
});

test('Community mutation sends the displayed actor membership without replay after 401', async () => {
  let count = 0;
  const tab = await browser(rotatedSession).openTab(async (url, options) => {
    count++;
    assert.equal(options.headers['X-SCDC-Membership-Id'], 'actor-membership');
    assert.equal(options.method, 'PUT');
    return response(401, { errorCode: 'SESSION_INVALID' });
  });
  await assert.rejects(tab.api('/servers/server/members/target/roles', {
    method: 'PUT', retry: false, actorMembershipId: 'actor-membership',
    body: { membershipId: 'target-membership', expectedVersion: '1', roleIds: [] },
  }), error => error.status === 401);
  assert.equal(count, 1);
});

test('accepted Community policy exposes its status reference and never returns success', async () => {
  let count = 0;
  const tab = await browser(rotatedSession).openTab(async () => {
    count++;
    return response(202, { operationId: 'policy', phase: 'fencing', statusUrl: '/api/v1/servers/server/access-operations/policy' });
  });
  await assert.rejects(tab.api('/servers/server/channels/channel/access', {
    method: 'PUT', retry: false, actorMembershipId: 'actor-membership', body: {},
  }), error => error.status === 202 && error.problem.statusUrl === '/api/v1/servers/server/access-operations/policy');
  assert.equal(count, 1);
});

test('confirmed anonymous password reset clears the current session without sending its bearer or replaying', async () => {
  let calls = 0;
  const tab = await browser(rotatedSession).openTab(async (url, options) => {
    calls++; assert.equal(url, '/api/v1/auth/reset-password');
    assert.equal(options.headers.Authorization, undefined);
    assert.equal(options.headers['X-SCDC-Token-Transport'], 'cookie');
    assert.deepEqual(JSON.parse(options.body), { token: 'reset-test-token', newPassword: 'new-password' });
    return response(204);
  });
  await tab.resetPassword('reset-test-token', 'new-password');
  assert.equal(calls, 1); assert.equal(tab.sessionStore.getSnapshot(), null);
});

for (const status of [202, 503, 200]) {
  test(`reset response ${status} cannot confirm completion or clear the session`, async () => {
    let calls = 0;
    const tab = await browser(rotatedSession).openTab(async () => { calls++; return response(status, { phase: status === 202 ? 'fencing' : undefined }); });
    await assert.rejects(tab.resetPassword('test-token', 'new-password'), error => error.status === status);
    assert.equal(calls, 1); assert.equal(tab.sessionStore.getSnapshot().user.id, 'user-1');
  });
}

test('late reset completion preserves a new login, including a login of the same account', async () => {
  for (const id of ['user-1', 'user-2']) {
    const pending = deferred(), started = deferred();
    const tab = await browser(rotatedSession).openTab(async () => { started.resolve(); return pending.promise; });
    const reset = tab.resetPassword('test-token', 'new-password');
    await started.promise;
    const fresh = { accessToken: jwt(id, 'sid-new'), accessTokenExpiresAt: rotatedSession.accessTokenExpiresAt, user: { id } };
    tab.emitSession(fresh);
    pending.resolve(response(204)); await reset;
    assert.equal(tab.sessionStore.getSnapshot().sessionId, 'sid-new');
  }
});

test('reset completion also clears a refresh rotation of the same JWT session', async () => {
  const initial = { ...rotatedSession, accessToken: jwt('user-1', 'same-session') };
  const pending = deferred(), started = deferred();
  const tab = await browser(initial).openTab(async () => { started.resolve(); return pending.promise; });
  const reset = tab.resetPassword('test-token', 'new-password'); await started.promise;
  tab.emitSession({ ...initial, accessToken: `${jwt('user-1', 'same-session')}-rotated` });
  pending.resolve(response(204)); await reset;
  assert.equal(tab.sessionStore.getSnapshot(), null);
});

test('profile edit keeps its displayed actor through preflight and never sends as a newer account', async () => {
  const pending = deferred(), started = deferred(); let posts = 0;
  const tab = await browser().openTab(async url => {
    if (url.endsWith('/auth/refresh')) { started.resolve(); return pending.promise; }
    posts++; return response(200, {});
  });
  const request = tab.updateMe({ displayName: 'Old actor draft' }, { actorId: 'user-1' });
  const rejected = assert.rejects(request, error => error.problem?.errorCode === 'CLIENT_SESSION_CHANGED');
  await started.promise;
  tab.emitSession({ accessToken: jwt('user-2', 'sid-2'), accessTokenExpiresAt: rotatedSession.accessTokenExpiresAt, user: { id: 'user-2' } });
  pending.resolve(response(200, rotatedSession)); await rejected;
  assert.equal(posts, 0);
});

test('profile response from the prior actor is discarded and a failed edit is not replayed', async () => {
  const pending = deferred(), started = deferred(); let calls = 0;
  const tab = await browser(rotatedSession).openTab(async () => { calls++; started.resolve(); return pending.promise; });
  const request = tab.updateMe({ displayName: 'Draft' }, { actorId: 'user-1' });
  const rejected = assert.rejects(request, error => error.problem?.errorCode === 'CLIENT_SESSION_CHANGED');
  await started.promise;
  tab.emitSession({ accessToken: jwt('user-2', 'sid-2'), accessTokenExpiresAt: rotatedSession.accessTokenExpiresAt, user: { id: 'user-2' } });
  pending.resolve(response(200, { id: 'user-1', displayName: 'Draft' })); await rejected;
  assert.equal(calls, 1);
  const denied = await browser(rotatedSession).openTab(async () => { calls++; return response(401, {}); });
  await assert.rejects(denied.updateMe({ displayName: 'Draft' }, { actorId: 'user-1' }), error => error.status === 401);
  assert.equal(calls, 2);
});

for (const method of ['password', 'logout-all']) {
  for (const status of [400, 202, 503]) {
    test(`${method} ${status} preserves the client session and does not replay`, async () => {
      let calls = 0;
      const tab = await browser(rotatedSession).openTab(async () => { calls++; return response(status, { phase: status === 202 ? 'fencing' : undefined }); });
      const action = method === 'password' ? tab.changePassword('current', 'new-password') : tab.logoutAll();
      await assert.rejects(action, error => error.status === status);
      assert.equal(calls, 1); assert.equal(tab.sessionStore.getSnapshot().user.id, 'user-1');
    });
  }
  test(`${method} completion preserves a newer login of the same actor`, async () => {
    const pending = deferred(), started = deferred();
    const tab = await browser(rotatedSession).openTab(async () => { started.resolve(); return pending.promise; });
    const action = method === 'password' ? tab.changePassword('current', 'new-password') : tab.logoutAll();
    await started.promise;
    tab.emitSession({ accessToken: jwt('user-1', 'sid-fresh'), accessTokenExpiresAt: rotatedSession.accessTokenExpiresAt, user: { id: 'user-1' } });
    pending.resolve(response(204)); await action;
    assert.equal(tab.sessionStore.getSnapshot().sessionId, 'sid-fresh');
  });
}

test('revoking only the actual JWT session clears the client, never a different displayed session', async () => {
  const tab = await browser({ ...rotatedSession, accessToken: jwt('user-1', 'current-session') }).openTab(async () => response(204));
  await tab.revokeSession('previous-session');
  assert.equal(tab.sessionStore.getSnapshot().sessionId, 'current-session');
  await tab.revokeSession('current-session');
  assert.equal(tab.sessionStore.getSnapshot(), null);
});

test('logout posts cookie transport body, clears only its initial session even on network failure', async () => {
  const pending = deferred(), started = deferred();
  const tab = await browser(rotatedSession).openTab(async (url, options) => {
    assert.equal(url, '/api/v1/auth/logout');
    assert.equal(options.headers['X-SCDC-Token-Transport'], 'cookie');
    assert.deepEqual(JSON.parse(options.body), {});
    started.resolve();
    return pending.promise;
  });
  const action = tab.logout(); await started.promise;
  tab.emitSession({ accessToken: jwt('user-1', 'sid-fresh'), accessTokenExpiresAt: rotatedSession.accessTokenExpiresAt, user: { id: 'user-1' } });
  pending.resolve(response(503, {})); await assert.rejects(action);
  assert.equal(tab.sessionStore.getSnapshot().sessionId, 'sid-fresh');
  const failed = await browser(rotatedSession).openTab(async () => { throw new Error('offline'); });
  await assert.rejects(failed.logout());
  assert.equal(failed.sessionStore.getSnapshot(), null);
});

test('revocation status is restricted to operation UUIDs and does not refresh/replay a denied read', async () => {
  let calls = 0;
  const tab = await browser(rotatedSession).openTab(async () => { calls++; return response(401, {}); });
  await assert.rejects(tab.getRevocationStatus('https://other.example/path'), error => error.status === 400);
  assert.equal(calls, 0);
  await assert.rejects(tab.getRevocationStatus('11111111-1111-4111-8111-111111111111'), error => error.status === 401);
  assert.equal(calls, 1); assert.equal(tab.sessionStore.getSnapshot().user.id, 'user-1');
});

test('moderation sends the chosen image, confirmation and feedback with the correct conversation and actor', async () => {
  const calls = [];
  const tab = await browser(rotatedSession).openTab(async (url, options) => {
    calls.push([url, options.method, options.body && JSON.parse(options.body)]);
    return response(200, {});
  });
  const user = { expectedActorId: 'user-1' };
  await tab.sendDirectMessage('space', 'op', '[Ảnh]', { ...user, image: 'AQID', confirmed: true });
  await tab.messageMedia('space', 'm', user);
  await tab.messageMedia('group', 'm', { ...user, version: '2', group: true });
  await assert.rejects(tab.messageMedia('space', 'm', { expectedActorId: 'other' }));
  assert.deepEqual(calls, [
    ['/api/v1/direct-conversations/space/messages', 'POST', { clientMessageId: 'op', content: '[Ảnh]', image: 'AQID', confirmed: true }],
    ['/api/v1/direct-conversations/space/messages/m/image', 'GET', undefined],
    ['/api/v1/group-conversations/group/messages/m/feedback?version=2', 'POST', undefined],
  ]);
});
