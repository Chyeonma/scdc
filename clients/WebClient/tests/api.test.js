import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import vm from 'node:vm';

const source = await readFile(new URL('../src/api.js', import.meta.url), 'utf8');
const sessionKey = 'scdc.chat.session.v1';
const expiredSession = {
  accessToken: 'access-1',
  refreshToken: 'refresh-1',
  accessTokenExpiresAt: '2000-01-01T00:00:00Z',
  user: { id: 'user-1' },
};
const rotatedSession = {
  ...expiredSession,
  accessToken: 'access-2',
  refreshToken: 'refresh-2',
  accessTokenExpiresAt: '2099-01-01T00:00:00Z',
};
const response = (status, body) => ({ ok: status >= 200 && status < 300, status, json: async () => body });
const deferred = () => {
  let resolve;
  const promise = new Promise((done) => { resolve = done; });
  return { promise, resolve };
};

test('Redis 503 during refresh preserves the session and prevents reusing the uncertain token, including after reload', async () => {
  const app = browser(); let requests = 0;
  const fetch = async () => { requests++; return response(503, { errorCode: 'ACCESS_CHECK_UNAVAILABLE' }); };
  const tab = await app.openTab(fetch);
  await assert.rejects(tab.getAccessToken(), error => error.status === 503);
  assert.equal(tab.sessionStore.getSnapshot().refreshToken, 'refresh-1');
  assert.equal(tab.sessionStore.getSnapshot().refreshOutcomeUnknown, true);
  await assert.rejects(tab.getAccessToken(), error => error.status === 503);
  const reloaded = await app.openTab(fetch);
  await assert.rejects(reloaded.getAccessToken(), error => error.status === 503);
  assert.equal(requests, 1);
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

function browser(initialSession = expiredSession) {
  const storage = new Map(initialSession ? [[sessionKey, JSON.stringify(initialSession)]] : []);
  const tabs = new Set();
  const locks = new Map();

  async function openTab(fetch, { deliverEvents = true, supportLocks = true } = {}) {
    const tab = { deliverEvents, storageListener: null };
    tabs.add(tab);
    const publish = () => {
      for (const other of tabs) {
        if (other !== tab && other.deliverEvents) {
          queueMicrotask(() => other.storageListener?.({ key: sessionKey }));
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
        setItem(key, value) { storage.set(key, value); publish(); },
        removeItem(key) { storage.delete(key); publish(); },
      },
      addEventListener(event, listener) {
        if (event === 'storage') tab.storageListener = listener;
      },
    };
    const module = new vm.SourceTextModule(source, { context: vm.createContext({ window, fetch, URLSearchParams }) });
    await module.link(() => { throw new Error('Unexpected import'); });
    await module.evaluate();
    return module.namespace;
  }

  return { openTab, storage };
}

test('two tabs refreshing together rotate a shared refresh token only once', async () => {
  const app = browser();
  const sentTokens = [];
  const fetch = async (url, options) => {
    assert.equal(url, '/api/v1/auth/refresh');
    sentTokens.push(JSON.parse(options.body).refreshToken);
    return response(200, rotatedSession);
  };
  const first = await app.openTab(fetch);
  const second = await app.openTab(fetch);
  assert.deepEqual(await Promise.all([first.getAccessToken(), second.getAccessToken()]), ['access-2', 'access-2']);
  assert.deepEqual(sentTokens, ['refresh-1']);
  assert.equal(second.sessionStore.getSnapshot().refreshToken, 'refresh-2');
});

test('a tab that missed storage events reads the rotated token before sending a request', async () => {
  const app = browser();
  let rotations = 0;
  const fetch = async (url, options) => {
    if (url.endsWith('/refresh')) {
      rotations++;
      return response(200, rotatedSession);
    }
    assert.equal(options.headers.Authorization, 'Bearer access-2');
    return response(200, { id: 'user-1' });
  };
  const first = await app.openTab(fetch);
  const second = await app.openTab(fetch, { deliverEvents: false });
  await first.getAccessToken();
  await second.api('/users/me');
  assert.equal(rotations, 1);
});

test('a delayed 401 uses the other tab\'s new access token without another rotation', async () => {
  const app = browser({ ...expiredSession, accessTokenExpiresAt: rotatedSession.accessTokenExpiresAt });
  const oldRequest = deferred();
  const requestStarted = deferred();
  let rotations = 0;
  const fetch = async (url, options) => {
    if (url.endsWith('/refresh')) {
      rotations++;
      return response(200, rotatedSession);
    }
    if (options.headers.Authorization === 'Bearer access-1') {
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
  assert.equal(app.storage.has(sessionKey), false);
});

test('a failed old refresh cannot clear a newer login', async () => {
  const app = browser();
  const started = deferred();
  const refreshResponse = deferred();
  const first = await app.openTab(async () => { started.resolve(); return refreshResponse.promise; });
  const second = await app.openTab(async () => { throw new Error('Unexpected request'); });
  const pending = first.getAccessToken();
  await started.promise;
  second.emitSession(rotatedSession);
  refreshResponse.resolve(response(401, {}));
  assert.equal(await pending, 'access-2');
  assert.equal(first.sessionStore.getSnapshot().refreshToken, 'refresh-2');
});

test('without Web Locks each tab keeps an independent session and deduplicates its own refresh', async () => {
  const app = browser();
  const sentTokens = [];
  const fetch = async (url, options) => {
    const token = JSON.parse(options.body).refreshToken;
    sentTokens.push(token);
    return response(200, { ...rotatedSession, refreshToken: `${token}-rotated` });
  };
  const first = await app.openTab(fetch, { supportLocks: false });
  const second = await app.openTab(fetch, { supportLocks: false });
  assert.equal(first.sessionStore.getSnapshot(), null);
  assert.equal(second.sessionStore.getSnapshot(), null);
  first.emitSession({ ...expiredSession, refreshToken: 'first-tab' });
  second.emitSession({ ...expiredSession, refreshToken: 'second-tab' });
  await Promise.all([first.getAccessToken(), first.getAccessToken(), second.getAccessToken()]);
  assert.deepEqual(sentTokens.sort(), ['first-tab', 'second-tab']);
  assert.equal(JSON.parse(app.storage.get(sessionKey)).refreshToken, 'refresh-1');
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
    assert.equal(options.signal, abort.signal);
    assert.equal(options.headers.Authorization, 'Bearer access-2');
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
  second.emitSession({ ...rotatedSession, refreshToken: 'other-actor-refresh', user: { id: 'user-2' } });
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
  await started.promise; second.emitSession({ ...rotatedSession, refreshToken: 'actor-2', user: { id: 'user-2' } });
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
  client.emitSession({ ...rotatedSession, user: { id: 'user-2' } });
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
  client.emitSession({ ...rotatedSession, user: { id: 'user-2' } });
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
    assert.equal(calls, 1); assert.equal(tab.sessionStore.getSnapshot().refreshToken, 'refresh-2');
  });
}

test('late reset completion preserves a new login, including a login of the same account', async () => {
  for (const id of ['user-1', 'user-2']) {
    const pending = deferred(), started = deferred();
    const tab = await browser(rotatedSession).openTab(async () => { started.resolve(); return pending.promise; });
    const reset = tab.resetPassword('test-token', 'new-password');
    await started.promise;
    tab.emitSession({ ...rotatedSession, accessToken: 'new-login', refreshToken: 'new-login', user: { id } });
    pending.resolve(response(204)); await reset;
    assert.equal(tab.sessionStore.getSnapshot().refreshToken, 'new-login');
  }
});

test('reset completion also clears a refresh rotation of the same JWT session', async () => {
  const access = 'e30.' + Buffer.from(JSON.stringify({ sub: 'user-1', sid: 'same-session' })).toString('base64url') + '.signature';
  const initial = { ...rotatedSession, accessToken: access };
  const pending = deferred(), started = deferred();
  const tab = await browser(initial).openTab(async () => { started.resolve(); return pending.promise; });
  const reset = tab.resetPassword('test-token', 'new-password'); await started.promise;
  tab.emitSession({ ...initial, refreshToken: 'rotated-again' });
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
  tab.emitSession({ ...rotatedSession, refreshToken: 'other-login', user: { id: 'user-2' } });
  pending.resolve(response(200, rotatedSession)); await rejected;
  assert.equal(posts, 0);
});

test('profile response from the prior actor is discarded and a failed edit is not replayed', async () => {
  const pending = deferred(), started = deferred(); let calls = 0;
  const tab = await browser(rotatedSession).openTab(async () => { calls++; started.resolve(); return pending.promise; });
  const request = tab.updateMe({ displayName: 'Draft' }, { actorId: 'user-1' });
  const rejected = assert.rejects(request, error => error.problem?.errorCode === 'CLIENT_SESSION_CHANGED');
  await started.promise;
  tab.emitSession({ ...rotatedSession, refreshToken: 'another-login', user: { id: 'user-2' } });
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
      assert.equal(calls, 1); assert.equal(tab.sessionStore.getSnapshot().refreshToken, 'refresh-2');
    });
  }
  test(`${method} completion preserves a newer login of the same actor`, async () => {
    const pending = deferred(), started = deferred();
    const tab = await browser(rotatedSession).openTab(async () => { started.resolve(); return pending.promise; });
    const action = method === 'password' ? tab.changePassword('current', 'new-password') : tab.logoutAll();
    await started.promise;
    tab.emitSession({ ...rotatedSession, accessToken: 'fresh-login', refreshToken: 'fresh-login' });
    pending.resolve(response(204)); await action;
    assert.equal(tab.sessionStore.getSnapshot().refreshToken, 'fresh-login');
  });
}

test('revoking only the actual JWT session clears the client, never a different displayed session', async () => {
  const auth = sid => ({ ...rotatedSession, accessToken: 'e30.' + Buffer.from(JSON.stringify({ sub: 'user-1', sid })).toString('base64url') + '.signature' });
  const tab = await browser(auth('current-session')).openTab(async () => response(204));
  await tab.revokeSession('previous-session');
  assert.equal(tab.sessionStore.getSnapshot().refreshToken, 'refresh-2');
  await tab.revokeSession('current-session');
  assert.equal(tab.sessionStore.getSnapshot(), null);
});

test('logout clears only its initial session even when the network fails or another tab logs in', async () => {
  const pending = deferred(), started = deferred();
  const tab = await browser(rotatedSession).openTab(async () => { started.resolve(); return pending.promise; });
  const action = tab.logout(); await started.promise;
  tab.emitSession({ ...rotatedSession, accessToken: 'fresh-login', refreshToken: 'fresh-login' });
  pending.resolve(response(503, {})); await assert.rejects(action);
  assert.equal(tab.sessionStore.getSnapshot().refreshToken, 'fresh-login');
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
  assert.equal(calls, 1); assert.equal(tab.sessionStore.getSnapshot().refreshToken, 'refresh-2');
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
