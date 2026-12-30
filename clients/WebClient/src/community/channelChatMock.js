import { createChannelChatSource } from './channelChatState.js';

export const MOCK_ACTOR = Object.freeze({
  id: '01950000-0000-7000-8000-000000000001',
  username: 'sang_review',
  displayName: 'Sáng (Reviewer)',
});

export const MOCK_MEMBERS = Object.freeze({
  sang: MOCK_ACTOR,
  vg: Object.freeze({
    id: '01950000-0000-7000-8000-000000000002',
    username: 'vg',
    displayName: 'Vg',
  }),
  thai: Object.freeze({
    id: '01950000-0000-7000-8000-000000000003',
    username: 'thai',
    displayName: 'Thái',
  }),
  former: Object.freeze({
    id: '01950000-0000-7000-8000-000000000099',
    username: 'cuu_thanh_vien',
    displayName: 'Cựu thành viên',
    availability: 'unavailable',
  }),
});

export const MOCK_SERVER = Object.freeze({
  id: '01950000-0000-7100-8000-000000000001',
  name: 'SCDC Community (E4-02)',
});

export const MOCK_CHANNELS = Object.freeze([
  Object.freeze({
    id: '01950000-0000-7200-8000-000000000001',
    name: 'thao-luan-chung',
    kind: 'text',
    topic: 'Lịch sử 65 tin phân trang, sửa/xóa, thử lỗi gửi & thu hồi',
    badge: '65 tin',
  }),
  Object.freeze({
    id: '01950000-0000-7200-8000-000000000002',
    name: 'phong-trong',
    kind: 'text',
    topic: 'Phòng văn bản chưa có tin nhắn nào',
    badge: 'Trống',
  }),
  Object.freeze({
    id: '01950000-0000-7200-8000-000000000003',
    name: 'phong-mat-quyen',
    kind: 'text',
    topic: 'Phòng đã bị thu hồi quyền xem (permission_changed)',
    badge: 'Mất quyền',
  }),
  Object.freeze({
    id: '01950000-0000-7200-8000-000000000004',
    name: 'phong-bi-xoa',
    kind: 'text',
    topic: 'Phòng đã bị quản trị viên xóa (channel_deleted)',
    badge: 'Đã xóa',
  }),
  Object.freeze({
    id: '01950000-0000-7200-8000-000000000005',
    name: 'phong-thoai-demo',
    kind: 'voice',
    topic: 'Phòng thoại không hỗ trợ tin nhắn văn bản',
    badge: 'Thoại',
  }),
]);

export const MOCK_SEND_SCENARIOS = Object.freeze([
  { value: 'normal', label: 'Bình thường' },
  { value: 'slow', label: 'Mạng chậm (Đang gửi…)' },
  { value: 'fail_once_503', label: 'Lỗi 503 một lần → Thử gửi lại' },
  { value: 'fail_503', label: 'Lỗi 503 liên tục' },
  { value: 'timeout', label: 'Timeout (không rõ kết quả)' },
  { value: 'conflict_409', label: 'Xung đột 409 (không gửi lại)' },
  { value: 'unverified_403', label: 'Chưa xác minh email (403)' },
]);

const DEFAULT_CHANNEL_STATUSES = () => new Map([
  [MOCK_CHANNELS[0].id, 'active'],
  [MOCK_CHANNELS[1].id, 'active'],
  [MOCK_CHANNELS[2].id, 'revoked'],
  [MOCK_CHANNELS[3].id, 'deleted'],
  [MOCK_CHANNELS[4].id, 'active'],
]);

function makeSeedId(index) {
  return `01950000-0000-7300-8000-${String(index).padStart(12, '0')}`;
}

function makeClientId(index) {
  return `00000000-0000-4000-8000-${String(index).padStart(12, '0')}`;
}

