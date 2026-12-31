const API_ROOT = '/api/v1';
const LEGACY_SESSION_KEY = 'scdc.chat.session.v1';
const SESSION_META_KEY = 'scdc.chat.session.meta.v1';
const SESSION_LOCK = `${SESSION_META_KEY}.refresh`;
const AUTH_CHANNEL_NAME = 'scdc.chat.auth.v1';
const COOKIE_TRANSPORT_HEADER = 'X-SCDC-Token-Transport';
// Without Web Locks, keep session strictly local to this tab so tabs never rotate the same cookie simultaneously.
const shareSession = Boolean(window.navigator?.locks?.request);

// Purge any legacy token bundle persisted by older builds.
try {
  window.localStorage?.removeItem?.(LEGACY_SESSION_KEY);
} catch {
  // Storage might be restricted.
}

const listeners = new Set();
let refreshPromise = null;
let authChannel = null;
let session = null;
let meta = readStoredMeta();

function sessionClaims(value) {
  try {
    return JSON.parse(window.atob(value.accessToken.split('.')[1].replaceAll('-', '+').replaceAll('_', '/')));
  } catch {
    return null;
  }
}

function sanitizeSession(value) {
  if (!value) return null;
  const { refreshToken: _discarded, ...safe } = value;
  const claims = safe.accessToken ? sessionClaims(safe) : null;
  const sid = safe.sessionId ?? claims?.sid ?? null;
  return {
    ...safe,
    ...(sid ? { sessionId: sid } : {}),
  };
}

function toMeta(nextSession, revision = Date.now()) {
  if (!nextSession) return null;
  const claims = nextSession.accessToken ? sessionClaims(nextSession) : null;
  return {
    active: true,
    userId: nextSession.user?.id ?? claims?.sub ?? null,
    sid: nextSession.sessionId ?? claims?.sid ?? null,
    revision,
    ...(nextSession.refreshOutcomeUnknown ? { refreshOutcomeUnknown: true } : {}),
  };
}

function readStoredMeta() {
  if (!shareSession) return null;
  try {
    const raw = window.localStorage?.getItem?.(SESSION_META_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw);
    if (!parsed?.active) return null;
    return {
      active: true,
      userId: parsed.userId ?? null,
      sid: parsed.sid ?? null,
      revision: typeof parsed.revision === 'number' ? parsed.revision : 0,
      ...(parsed.refreshOutcomeUnknown ? { refreshOutcomeUnknown: true } : {}),
    };
  } catch {
    return null;
  }
}

function writeStoredMeta(nextMeta) {
  meta = nextMeta;
  if (!shareSession) return;
  try {
    if (nextMeta) {
      window.localStorage.setItem(SESSION_META_KEY, JSON.stringify(nextMeta));
    } else {
      window.localStorage.removeItem(SESSION_META_KEY);
    }
  } catch {
    // Storage might be restricted.
  }
}

function sameSessionIdentity(left, right) {
  if (!left || !right) return false;
  if (left === right) return true;
  if (left.sessionId && right.sessionId && left.sessionId === right.sessionId) {
    return (left.user?.id ?? left.userId ?? null) === (right.user?.id ?? right.userId ?? null);
  }
  const leftClaims = left.accessToken ? sessionClaims(left) : null;
  const rightClaims = right.accessToken ? sessionClaims(right) : null;
  if (leftClaims?.sid && rightClaims?.sid && leftClaims.sid === rightClaims.sid) {
    return leftClaims.sub === rightClaims.sub;
  }
  return Boolean(left.accessToken && right.accessToken && left.accessToken === right.accessToken);
}

function applySession(nextSession) {
  const safe = sanitizeSession(nextSession);
  if (JSON.stringify(session) === JSON.stringify(safe)) return;
  session = safe;
  listeners.forEach((listener) => listener());
}

function broadcastSession(nextSession, nextMeta) {
  if (!shareSession || !authChannel) return;
  try {
    authChannel.postMessage({ type: 'session', session: sanitizeSession(nextSession), meta: nextMeta });
  } catch {
    // BroadcastChannel might be unavailable or closed.
  }
}

if (shareSession && typeof BroadcastChannel === 'function') {
  try {
    authChannel = new BroadcastChannel(AUTH_CHANNEL_NAME);
    authChannel.addEventListener('message', (event) => {
      const data = event?.data;
      if (data?.type === 'session') {
        meta = data.meta ?? null;
        applySession(data.session ?? null);
      }
    });
  } catch {
    authChannel = null;
  }
}

