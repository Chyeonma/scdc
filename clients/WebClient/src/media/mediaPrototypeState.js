// Pure state machine and mock controller for E4-03 (MEDIA-GAP-05).
// Strictly RAM-only: never reads or writes localStorage / IndexedDB.

export const MAX_ROOM_PARTICIPANTS = 10;
export const MAX_GLOBAL_PARTICIPANTS = 20;
export const MAX_SCREENS_PER_ROOM = 2;
export const RING_TIMEOUT_MS = 30_000;
export const RECONNECT_TIMEOUT_MS = 30_000;
export const REVOCATION_SLA_MS = 5_000;

export const LOCAL_ACTOR = Object.freeze({
  id: '0199ab12-3456-7000-8000-000000000001',
  username: 'sang',
  displayName: 'Sáng (Bạn)',
});

export function createClientInstanceId() {
  if (typeof globalThis.crypto?.randomUUID === 'function') {
    const candidate = globalThis.crypto.randomUUID().toLowerCase();
    if (/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/.test(candidate)) {
      return candidate;
    }
  }
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (ch) => {
    const r = Math.floor(Math.random() * 16);
    const v = ch === 'x' ? r : (r & 0x3) | 0x8;
    return v.toString(16);
  });
}

function makeUuidLike(prefix, index) {
  const tail = String(index).padStart(12, '0');
  return `${prefix}-7000-8000-${tail}`;
}

export function createSeedContacts() {
  return [
    {
      id: '0199ab12-3456-7000-8000-000000000011',
      username: 'vg',
      displayName: 'Vg',
      presence: 'online',
      statusLabel: 'Online · rảnh',
    },
    {
      id: '0199ab12-3456-7000-8000-000000000012',
      username: 'thai',
      displayName: 'Thái',
      presence: 'busy',
      statusLabel: 'Đang bận (trong phòng khác)',
    },
    {
      id: '0199ab12-3456-7000-8000-000000000013',
      username: 'minh',
      displayName: 'Minh',
      presence: 'offline',
      statusLabel: 'Vắng mặt / offline',
    },
  ];
}

function makeParticipant(id, name, username, opts = {}) {
  return {
    id,
    userId: `0199ab12-3456-7000-8000-${id.slice(-12)}`,
    displayName: name,
    username,
    state: opts.state || 'connected',
    microphone: opts.microphone || 'off',
    camera: opts.camera || 'off',
    screen: opts.screen || 'off',
    isLocal: Boolean(opts.isLocal),
  };
}

export function createSeedRooms() {
  const generalMembers = [
    makeParticipant('p-gen-000000000001', 'Vg', 'vg', { microphone: 'live', camera: 'live', screen: 'live' }),
    makeParticipant('p-gen-000000000002', 'Thái', 'thai', { microphone: 'muted' }),
    makeParticipant('p-gen-000000000003', 'Lan', 'lan', { microphone: 'off' }),
    makeParticipant('p-gen-000000000004', 'Nam', 'nam', { microphone: 'live' }),
  ];

  const fullMembers = Array.from({ length: 10 }, (_, idx) =>
    makeParticipant(`p-ful-${String(idx + 1).padStart(12, '0')}`, `Thành viên ${idx + 1}`, `member${idx + 1}`, {
      microphone: idx % 3 === 0 ? 'live' : 'muted',
      camera: idx === 0 ? 'live' : 'off',
    }),
  );

  const screensMembers = [
    makeParticipant('p-scr-000000000001', 'Vg', 'vg', { microphone: 'live', screen: 'live' }),
    makeParticipant('p-scr-000000000002', 'Thái', 'thai', { microphone: 'muted', screen: 'live' }),
    makeParticipant('p-scr-000000000003', 'An', 'an', { microphone: 'off' }),
  ];

  return [
    {
      id: 'voice-general',
      name: 'Phòng thoại Chung',
      description: '4/10 người · 1 màn hình đang chia sẻ',
      state: 'open',
      version: 1,
      participants: generalMembers,
      screens: [
        {
          sourceId: 'scr-gen-000000000001',
          participationId: 'p-gen-000000000001',
          ownerName: 'Vg',
          label: 'Màn hình của Vg · Slide kiến trúc',
          isLocal: false,
        },
      ],
    },
    {
      id: 'voice-empty',
      name: 'Phòng trống thử nghiệm',
      description: '0/10 người · kiểm tra trạng thái rỗng',
      state: 'open',
      version: 1,
      participants: [],
      screens: [],
    },
    {
      id: 'voice-full',
      name: 'Phòng đã đầy',
      description: '10/10 người · từ chối Media.RoomFull',
      state: 'open',
      version: 1,
      participants: fullMembers,
      screens: [],
    },
    {
      id: 'voice-screens-2',
      name: 'Phòng 2 màn hình',
      description: '3/10 người · đã đủ 2/2 màn hình chia sẻ',
      state: 'open',
      version: 1,
      participants: screensMembers,
      screens: [
        {
          sourceId: 'scr-two-000000000001',
          participationId: 'p-scr-000000000001',
          ownerName: 'Vg',
          label: 'Màn hình của Vg · Demo Backend',
          isLocal: false,
        },
        {
          sourceId: 'scr-two-000000000002',
          participationId: 'p-scr-000000000002',
          ownerName: 'Thái',
          label: 'Màn hình của Thái · LiveKit Metrics',
          isLocal: false,
        },
      ],
    },
  ];
}

export function createError(code, message, extra = {}) {
  return { code, message, ...extra };
}

function emptySourceMap() {
  return { microphone: null, camera: null, screen: null };
}