export function buildMockChannelSeed(baseTimeMs = Date.parse('2026-12-26T10:00:00.000Z')) {
  const generalId = MOCK_CHANNELS[0].id;
  const authors = [MOCK_MEMBERS.vg, MOCK_MEMBERS.thai, MOCK_MEMBERS.sang];
  const messages = [];

  for (let i = 1; i <= 65; i++) {
    const dayOffset = i <= 15 ? -2 : i <= 40 ? -1 : 0;
    const minuteOffset = (i - 1) * 3;
    const createdAt = new Date(baseTimeMs + dayOffset * 86_400_000 + minuteOffset * 60_000).toISOString();
    let author = authors[(i - 1) % authors.length];
    let content = `Tin nhắn mẫu #${i} — kiểm tra lịch sử phân trang phòng thảo luận.`;
    let version = '1';
    let editedAt = null;
    let deletedAt = null;

    if (i === 5) {
      author = MOCK_MEMBERS.former;
      content = 'Ghi chú bàn giao trước khi tài khoản rời dự án.';
    } else if (i === 12) {
      content = 'Tin kiểm tra Unicode tiếng Việt và emoji gia đình 👨‍👩‍👧‍👦';
    } else if (i === 58) {
      author = MOCK_MEMBERS.vg;
      content = 'Hợp đồng REST và realtime đã chốt cho màn hình tin phòng.';
      version = '2';
      editedAt = new Date(Date.parse(createdAt) + 120_000).toISOString();
    } else if (i === 60) {
      author = MOCK_MEMBERS.thai;
      content = null;
      version = '2';
      deletedAt = new Date(Date.parse(createdAt) + 180_000).toISOString();
    } else if (i === 62) {
      author = MOCK_MEMBERS.sang;
      content = 'Đây là tin của bạn — mở menu để thử Sửa hoặc Xóa.';
    } else if (i === 64) {
      author = MOCK_MEMBERS.sang;
      content = 'Bạn có thể đổi kịch bản gửi ở thanh phía trên để thử lỗi 503, timeout và 409.';
    } else if (i === 65) {
      author = MOCK_MEMBERS.vg;
      content = 'Bấm "Tải tin cũ hơn" để nạp đủ 65 tin (trang đầu hiển thị 50 tin mới nhất).';
    }

    messages.push({
      id: makeSeedId(i),
      author,
      clientMessageId: makeClientId(i),
      version,
      content,
      createdAt,
      editedAt,
      deletedAt,
    });
  }

  return {
    [generalId]: messages,
    [MOCK_CHANNELS[1].id]: [],
    [MOCK_CHANNELS[2].id]: [],
    [MOCK_CHANNELS[3].id]: [],
  };
}

function createAbortError() {
  if (typeof DOMException === 'function') {
    return new DOMException('Request cancelled', 'AbortError');
  }
  const error = new Error('Request cancelled');
  error.name = 'AbortError';
  return error;
}

function wait(ms, signal) {
  if (signal?.aborted) {
    return Promise.reject(signal.reason ?? createAbortError());
  }
  if (!ms || ms <= 0) {
    return Promise.resolve();
  }
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      signal?.removeEventListener('abort', onAbort);
      resolve();
    }, ms);
    const onAbort = () => {
      clearTimeout(timer);
      reject(signal.reason ?? createAbortError());
    };
    signal?.addEventListener('abort', onAbort, { once: true });
  });
}

function makeRoomError(status) {
  if (status === 'deleted') {
    return Object.assign(new Error('Phòng đã bị xóa'), {
      status: 404,
      problem: { errorCode: 'CHANNEL_DELETED' },
    });
  }
  return Object.assign(new Error('Không còn quyền xem phòng'), {
    status: 404,
    problem: { errorCode: 'CHANNEL_ACCESS_REVOKED' },
  });
}