window.addEventListener('storage', (event) => {
  if (!shareSession || (event.key !== SESSION_META_KEY && event.key !== null)) return;
  const stored = readStoredMeta();
  meta = stored;
  if (!stored) {
    applySession(null);
  } else if (stored.refreshOutcomeUnknown && session) {
    applySession({ ...session, refreshOutcomeUnknown: true });
  }
});

export function emitSession(nextSession) {
  const safe = sanitizeSession(nextSession);
  const nextMeta = toMeta(safe, (meta?.revision ?? 0) + 1);
  writeStoredMeta(nextMeta);
  applySession(safe);
  broadcastSession(safe, nextMeta);
}

function syncFromMeta() {
  if (!shareSession) return;
  const stored = readStoredMeta();
  meta = stored;
  if (!stored) {
    if (session) applySession(null);
  } else if (stored.refreshOutcomeUnknown && (!session || !session.refreshOutcomeUnknown)) {
    applySession({
      ...(session ?? {}),
      user: session?.user ?? (stored.userId ? { id: stored.userId } : null),
      ...(stored.sid ? { sessionId: stored.sid } : {}),
      refreshOutcomeUnknown: true,
    });
  }
}

export const sessionStore = {
  getSnapshot: () => session,
  subscribe(listener) {
    listeners.add(listener);
    return () => listeners.delete(listener);
  },
  clear: () => emitSession(null),
};

export function clearSessionIfCurrent(previous) {
  syncFromMeta();
  if (!previous) return false;
  const matches = sameSessionIdentity(session, previous)
    || Boolean(!session && meta && ((meta.sid && meta.sid === previous.sessionId) || (meta.userId && meta.userId === previous.user?.id)));
  if (matches) emitSession(null);
  return matches;
}

export function clearRevokedSessionIfCurrent(sessionId, previous) {
  const claims = previous?.accessToken ? sessionClaims(previous) : null;
  const prevSid = previous?.sessionId ?? claims?.sid;
  return prevSid === sessionId && clearSessionIfCurrent(previous);
}

export class ApiError extends Error {
  constructor(message, status, problem = null) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.problem = problem;
  }
}

async function readError(response) {
  let problem = null;
  try {
    problem = await response.json();
  } catch {
    // Fallback for non-json
  }

  const validationMessage = problem?.errors
    ? Object.values(problem.errors).flat().filter(Boolean).join(' ')
    : null;

  const message =
    validationMessage ||
    problem?.detail ||
    problem?.title ||
    `Yêu cầu thất bại (${response.status}).`;

  return new ApiError(message, response.status, problem);
}

function isSameAuthEpoch(beforeSession, beforeMeta) {
  if (beforeSession) return sameSessionIdentity(session, beforeSession);
  return Boolean(!session && beforeMeta && meta && meta.revision === beforeMeta.revision && meta.active);
}

