import React, { useEffect, useRef, useState } from 'react';
import {
  MAX_GLOBAL_PARTICIPANTS,
  MAX_ROOM_PARTICIPANTS,
  MAX_SCREENS_PER_ROOM,
  createMediaPrototypeController,
  createMediaTabSync,
} from './mediaPrototypeState.js';
import { SIMULATED_DEVICES, createMediaDeviceAdapter } from './mediaDeviceAdapter.js';
import './mediaPrototype.css';

const TAB_SYNC_CHANNEL = 'scdc-media-prototype-e4-03';

function initialsOf(name) {
  return String(name || '?')
    .split(/\s+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((part) => part[0].toUpperCase())
    .join('') || '?';
}

export function MediaPrototypeWorkspace() {
  const controllerRef = useRef(null);
  const syncRef = useRef(null);
  const adapterRef = useRef(null);
  const camVideoRef = useRef(null);
  const screenVideoRef = useRef(null);

  if (!controllerRef.current) {
    controllerRef.current = createMediaPrototypeController({
      onEvent: (event) => {
        syncRef.current?.post(event);
      },
    });
  }

  const [snap, setSnap] = useState(() => controllerRef.current.getState());
  const [deviceMode, setDeviceMode] = useState('simulated');
  const [devices, setDevices] = useState({
    microphones: [...SIMULATED_DEVICES.microphones],
    cameras: [...SIMULATED_DEVICES.cameras],
    labelsHidden: false,
  });
  const [selectedMicId, setSelectedMicId] = useState(SIMULATED_DEVICES.microphones[0].deviceId);
  const [selectedCamId, setSelectedCamId] = useState(SIMULATED_DEVICES.cameras[0].deviceId);
  const [selectedScreenId, setSelectedScreenId] = useState(null);
  const [localCamStream, setLocalCamStream] = useState(null);
  const [localScreenStream, setLocalScreenStream] = useState(null);
  const [tickNow, setTickNow] = useState(() => Date.now());
  const [simulatedReconnectOffsetMs, setSimulatedReconnectOffsetMs] = useState(null);

  useEffect(() => {
    const adapter = createMediaDeviceAdapter({
      mode: 'simulated',
      onTrackEnded: (kind, reason) => {
        const res = controllerRef.current.stopSource(kind, reason);
        if (kind === 'camera') setLocalCamStream(null);
        if (kind === 'screen') setLocalScreenStream(null);
        setSnap(res.state);
      },
      onDevicesChanged: async () => {
        const listed = await adapter.listDevices();
        setDevices(listed);
      },
    });
    adapterRef.current = adapter;
    adapter.bindDeviceChange();

    const sync = createMediaTabSync(TAB_SYNC_CHANNEL, controllerRef.current.clientInstanceId, (message) => {
      const next = controllerRef.current.applyRemoteTabEvent(message);
      setSnap(next);
    });
    syncRef.current = sync;

    return () => {
      adapter.unbindDeviceChange();
      adapter.stopAll();
      sync.close();
    };
  }, []);

  useEffect(() => {
    if (camVideoRef.current) camVideoRef.current.srcObject = localCamStream || null;
  }, [localCamStream, snap.participation?.id]);

  useEffect(() => {
    if (screenVideoRef.current) screenVideoRef.current.srcObject = localScreenStream || null;
  }, [localScreenStream, selectedScreenId, snap.activeRoom?.screens?.length]);

  useEffect(() => {
    const hasTimer = snap.incomingCall?.state === 'ringing'
      || snap.outgoingCall?.state === 'ringing'
      || snap.participation?.state === 'reconnecting';
    if (!hasTimer) return undefined;
    const id = setInterval(() => setTickNow(Date.now()), 250);
    return () => clearInterval(id);
  }, [snap.incomingCall?.state, snap.outgoingCall?.state, snap.participation?.state]);

  const activeParticipation = snap.participation && snap.participation.state !== 'ended' ? snap.participation : null;
  const activeScreens = snap.activeRoom?.screens || [];
  const primaryScreen = activeScreens.find((s) => s.sourceId === selectedScreenId) || activeScreens[0] || null;
  const otherScreens = primaryScreen ? activeScreens.filter((s) => s.sourceId !== primaryScreen.sourceId) : [];

  const reconnectRemainingSec = activeParticipation?.state === 'reconnecting' && activeParticipation.reconnectDeadlineMs
    ? Math.max(0, Math.ceil((activeParticipation.reconnectDeadlineMs - (simulatedReconnectOffsetMs ?? tickNow)) / 1000))
    : null;

  const ringRemainingSec = snap.incomingCall?.state === 'ringing' && snap.incomingCall.ringExpiresAtMs
    ? Math.max(0, Math.ceil((snap.incomingCall.ringExpiresAtMs - tickNow) / 1000))
    : (snap.outgoingCall?.state === 'ringing' && snap.outgoingCall.ringExpiresAtMs
      ? Math.max(0, Math.ceil((snap.outgoingCall.ringExpiresAtMs - tickNow) / 1000))
      : null);

  async function handleDeviceModeChange(event) {
    const nextMode = event.target.value;
    setDeviceMode(nextMode);
    adapterRef.current.setMode(nextMode);
    setLocalCamStream(null);
    setLocalScreenStream(null);
    const listed = await adapterRef.current.listDevices();
    setDevices(listed);
    if (listed.microphones[0]) setSelectedMicId(listed.microphones[0].deviceId);
    if (listed.cameras[0]) setSelectedCamId(listed.cameras[0].deviceId);
  }

  function handleJoinRoom(roomId) {
    setSimulatedReconnectOffsetMs(null);
    const res = controllerRef.current.joinVoiceRoom(roomId);
    setSnap(res.state);
    if (res.ok) {
      setSelectedScreenId(res.state.activeRoom?.screens?.[0]?.sourceId || null);
    }
  }

  function handleLeave() {
    adapterRef.current.stopAll();
    setLocalCamStream(null);
    setLocalScreenStream(null);
    setSimulatedReconnectOffsetMs(null);
    const res = controllerRef.current.leaveParticipation('left');
    setSnap(res.state);
  }

  async function handleToggleMic() {
    const active = snap.sources.microphone;
    if (active && active.state === 'live') {
      adapterRef.current.stopSource('microphone');
      setSnap(controllerRef.current.stopSource('microphone', 'user_stopped').state);
      return;
    }
    const acquired = await adapterRef.current.acquireMicrophone(selectedMicId);
    if (!acquired.ok) {
      const next = controllerRef.current.getState();
      setSnap({
        ...next,
        lastNotice: {
          code: acquired.errorCode,
          title: 'MEDIA-S05 · Không mở được micro',
          message: `${acquired.message} Bạn vẫn ở trong phòng để nghe (DEC-101).`,
          severity: 'error',
        },
      });
      return;
    }
    const res = controllerRef.current.reserveAndStartSource('microphone', {
      deviceId: acquired.deviceId,
      deviceLabel: acquired.deviceLabel,
    });
    if (!res.ok) adapterRef.current.stopSource('microphone');
    setSnap(res.state);
  }

  function handleToggleMicMute() {
    const src = snap.sources.microphone;
    if (!src) return;
    const nextMuted = !src.desiredMuted;
    adapterRef.current.setTrackEnabled('microphone', !nextMuted);
    setSnap(controllerRef.current.toggleSourceMute('microphone', nextMuted).state);
  }

  async function handleSwitchMic(event) {
    const nextId = event.target.value;
    setSelectedMicId(nextId);
    if (!snap.sources.microphone) return;
    const acquired = await adapterRef.current.acquireMicrophone(nextId);
    if (!acquired.ok) {
      setSnap(controllerRef.current.stopSource('microphone', 'device_unplugged').state);
      return;
    }
    setSnap(controllerRef.current.switchSourceDevice('microphone', acquired.deviceId, acquired.deviceLabel).state);
  }

  async function handleToggleCamera() {
    const active = snap.sources.camera;
    if (active && active.state === 'live') {
      adapterRef.current.stopSource('camera');
      setLocalCamStream(null);
      setSnap(controllerRef.current.stopSource('camera', 'user_stopped').state);
      return;
    }
    const acquired = await adapterRef.current.acquireCamera(selectedCamId);
    if (!acquired.ok) {
      const next = controllerRef.current.getState();
      setSnap({
        ...next,
        lastNotice: {
          code: acquired.errorCode,
          title: 'MEDIA-S05 · Không mở được camera',
          message: `${acquired.message} Bạn vẫn ở trong phòng để nghe (DEC-101).`,
          severity: 'error',
        },
      });
      return;
    }
    const res = controllerRef.current.reserveAndStartSource('camera', {
      deviceId: acquired.deviceId,
      deviceLabel: acquired.deviceLabel,
    });
    if (!res.ok) {
      adapterRef.current.stopSource('camera');
      setLocalCamStream(null);
    } else {
      setLocalCamStream(acquired.stream || null);
    }
    setSnap(res.state);
  }

  function handleToggleCameraMute() {
    const src = snap.sources.camera;
    if (!src) return;
    const nextMuted = !src.desiredMuted;
    adapterRef.current.setTrackEnabled('camera', !nextMuted);
    setSnap(controllerRef.current.toggleSourceMute('camera', nextMuted).state);
  }

  async function handleSwitchCam(event) {
    const nextId = event.target.value;
    setSelectedCamId(nextId);
    if (!snap.sources.camera) return;
    const acquired = await adapterRef.current.acquireCamera(nextId);
    if (!acquired.ok) {
      setLocalCamStream(null);
      setSnap(controllerRef.current.stopSource('camera', 'device_unplugged').state);
      return;
    }
    setLocalCamStream(acquired.stream || null);
    setSnap(controllerRef.current.switchSourceDevice('camera', acquired.deviceId, acquired.deviceLabel).state);
  }

  async function handleToggleScreen(forceScreenAudio = false) {
    const active = snap.sources.screen;
    if (active && active.state === 'live' && !forceScreenAudio) {
      adapterRef.current.stopSource('screen');
      setLocalScreenStream(null);
      setSnap(controllerRef.current.stopSource('screen', 'user_stopped').state);
      return;
    }
    // Call getDisplayMedia synchronously inside the user click handler before any network await.
    const acquired = forceScreenAudio
      ? { ok: true, stream: null, strippedAudioTracks: 1, label: 'Màn hình của bạn (mô phỏng kèm audio)' }
      : await adapterRef.current.acquireScreen();
    if (!acquired.ok) {
      const next = controllerRef.current.getState();
      setSnap({
        ...next,
        lastNotice: {
          code: acquired.errorCode,
          title: 'MEDIA-S05 · Chia sẻ màn hình bị hủy/từ chối',
          message: acquired.message,
          severity: 'warning',
        },
      });
      return;
    }
    const res = controllerRef.current.reserveAndStartSource('screen', {
      hasScreenAudio: acquired.strippedAudioTracks > 0,
      label: acquired.label,
    });
    if (!res.ok) {
      adapterRef.current.stopSource('screen');
      setLocalScreenStream(null);
    } else {
      setLocalScreenStream(acquired.stream || null);
      setSelectedScreenId(res.source.id);
    }
    setSnap(res.state);
  }

  function handleSimulatePermissionDenied() {
    const next = controllerRef.current.getState();
    setSnap({
      ...next,
      lastNotice: {
        code: 'NotAllowedError',
        title: 'MEDIA-S05 · Quyền thiết bị bị từ chối',
        message: 'Trình duyệt từ chối quyền truy cập micro/camera (NotAllowedError). Hệ thống giữ nguồn ở trạng thái TẮT; bạn vẫn nghe được và có thể bấm thử lại sau khi cấp quyền.',
        severity: 'error',
      },
    });
  }

  function handleReset() {
    adapterRef.current.stopAll();
    setLocalCamStream(null);
    setLocalScreenStream(null);
    setSimulatedReconnectOffsetMs(null);
    setSelectedScreenId(null);
    setSnap(controllerRef.current.reset());
  }

  return (
    <div className="mp-shell" data-testid="media-prototype-workspace">
      <header className="mp-topbar">
        <div className="mp-brand">
          <span className="mp-badge">E4-03 · MEDIA-GAP-05</span>
          <h1 className="mp-title">Prototype phòng thoại &amp; gọi riêng (dữ liệu giả)</h1>
          <span className="mp-pill" title="Mã tab chỉ giữ trong RAM, không ghi localStorage">
            Tab: {snap.clientInstanceId.slice(0, 8)}
          </span>
        </div>
        <div className="mp-meta-group">
          {snap.isOwningInstance && (
            <span className="mp-pill mp-pill-owner">Tab sở hữu phiên</span>
          )}
          {snap.externalClaim && !snap.isOwningInstance && (
            <span className="mp-pill mp-pill-warn">
              Tab {snap.externalClaim.ownerInstanceId.slice(0, 8)} đang giữ: {snap.externalClaim.label}
            </span>
          )}
          <span className="mp-pill" data-testid="global-capacity">
            Hệ thống: {snap.globalOccupied}/{MAX_GLOBAL_PARTICIPANTS}
          </span>
          <select
            className="mp-select"
            aria-label="Chế độ thiết bị"
            value={deviceMode}
            onChange={handleDeviceModeChange}
          >
            <option value="simulated">Mô phỏng thiết bị</option>
            <option value="browser">Thiết bị trình duyệt thật</option>
          </select>
          <button type="button" className="mp-btn mp-btn-sm" onClick={handleReset}>
            Khôi phục
          </button>
        </div>
      </header>

      <div className="mp-layout">
        <aside className="mp-sidebar">
          <div>
            <h2 className="mp-section-title">Phòng thoại (tối đa {MAX_ROOM_PARTICIPANTS}/phòng)</h2>
            <div className="mp-list">
              {snap.rooms.map((room) => {
                const isActive = activeParticipation?.roomKind === 'channel' && activeParticipation?.roomId === room.id;
                const isDeleted = room.state === 'closed';
                return (
                  <button
                    key={room.id}
                    type="button"
                    data-testid={`room-btn-${room.id}`}
                    className={`mp-room-card ${isActive ? 'is-active' : ''}`}
                    disabled={isDeleted}
                    onClick={() => handleJoinRoom(room.id)}
                  >
                    <div className="mp-row-between">
                      <strong>#{room.name}</strong>
                      <span className="mp-muted">
                        {isDeleted ? 'Đã xóa' : `${room.participants.length}/${MAX_ROOM_PARTICIPANTS}`}
                      </span>
                    </div>
                    <span className="mp-muted">
                      {isDeleted
                        ? 'Phòng đã ngừng truy cập (DEC-077)'
                        : `${room.description}${room.screens.length ? ` · ${room.screens.length}/${MAX_SCREENS_PER_ROOM} màn hình` : ''}`}
                    </span>
                  </button>
                );
              })}
            </div>
          </div>

          <div>
            <h2 className="mp-section-title">Gọi riêng (DM)</h2>
            <div className="mp-list">
              {snap.contacts.map((contact) => (
                <div key={contact.id} className="mp-contact-card">
                  <div className="mp-row-between">
                    <div>
                      <strong>{contact.displayName}</strong>
                      <div className="mp-muted">@{contact.username} · {contact.statusLabel}</div>
                    </div>
                    <button
                      type="button"
                      data-testid={`call-btn-${contact.username}`}
                      className="mp-btn mp-btn-sm mp-btn-primary"
                      onClick={() => setSnap(controllerRef.current.startDirectCall(contact.id).state)}
                    >
                      Gọi
                    </button>
                  </div>
                </div>
              ))}
              <button
                type="button"
                data-testid="simulate-incoming-call"
                className="mp-btn"
                onClick={() => setSnap(controllerRef.current.triggerIncomingCall().state)}
              >
                Mô phỏng cuộc gọi đến (MEDIA-S01)
              </button>
            </div>
          </div>

          <div>
            <h2 className="mp-section-title">Mô phỏng tải toàn hệ thống</h2>
            <div className="mp-qa-actions">
              <button type="button" className="mp-btn mp-btn-sm" onClick={() => setSnap(controllerRef.current.setGlobalOccupiedBaseline(6).state)}>
                6/20
              </button>
              <button type="button" className="mp-btn mp-btn-sm" onClick={() => setSnap(controllerRef.current.setGlobalOccupiedBaseline(19).state)}>
                19/20 (thiếu chỗ gọi riêng)
              </button>
              <button type="button" className="mp-btn mp-btn-sm" onClick={() => setSnap(controllerRef.current.setGlobalOccupiedBaseline(20).state)}>
                20/20 (đầy)
              </button>
              {snap.drainingSlots > 0 && (
                <button type="button" className="mp-btn mp-btn-sm mp-btn-primary" onClick={() => setSnap(controllerRef.current.acknowledgeDrained().state)}>
                  Xác nhận đã dừng ({snap.drainingSlots})
                </button>
              )}
            </div>
          </div>
        </aside>

        <main className="mp-main">
          {snap.lastNotice && (
            <div
              role="alert"
              data-testid="media-notice-banner"
              className={`mp-banner mp-banner-${snap.lastNotice.severity}`}
            >
              <div>
                <div className="mp-banner-title">{snap.lastNotice.title}</div>
                <div className="mp-banner-msg">{snap.lastNotice.message}</div>
              </div>
              <button
                type="button"
                className="mp-btn mp-btn-sm"
                onClick={() => setSnap(controllerRef.current.clearNotice().state)}
              >
                Đóng
              </button>
            </div>
          )}

          {snap.incomingCall?.state === 'ringing' && (
            <section className="mp-incoming-card" data-testid="incoming-call-card" aria-live="assertive">
              <div>
                <div className="mp-banner-title">MEDIA-S01 · Cuộc gọi đến</div>
                <div>
                  <strong>{snap.incomingCall.callerName}</strong> · @{snap.incomingCall.callerUsername}
                  {ringRemainingSec !== null && <span className="mp-muted"> · còn {ringRemainingSec}s</span>}
                </div>
              </div>
              <div className="mp-qa-actions">
                <button
                  type="button"
                  data-testid="reject-call-btn"
                  className="mp-btn mp-btn-danger"
                  onClick={() => setSnap(controllerRef.current.rejectIncomingCall(snap.incomingCall.id).state)}
                >
                  Từ chối
                </button>
                <button
                  type="button"
                  data-testid="accept-call-btn"
                  className="mp-btn mp-btn-primary"
                  onClick={() => setSnap(controllerRef.current.acceptIncomingCall(snap.incomingCall.id, {
                    expectedVersion: snap.incomingCall.version,
                  }).state)}
                >
                  Nhận
                </button>
                <button
                  type="button"
                  className="mp-btn mp-btn-sm"
                  onClick={() => setSnap(controllerRef.current.expireRingingCall().state)}
                >
                  Hết 30s
                </button>
              </div>
            </section>
          )}

          {snap.outgoingCall?.state === 'ringing' && (
            <section className="mp-incoming-card" data-testid="outgoing-call-card">
              <div>
                <div className="mp-banner-title">Đang gọi tới {snap.outgoingCall.calleeName}</div>
                <div className="mp-muted">
                  Chưa ai nghe được cho tới khi người nhận bấm Nhận{ringRemainingSec !== null ? ` · còn ${ringRemainingSec}s` : ''}.
                </div>
              </div>
              <div className="mp-qa-actions">
                <button
                  type="button"
                  className="mp-btn mp-btn-primary"
                  onClick={() => setSnap(controllerRef.current.simulateOutgoingAccepted().state)}
                >
                  Mô phỏng bên kia nhận
                </button>
                <button
                  type="button"
                  className="mp-btn mp-btn-danger"
                  onClick={() => setSnap(controllerRef.current.cancelOutgoingCall().state)}
                >
                  Hủy gọi
                </button>
                <button
                  type="button"
                  className="mp-btn mp-btn-sm"
                  onClick={() => setSnap(controllerRef.current.expireRingingCall().state)}
                >
                  Hết 30s
                </button>
              </div>
            </section>
          )}

          {activeParticipation?.state === 'reconnecting' && (
            <section className="mp-banner mp-banner-warning" data-testid="reconnecting-banner" aria-live="polite">
              <div>
                <div className="mp-banner-title">
                  MEDIA-S03 · Đang kết nối lại ({reconnectRemainingSec}s còn lại)
                </div>
                <div className="mp-banner-msg">
                  Giữ chỗ tối đa 30 giây cố định (DEC-080). Heartbeat không kéo dài thời hạn này.
                </div>
              </div>
              <div className="mp-qa-actions">
                <button
                  type="button"
                  className="mp-btn mp-btn-sm"
                  onClick={() => setSnap(controllerRef.current.sendHeartbeat().state)}
                >
                  Thử Heartbeat
                </button>
                <button
                  type="button"
                  className="mp-btn mp-btn-sm mp-btn-primary"
                  onClick={() => {
                    const targetNow = activeParticipation.reconnectDeadlineMs - 1_000;
                    setSimulatedReconnectOffsetMs(null);
                    setSnap(controllerRef.current.attemptResume({ now: targetNow }).state);
                  }}
                >
                  Có mạng ở giây 29
                </button>
                <button
                  type="button"
                  className="mp-btn mp-btn-sm mp-btn-danger"
                  onClick={() => {
                    const targetNow = activeParticipation.reconnectDeadlineMs + 100;
                    setSimulatedReconnectOffsetMs(null);
                    setSnap(controllerRef.current.attemptResume({ now: targetNow }).state);
                  }}
                >
                  Quá hạn 30 giây
                </button>
              </div>
            </section>
          )}

          <section className="mp-stage" data-testid="media-stage">
            {!activeParticipation ? (
              <div style={{ padding: '24px 8px' }}>
                <h2 style={{ margin: '0 0 8px', fontSize: 18 }}>Chọn một phòng thoại hoặc bắt đầu cuộc gọi riêng</h2>
                <p className="mp-muted" style={{ margin: 0, maxWidth: 640, lineHeight: 1.5 }}>
                  Khi vào phòng, micro, camera và chia sẻ màn hình luôn mặc định TẮT (DEC-101).
                  Mở thêm một tab trình duyệt cùng địa chỉ để thử tranh chấp nhận cuộc gọi đầu tiên thắng (DEC-100) qua <code>BroadcastChannel</code>.
                </p>
              </div>
            ) : (
              <>
                <div className="mp-row-between">
                  <div>
                    <h2 style={{ margin: 0, fontSize: 16 }}>
                      MEDIA-S02 · {activeParticipation.roomName}
                    </h2>
                    <div className="mp-muted" data-testid="participation-meta">
                      Lượt tham gia: {activeParticipation.id.slice(-8)} · epoch {activeParticipation.connectionEpoch} · trạng thái: {activeParticipation.state}
                    </div>
                  </div>
                  <button type="button" className="mp-btn mp-btn-danger" onClick={handleLeave}>
                    Rời phòng / Kết thúc
                  </button>
                </div>

                {activeScreens.length > 0 && primaryScreen && (
                  <div className={`mp-screens ${otherScreens.length === 0 ? 'single' : ''}`}>
                    <div className="mp-screen-primary" data-testid="primary-screen-viewer">
                      <div className="mp-row-between">
                        <strong>{primaryScreen.label}</strong>
                        <span className="mp-tag mp-tag-live">
                          {activeScreens.length}/{MAX_SCREENS_PER_ROOM} màn hình · {primaryScreen.ownerName}
                        </span>
                      </div>
                      {primaryScreen.isLocal && localScreenStream ? (
                        <video ref={screenVideoRef} autoPlay playsInline muted className="mp-video" />
                      ) : (
                        <div className="mp-muted">
                          {primaryScreen.isLocal
                            ? 'Bản xem trước chia sẻ màn hình mô phỏng (chỉ hình, không có âm thanh màn hình — DEC-102).'
                            : `Đang xem luồng chia sẻ của ${primaryScreen.ownerName} (dữ liệu giả).`}
                        </div>
                      )}
                    </div>
                    {otherScreens.length > 0 && (
                      <div className="mp-screen-thumbs">
                        <div className="mp-muted">Nguồn khác (bấm để phóng to):</div>
                        {otherScreens.map((screen) => (
                          <button
                            key={screen.sourceId}
                            type="button"
                            className={`mp-thumb-btn ${screen.sourceId === primaryScreen.sourceId ? 'is-selected' : ''}`}
                            onClick={() => setSelectedScreenId(screen.sourceId)}
                          >
                            <strong>{screen.ownerName}</strong>
                            <div className="mp-muted">{screen.label}</div>
                          </button>
                        ))}
                      </div>
                    )}
                  </div>
                )}

                {activeParticipation.roomKind === 'channel' ? (
                  <>
                    {snap.activeRoom?.participants.filter((p) => !p.isLocal).length === 0 && (
                      <div className="mp-muted" data-testid="empty-room-state">
                        Chưa có thành viên khác trong phòng. Đây là trạng thái bình thường, không phải lỗi không tìm thấy.
                      </div>
                    )}
                    <div className="mp-grid">
                      {snap.activeRoom?.participants.map((p) => (
                        <div key={p.id} className={`mp-tile ${p.isLocal ? 'is-local' : ''}`}>
                          <div className="mp-row-between">
                            <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                              <span className="mp-avatar">{initialsOf(p.displayName)}</span>
                              <div>
                                <div style={{ fontWeight: 600, fontSize: 13 }}>{p.displayName}</div>
                                <div className="mp-muted">@{p.username}</div>
                              </div>
                            </div>
                          </div>
                          {p.isLocal && localCamStream && !snap.sources.camera?.desiredMuted && (
                            <video ref={camVideoRef} autoPlay playsInline muted className="mp-video" />
                          )}
                          <div className="mp-status-tags">
                            <span className={`mp-tag ${p.microphone === 'live' ? 'mp-tag-live' : (p.microphone === 'muted' ? 'mp-tag-muted' : '')}`}>
                              Mic: {p.microphone === 'live' ? 'Đang phát' : (p.microphone === 'muted' ? 'Tắt tiếng' : 'Tắt')}
                            </span>
                            <span className={`mp-tag ${p.camera === 'live' ? 'mp-tag-live' : ''}`}>
                              Cam: {p.camera === 'live' ? 'Đang phát' : 'Tắt'}
                            </span>
                            {p.screen === 'live' && <span className="mp-tag mp-tag-live">Đang chia sẻ</span>}
                          </div>
                        </div>
                      ))}
                    </div>
                  </>
                ) : (
                  <div className="mp-grid">
                    <div className="mp-tile is-local">
                      <strong>Bạn ({snap.sources.microphone?.confirmedMuted ? 'Mic tắt tiếng' : (snap.sources.microphone ? 'Mic đang phát' : 'Mic tắt')})</strong>
                      {localCamStream && !snap.sources.camera?.desiredMuted && (
                        <video ref={camVideoRef} autoPlay playsInline muted className="mp-video" />
                      )}
                      <div className="mp-muted">
                        Cam: {snap.sources.camera ? (snap.sources.camera.confirmedMuted ? 'Tắt' : 'Đang phát') : 'Tắt'} ·
                        Chia sẻ: {snap.sources.screen ? 'Đang chia sẻ' : 'Tắt'}
                      </div>
                    </div>
                    <div className="mp-tile">
                      <strong>{activeParticipation.peerName}</strong>
                      <div className="mp-muted">@{activeParticipation.peerUsername} · đã kết nối</div>
                    </div>
                  </div>
                )}

                <div className="mp-controls">
                  <button
                    type="button"
                    data-testid="toggle-mic-btn"
                    className={`mp-btn ${snap.sources.microphone ? 'mp-btn-primary' : ''}`}
                    onClick={handleToggleMic}
                  >
                    {snap.sources.microphone ? 'Tắt hẳn Micro' : 'Bật Micro'}
                  </button>
                  {snap.sources.microphone && (
                    <button type="button" className="mp-btn mp-btn-sm" onClick={handleToggleMicMute}>
                      {snap.sources.microphone.desiredMuted ? 'Bỏ tắt tiếng Mic' : 'Tắt tiếng Mic'}
                    </button>
                  )}
                  <select className="mp-select" aria-label="Chọn micro" value={selectedMicId} onChange={handleSwitchMic}>
                    {devices.microphones.map((d) => (
                      <option key={d.deviceId} value={d.deviceId}>{d.label}</option>
                    ))}
                  </select>

                  <button
                    type="button"
                    data-testid="toggle-cam-btn"
                    className={`mp-btn ${snap.sources.camera ? 'mp-btn-primary' : ''}`}
                    onClick={handleToggleCamera}
                  >
                    {snap.sources.camera ? 'Tắt Camera' : 'Bật Camera'}
                  </button>
                  {snap.sources.camera && (
                    <button type="button" className="mp-btn mp-btn-sm" onClick={handleToggleCameraMute}>
                      {snap.sources.camera.desiredMuted ? 'Hiện lại Camera' : 'Tạm dừng Camera'}
                    </button>
                  )}
                  <select className="mp-select" aria-label="Chọn camera" value={selectedCamId} onChange={handleSwitchCam}>
                    {devices.cameras.map((d) => (
                      <option key={d.deviceId} value={d.deviceId}>{d.label}</option>
                    ))}
                  </select>

                  <button
                    type="button"
                    data-testid="toggle-screen-btn"
                    className={`mp-btn ${snap.sources.screen ? 'mp-btn-primary' : ''}`}
                    onClick={() => handleToggleScreen(false)}
                  >
                    {snap.sources.screen ? 'Dừng chia sẻ' : 'Chia sẻ màn hình'}
                  </button>
                </div>
              </>
            )}
          </section>

          <section className="mp-panel-qa">
            <h2 className="mp-section-title" style={{ margin: 0 }}>Thanh kịch bản kiểm thử MEDIA-GAP-05</h2>
            <div className="mp-qa-actions">
              <button type="button" className="mp-btn mp-btn-sm" onClick={handleSimulatePermissionDenied}>
                Từ chối quyền thiết bị
              </button>
              <button
                type="button"
                className="mp-btn mp-btn-sm"
                disabled={!snap.sources.microphone}
                onClick={() => setSnap(controllerRef.current.stopSource('microphone', 'device_unplugged').state)}
              >
                Rút micro đang phát
              </button>
              <button
                type="button"
                className="mp-btn mp-btn-sm"
                disabled={!snap.sources.screen}
                onClick={() => setSnap(controllerRef.current.stopSource('screen', 'browser_stopped').state)}
              >
                Trình duyệt dừng chia sẻ
              </button>
              <button
                type="button"
                className="mp-btn mp-btn-sm"
                disabled={!activeParticipation}
                onClick={() => handleToggleScreen(true)}
              >
                Chia sẻ kèm audio (DEC-102)
              </button>
              <button
                type="button"
                className="mp-btn mp-btn-sm"
                disabled={activeParticipation?.roomKind !== 'channel'}
                onClick={() => setSnap(controllerRef.current.releaseOneRemoteScreen().state)}
              >
                Dừng 1 màn hình người khác
              </button>
              <button
                type="button"
                className="mp-btn mp-btn-sm"
                disabled={!activeParticipation || activeParticipation.state === 'reconnecting'}
                onClick={() => setSnap(controllerRef.current.startReconnect().state)}
              >
                Mô phỏng mất mạng (30s)
              </button>
              <button
                type="button"
                className="mp-btn mp-btn-sm mp-btn-danger"
                onClick={() => {
                  adapterRef.current.stopAll();
                  setLocalCamStream(null);
                  setLocalScreenStream(null);
                  setSnap(controllerRef.current.triggerRevocation('session_revoked').state);
                }}
              >
                Thu hồi phiên
              </button>
              <button
                type="button"
                className="mp-btn mp-btn-sm mp-btn-danger"
                onClick={() => {
                  adapterRef.current.stopAll();
                  setLocalCamStream(null);
                  setLocalScreenStream(null);
                  setSnap(controllerRef.current.triggerRevocation('access_revoked').state);
                }}
              >
                Mất quyền xem phòng
              </button>
              <button
                type="button"
                className="mp-btn mp-btn-sm mp-btn-danger"
                onClick={() => {
                  adapterRef.current.stopAll();
                  setLocalCamStream(null);
                  setLocalScreenStream(null);
                  setSnap(controllerRef.current.triggerRevocation('channel_deleted').state);
                }}
              >
                Xóa phòng
              </button>
            </div>
            <div className="mp-log" aria-label="Nhật ký trạng thái prototype">
              {snap.logs.map((entry) => (
                <div key={entry.id} className={`mp-log-line is-${entry.level}`}>
                  [{entry.time.slice(11, 19)}] {entry.message}
                </div>
              ))}
            </div>
          </section>
        </main>
      </div>
    </div>
  );
}

