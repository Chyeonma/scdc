import React, { useState } from 'react';
import {
  DISCORD_CHANNEL_PACKS,
  PAGE_TEMPLATE_CATALOG,
  QUICK_CHANNEL_TEMPLATES,
  filterMissingPackChannels,
} from './channelPages.js';

const foldText = (value = '') =>
  String(value)
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .replace(/đ/gi, 'd')
    .toLowerCase();

const matchesSearch = (query, ...fields) => {
  const q = foldText(query).trim();
  if (!q) return true;
  return fields.some((field) => foldText(field).includes(q));
};

export function ChannelPageView({
  page,
  onUpdatePage,
  onToggleChecklist,
  onAddChecklist,
  onAddResource,
  onRemovePage,
}) {
  const [editingDoc, setEditingDoc] = useState(false);
  const [docTitle, setDocTitle] = useState(page.title);
  const [docSubtitle, setDocSubtitle] = useState(page.subtitle || '');
  const [docContent, setDocContent] = useState(page.content || '');

  const [newTask, setNewTask] = useState('');
  const [showAddResource, setShowAddResource] = useState(false);
  const [resTitle, setResTitle] = useState('');
  const [resUrl, setResUrl] = useState('');
  const [resTag, setResTag] = useState('');

  function saveDoc(event) {
    event.preventDefault();
    if (!docTitle.trim()) return;
    onUpdatePage(page.id, {
      title: docTitle.trim(),
      subtitle: docSubtitle.trim(),
      content: docContent,
    });
    setEditingDoc(false);
  }

  function submitTask(event) {
    event.preventDefault();
    if (!newTask.trim()) return;
    onAddChecklist(page.id, newTask);
    setNewTask('');
  }

  function submitResource(event) {
    event.preventDefault();
    if (!resTitle.trim()) return;
    onAddResource(page.id, { title: resTitle, url: resUrl, tag: resTag });
    setResTitle('');
    setResUrl('');
    setResTag('');
    setShowAddResource(false);
  }

  const totalTasks = page.kind === 'checklist' ? (page.items?.length || 0) : 0;
  const doneTasks = page.kind === 'checklist' ? (page.items?.filter((i) => i.done).length || 0) : 0;
  const percent = totalTasks ? Math.round((doneTasks / totalTasks) * 100) : 0;

  return (
    <section className="channel-page-panel" key={page.id} aria-label={`Trang ${page.title}`}>
      <header className="channel-page-header">
        <div className="channel-page-header__title">
          <span className="channel-page-icon" aria-hidden="true">{page.icon}</span>
          <div>
            <h3>{page.title}</h3>
            {page.subtitle && <p>{page.subtitle}</p>}
          </div>
        </div>
        <div className="channel-page-header__actions">
          {page.kind === 'doc' && (
            <button
              type="button"
              className="btn btn--secondary btn-sm"
              onClick={() => {
                setDocTitle(page.title);
                setDocSubtitle(page.subtitle || '');
                setDocContent(page.content || '');
                setEditingDoc((v) => !v);
              }}
            >
              {editingDoc ? 'Đóng chỉnh sửa' : '✎ Chỉnh sửa trang'}
            </button>
          )}
          {page.kind === 'resources' && (
            <button
              type="button"
              className="btn btn--primary btn-sm"
              onClick={() => setShowAddResource((v) => !v)}
            >
              {showAddResource ? 'Đóng biểu mẫu' : `+ ${page.addLabel || 'Thêm mục mới'}`}
            </button>
          )}
          {page.removable && (
            <button
              type="button"
              className="btn btn--secondary btn-sm channel-page-remove"
              onClick={() => onRemovePage(page.id)}
              title="Gỡ chức năng này khỏi phòng"
            >
              Gỡ trang
            </button>
          )}
        </div>
      </header>

      {page.kind === 'doc' && (
        editingDoc ? (
          <form className="channel-page-editor" onSubmit={saveDoc}>
            <label htmlFor={`doc-title-${page.id}`}>Tiêu đề trang</label>
            <input
              id={`doc-title-${page.id}`}
              value={docTitle}
              onChange={(e) => setDocTitle(e.target.value)}
            />
            <label htmlFor={`doc-sub-${page.id}`}>Mô tả ngắn</label>
            <input
              id={`doc-sub-${page.id}`}
              value={docSubtitle}
              onChange={(e) => setDocSubtitle(e.target.value)}
            />
            <label htmlFor={`doc-body-${page.id}`}>Nội dung</label>
            <textarea
              id={`doc-body-${page.id}`}
              rows={6}
              value={docContent}
              onChange={(e) => setDocContent(e.target.value)}
            />
            <div className="channel-page-editor__actions">
              <button type="submit" className="btn btn--primary">Lưu trang</button>
              <button type="button" className="btn btn--secondary" onClick={() => setEditingDoc(false)}>Hủy</button>
            </div>
          </form>
        ) : (
          <div className="channel-doc-card">
            {Array.isArray(page.highlights) && page.highlights.length > 0 && (
              <div className="channel-doc-pills">
                {page.highlights.map((pill) => <span key={pill}>{pill}</span>)}
              </div>
            )}
            <div className="channel-doc-content">{page.content}</div>
          </div>
        )
      )}

      {page.kind === 'checklist' && (
        <div className="channel-checklist">
          <div className="channel-checklist__progress">
            <div className="channel-checklist__meta">
              <span>Tiến độ hoàn thành</span>
              <strong>{doneTasks}/{totalTasks} ({percent}%)</strong>
            </div>
            <div className="channel-checklist__bar" aria-hidden="true">
              <div className="channel-checklist__fill" style={{ width: `${percent}%` }} />
            </div>
          </div>

          <ul className="channel-checklist__list">
            {(page.items || []).map((item) => (
              <li key={item.id} className={item.done ? 'is-done' : ''}>
                <label>
                  <input
                    type="checkbox"
                    checked={Boolean(item.done)}
                    onChange={() => onToggleChecklist(page.id, item.id)}
                  />
                  <span>{item.text}</span>
                </label>
              </li>
            ))}
          </ul>

          <form className="channel-checklist__add" onSubmit={submitTask}>
            <input
              aria-label="Đầu việc mới"
              placeholder="Thêm đầu việc cần làm rồi nhấn Enter…"
              value={newTask}
              onChange={(e) => setNewTask(e.target.value)}
            />
            <button type="submit" className="btn btn--primary btn-sm">+ Thêm</button>
          </form>
        </div>
      )}

      {page.kind === 'resources' && (
        <div className="channel-resources">
          {showAddResource && (
            <form className="channel-page-editor channel-resource-form" onSubmit={submitResource}>
              <label htmlFor={`res-title-${page.id}`}>Tiêu đề mục</label>
              <input
                id={`res-title-${page.id}`}
                placeholder="Ví dụ: Tài liệu thiết kế hệ thống"
                value={resTitle}
                onChange={(e) => setResTitle(e.target.value)}
              />
              <label htmlFor={`res-url-${page.id}`}>Liên kết hoặc ghi chú chi tiết</label>
              <input
                id={`res-url-${page.id}`}
                placeholder="https://... hoặc ghi chú thời gian / hướng dẫn"
                value={resUrl}
                onChange={(e) => setResUrl(e.target.value)}
              />
              <label htmlFor={`res-tag-${page.id}`}>Nhãn phân loại</label>
              <input
                id={`res-tag-${page.id}`}
                placeholder="Tài liệu / Lịch họp / FAQ"
                value={resTag}
                onChange={(e) => setResTag(e.target.value)}
              />
              <div className="channel-page-editor__actions">
                <button type="submit" className="btn btn--primary">Lưu mục mới</button>
              </div>
            </form>
          )}

          <div className="channel-resource-grid">
            {(page.items || []).map((item) => {
              const isLink = /^https?:\/\//i.test(item.url || '');
              return (
                <article className="channel-resource-card" key={item.id}>
                  <div className="channel-resource-card__top">
                    <span className="channel-resource-tag">{item.tag || 'Chung'}</span>
                  </div>
                  <h4>{item.title}</h4>
                  {item.url && (
                    isLink ? (
                      <a href={item.url} target="_blank" rel="noreferrer" className="channel-resource-link">
                        {item.url} ↗
                      </a>
                    ) : (
                      <p>{item.url}</p>
                    )
                  )}
                </article>
              );
            })}
          </div>
        </div>
      )}
    </section>
  );
}

