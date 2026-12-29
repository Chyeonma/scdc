import { mergeDmMessages, mergeDmLatestPage } from '../dmHistory.js';
import { validateDmText } from '../dmTextPolicy.js';
import { CHANNEL_CHAT_MODE } from './channelChatConfig.js';

let defaultApiPromise = null;
const loadDefaultApi = () => (defaultApiPromise ??= import('./api.js'));

export const CHANNEL_SEND_TIMEOUT_MS = 15_000;

// Single configuration point to switch between real backend API and offline mock adapter (E4-02 / COM-W03).
export const DEFAULT_CHANNEL_CHAT_MODE = CHANNEL_CHAT_MODE;

export function emptyChannelSpaceState() {
  return {
    draft: '',
    draftRevision: 0,
    rows: [],
    nextCursor: null,
    resumeCursor: null,
    recoveryCursor: null,
    recoveryThrough: null,
    throughSequence: '0',
    historyLoading: false,
    historyLoaded: false,
    historyError: null,
    failedOlder: false,
    validationError: null,
    edit: null,
    deleting: null,
    mutationBusy: null,
    mutationError: null,
    unavailable: false,
    unavailableKind: null,
    unavailableTitle: null,
    unavailableMessage: null,
  };
}

export function createChannelOperation(actorId, serverId, channelId, content, draftRevision, uuid = crypto.randomUUID()) {
  return Object.freeze({
    actorId,
    serverId,
    channelId,
    content,
    draftRevision,
    clientMessageId: uuid,
  });
}

// A deadline means unknown outcome, not rollback. Only an explicit user action may retry with the same operation.
export async function sendChannelOperation(operation, send, { signal, timeoutMs = CHANNEL_SEND_TIMEOUT_MS } = {}) {
  const controller = new AbortController();
  let timer;
  let cancel;
  try {
    return await new Promise((resolve, reject) => {
      cancel = () => {
        const reason = signal?.reason ?? new DOMException('Request cancelled', 'AbortError');
        reject(reason);
        controller.abort(reason);
      };
      if (signal?.aborted) {
        cancel();
        return;
      }
      signal?.addEventListener('abort', cancel, { once: true });
      timer = setTimeout(() => {
        const error = Object.assign(new Error('The send outcome is unknown.'), { errorCode: 'SEND_TIMEOUT' });
        reject(error);
        controller.abort(error);
      }, timeoutMs);

      Promise.resolve()
        .then(() => {
          controller.signal.throwIfAborted();
          return send(
            operation.actorId,
            operation.serverId,
            operation.channelId,
            operation.clientMessageId,
            operation.content,
            { signal: controller.signal },
          );
        })
        .then((message) => {
          if (
            !message
            || !message.id
            || message.channelId !== operation.channelId
            || message.clientMessageId !== operation.clientMessageId
            || message.author?.id !== operation.actorId
          ) {
            reject(Object.assign(new Error('The response does not confirm this operation.'), { errorCode: 'OPERATION_RESPONSE_MISMATCH' }));
          } else {
            resolve(message);
          }
        }, reject)
        .catch(reject);
    });
  } finally {
    clearTimeout(timer);
    signal?.removeEventListener('abort', cancel);
  }
}

export function mergeChannelMessages(previous, incoming) {
  return mergeDmMessages(previous, incoming);
}

export function mergeChannelLatestPage(previous, page) {
  return mergeDmLatestPage(previous, page);
}

