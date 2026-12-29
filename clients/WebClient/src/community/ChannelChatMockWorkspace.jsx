import React, { useCallback, useEffect, useRef, useState } from 'react';
import { ChannelChat } from './ChannelChat.jsx';
import {
  MOCK_ACTOR,
  MOCK_CHANNELS,
  MOCK_SEND_SCENARIOS,
  MOCK_SERVER,
  createMockChannelChatController,
} from './channelChatMock.js';

export function ChannelChatMockWorkspace() {
  const controllerRef = useRef(null);
  if (!controllerRef.current) {
    controllerRef.current = createMockChannelChatController();
  }
  const spacesRef = useRef({});
  const incomingCounterRef = useRef(1);
  const toastTimerRef = useRef(null);

  const [activeChannelId, setActiveChannelId] = useState(MOCK_CHANNELS[0].id);
  const [sendScenario, setSendScenario] = useState('normal');
  const [resetNonce, setResetNonce] = useState(0);
  const [reloadNonce, setReloadNonce] = useState(0);
  const [toast, setToast] = useState(null);
  const [, setStatusTick] = useState(0);

  const activeChannel = MOCK_CHANNELS.find((item) => item.id === activeChannelId) || MOCK_CHANNELS[0];

  const notify = useCallback((type, message) => {
    clearTimeout(toastTimerRef.current);
    setToast({ type, message });
    toastTimerRef.current = setTimeout(() => setToast(null), 4000);
  }, []);

  useEffect(() => () => clearTimeout(toastTimerRef.current), []);

  function handleScenarioChange(event) {
    const next = event.target.value;
    setSendScenario(next);
    controllerRef.current.setSendScenario(next);
    const label = MOCK_SEND_SCENARIOS.find((item) => item.value === next)?.label || next;
    notify('info', `Đã chuyển kịch bản gửi: ${label}`);
  }

  function handleFailHistory() {
    const targetId = activeChannel.id;
    controllerRef.current.failNextHistoryLoad();
    delete spacesRef.current[targetId];
    setReloadNonce((n) => n + 1);
    notify('info', 'Đã mô phỏng lỗi tải lịch sử (503). Bấm "Thử tải lại" để phục hồi.');
  }

  async function handleIncomingMessage() {
    const targetId = activeChannel.id;
    if (activeChannel.kind !== 'text') {
      notify('error', 'Phòng thoại không nhận tin nhắn văn bản.');
      return;
    }
    try {
      const idx = incomingCounterRef.current++;
      await controllerRef.current.simulateIncomingMessage(
        targetId,
        `Tin nhắn mô phỏng đến trực tiếp #${idx} từ Vg.`,
      );
      notify('success', 'Đã nhận tin nhắn mẫu mới.');
    } catch (error) {
      notify('error', error.message || 'Không gửi được tin nhắn mô phỏng.');
    }
  }

  function handleRevokeRoom() {
    controllerRef.current.revokeChannel(activeChannel.id);
    setStatusTick((n) => n + 1);
    notify('error', `Đã mô phỏng mất quyền xem #${activeChannel.name}.`);
  }

  function handleDeleteRoom() {
    controllerRef.current.deleteChannel(activeChannel.id);
    setStatusTick((n) => n + 1);
    notify('error', `Đã mô phỏng xóa phòng #${activeChannel.name}.`);
  }

  function handleReset() {
    controllerRef.current.reset();
    spacesRef.current = {};
    incomingCounterRef.current = 1;
    setSendScenario('normal');
    setActiveChannelId(MOCK_CHANNELS[0].id);
    setResetNonce((n) => n + 1);
    setReloadNonce(0);
    setStatusTick((n) => n + 1);
    notify('success', 'Đã khôi phục dữ liệu giả E4-02 ban đầu.');
  }

  function handleChannelUnavailable() {
    setActiveChannelId(MOCK_CHANNELS[0].id);
    notify('info', 'Đã quay về danh sách phòng khả dụng.');
  }

  return (
    <div className="app-shell community-shell e402-mock-shell">
      <div className="community-workspace is-channels-fullscreen">
        <div className="community-stage channel-workspace-stage">
          <div className="channel-app-grid community-channel-layout">
            <aside className="channel-sidebar community-section" aria-label="Danh sách phòng dữ liệu giả">
              <div className="e402-sidebar-header">
                <div className="e402-sidebar-title">
                  <strong>{MOCK_SERVER.name}</strong>
                  <span className="e402-mock-badge">Dữ liệu giả · E4-02</span>
                </div>
                <p className="e402-sidebar-hint">
                  Chuyển API/Mock tại <code>channelChatConfig.js</code> (<code>VITE_CHANNEL_CHAT_MODE</code>)
                </p>
              </div>
              <div className="channel-sidebar__scroll">
                <div className="channel-category-group">
                  <div className="channel-category-label">PHÒNG MẪU KIỂM THỬ</div>
                  <ul className="e402-room-list">
                    {MOCK_CHANNELS.map((room) => {
                      const roomStatus = controllerRef.current.getChannelStatus(room.id);
                      const isActive = room.id === activeChannel.id;
                      const badge = roomStatus === 'deleted'
                        ? 'Đã xóa'
                        : roomStatus === 'revoked'
                          ? 'Mất quyền'
                          : room.badge;
                      return (
                        <li key={room.id}>
                          <button
                            type="button"
                            className={`e402-room-btn${isActive ? ' is-active' : ''}`}
                            aria-label={`Mở phòng ${room.name}`}
                            aria-current={isActive ? 'true' : undefined}
                            onClick={() => setActiveChannelId(room.id)}
                          >
                            <span className="e402-room-prefix" aria-hidden="true">
                              {room.kind === 'voice' ? '🔊' : '#'}
                            </span>
                            <span className="e402-room-name">{room.name}</span>
                            <span className={`e402-room-badge${roomStatus !== 'active' ? ' is-warning' : ''}`}>
                              {badge}
                            </span>
                          </button>
                        </li>
                      );
                    })}
                  </ul>
                </div>
              </div>
            </aside>

            <main className="channel-main-panel community-section">
              <div className="channel-detail-shell">
                <header className="channel-room-header">
                  <div className="channel-room-header__identity">
                    <span className="channel-room-hash" aria-hidden="true">
                      {activeChannel.kind === 'voice' ? '🔊' : '#'}
                    </span>
                    <h2>{activeChannel.name}</h2>
                    <span className="channel-room-topic">{activeChannel.topic}</span>
                  </div>
                </header>

                <div
                  className="e402-scenario-bar"
                  role="region"
                  aria-label="Điều khiển kịch bản dữ liệu giả E4-02"
                >
                  <label className="e402-scenario-label">
                    <span>Kịch bản gửi:</span>
                    <select
                      className="e402-scenario-select"
                      aria-label="Kịch bản gửi tin"
                      value={sendScenario}
                      onChange={handleScenarioChange}
                    >
                      {MOCK_SEND_SCENARIOS.map((option) => (
                        <option key={option.value} value={option.value}>{option.label}</option>
                      ))}
                    </select>
                  </label>
                  <div className="e402-scenario-actions">
                    <button type="button" className="btn btn--secondary" onClick={handleFailHistory}>
                      Lỗi tải lịch sử
                    </button>
                    <button type="button" className="btn btn--secondary" onClick={() => void handleIncomingMessage()}>
                      Nhận tin mẫu
                    </button>
                    <button type="button" className="btn btn--secondary" onClick={handleRevokeRoom}>
                      Mô phỏng mất quyền
                    </button>
                    <button type="button" className="btn btn--secondary" onClick={handleDeleteRoom}>
                      Mô phỏng xóa phòng
                    </button>
                    <button type="button" className="btn btn--primary" onClick={handleReset}>
                      Khôi phục dữ liệu giả
                    </button>
                  </div>
                </div>

                <div className="channel-tab-stage channel-tab-stage--chat">
                  <ChannelChat
                    key={`${resetNonce}:${reloadNonce}:${activeChannel.id}`}
                    actorId={MOCK_ACTOR.id}
                    author={MOCK_ACTOR}
                    serverId={MOCK_SERVER.id}
                    channel={activeChannel}
                    spacesRef={spacesRef}
                    mode="mock"
                    source={controllerRef.current.source}
                    notify={notify}
                    onChannelUnavailable={handleChannelUnavailable}
                  />
                </div>
              </div>
            </main>
          </div>
        </div>
      </div>

      {toast && (
        <div className="toast-container">
          <div className={`toast toast--${toast.type}`} role={toast.type === 'error' ? 'alert' : 'status'}>
            <span>{toast.message}</span>
            <button type="button" className="toast-close-btn" onClick={() => setToast(null)}>✕</button>
          </div>
        </div>
      )}
    </div>
  );
}