export function createMediaPrototypeController(options = {}) {
  const clientInstanceId = options.clientInstanceId || createClientInstanceId();
  const nowFn = options.now || (() => Date.now());
  const onEvent = options.onEvent || (() => {});

  let seq = 1;
  let rooms = createSeedRooms();
  let contacts = createSeedContacts();
  let globalOccupiedBaseline = 6; // baseline simulated outside current tab
  let drainingSlots = 0;

  let incomingCall = null;
  let outgoingCall = null;
  let participation = null;
  let activeCall = null;
  let externalClaim = null; // { ownerInstanceId, label, kind: 'room'|'call' }
  let isOwningInstance = false;
  let sources = emptySourceMap();
  let lastNotice = null; // persistent banner for MEDIA-S04 / S05 / DEC-102
  let lastCutoffResult = null;
  let logs = [];

  function pushLog(level, message) {
    const entry = {
      id: seq++,
      time: new Date(nowFn()).toISOString(),
      level,
      message,
    };
    logs = [entry, ...logs].slice(0, 60);
    return entry;
  }

  function cloneState() {
    const activeRoom = participation?.roomKind === 'channel'
      ? rooms.find((r) => r.id === participation.roomId) || null
      : null;

    const currentLocalOccupied = participation && participation.state !== 'ended'
      ? (participation.roomKind === 'direct' ? 2 : 1)
      : 0;

    return {
      clientInstanceId,
      rooms: rooms.map((r) => ({
        ...r,
        participants: r.participants.map((p) => ({ ...p })),
        screens: r.screens.map((s) => ({ ...s })),
      })),
      contacts: contacts.map((c) => ({ ...c })),
      globalOccupiedBaseline,
      globalOccupied: Math.min(MAX_GLOBAL_PARTICIPANTS, globalOccupiedBaseline + currentLocalOccupied + drainingSlots),
      drainingSlots,
      incomingCall: incomingCall ? { ...incomingCall } : null,
      outgoingCall: outgoingCall ? { ...outgoingCall } : null,
      activeCall: activeCall ? { ...activeCall } : null,
      participation: participation ? { ...participation, sources: activeSourcesList() } : null,
      activeRoom: activeRoom ? {
        ...activeRoom,
        participants: activeRoom.participants.map((p) => ({ ...p })),
        screens: activeRoom.screens.map((s) => ({ ...s })),
      } : null,
      externalClaim: externalClaim ? { ...externalClaim } : null,
      isOwningInstance,
      sources: {
        microphone: sources.microphone ? { ...sources.microphone } : null,
        camera: sources.camera ? { ...sources.camera } : null,
        screen: sources.screen ? { ...sources.screen } : null,
      },
      lastNotice: lastNotice ? { ...lastNotice } : null,
      lastCutoffResult: lastCutoffResult ? { ...lastCutoffResult } : null,
      logs: logs.map((l) => ({ ...l })),
    };
  }

  function activeSourcesList() {
    return Object.values(sources).filter(Boolean).map((s) => ({ ...s }));
  }

  function syncLocalParticipantSummary() {
    if (!participation || participation.roomKind !== 'channel') return;
    const room = rooms.find((r) => r.id === participation.roomId);
    if (!room) return;
    const micState = !sources.microphone || sources.microphone.state === 'ended'
      ? 'off'
      : (sources.microphone.confirmedMuted ? 'muted' : 'live');
    const camState = !sources.camera || sources.camera.state === 'ended'
      ? 'off'
      : (sources.camera.confirmedMuted ? 'off' : 'live');
    const screenState = sources.screen && ['reserved', 'live'].includes(sources.screen.state) ? 'live' : 'off';

    const existing = room.participants.find((p) => p.isLocal);
    if (existing) {
      existing.state = participation.state;
      existing.microphone = micState;
      existing.camera = camState;
      existing.screen = screenState;
    }

    room.screens = room.screens.filter((s) => !s.isLocal);
    if (sources.screen && ['reserved', 'live', 'stopping'].includes(sources.screen.state)) {
      room.screens.push({
        sourceId: sources.screen.id,
        participationId: participation.id,
        ownerName: LOCAL_ACTOR.displayName,
        label: sources.screen.label || 'Màn hình của bạn',
        isLocal: true,
        state: sources.screen.state,
      });
    }
  }

  function removeLocalFromRoom(roomId) {
    const room = rooms.find((r) => r.id === roomId);
    if (!room) return;
    room.participants = room.participants.filter((p) => !p.isLocal);
    room.screens = room.screens.filter((s) => !s.isLocal);
  }

  function setGlobalOccupiedBaseline(value) {
    const clamped = Math.max(0, Math.min(MAX_GLOBAL_PARTICIPANTS, Number(value) || 0));
    globalOccupiedBaseline = clamped;
    pushLog('info', `Đã đặt tải nền toàn hệ thống: ${clamped}/${MAX_GLOBAL_PARTICIPANTS}.`);
    return { ok: true, state: cloneState() };
  }

  function clearNotice() {
    lastNotice = null;
    return { ok: true, state: cloneState() };
  }

  function setNotice(code, title, message, severity = 'warning') {
    lastNotice = { code, title, message, severity, at: nowFn() };
  }

  function hasActiveParticipation() {
    return Boolean(participation && participation.state !== 'ended');
  }

  function joinVoiceRoom(roomId, opts = {}) {
    const now = opts.now ?? nowFn();
    if (externalClaim && externalClaim.ownerInstanceId !== clientInstanceId) {
      const error = createError(
        'Media.Busy',
        `Tab khác đang trong ${externalClaim.label}. Không tự chuyển hoặc chiếm phiên (DEC-100).`,
      );
      setNotice(error.code, 'MEDIA-S04 · Đang bận ở tab khác', error.message, 'error');
      pushLog('warn', `${error.code}: ${error.message}`);
      return { ok: false, error, state: cloneState() };
    }
    if (hasActiveParticipation()) {
      const error = createError('Media.Busy', 'Bạn đang ở một phòng thoại hoặc cuộc gọi khác. Hãy rời trước.');
      setNotice(error.code, 'MEDIA-S04 · Đang bận', error.message, 'error');
      return { ok: false, error, state: cloneState() };
    }

    const room = rooms.find((r) => r.id === roomId);
    if (!room) {
      return { ok: false, error: createError('Media.NotFound', 'Không tìm thấy phòng thoại.'), state: cloneState() };
    }

    const effectiveGlobal = opts.globalOccupiedOverride ?? (globalOccupiedBaseline + drainingSlots);
    if (effectiveGlobal >= MAX_GLOBAL_PARTICIPANTS) {
      const error = createError('Media.SystemFull', `Hệ thống đã đạt hạn mức ${MAX_GLOBAL_PARTICIPANTS}/${MAX_GLOBAL_PARTICIPANTS} người gọi đồng thời (DEC-079).`);
      setNotice(error.code, 'MEDIA-S04 · Hệ thống đầy', error.message, 'error');
      pushLog('warn', `${error.code}: từ chối vào #${room.name} (${effectiveGlobal}/${MAX_GLOBAL_PARTICIPANTS}).`);
      return { ok: false, error, state: cloneState() };
    }

    if (room.participants.length >= MAX_ROOM_PARTICIPANTS) {
      const error = createError('Media.RoomFull', `Phòng "${room.name}" đã đạt hạn mức ${MAX_ROOM_PARTICIPANTS}/${MAX_ROOM_PARTICIPANTS} người (DEC-079).`);
      setNotice(error.code, 'MEDIA-S04 · Phòng đầy', error.message, 'error');
      pushLog('warn', `${error.code}: từ chối vào #${room.name} (${room.participants.length}/${MAX_ROOM_PARTICIPANTS}).`);
      return { ok: false, error, state: cloneState() };
    }

    const partId = makeUuidLike('0199ab12-part', seq++);
    participation = {
      id: partId,
      userId: LOCAL_ACTOR.id,
      roomId: room.id,
      roomKind: 'channel',
      roomName: room.name,
      owningClientInstanceId: clientInstanceId,
      state: 'connected',
      reason: null,
      version: '1',
      connectionEpoch: '1',
      connectDeadline: new Date(now + RECONNECT_TIMEOUT_MS).toISOString(),
      reconnectDeadlineMs: null,
      reconnectDeadline: null,
    };
    sources = emptySourceMap(); // DEC-101: all sources start OFF
    isOwningInstance = true;
    lastCutoffResult = null;
    lastNotice = null;
    incomingCall = null;
    outgoingCall = null;
    activeCall = null;

    room.participants.push(
      makeParticipant(partId, LOCAL_ACTOR.displayName, LOCAL_ACTOR.username, {
        isLocal: true,
        state: 'connected',
        microphone: 'off',
        camera: 'off',
        screen: 'off',
      }),
    );

    pushLog('info', `Đã vào "${room.name}" (participation=${partId.slice(-6)}, micro/camera/chia sẻ đều TẮT theo DEC-101).`);
    onEvent({ type: 'participation_started', ownerInstanceId: clientInstanceId, kind: 'room', label: room.name });
    return { ok: true, participation: { ...participation }, state: cloneState() };
  }

  function leaveParticipation(reason = 'left', opts = {}) {
    if (!participation) {
      return { ok: true, stoppedSources: [], state: cloneState() };
    }
    const stoppedSources = Object.entries(sources)
      .filter(([, s]) => s && s.state !== 'ended')
      .map(([kind]) => kind);
    const roomId = participation.roomId;
    const roomKind = participation.roomKind;
    const prevName = participation.roomName;

    if (roomKind === 'channel') {
      removeLocalFromRoom(roomId);
    }

    participation = {
      ...participation,
      state: 'ended',
      reason,
      version: String(BigInt(participation.version) + 1n),
      reconnectDeadlineMs: null,
      reconnectDeadline: null,
    };
    if (activeCall) {
      activeCall = {
        ...activeCall,
        state: 'ended',
        reason,
        version: String(BigInt(activeCall.version) + 1n),
      };
    }
    sources = emptySourceMap();
    isOwningInstance = false;

    if (opts.simulateDrain) {
      drainingSlots += 1;
      pushLog('info', `Đang chờ LiveKit xác nhận dừng hẳn (drainingSlots=${drainingSlots}).`);
    }

    pushLog('info', `Đã rời "${prevName}" (reason=${reason}, đã dừng ${stoppedSources.length} nguồn phát).`);
    onEvent({ type: 'participation_ended', ownerInstanceId: clientInstanceId, reason });
    return { ok: true, stoppedSources, state: cloneState() };
  }

  function acknowledgeDrained() {
    drainingSlots = 0;
    pushLog('info', 'LiveKit xác nhận quiesced — đã giải phóng chỗ đang thoát.');
    return { ok: true, state: cloneState() };
  }

  function startDirectCall(peerId, opts = {}) {
    const now = opts.now ?? nowFn();
    if (externalClaim && externalClaim.ownerInstanceId !== clientInstanceId) {
      const error = createError('Media.Busy', `Tab khác đang trong ${externalClaim.label}.`);
      setNotice(error.code, 'MEDIA-S04 · Đang bận ở tab khác', error.message, 'error');
      return { ok: false, error, state: cloneState() };
    }
    if (hasActiveParticipation() || outgoingCall?.state === 'ringing' || incomingCall?.state === 'ringing') {
      const error = createError('Media.Busy', 'Bạn đang có một cuộc gọi hoặc phòng thoại khác.');
      setNotice(error.code, 'MEDIA-S04 · Đang bận', error.message, 'error');
      return { ok: false, error, state: cloneState() };
    }
    const peer = contacts.find((c) => c.id === peerId);
    if (!peer) {
      return { ok: false, error: createError('Media.NotFound', 'Không tìm thấy người dùng.'), state: cloneState() };
    }
    if (peer.presence === 'busy') {
      const error = createError('Media.PeerBusy', `${peer.displayName} hiện đang bận trong cuộc gọi hoặc phòng thoại khác.`);
      setNotice(error.code, 'MEDIA-S04 · Người nhận bận', error.message, 'warning');
      pushLog('warn', `${error.code}: gọi @${peer.username}.`);
      return { ok: false, error, state: cloneState() };
    }
    if (peer.presence === 'offline') {
      const error = createError('Media.PeerUnavailable', `${peer.displayName} hiện không trực tuyến trên máy tính.`);
      setNotice(error.code, 'MEDIA-S04 · Không khả dụng', error.message, 'warning');
      pushLog('warn', `${error.code}: gọi @${peer.username}.`);
      return { ok: false, error, state: cloneState() };
    }

    const callId = makeUuidLike('0199ab12-call', seq++);
    outgoingCall = {
      id: callId,
      callerUserId: LOCAL_ACTOR.id,
      callerName: LOCAL_ACTOR.displayName,
      callerUsername: LOCAL_ACTOR.username,
      calleeUserId: peer.id,
      calleeName: peer.displayName,
      calleeUsername: peer.username,
      state: 'ringing',
      reason: null,
      version: '1',
      ringExpiresAtMs: now + RING_TIMEOUT_MS,
      ringExpiresAt: new Date(now + RING_TIMEOUT_MS).toISOString(),
      roomId: null,
    };
    lastNotice = null;
    pushLog('info', `Đang gọi @${peer.username} (đổ chuông tối đa 30 giây, chưa tính hạn mức media).`);
    return { ok: true, call: { ...outgoingCall }, state: cloneState() };
  }

  function simulateOutgoingAccepted(opts = {}) {
    if (!outgoingCall || outgoingCall.state !== 'ringing') {
      return { ok: false, error: createError('Media.NotFound', 'Không có cuộc gọi đi đang đổ chuông.'), state: cloneState() };
    }
    const now = opts.now ?? nowFn();
    const effectiveGlobal = opts.globalOccupiedOverride ?? (globalOccupiedBaseline + drainingSlots);
    if (effectiveGlobal + 2 > MAX_GLOBAL_PARTICIPANTS) {
      const error = createError('Media.SystemFull', `Cần đủ 2 chỗ trống toàn hệ thống để nhận gọi riêng (hiện tại ${effectiveGlobal}/${MAX_GLOBAL_PARTICIPANTS}). Giữ nguyên trạng thái đổ chuông.`);
      setNotice(error.code, 'MEDIA-S04 · Không đủ 2 chỗ trống', error.message, 'error');
      pushLog('warn', `${error.code}: accept gọi riêng bị từ chối (cần 2 chỗ, còn ${MAX_GLOBAL_PARTICIPANTS - effectiveGlobal}).`);
      return { ok: false, error, state: cloneState() };
    }
    const roomId = makeUuidLike('0199ab12-drom', seq++);
    const partId = makeUuidLike('0199ab12-part', seq++);
    activeCall = {
      ...outgoingCall,
      state: 'active',
      version: String(BigInt(outgoingCall.version) + 1n),
      roomId,
    };
    outgoingCall = null;
    participation = {
      id: partId,
      userId: LOCAL_ACTOR.id,
      roomId,
      roomKind: 'direct',
      roomName: `Gọi riêng với ${activeCall.calleeName}`,
      owningClientInstanceId: clientInstanceId,
      state: 'connected',
      reason: null,
      version: '1',
      connectionEpoch: '1',
      connectDeadline: new Date(now + RECONNECT_TIMEOUT_MS).toISOString(),
      reconnectDeadlineMs: null,
      reconnectDeadline: null,
      peerName: activeCall.calleeName,
      peerUsername: activeCall.calleeUsername,
    };
    sources = emptySourceMap(); // DEC-101
    isOwningInstance = true;
    lastCutoffResult = null;
    pushLog('info', `${activeCall.calleeName} đã nhận cuộc gọi (cấp 2 chỗ nguyên tử, thiết bị ban đầu tắt).`);
    onEvent({ type: 'participation_started', ownerInstanceId: clientInstanceId, kind: 'call', label: participation.roomName });
    return { ok: true, call: { ...activeCall }, state: cloneState() };
  }

  function cancelOutgoingCall() {
    if (!outgoingCall || outgoingCall.state !== 'ringing') {
      return { ok: false, error: createError('Media.NotFound', 'Không có cuộc gọi đi để hủy.'), state: cloneState() };
    }
    const name = outgoingCall.calleeName;
    outgoingCall = { ...outgoingCall, state: 'ended', reason: 'cancelled', version: String(BigInt(outgoingCall.version) + 1n) };
    setNotice('Call.Cancelled', 'Đã hủy cuộc gọi', `Bạn đã hủy cuộc gọi tới ${name}. Không lưu cuộc gọi nhỡ vào lịch sử DM (DEC-047).`, 'info');
    pushLog('info', `Đã hủy cuộc gọi tới ${name} (không ghi cuộc gọi nhỡ).`);
    return { ok: true, state: cloneState() };
  }

  function triggerIncomingCall(caller = null, opts = {}) {
    const now = opts.now ?? nowFn();
    const effectiveCaller = caller || contacts[0];
    const callId = opts.callId || makeUuidLike('0199ab12-call', seq++);
    incomingCall = {
      id: callId,
      callerUserId: effectiveCaller.id,
      callerName: effectiveCaller.displayName,
      callerUsername: effectiveCaller.username,
      calleeUserId: LOCAL_ACTOR.id,
      calleeName: LOCAL_ACTOR.displayName,
      calleeUsername: LOCAL_ACTOR.username,
      state: 'ringing',
      reason: null,
      version: '1',
      ringExpiresAtMs: now + RING_TIMEOUT_MS,
      ringExpiresAt: new Date(now + RING_TIMEOUT_MS).toISOString(),
      roomId: null,
    };
    lastNotice = null;
    pushLog('info', `MEDIA-S01: Cuộc gọi đến từ ${effectiveCaller.displayName} (@${effectiveCaller.username}) · hạn 30 giây.`);
    if (!opts.fromBroadcast) {
      onEvent({ type: 'incoming_call', call: { ...incomingCall }, originInstanceId: clientInstanceId });
    }
    return { ok: true, call: { ...incomingCall }, state: cloneState() };
  }

  function acceptIncomingCall(callId, opts = {}) {
    const now = opts.now ?? nowFn();
    const callerTab = opts.clientInstanceId || clientInstanceId;
    if (!incomingCall || incomingCall.id !== callId || incomingCall.state !== 'ringing') {
      const error = createError('Media.VersionConflict', 'Cuộc gọi đã được xử lý ở tab khác hoặc đã hết hạn (DEC-100).');
      setNotice(error.code, 'MEDIA-S04 · Xung đột trạng thái', error.message, 'warning');
      return { ok: false, error, state: cloneState() };
    }
    if (opts.expectedVersion && String(opts.expectedVersion) !== String(incomingCall.version)) {
      const error = createError('Media.VersionConflict', 'Phiên bản cuộc gọi đã thay đổi — lần nhận đầu tiên thắng (DEC-100).');
      setNotice(error.code, 'MEDIA-S04 · Đã được nhận ở tab khác', error.message, 'warning');
      return { ok: false, error, state: cloneState() };
    }
    if (now >= incomingCall.ringExpiresAtMs) {
      incomingCall = { ...incomingCall, state: 'ended', reason: 'no_answer', version: String(BigInt(incomingCall.version) + 1n) };
      const error = createError('Media.Expired', 'Cuộc gọi đã hết 30 giây đổ chuông (không trả lời).');
      setNotice(error.code, 'Không trả lời', `${error.message} Không ghi cuộc gọi nhỡ (DEC-047).`, 'info');
      return { ok: false, error, state: cloneState() };
    }
    const effectiveGlobal = opts.globalOccupiedOverride ?? (globalOccupiedBaseline + drainingSlots);
    if (effectiveGlobal + 2 > MAX_GLOBAL_PARTICIPANTS) {
      const error = createError(
        'Media.SystemFull',
        `Hệ thống còn dưới 2 chỗ trống (${effectiveGlobal}/${MAX_GLOBAL_PARTICIPANTS}). Giữ trạng thái đổ chuông, không cấp nửa cuộc gọi.`,
      );
      setNotice(error.code, 'MEDIA-S04 · Hệ thống đầy', error.message, 'error');
      pushLog('warn', `${error.code}: từ chối accept (${effectiveGlobal}/${MAX_GLOBAL_PARTICIPANTS}).`);
      return { ok: false, error, state: cloneState() };
    }
    if (externalClaim && externalClaim.ownerInstanceId !== callerTab) {
      const error = createError('Media.Busy', `Tab khác đang trong ${externalClaim.label}.`);
      setNotice(error.code, 'MEDIA-S04 · Đang bận', error.message, 'error');
      return { ok: false, error, state: cloneState() };
    }

    const roomId = makeUuidLike('0199ab12-drom', seq++);
    const partId = makeUuidLike('0199ab12-part', seq++);
    const nextVersion = String(BigInt(incomingCall.version) + 1n);
    activeCall = {
      ...incomingCall,
      state: 'active',
      version: nextVersion,
      roomId,
    };
    incomingCall = null;
    participation = {
      id: partId,
      userId: LOCAL_ACTOR.id,
      roomId,
      roomKind: 'direct',
      roomName: `Gọi riêng với ${activeCall.callerName}`,
      owningClientInstanceId: callerTab,
      state: 'connected',
      reason: null,
      version: '1',
      connectionEpoch: '1',
      connectDeadline: new Date(now + RECONNECT_TIMEOUT_MS).toISOString(),
      reconnectDeadlineMs: null,
      reconnectDeadline: null,
      peerName: activeCall.callerName,
      peerUsername: activeCall.callerUsername,
    };
    sources = emptySourceMap(); // DEC-101
    isOwningInstance = true;
    lastCutoffResult = null;
    lastNotice = null;
    pushLog('info', `Tab này thắng lần nhận đầu tiên (DEC-100, version=${nextVersion}). Thiết bị ban đầu TẮT.`);
    onEvent({
      type: 'call_claimed',
      callId: activeCall.id,
      winnerInstanceId: callerTab,
      version: nextVersion,
      label: participation.roomName,
    });
    return { ok: true, call: { ...activeCall }, participation: { ...participation }, state: cloneState() };
  }

  function rejectIncomingCall(callId) {
    if (!incomingCall || incomingCall.id !== callId || incomingCall.state !== 'ringing') {
      return { ok: false, error: createError('Media.NotFound', 'Không còn cuộc gọi đến.'), state: cloneState() };
    }
    const name = incomingCall.callerName;
    incomingCall = { ...incomingCall, state: 'ended', reason: 'rejected', version: String(BigInt(incomingCall.version) + 1n) };
    setNotice('Call.Rejected', 'Đã từ chối cuộc gọi', `Bạn đã từ chối cuộc gọi từ ${name}. Không ghi cuộc gọi nhỡ (DEC-047).`, 'info');
    pushLog('info', `Đã từ chối cuộc gọi từ ${name}.`);
    onEvent({ type: 'call_claimed', callId, winnerInstanceId: clientInstanceId, version: incomingCall.version, label: `từ chối ${name}`, rejected: true });
    return { ok: true, state: cloneState() };
  }

  function expireRingingCall() {
    const target = incomingCall?.state === 'ringing' ? incomingCall : (outgoingCall?.state === 'ringing' ? outgoingCall : null);
    if (!target) {
      return { ok: false, error: createError('Media.NotFound', 'Không có cuộc gọi đang đổ chuông.'), state: cloneState() };
    }
    if (incomingCall?.id === target.id) {
      incomingCall = { ...incomingCall, state: 'ended', reason: 'no_answer', version: String(BigInt(incomingCall.version) + 1n) };
    } else if (outgoingCall?.id === target.id) {
      outgoingCall = { ...outgoingCall, state: 'ended', reason: 'no_answer', version: String(BigInt(outgoingCall.version) + 1n) };
    }
    setNotice('Call.NoAnswer', 'Hết 30 giây đổ chuông', 'Cuộc gọi kết thúc với lý do no_answer. Không lưu cuộc gọi nhỡ vào lịch sử DM (DEC-047).', 'info');
    pushLog('info', 'Cuộc gọi hết 30 giây đổ chuông (no_answer).');
    return { ok: true, state: cloneState() };
  }

  function applyRemoteTabEvent(message) {
    if (!message || typeof message !== 'object') return cloneState();
    if (message.originInstanceId === clientInstanceId || message.winnerInstanceId === clientInstanceId || message.ownerInstanceId === clientInstanceId) {
      return cloneState();
    }
    if (message.type === 'incoming_call' && message.call) {
      triggerIncomingCall(
        {
          id: message.call.callerUserId,
          displayName: message.call.callerName,
          username: message.call.callerUsername,
        },
        { callId: message.call.id, fromBroadcast: true },
      );
      return cloneState();
    }
    if (message.type === 'call_claimed') {
      if (incomingCall && incomingCall.id === message.callId) {
        incomingCall = null;
        if (!message.rejected) {
          externalClaim = { ownerInstanceId: message.winnerInstanceId, label: message.label || 'cuộc gọi riêng', kind: 'call' };
          setNotice(
            'Media.Busy',
            'Đã được nhận ở tab khác (DEC-100)',
            `Tab ${message.winnerInstanceId.slice(0, 8)} đã thắng lần nhận đầu tiên. Tab này ngừng đổ chuông và không tự chuyển cuộc gọi.`,
            'warning',
          );
          pushLog('info', `Tab ${message.winnerInstanceId.slice(0, 8)} đã nhận cuộc gọi — dừng đổ chuông ở tab này.`);
        } else {
          setNotice('Call.Rejected', 'Cuộc gọi đã được từ chối ở tab khác', 'Đã đóng thông báo đổ chuông trên tab này.', 'info');
        }
      }
      return cloneState();
    }
    if (message.type === 'participation_started') {
      externalClaim = { ownerInstanceId: message.ownerInstanceId, label: message.label || 'phiên media', kind: message.kind || 'room' };
      pushLog('info', `Phát hiện tab ${message.ownerInstanceId.slice(0, 8)} đang giữ phiên "${externalClaim.label}".`);
      return cloneState();
    }
    if (message.type === 'participation_ended' || message.type === 'revoked') {
      if (externalClaim && externalClaim.ownerInstanceId === message.ownerInstanceId) {
        externalClaim = null;
        pushLog('info', `Tab ${message.ownerInstanceId.slice(0, 8)} đã kết thúc phiên — tab này hết bận.`);
      }
      return cloneState();
    }
    return cloneState();
  }

  function reserveAndStartSource(kind, opts = {}) {
    if (!hasActiveParticipation()) {
      return { ok: false, error: createError('Media.SessionInvalid', 'Bạn chưa tham gia phòng thoại hoặc cuộc gọi.'), state: cloneState() };
    }
    if (participation.state === 'reconnecting') {
      return { ok: false, error: createError('Media.Expired', 'Đang kết nối lại — không thể mở nguồn mới.'), state: cloneState() };
    }
    if (!['microphone', 'camera', 'screen'].includes(kind)) {
      return { ok: false, error: createError('Common.ValidationFailed', 'Loại nguồn không hợp lệ.'), state: cloneState() };
    }
    if (sources[kind] && sources[kind].state !== 'ended') {
      const error = createError('Media.SourceLimit', `Mỗi người chỉ có tối đa 1 nguồn ${kind} (DEC-079).`);
      setNotice(error.code, 'MEDIA-S05 · Giới hạn nguồn', error.message, 'warning');
      return { ok: false, error, state: cloneState() };
    }

    if (kind === 'screen' && participation.roomKind === 'channel') {
      const room = rooms.find((r) => r.id === participation.roomId);
      const activeScreens = room ? room.screens.filter((s) => !s.isLocal).length : 0;
      if (activeScreens >= MAX_SCREENS_PER_ROOM) {
        const error = createError(
          'Media.ScreenLimit',
          `Phòng đã đạt tối đa ${MAX_SCREENS_PER_ROOM}/${MAX_SCREENS_PER_ROOM} màn hình chia sẻ (DEC-079). Đã dừng bản xem trước.`,
        );
        setNotice(error.code, 'MEDIA-S05 · Đủ 2 màn hình chia sẻ', error.message, 'error');
        pushLog('warn', `${error.code}: từ chối chia sẻ màn hình.`);
        return { ok: false, error, state: cloneState() };
      }
    }

    const strippedScreenAudio = kind === 'screen' && Boolean(opts.hasScreenAudio);
    const sourceId = makeUuidLike('0199ab12-src', seq++);
    const now = opts.now ?? nowFn();
    sources[kind] = {
      id: sourceId,
      participationId: participation.id,
      kind,
      state: 'live',
      version: '1',
      sourceEpoch: '1',
      desiredMuted: false,
      confirmedMuted: false,
      pendingSync: false,
      deviceId: opts.deviceId || null,
      deviceLabel: opts.deviceLabel || null,
      label: opts.label || (kind === 'screen' ? 'Màn hình của bạn' : kind),
      publishDeadline: new Date(now + 10_000).toISOString(),
      strippedScreenAudio,
    };

    syncLocalParticipantSummary();
    if (strippedScreenAudio) {
      setNotice(
        'Screen.AudioStripped',
        'DEC-102 · Đã dừng âm thanh màn hình',
        'Trình duyệt trả kèm track âm thanh khi chia sẻ màn hình. Hệ thống đã dừng track đó; tiếng nói vẫn truyền qua micro độc lập.',
        'warning',
      );
      pushLog('warn', 'DEC-102: Đã tự động dừng track audio của màn hình chia sẻ; micro không bị ảnh hưởng.');
    } else {
      pushLog('info', `Nguồn ${kind} đã xác nhận đang phát (device=${opts.deviceLabel || 'mặc định'}).`);
    }
    return { ok: true, source: { ...sources[kind] }, strippedScreenAudio, state: cloneState() };
  }

  function toggleSourceMute(kind, muted) {
    if (!['microphone', 'camera'].includes(kind)) {
      return { ok: false, error: createError('Common.ValidationFailed', 'Chỉ hỗ trợ tắt tiếng/tạm dừng cho micro và camera; màn hình dùng dừng.'), state: cloneState() };
    }
    const src = sources[kind];
    if (!src || src.state !== 'live') {
      return { ok: false, error: createError('Media.NotFound', `Nguồn ${kind} chưa bật.`), state: cloneState() };
    }
    const nextMuted = Boolean(muted);
    src.desiredMuted = nextMuted;
    src.confirmedMuted = nextMuted;
    src.version = String(BigInt(src.version) + 1n);
    syncLocalParticipantSummary();
    pushLog('info', `Đã ${nextMuted ? 'tắt' : 'bật'} ${kind} (desiredMuted=${nextMuted}, confirmedMuted=${nextMuted}).`);
    return { ok: true, source: { ...src }, state: cloneState() };
  }

  function stopSource(kind, reason = 'user_stopped') {
    const src = sources[kind];
    if (!src || src.state === 'ended') {
      return { ok: true, state: cloneState() };
    }
    src.state = 'ended';
    src.version = String(BigInt(src.version) + 1n);
    src.stopReason = reason;
    sources[kind] = null;
    syncLocalParticipantSummary();
    if (reason === 'device_unplugged') {
      setNotice('Device.Unplugged', 'MEDIA-S05 · Thiết bị đã bị rút', `Nguồn ${kind} đã phát sự kiện ended và đã ngừng phát. Bạn vẫn ở trong phòng.`, 'warning');
    } else if (reason === 'browser_stopped') {
      setNotice('Screen.BrowserStopped', 'Trình duyệt đã dừng chia sẻ', 'Nguồn chia sẻ màn hình đã kết thúc từ thanh điều khiển trình duyệt và đã trả chỗ.', 'info');
    } else {
      pushLog('info', `Đã dừng nguồn ${kind} (reason=${reason}).`);
    }
    return { ok: true, state: cloneState() };
  }

  function switchSourceDevice(kind, deviceId, deviceLabel) {
    const src = sources[kind];
    if (!src || src.state !== 'live') {
      return { ok: false, error: createError('Media.NotFound', `Hãy bật ${kind} trước khi đổi thiết bị.`), state: cloneState() };
    }
    src.deviceId = deviceId;
    src.deviceLabel = deviceLabel;
    src.version = String(BigInt(src.version) + 1n);
    pushLog('info', `Đã đổi thiết bị ${kind} (dừng track cũ trước khi mở mới) -> ${deviceLabel}.`);
    return { ok: true, source: { ...src }, state: cloneState() };
  }

  function releaseOneRemoteScreen(roomId) {
    const room = rooms.find((r) => r.id === (roomId || participation?.roomId));
    if (!room) return { ok: false, state: cloneState() };
    const remoteScreen = room.screens.find((s) => !s.isLocal);
    if (!remoteScreen) return { ok: false, state: cloneState() };
    room.screens = room.screens.filter((s) => s.sourceId !== remoteScreen.sourceId);
    const owner = room.participants.find((p) => p.id === remoteScreen.participationId);
    if (owner) owner.screen = 'off';
    setNotice('Screen.SlotFreed', 'Đã có chỗ chia sẻ màn hình', `${remoteScreen.ownerName} đã dừng chia sẻ (${room.screens.length}/${MAX_SCREENS_PER_ROOM}). Bạn có thể chia sẻ ngay.`, 'info');
    pushLog('info', `${remoteScreen.ownerName} dừng chia sẻ màn hình — còn ${room.screens.length}/${MAX_SCREENS_PER_ROOM}.`);
    return { ok: true, state: cloneState() };
  }

  function startReconnect(opts = {}) {
    if (!hasActiveParticipation()) {
      return { ok: false, error: createError('Media.SessionInvalid', 'Không có phiên đang hoạt động để mô phỏng mất mạng.'), state: cloneState() };
    }
    const now = opts.now ?? nowFn();
    const deadlineMs = now + RECONNECT_TIMEOUT_MS;
    participation = {
      ...participation,
      state: 'reconnecting',
      reconnectDeadlineMs: deadlineMs,
      reconnectDeadline: new Date(deadlineMs).toISOString(),
      version: String(BigInt(participation.version) + 1n),
    };
    syncLocalParticipantSummary();
    pushLog('warn', `MEDIA-S03: Mất kết nối mạng — giữ chỗ cố định 30 giây (đến ${participation.reconnectDeadline}).`);
    return { ok: true, reconnectDeadlineMs: deadlineMs, state: cloneState() };
  }

  function sendHeartbeat(opts = {}) {
    if (!participation || participation.state === 'ended') {
      return { ok: false, error: createError('Media.SessionInvalid', 'Không có phiên đang hoạt động.'), state: cloneState() };
    }
    const before = participation.reconnectDeadlineMs;
    pushLog('info', `Heartbeat gửi thành công — không kéo dài hạn kết nối lại (L05, deadline=${before ? new Date(before).toISOString() : 'n/a'}).`);
    return { ok: true, deadlineUnchanged: participation.reconnectDeadlineMs === before, state: cloneState() };
  }

  function attemptResume(opts = {}) {
    if (!participation || participation.state !== 'reconnecting') {
      return { ok: false, error: createError('Media.NotFound', 'Không ở trạng thái đang kết nối lại.'), state: cloneState() };
    }
    const now = opts.now ?? nowFn();
    if (now >= participation.reconnectDeadlineMs) {
      leaveParticipation('reconnect_timeout');
      setNotice('Media.Expired', 'Hết hạn kết nối lại (30 giây)', 'Quá hạn 30 giây (DEC-080). Quyền cũ bị từ chối; bạn cần vào lại bằng lượt tham gia mới.', 'error');
      return { ok: false, error: createError('Media.Expired', 'Quá hạn kết nối lại 30 giây.'), state: cloneState() };
    }
    const hadScreen = Boolean(sources.screen);
    if (hadScreen) {
      // Full reconnect must not auto-reopen getDisplayMedia picker.
      sources.screen = null;
    }
    participation = {
      ...participation,
      state: 'connected',
      reconnectDeadlineMs: null,
      reconnectDeadline: null,
      connectionEpoch: String(BigInt(participation.connectionEpoch) + 1n),
      version: String(BigInt(participation.version) + 1n),
    };
    syncLocalParticipantSummary();
    if (hadScreen) {
      setNotice('Screen.ManualRestart', 'Đã kết nối lại thành công', 'Giữ nguyên mã lượt tham gia cũ. Chia sẻ màn hình đã dừng để không tự mở hộp chọn trình duyệt; hãy bấm Chia sẻ lại nếu cần.', 'info');
    } else {
      pushLog('info', `Đã kết nối lại trong hạn 30s — giữ đúng participationId=${participation.id.slice(-6)}, epoch=${participation.connectionEpoch}.`);
    }
    return { ok: true, participation: { ...participation }, screenCleared: hadScreen, state: cloneState() };
  }

  function triggerRevocation(reason = 'access_revoked') {
    const startMs = nowFn();
    const hadActive = hasActiveParticipation();
    const stoppedSources = Object.entries(sources)
      .filter(([, s]) => s && s.state !== 'ended')
      .map(([kind]) => kind);
    const prevName = participation?.roomName || 'phiên hiện tại';
    const roomId = participation?.roomId;

    if (participation?.roomKind === 'channel' && roomId) {
      removeLocalFromRoom(roomId);
      if (reason === 'channel_deleted') {
        const room = rooms.find((r) => r.id === roomId);
        if (room) room.state = 'closed';
      }
    }

    if (participation) {
      participation = {
        ...participation,
        state: 'ended',
        reason,
        version: String(BigInt(participation.version) + 1n),
        reconnectDeadlineMs: null,
        reconnectDeadline: null,
      };
    }
    if (incomingCall) incomingCall = null;
    if (outgoingCall) outgoingCall = null;
    if (activeCall) activeCall = { ...activeCall, state: 'ended', reason };
    sources = emptySourceMap();
    isOwningInstance = false;
    const elapsedMs = Math.max(1, nowFn() - startMs);
    lastCutoffResult = { reason, elapsedMs, stoppedSources, withinSla: elapsedMs < REVOCATION_SLA_MS };

    const labels = {
      session_revoked: 'Phiên đăng nhập bị thu hồi',
      access_revoked: 'Mất quyền xem phòng',
      channel_deleted: 'Phòng thoại đã bị xóa',
      authority_unavailable: 'Không xác nhận được quyền (fail-close)',
    };
    setNotice(
      `Media.${reason}`,
      `MEDIA-S04 · ${labels[reason] || reason}`,
      `Đã ngắt "${prevName}" và dừng ${stoppedSources.length} nguồn phát tại client trong ${elapsedMs} ms (ngưỡng DEC-099: < 5.000 ms).`,
      'error',
    );
    pushLog('error', `Thu hồi (${reason}): ${hadActive ? 'đã ngắt phiên' : 'không có phiên'}, dừng [${stoppedSources.join(', ') || 'không có'}] trong ${elapsedMs} ms.`);
    onEvent({ type: 'revoked', ownerInstanceId: clientInstanceId, reason });
    return { ok: true, cutoff: lastCutoffResult, state: cloneState() };
  }

  function reset() {
    seq = 1;
    rooms = createSeedRooms();
    contacts = createSeedContacts();
    globalOccupiedBaseline = 6;
    drainingSlots = 0;
    incomingCall = null;
    outgoingCall = null;
    activeCall = null;
    participation = null;
    externalClaim = null;
    isOwningInstance = false;
    sources = emptySourceMap();
    lastNotice = null;
    lastCutoffResult = null;
    logs = [];
    pushLog('info', 'Đã khôi phục dữ liệu giả E4-03 (MEDIA-GAP-05).');
    return cloneState();
  }

  pushLog('info', `Khởi tạo prototype E4-03 (tab=${clientInstanceId.slice(0, 8)}, chỉ lưu RAM).`);

  return {
    clientInstanceId,
    getState: cloneState,
    setGlobalOccupiedBaseline,
    clearNotice,
    joinVoiceRoom,
    leaveParticipation,
    acknowledgeDrained,
    startDirectCall,
    simulateOutgoingAccepted,
    cancelOutgoingCall,
    triggerIncomingCall,
    acceptIncomingCall,
    rejectIncomingCall,
    expireRingingCall,
    applyRemoteTabEvent,
    reserveAndStartSource,
    toggleSourceMute,
    stopSource,
    switchSourceDevice,
    releaseOneRemoteScreen,
    startReconnect,
    sendHeartbeat,
    attemptResume,
    triggerRevocation,
    reset,
  };
}

export function createMediaTabSync(channelName, clientInstanceId, onMessage) {
  if (typeof globalThis.BroadcastChannel !== 'function') {
    return { post: () => {}, close: () => {}, supported: false };
  }
  const channel = new globalThis.BroadcastChannel(channelName);
  channel.onmessage = (event) => {
    const data = event?.data;
    if (!data || data.senderId === clientInstanceId) return;
    onMessage(data);
  };
  return {
    supported: true,
    post(payload) {
      try {
        channel.postMessage({ ...payload, senderId: clientInstanceId });
      } catch {
        // Ignore closed channel errors during teardown.
      }
    },
    close() {
      channel.close();
    },
  };
}