export async function recoverChannelHistory({ read, cache, merge, progress, isCurrent }) {
  const persisted = cache.recoveryCursor || cache.resumeCursor;
  const refreshed = [];
  let cursor = persisted;
  let through = cache.recoveryThrough || null;
  if (cursor) {
    try {
      for (;;) {
        const page = await read({ after: cursor, through });
        if (!isCurrent()) return false;
        merge(page.items);
        refreshed.push(...page.items);
        if (page.hasMore) {
          cursor = page.nextCursor;
          through = page.throughSequence;
          if (!cursor) throw new Error('Missing recovery cursor');
          progress({ recoveryCursor: cursor, recoveryThrough: through });
        } else {
          if (!page.resumeCursor) throw new Error('Missing completed frontier');
          progress({ resumeCursor: page.resumeCursor, recoveryCursor: null, recoveryThrough: null });
          break;
        }
      }
    } catch (error) {
      const code = error?.problem?.errorCode || error?.errorCode;
      if (code !== 'CURSOR_INVALID' && code !== 'ACCESS_CHANGED') throw error;
      // Expired cursor or new membership epoch after rejoin: discard stale cursor and reload fresh snapshot.
      cursor = null;
      progress({ recoveryCursor: null, recoveryThrough: null, resumeCursor: null, nextCursor: null });
    }
  }

  const visible = [...cache.rows, ...refreshed].filter((m) => m.id && m.sequence);
  const oldest = visible.reduce((min, m) => (min === null || BigInt(m.sequence) < min ? BigInt(m.sequence) : min), null);
  let before = null;
  for (;;) {
    const page = await read({ before });
    if (!isCurrent()) return false;
    merge(page.items);
    if (!cursor) progress({ resumeCursor: page.resumeCursor || cache.resumeCursor });
    const reached = !page.hasMore || oldest === null || page.items.some((m) => BigInt(m.sequence) <= oldest);
    if (reached) {
      progress({ nextCursor: page.nextCursor, throughSequence: page.throughSequence });
      return true;
    }
    before = page.nextCursor;
    if (!before) throw new Error('Missing window cursor');
  }
}

export function describeChannelRevocation(reason) {
  if (reason === 'channel_deleted') {
    return {
      kind: 'deleted',
      title: 'Phòng đã bị xóa',
      message: 'Phòng này đã bị xóa và không còn khả dụng.',
    };
  }
  if (reason === 'permission_changed') {
    return {
      kind: 'revoked',
      title: 'Không còn quyền xem phòng',
      message: 'Quyền xem phòng đã bị thu hồi. Bạn không còn quyền xem phòng này.',
    };
  }
  if (reason === 'membership_left') {
    return {
      kind: 'revoked',
      title: 'Không còn quyền xem phòng',
      message: 'Bạn không còn là thành viên của cộng đồng này và không còn quyền xem phòng.',
    };
  }
  if (reason === 'account_unavailable') {
    return {
      kind: 'account',
      title: 'Tài khoản chưa đủ điều kiện',
      message: 'Tài khoản không còn đủ điều kiện truy cập hoặc email chính chưa xác minh.',
    };
  }
  return {
    kind: 'unavailable',
    title: 'Phòng không khả dụng',
    message: 'Phòng không còn khả dụng hoặc bạn đã mất quyền xem phòng này.',
  };
}

export function isChannelAccessLost(error) {
  const code = error?.problem?.errorCode || error?.errorCode;
  return error?.status === 404
    || code === 'RESOURCE_NOT_FOUND'
    || code === 'CHANNEL_DELETED'
    || code === 'CHANNEL_ACCESS_REVOKED';
}

