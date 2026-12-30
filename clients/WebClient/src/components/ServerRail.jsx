import React from 'react';

export function initials(name) {
  return (name || '?')
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((part) => [...part][0]?.toUpperCase())
    .join('');
}

export function ServerRail({
  servers,
  activeServerId,
  isHomeActive,
  onSelectHome,
  onSelectOverview,
  onSelectServer,
  onOpenCreateServer,
  totalUnreadDMs = 0,
}) {
  return (
    <nav className="server-rail" aria-label="Danh sách Server">
      <div className="workspace-brand"><span aria-hidden="true">S</span><strong>SCDC</strong></div>
      {/* Home / Direct Messages Icon */}
      <div className="server-rail__item">
        <div
          className={`server-rail__pill ${isHomeActive ? 'server-rail__pill--active' : totalUnreadDMs > 0 ? 'server-rail__pill--unread' : ''}`}
        />
        <button
          type="button"
          className={`server-icon server-icon--home ${isHomeActive ? 'is-active' : ''}`}
          onClick={onSelectHome}
          title="Tin nhắn trực tiếp"
          aria-label="Tin nhắn trực tiếp"
        >
          <svg className="navigation-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" aria-hidden="true"><path d="M20 11.5a8.5 8.5 0 0 1-8.5 8.5c-1.4 0-2.7-.3-3.9-.9L3 21l1.5-5A8.5 8.5 0 1 1 20 11.5Z" /><path d="M7.5 11.5h.1m3.9 0h.1m3.9 0h.1" strokeLinecap="round" /></svg>
          <span className="server-icon__label">Tin nhắn</span>
          {totalUnreadDMs > 0 && (
            <span className="server-icon__badge">{totalUnreadDMs > 99 ? '99+' : totalUnreadDMs}</span>
          )}
        </button>
      </div>

      <div className="server-rail__divider" role="separator" />

      <div className="server-rail__item">
        <button type="button" className={`server-icon ${!isHomeActive && !activeServerId ? 'is-active' : ''}`} title="Cộng đồng của tôi" aria-label="Cộng đồng của tôi" onClick={onSelectOverview}>
          <svg className="navigation-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" aria-hidden="true"><circle cx="9" cy="8" r="3" /><path d="M3 21v-3a6 6 0 0 1 12 0v3m0-16a3 3 0 0 1 0 6m3 4a5 5 0 0 1 3 4v2" /></svg>
          <span className="server-icon__label">Cộng đồng</span>
        </button>
      </div>
      <div className="workspace-section-label">KHÔNG GIAN CỦA TÔI</div>
      {/* Server List */}
      <div className="server-rail__list">
        {servers.map((server) => {
          const isActive = !isHomeActive && server.id === activeServerId;
          const hasUnread = server.unreadCount > 0 || server.channels?.some(c => c.unread);

          return (
            <div className="server-rail__item" key={server.id}>
              <div
                className={`server-rail__pill ${isActive ? 'server-rail__pill--active' : hasUnread ? 'server-rail__pill--unread' : ''}`}
              />
              <button
                type="button"
                className={`server-icon ${isActive ? 'is-active' : ''}`}
                onClick={() => onSelectServer(server.id)}
                title={server.name}
                aria-label={server.name}
              >
                {server.avatar ? (
                  <img src={server.avatar} alt={server.name} className="server-icon__img" />
                ) : (
                  <span className="server-icon__text">{initials(server.name)}</span>
                )}
                <span className="server-icon__label">{server.name}</span>
                {server.unreadCount > 0 && (
                  <span className="server-icon__badge">{server.unreadCount}</span>
                )}
              </button>
            </div>
          );
        })}
      </div>

      {/* Add Server Button */}
      <div className="server-rail__item">
        <button
          type="button"
          className="server-icon server-icon--action"
          onClick={onOpenCreateServer}
          title="Tạo cộng đồng mới"
          aria-label="Tạo cộng đồng mới"
        >
          <span className="icon-plus">+</span>
          <span className="server-icon__label">Tạo cộng đồng</span>
        </button>
      </div>
    </nav>
  );
}