async function refreshSession(failedAccessToken, { bootstrap = false } = {}) {
  if (!refreshPromise) {
    const callerRevision = meta?.revision ?? 0;
    const rotate = async () => {
      syncFromMeta();
      const beforeMeta = meta;
      if (!beforeMeta?.active && !session) return null;
      if (session?.refreshOutcomeUnknown || beforeMeta?.refreshOutcomeUnknown) {
        throw new ApiError('Chưa xác định được kết quả làm mới phiên. Vui lòng đăng nhập lại.', 503,
          { errorCode: 'OPERATION_OUTCOME_UNKNOWN' });
      }
      // Another tab may have already rotated the token while we waited for the Web Lock.
      if (!bootstrap && session?.accessToken && (
        (failedAccessToken && session.accessToken !== failedAccessToken)
        || (beforeMeta?.revision ?? 0) !== callerRevision
      )) {
        return session;
      }
      if (bootstrap && session?.accessToken) {
        return session;
      }

      const previousSession = session;
      const previousMeta = beforeMeta;
      try {
        const response = await fetch(`${API_ROOT}/auth/refresh`, {
          method: 'POST',
          credentials: 'same-origin',
          headers: {
            'Content-Type': 'application/json',
            [COOKIE_TRANSPORT_HEADER]: 'cookie',
          },
          body: JSON.stringify({}),
        });
        if (!response.ok) {
          throw await readError(response);
        }
        const tokens = await response.json();
        if (response.status === 202) {
          throw new ApiError('Yêu cầu thu hồi phiên đang được xử lý.', 202, tokens);
        }
        syncFromMeta();
        // Do not restore a session after logout or overwrite a newer login.
        if (isSameAuthEpoch(previousSession, previousMeta)) {
          emitSession({ ...(previousSession ?? {}), ...tokens });
        }
        return session;
      } catch (error) {
        syncFromMeta();
        if (!isSameAuthEpoch(previousSession, previousMeta)) return session;
        if (error instanceof ApiError && (error.status === 503 || error.status === 202)) {
          // Rotation may have committed before Redis publication failed. Preserve metadata,
          // but never automatically replay that refresh cookie again, including after reload.
          emitSession({
            ...(previousSession ?? {}),
            user: previousSession?.user ?? (previousMeta?.userId ? { id: previousMeta.userId } : null),
            ...(previousMeta?.sid ? { sessionId: previousMeta.sid } : {}),
            refreshOutcomeUnknown: true,
          });
        } else {
          emitSession(null);
        }
        throw error;
      }
    };

    const rotation = shareSession
      ? window.navigator.locks.request(SESSION_LOCK, rotate)
      : rotate();
    refreshPromise = rotation.finally(() => {
      refreshPromise = null;
    });
  }

  return refreshPromise;
}

export async function bootstrapSession() {
  syncFromMeta();
  if (session?.accessToken) return session;
  if (!meta?.active) return null;
  if (meta.refreshOutcomeUnknown) {
    applySession({
      user: meta.userId ? { id: meta.userId } : null,
      ...(meta.sid ? { sessionId: meta.sid } : {}),
      refreshOutcomeUnknown: true,
    });
    return session;
  }
  try {
    return await refreshSession(null, { bootstrap: true });
  } catch {
    return session;
  }
}

export async function getAccessToken() {
  syncFromMeta();
  if (session?.refreshOutcomeUnknown || meta?.refreshOutcomeUnknown) {
    throw new ApiError('Chưa xác định được kết quả làm mới phiên. Vui lòng đăng nhập lại.', 503,
      { errorCode: 'OPERATION_OUTCOME_UNKNOWN' });
  }
  if (!session) {
    return '';
  }

  const expiresAt = Date.parse(session.accessTokenExpiresAt);
  if (Number.isFinite(expiresAt) && expiresAt - Date.now() < 30_000) {
    await refreshSession(session.accessToken);
  }

  return session?.accessToken ?? '';
}

export async function api(path, options = {}) {
  const {
    method = 'GET',
    body,
    auth = true,
    retry = true,
    signal,
    expectedActorId,
    expectedStatus,
    actorMembershipId,
    actorId = expectedActorId,
    headers: extraHeaders,
  } = options;

  const checkActor = () => {
    if (actorId === undefined) return;
    syncFromMeta();
    if (session?.user?.id !== actorId) {
      throw new ApiError('Phiên đăng nhập đã thay đổi. Vui lòng đăng nhập lại.', 401,
        { errorCode: 'CLIENT_SESSION_CHANGED' });
    }
  };
  checkActor();

  const headers = { Accept: 'application/json', ...(extraHeaders ?? {}) };
  if (actorMembershipId) headers['X-SCDC-Membership-Id'] = actorMembershipId;

  if (body !== undefined) {
    headers['Content-Type'] = 'application/json';
  }

  signal?.throwIfAborted();
  const accessToken = auth ? await getAccessToken() : '';
  signal?.throwIfAborted();
  checkActor();
  if (accessToken) {
    headers.Authorization = `Bearer ${accessToken}`;
  }

  const response = await fetch(`${API_ROOT}${path}`, {
    method,
    credentials: 'same-origin',
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
    signal,
  });
  checkActor();

  if (response.status === 401 && auth && retry && (meta?.active || session)) {
    await refreshSession(accessToken);
    return api(path, { ...options, retry: false });
  }

  if (!response.ok) {
    const error = await readError(response);
    checkActor();
    throw error;
  }

  if (expectedStatus !== undefined && response.status !== expectedStatus) {
    let problem = null;
    try { problem = await response.json(); } catch { /* No usable status body. */ }
    checkActor();
    throw new ApiError(response.status === 202 ? 'Yêu cầu đang xử lý. Chưa xác nhận hoàn tất.'
      : 'Chưa xác định được kết quả yêu cầu.', response.status, problem);
  }

  if (response.status === 204) {
    return null;
  }

  const value = await response.json();
  checkActor();
  if (response.status === 202 && value?.phase === 'fencing') {
    throw new ApiError('Yêu cầu đã được tiếp nhận và đang xử lý. Chưa xác nhận hoàn tất.', 202, value);
  }
  return value;
}