export function describeChannelChatError(error) {
  const code = error?.problem?.errorCode || error?.errorCode;
  if (code === 'SEND_TIMEOUT') {
    return {
      code,
      nonRetryable: false,
      message: 'Quá 15 giây chờ phản hồi; tin có thể đã được lưu. Bấm "Thử gửi lại" để đối chiếu an toàn.',
    };
  }
  if (error?.status === 401 || code === 'Common.Unauthorized' || code === 'SESSION_INVALID' || code === 'CLIENT_SESSION_CHANGED') {
    return {
      code: code || 'Common.Unauthorized',
      nonRetryable: false,
      message: 'Phiên đăng nhập không còn hợp lệ (401). Kiểm tra lại phiên trước khi bấm "Thử gửi lại".',
    };
  }
  if (code === 'AUTHOR_REQUIRED') {
    return {
      code,
      nonRetryable: true,
      message: 'Bạn chỉ có thể sửa hoặc xóa tin nhắn do chính mình gửi.',
    };
  }
  if (error?.status === 403 || code === 'ACCOUNT_ACCESS_DENIED') {
    return {
      code: code || 'ACCOUNT_ACCESS_DENIED',
      nonRetryable: false,
      message: 'Tài khoản cần xác minh email chính trước khi đọc hoặc gửi tin nhắn phòng.',
    };
  }
  if (code === 'CHANNEL_DELETED') {
    return {
      code: 'CHANNEL_DELETED',
      nonRetryable: true,
      unavailableKind: 'deleted',
      unavailableTitle: 'Phòng đã bị xóa',
      message: 'Phòng này đã bị xóa và không còn khả dụng.',
    };
  }
  if (code === 'CHANNEL_ACCESS_REVOKED') {
    return {
      code: 'CHANNEL_ACCESS_REVOKED',
      nonRetryable: true,
      unavailableKind: 'revoked',
      unavailableTitle: 'Không còn quyền xem phòng',
      message: 'Quyền xem phòng đã bị thu hồi. Bạn không còn quyền xem phòng này.',
    };
  }
  if (isChannelAccessLost(error)) {
    return {
      code: 'RESOURCE_NOT_FOUND',
      nonRetryable: true,
      unavailableKind: 'unavailable',
      unavailableTitle: 'Phòng không khả dụng',
      message: 'Phòng không còn khả dụng hoặc bạn đã mất quyền xem phòng này.',
    };
  }
  if (code === 'VERSION_CONFLICT') {
    return {
      code,
      nonRetryable: true,
      message: 'Tin đã thay đổi phiên bản (VERSION_CONFLICT). Đã tải bản hiện tại; hãy kiểm tra trước khi thao tác tiếp.',
    };
  }
  if (code === 'MESSAGE_DELETED') {
    return {
      code,
      nonRetryable: true,
      message: 'Tin nhắn này đã bị xóa (MESSAGE_DELETED).',
    };
  }
  if (code === 'OPERATION_CONFLICT') {
    return {
      code,
      nonRetryable: true,
      message: 'Mã thao tác này đã gắn với nội dung khác (OPERATION_CONFLICT). Hãy bỏ tin lỗi và soạn tin mới.',
    };
  }
  if (code === 'OPERATION_UNVERIFIABLE') {
    return {
      code,
      nonRetryable: true,
      message: 'Không xác minh được dấu vân tay của thao tác cũ (OPERATION_UNVERIFIABLE). Hãy tải lại lịch sử trước khi gửi mới.',
    };
  }
  if (code === 'ACCESS_CHANGED') {
    return {
      code,
      nonRetryable: false,
      message: 'Quyền hoặc tư cách thành viên vừa thay đổi (ACCESS_CHANGED). Hãy tải lại lịch sử rồi bấm "Thử gửi lại".',
    };
  }
  if (code === 'ACCESS_PENDING') {
    return {
      code,
      nonRetryable: false,
      message: 'Quyền truy cập phòng đang được cập nhật (ACCESS_PENDING). Chờ vài giây rồi bấm "Thử gửi lại".',
    };
  }
  if (code === 'FINGERPRINT_KEY_UNAVAILABLE') {
    return {
      code,
      nonRetryable: false,
      message: 'Máy chủ tạm thời thiếu khóa chống trùng (FINGERPRINT_KEY_UNAVAILABLE). Bấm "Thử gửi lại" sau ít phút.',
    };
  }
  return {
    code: code || 'AUTHORITY_UNAVAILABLE',
    nonRetryable: false,
    message: 'Chưa xác nhận được kết quả từ máy chủ. Bấm "Thử gửi lại" để gửi lại an toàn không tạo tin trùng.',
  };
}