export function createMockChannelChatController({
  delayMs = { normal: 150, slow: 1400, error: 180 },
} = {}) {
  let baseSource = createChannelChatSource({ mode: 'mock', mockSeed: buildMockChannelSeed() });
  let statuses = DEFAULT_CHANNEL_STATUSES();
  let sendScenario = 'normal';
  let failHistoryOnce = false;
  const failedOnceIds = new Set();
  const listeners = new Set();

  const resolveDelay = (key) => (typeof delayMs[key] === 'number' ? delayMs[key] : 0);

  const emit = (event) => {
    listeners.forEach((listener) => listener(event));
  };

  const assertRoomAccessible = (channelId) => {
    const status = statuses.get(channelId) || 'active';
    if (status === 'deleted' || status === 'revoked') {
      throw makeRoomError(status);
    }
  };

  const source = {
    mode: 'mock',
    subscribeEvents(listener) {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
    async getMessages(actorId, serverId, channelId, options = {}) {
      await wait(resolveDelay('normal'), options.signal);
      assertRoomAccessible(channelId);
      if (failHistoryOnce) {
        failHistoryOnce = false;
        throw Object.assign(new Error('Lỗi tạm thời khi tải lịch sử'), {
          status: 503,
          problem: { errorCode: 'AUTHORITY_UNAVAILABLE' },
        });
      }
      return baseSource.getMessages(actorId, serverId, channelId, options);
    },
    async sendMessage(actorId, serverId, channelId, clientMessageId, content, options = {}) {
      assertRoomAccessible(channelId);

      if (sendScenario === 'slow') {
        await wait(resolveDelay('slow'), options.signal);
      } else if (sendScenario === 'fail_once_503') {
        if (!failedOnceIds.has(clientMessageId)) {
          await wait(resolveDelay('error'), options.signal);
          failedOnceIds.add(clientMessageId);
          throw Object.assign(new Error('Dịch vụ tạm thời không khả dụng'), {
            status: 503,
            problem: { errorCode: 'AUTHORITY_UNAVAILABLE' },
          });
        }
        await wait(resolveDelay('normal'), options.signal);
      } else if (sendScenario === 'fail_503') {
        await wait(resolveDelay('error'), options.signal);
        throw Object.assign(new Error('Dịch vụ tạm thời không khả dụng'), {
          status: 503,
          problem: { errorCode: 'AUTHORITY_UNAVAILABLE' },
        });
      } else if (sendScenario === 'timeout') {
        await wait(resolveDelay('error'), options.signal);
        throw Object.assign(new Error('The send outcome is unknown.'), {
          errorCode: 'SEND_TIMEOUT',
        });
      } else if (sendScenario === 'conflict_409') {
        await wait(resolveDelay('error'), options.signal);
        throw Object.assign(new Error('Xung đột mã thao tác'), {
          status: 409,
          problem: { errorCode: 'OPERATION_CONFLICT' },
        });
      } else if (sendScenario === 'unverified_403') {
        await wait(resolveDelay('error'), options.signal);
        throw Object.assign(new Error('Chưa xác minh email'), {
          status: 403,
          problem: { errorCode: 'ACCOUNT_ACCESS_DENIED' },
        });
      } else {
        await wait(resolveDelay('normal'), options.signal);
      }

      return baseSource.sendMessage(actorId, serverId, channelId, clientMessageId, content, options);
    },
    async editMessage(actorId, serverId, channelId, messageId, content, expectedVersion, options = {}) {
      await wait(resolveDelay('normal'), options.signal);
      assertRoomAccessible(channelId);
      return baseSource.editMessage(actorId, serverId, channelId, messageId, content, expectedVersion, options);
    },
    async deleteMessage(actorId, serverId, channelId, messageId, expectedVersion, options = {}) {
      await wait(resolveDelay('normal'), options.signal);
      assertRoomAccessible(channelId);
      return baseSource.deleteMessage(actorId, serverId, channelId, messageId, expectedVersion, options);
    },
  };

  return {
    source,
    getSendScenario: () => sendScenario,
    setSendScenario(scenario) {
      sendScenario = scenario;
    },
    getChannelStatus: (channelId) => statuses.get(channelId) || 'active',
    failNextHistoryLoad() {
      failHistoryOnce = true;
    },
    revokeChannel(channelId) {
      statuses.set(channelId, 'revoked');
      emit({ type: 'revoked', channelId, reason: 'permission_changed' });
    },
    deleteChannel(channelId) {
      statuses.set(channelId, 'deleted');
      emit({ type: 'revoked', channelId, reason: 'channel_deleted' });
    },
    restoreChannel(channelId) {
      statuses.set(channelId, 'active');
    },
    async simulateIncomingMessage(channelId, content) {
      assertRoomAccessible(channelId);
      const clientMessageId = crypto.randomUUID();
      const message = await baseSource.sendMessage(
        MOCK_MEMBERS.vg.id,
        MOCK_SERVER.id,
        channelId,
        clientMessageId,
        content,
        { author: MOCK_MEMBERS.vg },
      );
      emit({ type: 'message', channelId, message });
      return message;
    },
    reset() {
      baseSource = createChannelChatSource({ mode: 'mock', mockSeed: buildMockChannelSeed() });
      statuses = DEFAULT_CHANNEL_STATUSES();
      sendScenario = 'normal';
      failHistoryOnce = false;
      failedOnceIds.clear();
    },
  };
}