const COOKIE_HEADERS = { [COOKIE_TRANSPORT_HEADER]: 'cookie' };

// Authentication & Identity API Calls
export async function login(credentials) {
  const auth = await api('/auth/login', {
    method: 'POST',
    body: credentials,
    auth: false,
    headers: COOKIE_HEADERS,
  });
  emitSession(auth);
  return sanitizeSession(auth);
}

export async function register(account) {
  return api('/auth/register', {
    method: 'POST',
    body: account,
    auth: false,
  });
}

export async function verifyEmail(token) {
  return api('/auth/verify-email', {
    method: 'POST',
    body: { token },
    auth: false,
    expectedStatus: 204,
  });
}

export async function forgotPassword(email) {
  return api('/auth/forgot-password', {
    method: 'POST',
    body: { email },
    auth: false,
  });
}

export async function resendVerification(email) {
  return api('/auth/resend-verification', { method: 'POST', body: { email }, auth: false, retry: false });
}

export async function resetPassword(token, newPassword) {
  syncFromMeta();
  const previous = session;
  const result = await api('/auth/reset-password', {
    method: 'POST',
    body: { token, newPassword },
    auth: false,
    retry: false,
    expectedStatus: 204,
    headers: COOKIE_HEADERS,
  });
  clearSessionIfCurrent(previous);
  return result;
}

export async function changePassword(currentPassword, newPassword, { actorId = session?.user?.id } = {}) {
  syncFromMeta();
  const previous = session;
  const result = await api('/auth/change-password', {
    method: 'POST',
    retry: false,
    body: { currentPassword, newPassword },
    actorId,
    expectedStatus: 204,
    headers: COOKIE_HEADERS,
  });
  clearSessionIfCurrent(previous);
  return result;
}

export async function getSessions({ actorId = session?.user?.id } = {}) {
  return api('/auth/sessions', { actorId, retry: false, expectedStatus: 200 });
}

export async function revokeSession(sessionId, { actorId = session?.user?.id } = {}) {
  syncFromMeta();
  const previous = session;
  const result = await api(`/auth/sessions/${encodeURIComponent(sessionId)}`, {
    method: 'DELETE',
    retry: false,
    actorId,
    expectedStatus: 204,
  });
  clearRevokedSessionIfCurrent(sessionId, previous);
  return result;
}

export async function getRevocationStatus(operationId, { actorId = session?.user?.id } = {}) {
  if (!/^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(operationId)) throw new ApiError('Không có mã đối chiếu hợp lệ.', 400);
  return api(`/auth/revocations/${operationId}`, { actorId, retry: false, expectedStatus: 200 });
}

export async function logout() {
  syncFromMeta();
  const previous = session;
  try {
    if (previous || meta?.active) {
      await api('/auth/logout', {
        method: 'POST',
        body: {},
        auth: false,
        retry: false,
        expectedStatus: 204,
        headers: COOKIE_HEADERS,
      });
    }
  } finally {
    clearSessionIfCurrent(previous);
  }
}

export async function logoutAll({ actorId = session?.user?.id } = {}) {
  syncFromMeta();
  const previous = session;
  await api('/auth/logout-all', { method: 'POST', retry: false, actorId, expectedStatus: 204, headers: COOKIE_HEADERS });
  clearSessionIfCurrent(previous);
}

export async function getMe() {
  return api('/users/me');
}

export async function updateMe(profile, { actorId = session?.user?.id } = {}) {
  if (!actorId) throw new ApiError('Cần đăng nhập để cập nhật hồ sơ.', 401);
  return api('/users/me', {
    method: 'PATCH',
    body: profile,
    actorId,
    retry: false,
    expectedStatus: 200,
  });
}