export function createChannelChatSource({
  mode = DEFAULT_CHANNEL_CHAT_MODE,
  apiAdapter = null,
  mockSeed = {},
} = {}) {
  if (mode !== 'mock') {
    return {
      mode: 'api',
      async getMessages(actorId, serverId, channelId, options = {}) {
        const adapter = apiAdapter || await loadDefaultApi();
        return adapter.getChannelMessages(actorId, serverId, channelId, options);
      },
      async sendMessage(actorId, serverId, channelId, clientMessageId, content, options = {}) {
        const adapter = apiAdapter || await loadDefaultApi();
        return adapter.sendChannelMessage(actorId, serverId, channelId, clientMessageId, content, options);
      },
      async editMessage(actorId, serverId, channelId, messageId, content, expectedVersion, options = {}) {
        const adapter = apiAdapter || await loadDefaultApi();
        return adapter.editChannelMessage(actorId, serverId, channelId, messageId, content, expectedVersion, options);
      },
      async deleteMessage(actorId, serverId, channelId, messageId, expectedVersion, options = {}) {
        const adapter = apiAdapter || await loadDefaultApi();
        return adapter.deleteChannelMessage(actorId, serverId, channelId, messageId, expectedVersion, options);
      },
    };
  }

  // Deterministic in-memory mock store for standalone UI verification (E4-02).
  const channels = new Map();
  const operations = new Map();
  const ensureRoom = (channelId) => {
    if (!channels.has(channelId)) {
      const seeded = (mockSeed[channelId] || []).map((m, idx) => ({
        id: m.id || crypto.randomUUID(),
        channelId,
        author: m.author || { id: 'seed-user', username: 'thanhvien', displayName: 'Thành viên mẫu' },
        clientMessageId: m.clientMessageId || crypto.randomUUID(),
        sequence: String(idx + 1),
        version: m.version || '1',
        content: m.deletedAt ? null : (m.content ?? 'Tin nhắn mẫu'),
        createdAt: m.createdAt || new Date().toISOString(),
        editedAt: m.editedAt || null,
        deletedAt: m.deletedAt || null,
      }));
      channels.set(channelId, seeded);
    }
    return channels.get(channelId);
  };

  return {
    mode: 'mock',
    async getMessages(actorId, serverId, channelId, { before = null, after = null, limit = 50 } = {}) {
      const list = ensureRoom(channelId);
      const frontier = list.length ? BigInt(list[list.length - 1].sequence) : 0n;
      let slice;
      let hasMore = false;
      let nextCursor = null;
      if (after !== null) {
        const pos = after === '0' ? 0n : BigInt(after.replace(/^mock-after:/, ''));
        const newer = list.filter((m) => BigInt(m.sequence) > pos && BigInt(m.sequence) <= frontier);
        hasMore = newer.length > limit;
        slice = newer.slice(0, limit);
        nextCursor = hasMore ? `mock-after:${slice[slice.length - 1].sequence}` : null;
      } else {
        const upper = before ? BigInt(before.replace(/^mock-before:/, '')) : frontier + 1n;
        const older = list.filter((m) => BigInt(m.sequence) < upper);
        hasMore = older.length > limit;
        slice = older.slice(Math.max(0, older.length - limit));
        nextCursor = hasMore ? `mock-before:${slice[0].sequence}` : null;
      }
      return {
        items: slice,
        hasMore,
        nextCursor,
        throughSequence: frontier.toString(),
        resumeCursor: before === null && (!after || !hasMore) ? `mock-after:${frontier}` : null,
      };
    },
    async sendMessage(actorId, _serverId, channelId, clientMessageId, rawContent, { author } = {}) {
      const checked = validateDmText(rawContent);
      if (checked.error) {
        throw Object.assign(new Error(checked.error), { status: 400, problem: { errorCode: checked.error } });
      }
      const opKey = `${channelId}:${actorId}:${clientMessageId}`;
      const existing = operations.get(opKey);
      if (existing) {
        if (existing.originalContent !== checked.content) {
          throw Object.assign(new Error('Conflict'), { status: 409, problem: { errorCode: 'OPERATION_CONFLICT' } });
        }
        return ensureRoom(channelId).find((m) => m.id === existing.messageId);
      }
      const list = ensureRoom(channelId);
      const nextSeq = list.length ? BigInt(list[list.length - 1].sequence) + 1n : 1n;
      const message = {
        id: crypto.randomUUID(),
        channelId,
        author: author || { id: actorId, username: actorId.slice(0, 8), displayName: 'Bạn' },
        clientMessageId,
        sequence: nextSeq.toString(),
        version: '1',
        content: checked.content,
        createdAt: new Date().toISOString(),
        editedAt: null,
        deletedAt: null,
      };
      list.push(message);
      operations.set(opKey, { originalContent: checked.content, messageId: message.id });
      return message;
    },
    async editMessage(actorId, _serverId, channelId, messageId, rawContent, expectedVersion) {
      const list = ensureRoom(channelId);
      const idx = list.findIndex((m) => m.id === messageId);
      if (idx < 0) {
        throw Object.assign(new Error('Not Found'), { status: 404, problem: { errorCode: 'RESOURCE_NOT_FOUND' } });
      }
      const current = list[idx];
      if (current.author?.id !== actorId) {
        throw Object.assign(new Error('Forbidden'), { status: 403, problem: { errorCode: 'AUTHOR_REQUIRED' } });
      }
      if (typeof expectedVersion !== 'string' || !/^[1-9]\d*$/.test(expectedVersion)) {
        throw Object.assign(new Error('Validation'), { status: 400, problem: { errorCode: 'Common.ValidationFailed' } });
      }
      if (current.deletedAt) {
        throw Object.assign(new Error('Deleted'), { status: 409, problem: { errorCode: 'MESSAGE_DELETED' } });
      }
      if (BigInt(expectedVersion) !== BigInt(current.version)) {
        throw Object.assign(new Error('Version conflict'), { status: 409, problem: { errorCode: 'VERSION_CONFLICT' } });
      }
      const checked = validateDmText(rawContent);
      if (checked.error) {
        throw Object.assign(new Error(checked.error), { status: 400, problem: { errorCode: checked.error } });
      }
      if (current.content === checked.content) {
        return current;
      }
      const updated = {
        ...current,
        content: checked.content,
        version: (BigInt(current.version) + 1n).toString(),
        editedAt: new Date().toISOString(),
      };
      list[idx] = updated;
      return updated;
    },
    async deleteMessage(actorId, _serverId, channelId, messageId, expectedVersion) {
      const list = ensureRoom(channelId);
      const idx = list.findIndex((m) => m.id === messageId);
      if (idx < 0) {
        throw Object.assign(new Error('Not Found'), { status: 404, problem: { errorCode: 'RESOURCE_NOT_FOUND' } });
      }
      const current = list[idx];
      if (current.author?.id !== actorId) {
        throw Object.assign(new Error('Forbidden'), { status: 403, problem: { errorCode: 'AUTHOR_REQUIRED' } });
      }
      if (typeof expectedVersion !== 'string' || !/^[1-9]\d*$/.test(expectedVersion)) {
        throw Object.assign(new Error('Validation'), { status: 400, problem: { errorCode: 'Common.ValidationFailed' } });
      }
      if (current.deletedAt) {
        return current;
      }
      if (BigInt(expectedVersion) !== BigInt(current.version)) {
        throw Object.assign(new Error('Version conflict'), { status: 409, problem: { errorCode: 'VERSION_CONFLICT' } });
      }
      const deleted = {
        ...current,
        content: null,
        version: (BigInt(current.version) + 1n).toString(),
        deletedAt: new Date().toISOString(),
      };
      list[idx] = deleted;
      return deleted;
    },
  };
}