export function ChannelBurgerDrawer({
  channelName,
  activeView,
  pages = [],
  hasSettings = false,
  canCreateChannel = false,
  onSelectView,
  onAddTemplatePage,
  onQuickCreateChannel,
  onOpenDiscordPacks,
  onClose,
}) {
  const [query, setQuery] = useState('');
  const [customTitle, setCustomTitle] = useState('');
  const [selectedCustom, setSelectedCustom] = useState(false);

  const builtInItems = [
    { id: 'chat', icon: '💬', title: 'Trò chuyện', desc: 'Luồng tin nhắn thời gian thực của phòng' },
    ...pages.map((p) => ({
      id: p.id,
      icon: p.icon,
      title: p.title,
      desc: p.subtitle || 'Trang tiện ích trong phòng',
    })),
    ...(hasSettings
      ? [{ id: 'settings', icon: '⚙️', title: 'Cài đặt & Quyền', desc: 'Đổi tên, chủ đề và quyền xem phòng (ACL)' }]
      : []),
  ];

  const filteredBuiltIn = builtInItems.filter((item) => matchesSearch(query, item.title, item.desc));
  const filteredCatalog = PAGE_TEMPLATE_CATALOG.filter((tpl) => matchesSearch(query, tpl.title, tpl.description));
  const filteredQuickRooms = canCreateChannel
    ? QUICK_CHANNEL_TEMPLATES.filter((tpl) => matchesSearch(query, tpl.label, tpl.name, tpl.topic))
    : [];
  const showPackShortcut = canCreateChannel && matchesSearch(query, 'Mẫu bộ phòng Discord', 'danh sách phòng', 'discord');
  const hasAnyMatch = filteredBuiltIn.length > 0 || filteredCatalog.length > 0 || filteredQuickRooms.length > 0 || showPackShortcut;

  return (
    <div className="burger-drawer-backdrop" role="presentation" onClick={onClose}>
      <aside
        className="burger-drawer"
        role="dialog"
        aria-modal="true"
        aria-label="Menu chức năng phòng"
        onClick={(e) => e.stopPropagation()}
      >
        <header className="burger-drawer__header">
          <div>
            <p className="eyebrow">CHỨC NĂNG & TIỆN ÍCH</p>
            <h2>#{channelName}</h2>
          </div>
          <button
            type="button"
            className="btn btn--secondary btn-sm"
            onClick={onClose}
            aria-label="Đóng menu chức năng"
          >
            ✕
          </button>
        </header>

        <div className="burger-drawer__search">
          <input
            type="search"
            aria-label="Tìm chức năng phòng"
            placeholder="Tìm chức năng hoặc thêm tiện ích cho phòng…"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            autoFocus
          />
        </div>

        <div className="burger-drawer__body">
          {!hasAnyMatch && (
            <p className="burger-drawer__empty">Không tìm thấy chức năng phù hợp với "{query}".</p>
          )}

          {filteredBuiltIn.length > 0 && (
            <section className="burger-section">
              <h3 className="burger-section__title">CHỨC NĂNG TRONG PHÒNG</h3>
              <div className="burger-nav-list">
                {filteredBuiltIn.map((item) => {
                  const isCurrent = activeView === item.id;
                  return (
                    <button
                      key={item.id}
                      type="button"
                      className={`burger-nav-item${isCurrent ? ' is-active' : ''}`}
                      onClick={() => {
                        onSelectView(item.id);
                        onClose();
                      }}
                    >
                      <span className="burger-nav-item__icon" aria-hidden="true">{item.icon}</span>
                      <div className="burger-nav-item__copy">
                        <strong>{item.title}</strong>
                        <small>{item.desc}</small>
                      </div>
                      {isCurrent && <span className="burger-nav-badge">Đang mở</span>}
                    </button>
                  );
                })}
              </div>
            </section>
          )}

          {filteredCatalog.length > 0 && (
            <section className="burger-section">
              <h3 className="burger-section__title">THÊM CHỨC NĂNG CHO PHÒNG CHAT</h3>
              <div className="template-gallery-grid">
                {filteredCatalog.map((tpl) => {
                  const isCustom = tpl.key === 'custom';
                  return (
                    <article className="template-gallery-card burger-template-card" key={tpl.key}>
                      <span className="template-gallery-icon" aria-hidden="true">{tpl.icon}</span>
                      <div className="template-gallery-body">
                        <h4>{tpl.title}</h4>
                        <p>{tpl.description}</p>
                        {isCustom && selectedCustom && (
                          <div className="template-custom-inline">
                            <input
                              aria-label="Tên trang tùy chỉnh"
                              placeholder="Nhập tên chức năng (ví dụ: Nội quy team)…"
                              value={customTitle}
                              onChange={(e) => setCustomTitle(e.target.value)}
                            />
                          </div>
                        )}
                      </div>
                      <button
                        type="button"
                        className="btn btn--secondary btn-sm"
                        onClick={() => {
                          if (isCustom && !selectedCustom) {
                            setSelectedCustom(true);
                            return;
                          }
                          onAddTemplatePage(tpl.key, isCustom ? { title: customTitle || 'Trang mới' } : {});
                          onClose();
                        }}
                      >
                        {isCustom && selectedCustom ? 'Tạo' : '+ Thêm'}
                      </button>
                    </article>
                  );
                })}
              </div>
            </section>
          )}

          {(filteredQuickRooms.length > 0 || showPackShortcut) && (
            <section className="burger-section">
              <h3 className="burger-section__title">TẠO PHÒNG MỚI TỪ MẪU NHANH</h3>
              {filteredQuickRooms.length > 0 && (
                <div className="channel-template-chips">
                  {filteredQuickRooms.map((tpl) => (
                    <button
                      key={tpl.id}
                      type="button"
                      className="channel-template-chip"
                      onClick={() => {
                        onClose();
                        onQuickCreateChannel?.(tpl);
                      }}
                    >
                      <span aria-hidden="true">{tpl.icon}</span>
                      <span>{tpl.label}</span>
                    </button>
                  ))}
                </div>
              )}
              {showPackShortcut && onOpenDiscordPacks && (
                <button
                  type="button"
                  className="btn btn--secondary btn-sm burger-pack-btn"
                  onClick={() => {
                    onClose();
                    onOpenDiscordPacks();
                  }}
                >
                  ✨ Mẫu danh sách phòng kiểu Discord
                </button>
              )}
            </section>
          )}
        </div>
      </aside>
    </div>
  );
}