export async function searchUsers(q, { cursor = null, limit = 20, signal } = {}) {
  const parameters = new URLSearchParams({ q, limit: String(limit) });
  if (cursor !== null) parameters.set('cursor', cursor);
  return api(`/users/search?${parameters}`, { signal });
}

export function openDirectConversation(peerUserId, { signal } = {}) {
  return api('/direct-conversations', { method: 'POST', body: { peerUserId }, retry: false, signal,
    expectedActorId: session?.user?.id ?? null });
}

export function listDirectConversations({ cursor = null, limit = 20, signal,
  expectedActorId = session?.user?.id ?? null } = {}) {
  const parameters = new URLSearchParams({ limit: String(limit) });
  if (cursor !== null) parameters.set('cursor', cursor);
  return api(`/direct-conversations?${parameters}`, { signal, expectedActorId });
}

export function createGroupConversation(body, { signal, expectedActorId } = {}) {
  return api('/group-conversations', { method: 'POST', body, retry: false, signal, expectedActorId });
}

export function renameGroupConversation(id, body, actorId, signal) {
  return api(`/group-conversations/${encodeURIComponent(id)}`, { method: 'PATCH', body, actorId, signal, retry: false });
}

export function deleteGroupConversation(id, actorId, signal) {
  return api(`/group-conversations/${encodeURIComponent(id)}`, { method: 'DELETE', actorId, signal, retry: false, expectedStatus: 204 });
}

export function listGroupConversations({ cursor = null, limit = 20, signal, expectedActorId } = {}) {
  const parameters = new URLSearchParams({ limit: String(limit) });
  if (cursor !== null) parameters.set('cursor', cursor);
  return api(`/group-conversations?${parameters}`, { signal, expectedActorId });
}

function messagesPath(id, group) {
  return `/${group ? 'group-conversations' : 'direct-conversations'}/${id}/messages`;
}

export function messageMedia(conversationId, messageId, { group, serverId, expectedActorId, signal, version }) {
  const base = serverId
    ? `/servers/${encodeURIComponent(serverId)}/channels/${encodeURIComponent(conversationId)}/messages`
    : messagesPath(conversationId, group);
  const path = base + '/' + encodeURIComponent(messageId);
  return version
    ? api(path + '/feedback?version=' + encodeURIComponent(version), { method: 'POST', signal, expectedActorId, retry: false })
    : api(path + '/image', { signal, expectedActorId });
}

export function sendDirectMessage(conversationId, clientMessageId, content, { signal, group = false, image, confirmed, replyToMessageId, expectedActorId = session?.user?.id ?? null } = {}) {
  return api(messagesPath(conversationId, group), {
    method: 'POST', body: { clientMessageId, content, replyToMessageId, image, confirmed }, retry: false, signal, expectedActorId,
  });
}

export function getDirectMessages(conversationId, { before = null, after = null, through = null, limit = 50,
  signal, group = false, expectedActorId = session?.user?.id ?? null } = {}) {
  const parameters = new URLSearchParams({ limit: String(limit) });
  for (const [key, value] of Object.entries({ before, after, through })) if (value !== null) parameters.set(key, value);
  return api(`${messagesPath(conversationId, group)}?${parameters}`, { signal, expectedActorId });
}

export function editDirectMessage(conversationId, messageId, content, expectedVersion, { signal, group = false, confirmed, expectedActorId = session?.user?.id ?? null } = {}) {
  return api(`${messagesPath(conversationId, group)}/${messageId}`, {
    method: 'PATCH', body: { content, expectedVersion, confirmed }, retry: false, signal, expectedActorId,
  });
}
export function deleteDirectMessage(conversationId, messageId, expectedVersion, { signal, group = false, expectedActorId = session?.user?.id ?? null } = {}) {
  return api(`${messagesPath(conversationId, group)}/${messageId}?expectedVersion=${encodeURIComponent(expectedVersion)}`, {
    method: 'DELETE', retry: false, signal, expectedActorId,
  });
}

export function getGroupMessageLikes(conversationId, messageId, { signal, expectedActorId } = {}) {
  return api(`${messagesPath(conversationId, true)}/${messageId}/like`, { signal, expectedActorId });
}

export function setGroupMessageLike(conversationId, messageId, liked, { signal, expectedActorId } = {}) {
  return api(`${messagesPath(conversationId, true)}/${messageId}/like`, {
    method: liked ? 'PUT' : 'DELETE', retry: false, signal, expectedActorId,
  });
}
