const API_ROOT = '/api/v1';
const SESSION_KEY = 'scdc.chat.session.v1';
const SESSION_LOCK = `${SESSION_KEY}.refresh`;
// Without Web Locks, keep tokens in this tab only so tabs never rotate the same token.
const shareSession = Boolean(window.navigator?.locks?.request);

const listeners = new Set();
let refreshPromise = null;
let session = readStoredSession();

function readStoredSession(fallback = null) {
  if (!shareSession) return fallback;
  try {
    const value = window.localStorage.getItem(SESSION_KEY);
    return value ? JSON.parse(value) : null;
  } catch {
    return fallback;
  }
}

function applySession(nextSession) {
  if (JSON.stringify(session) === JSON.stringify(nextSession)) return;
  session = nextSession;
  listeners.forEach((listener) => listener());
}

function syncStoredSession() {
  applySession(readStoredSession(session));
}

window.addEventListener('storage', (event) => {
  if (shareSession && (event.key === SESSION_KEY || event.key === null)) {
    syncStoredSession();
  }
});

export function emitSession(nextSession) {
  if (shareSession) {
    try {
      if (nextSession) {
        window.localStorage.setItem(SESSION_KEY, JSON.stringify(nextSession));
      } else {
        window.localStorage.removeItem(SESSION_KEY);
      }
    } catch {
      // Storage might be restricted
    }
  }
  applySession(nextSession);
}

export const sessionStore = {
  getSnapshot: () => session,
  subscribe(listener) {
    listeners.add(listener);
    return () => listeners.delete(listener);
  },
  clear: () => emitSession(null),
};

// Compare session identity, not just actor: a late security response must not
// erase a newer login, including a newer login for the same account.
function sessionClaims(value) {
  try { return JSON.parse(window.atob(value.accessToken.split('.')[1].replaceAll('-', '+').replaceAll('_', '/'))); }
  catch { return null; }
}

export function clearSessionIfCurrent(previous) {
  syncStoredSession();
  let matches = session === previous || Boolean(session && previous && session.refreshToken === previous.refreshToken);
  if (!matches && session?.user?.id === previous?.user?.id && session && previous) {
    try {
      const before = sessionClaims(previous), current = sessionClaims(session);
      matches = Boolean(before.sid && before.sid === current.sid && before.sub === current.sub);
    } catch { /* Opaque test/legacy tokens require an exact refresh token match. */ }
  }
  if (matches) emitSession(null);
  return matches;
}

export function clearRevokedSessionIfCurrent(sessionId, previous) {
  return sessionClaims(previous)?.sid === sessionId && clearSessionIfCurrent(previous);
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

async function refreshSession(failedAccessToken) {
  if (!refreshPromise) {
    const rotate = async () => {
      // Another tab may have rotated or cleared the session while we waited for the lock.
      syncStoredSession();
      if (!session?.refreshToken || session.accessToken !== failedAccessToken) return session;
      if (session.refreshOutcomeUnknown) {
        throw new ApiError('Chưa xác định được kết quả làm mới phiên. Vui lòng đăng nhập lại.', 503,
          { errorCode: 'OPERATION_OUTCOME_UNKNOWN' });
      }

      const previousSession = session;
      try {
        const response = await fetch(`${API_ROOT}/auth/refresh`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ refreshToken: previousSession.refreshToken }),
        });
        if (!response.ok) {
          throw await readError(response);
        }
        const tokens = await response.json();
        if (response.status === 202) {
          throw new ApiError('Yêu cầu thu hồi phiên đang được xử lý.', 202, tokens);
        }
        syncStoredSession();
        // Do not restore a session after logout or overwrite a newer login.
        if (session?.refreshToken === previousSession.refreshToken) {
          emitSession({ ...previousSession, ...tokens });
        }
        return session;
      } catch (error) {
        syncStoredSession();
        if (session?.refreshToken !== previousSession.refreshToken) return session;
        if (error instanceof ApiError && (error.status === 503 || error.status === 202)) {
          // Rotation may have committed before Redis publication failed. Preserve the session,
          // but never automatically send that refresh token again, including after reload.
          emitSession({ ...previousSession, refreshOutcomeUnknown: true });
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

export async function getAccessToken() {
  syncStoredSession();
  if (session?.refreshOutcomeUnknown) {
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
  } = options;

  const checkActor = () => {
    if (actorId === undefined) return;
    syncStoredSession();
    if (session?.user?.id !== actorId) {
      throw new ApiError('Phiên đăng nhập đã thay đổi. Vui lòng đăng nhập lại.', 401,
        { errorCode: 'CLIENT_SESSION_CHANGED' });
    }
  };
  checkActor();

  const headers = { Accept: 'application/json' };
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
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
    signal,
  });
  checkActor();

  if (response.status === 401 && auth && retry && session?.refreshToken) {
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

// Authentication & Identity API Calls
export async function login(credentials) {
  const auth = await api('/auth/login', {
    method: 'POST',
    body: credentials,
    auth: false,
  });
  emitSession(auth);
  return auth;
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
  syncStoredSession();
  const previous = session;
  const result = await api('/auth/reset-password', {
    method: 'POST',
    body: { token, newPassword },
    auth: false,
    retry: false,
    expectedStatus: 204,
  });
  clearSessionIfCurrent(previous);
  return result;
}

export async function changePassword(currentPassword, newPassword, { actorId = session?.user?.id } = {}) {
  syncStoredSession();
  const previous = session;
  const result = await api('/auth/change-password', {
    method: 'POST',
    retry: false,
    body: { currentPassword, newPassword },
    actorId,
    expectedStatus: 204,
  });
  clearSessionIfCurrent(previous);
  return result;
}

export async function getSessions({ actorId = session?.user?.id } = {}) {
  return api('/auth/sessions', { actorId, retry: false, expectedStatus: 200 });
}

export async function revokeSession(sessionId, { actorId = session?.user?.id } = {}) {
  syncStoredSession();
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
  syncStoredSession();
  const previous = session, refreshToken = previous?.refreshToken;
  try {
    if (refreshToken) {
      await api('/auth/logout', {
        method: 'POST',
        body: { refreshToken },
        auth: false,
        retry: false,
        expectedStatus: 204,
      });
    }
  } finally {
    clearSessionIfCurrent(previous);
  }
}

export async function logoutAll({ actorId = session?.user?.id } = {}) {
  syncStoredSession();
  const previous = session;
  await api('/auth/logout-all', { method: 'POST', retry: false, actorId, expectedStatus: 204 });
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

export function listGroupConversations({ cursor = null, limit = 20, signal, expectedActorId } = {}) {
  const parameters = new URLSearchParams({ limit: String(limit) });
  if (cursor !== null) parameters.set('cursor', cursor);
  return api(`/group-conversations?${parameters}`, { signal, expectedActorId });
}

function messagesPath(id, group) {
  return `/${group ? 'group-conversations' : 'direct-conversations'}/${id}/messages`;
}

export function messageMedia(conversationId, messageId, { group, expectedActorId, signal, version }) {
  const path = messagesPath(conversationId, group) + '/' + messageId;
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