export function DiscordChannelPackModal({
  existingChannels = [],
  busy = false,
  initialPackId = DISCORD_CHANNEL_PACKS[0].id,
  onApplyPack,
  onClose,
}) {
  const [packId, setPackId] = useState(initialPackId);
  const activePack = DISCORD_CHANNEL_PACKS.find((p) => p.id === packId) || DISCORD_CHANNEL_PACKS[0];
  const missingSet = new Set(filterMissingPackChannels(activePack, existingChannels).map((c) => c.name));
  const [unchecked, setUnchecked] = useState(() => new Set());

  function selectPack(id) {
    setPackId(id);
    setUnchecked(new Set());
  }

  function toggleRoom(roomName) {
    setUnchecked((prev) => {
      const next = new Set(prev);
      if (next.has(roomName)) next.delete(roomName);
      else next.add(roomName);
      return next;
    });
  }

  const toCreate = activePack.channels.filter((ch) => missingSet.has(ch.name) && !unchecked.has(ch.name));
  const groupedPreview = activePack.channels.reduce((acc, ch) => {
    const key = ch.category || 'KÊNH TRÒ CHUYỆN';
    if (!acc[key]) acc[key] = [];
    acc[key].push(ch);
    return acc;
  }, {});

  return (
    <div className="community-modal-backdrop" role="presentation" onClick={() => { if (!busy) onClose(); }}>
      <div
        className="community-modal-dialog discord-pack-dialog"
        role="dialog"
        aria-modal="true"
        aria-label="Mẫu danh sách phòng kiểu Discord"
        onClick={(e) => e.stopPropagation()}
      >
        <header className="community-modal-header">
          <div>
            <p className="eyebrow">KHỞI TẠO CẤU TRÚC KÊNH</p>
            <h2>Mẫu danh sách phòng kiểu Discord</h2>
          </div>
          <button
            type="button"
            className="btn btn--secondary btn-sm"
            disabled={busy}
            onClick={onClose}
            aria-label="Đóng hộp thoại mẫu phòng"
          >
            ✕
          </button>
        </header>
        <p className="community-modal-lead">
          Chọn một mẫu cấu trúc chuẩn và đánh dấu những kênh bạn muốn tạo tự động vào danh sách phòng bên trái.
        </p>

        <div className="discord-pack-tabs" role="tablist" aria-label="Các gói mẫu cộng đồng">
          {DISCORD_CHANNEL_PACKS.map((pack) => (
            <button
              key={pack.id}
              type="button"
              role="tab"
              aria-selected={pack.id === activePack.id}
              className={`discord-pack-tab${pack.id === activePack.id ? ' is-active' : ''}`}
              disabled={busy}
              onClick={() => selectPack(pack.id)}
            >
              <span aria-hidden="true">{pack.icon}</span>
              <span>{pack.title}</span>
            </button>
          ))}
        </div>

        <div className="discord-pack-preview">
          <p className="discord-pack-subtitle">{activePack.subtitle}</p>
          {Object.entries(groupedPreview).map(([category, rooms]) => (
            <div className="discord-pack-group" key={category}>
              <div className="discord-pack-group__title">▾ {category}</div>
              <ul className="discord-pack-list">
                {rooms.map((room) => {
                  const alreadyExists = !missingSet.has(room.name);
                  const checked = !alreadyExists && !unchecked.has(room.name);
                  return (
                    <li key={room.name} className={alreadyExists ? 'is-existing' : ''}>
                      <label>
                        <input
                          type="checkbox"
                          checked={checked}
                          disabled={alreadyExists || busy}
                          onChange={() => toggleRoom(room.name)}
                        />
                        <span className="discord-pack-hash" aria-hidden="true">#</span>
                        <div className="discord-pack-room-copy">
                          <strong>{room.name}</strong>
                          <small>{room.topic}</small>
                        </div>
                        {alreadyExists && <span className="discord-pack-badge">Đã có</span>}
                      </label>
                    </li>
                  );
                })}
              </ul>
            </div>
          ))}
        </div>

        <div className="community-modal-actions">
          <button
            type="button"
            className="btn btn--primary"
            disabled={busy || toCreate.length === 0}
            onClick={() => onApplyPack(toCreate)}
          >
            {busy ? 'Đang khởi tạo bộ phòng…' : `Tạo ${toCreate.length} phòng đã chọn`}
          </button>
          <button type="button" className="btn btn--secondary" disabled={busy} onClick={onClose}>
            Đóng
          </button>
        </div>
      </div>
    </div>
  );
}
