import { readPendingPolicy, savePendingPolicy, clearPendingPolicy } from './pendingPolicy.js';
import React, { useCallback, useEffect, useRef, useState } from 'react';
import { ChatSidebarResize, useChatSidebarWidth } from '../components/ChatSidebarResize.jsx';
import { ConnectionIndicator } from '../components/ConnectionIndicator.jsx';
import {
  getAccessChange,
  getServer,
  getChannels,
  getChannel,
  getChannelOperation,
  createChannel,
  updateChannel,
  deleteChannel,
  getChannelAccess,
  replaceChannelAccess,
  getRoles,
  getMembers,
} from './api.js';
import { ChannelChat } from './ChannelChat.jsx';
import {
  ChannelBurgerDrawer,
  ChannelPageView,
  DiscordChannelPackModal,
} from './ChannelWorkspacePages.jsx';
import {
  DISCORD_CHANNEL_PACKS,
  QUICK_CHANNEL_TEMPLATES,
  addChannelPageFromTemplate,
  addChecklistItem,
  addResourceItem,
  addServerCategory,
  assignChannelCategory,
  groupChannelsByCategory,
  loadChannelPages,
  loadServerCategories,
  purgeChannelPages,
  removeChannelPage,
  toggleChecklistItem,
  updateChannelPage,
} from './channelPages.js';
import { permissionLabels } from './permissionConfig.js';
import { validateChannelInput } from './text.js';
import { operationId } from './pendingCreate.js';
import { readPendingChannel, savePendingChannel, clearPendingChannel } from './pendingChannel.js';

const empty = () => ({ loading: true, items: [], nextCursor: null });
const initials = (text = '') => [...String(text).trim()].slice(0, 2).join('').toUpperCase() || '?';

export function CommunityChannels({
  actorId,
  author,
  serverId,
  initialServer = null,
  onReloadServer = null,
  onManage = null,
  onSettings = null,
  onBack,
  backLabel = '← Cộng đồng của tôi',
  onOpenProfile,
  onOpenUserSettings,
  notify,
}) {
  const [sidebarWidth, setSidebarWidth] = useChatSidebarWidth('scdc.chat.channelSidebarWidth', 268);
  const [data, setData] = useState(() => (initialServer ? { ...empty(), server: initialServer } : empty()));
  const [detail, setDetail] = useState(null);
  const chatSpacesRef = useRef({});
  const activeTabsRef = useRef({});
  const [pendingState, setPendingState] = useState(() => {
    try { return { body: readPendingChannel(window.sessionStorage, actorId, serverId) }; }
    catch (error) { return { error }; }
  });
  const pending = pendingState.body;
  const [showCreateModal, setShowCreateModal] = useState(() => Boolean(pending || pendingState.error));
  const [showServerSettings, setShowServerSettings] = useState(false);
  const [showServerPermissions, setShowServerPermissions] = useState(false);
  const [packModalState, setPackModalState] = useState({ open: false, packId: DISCORD_CHANNEL_PACKS[0].id });
  const [categoryState, setCategoryState] = useState(() => loadServerCategories(window.localStorage, serverId));
  const [showCategoryForm, setShowCategoryForm] = useState(false);
  const [newCategoryName, setNewCategoryName] = useState('');
  const [targetCategoryId, setTargetCategoryId] = useState('info');
  const [collapsedCats, setCollapsedCats] = useState({});
  const [name, setName] = useState(pending?.name || '');
  const [topic, setTopic] = useState(pending?.topic || '');
  const [errors, setErrors] = useState({});
  const [notice, setNotice] = useState(null);
  const [acceptedChange, setAcceptedChange] = useState(() => {
    try { return readPendingPolicy(window.sessionStorage, actorId, serverId); } catch { return null; }
  });

  useEffect(() => {
    activeTabsRef.current = {};
    setCategoryState(loadServerCategories(window.localStorage, serverId));
    setShowCategoryForm(false);
    setNewCategoryName('');
    setShowServerPermissions(false);
    try { setAcceptedChange(readPendingPolicy(window.sessionStorage, actorId, serverId)); } catch { setAcceptedChange(null); }
  }, [actorId, serverId]);

  const [busy, setBusy] = useState(false);
  const [uncertain, setUncertain] = useState(false);
  const reading = useRef(null);
  const selecting = useRef(null);
  const mutation = useRef(null);
  const selectedId = useRef(null);
  const detailChannelIdRef = useRef(null);
  const disposed = useRef(false);
  detailChannelIdRef.current = detail?.channel?.id || null;

  const readDetail = useCallback(async (server, id, signal) => {
    const channel = await getChannel(actorId, serverId, id, signal);
    if (!server.effectivePermissions.includes('manage_channel_access')) return { channel };
    const [acl, roles, members] = await Promise.all([
      getChannelAccess(actorId, serverId, id, signal),
      getRoles(actorId, serverId, signal),
      getMembers(actorId, serverId, { signal }),
    ]);
    return { channel, acl, roles: roles.items, members: members.items, nextCursor: members.nextCursor };
  }, [actorId, serverId]);

  const load = useCallback(async (background = false) => {
    const isBackground = background === true;
    if (isBackground && (reading.current || mutation.current)) return;
    reading.current?.abort();
    if (!isBackground) selecting.current?.abort();
    const controller = new AbortController();
    reading.current = controller;
    if (!isBackground) {
      setData(empty());
      setDetail(null);
    }
    try {
      const server = await getServer(actorId, serverId, controller.signal);
      const page = await getChannels(actorId, serverId, { signal: controller.signal });
      if (!selectedId.current && page.items.length > 0 && !isBackground) {
        const defaultChannel = page.items.find((item) => item.kind === 'text') || page.items[0];
        selectedId.current = defaultChannel.id;
      }
      let selected = null;
      if (selectedId.current && (!isBackground || detailChannelIdRef.current !== selectedId.current)) {
        const previousId = selectedId.current;
        try {
          selected = await readDetail(server, previousId, controller.signal);
        } catch (error) {
          if (error.status !== 404) throw error;
          delete chatSpacesRef.current[previousId];
          delete activeTabsRef.current[previousId];
          purgeChannelPages(window.localStorage, actorId, serverId, previousId);
          selectedId.current = null;
        }
      }
      if (controller.signal.aborted || disposed.current) return;
      setData({ server, ...page, loading: false });
      if (!isBackground || selected) {
        setDetail((old) => selected || (selectedId.current ? old : null));
      }
      setUncertain(false);
    } catch (error) {
      if (controller.signal.aborted || disposed.current) return;
      if (isBackground && ![401, 403, 404].includes(error.status)) return;
      if ([401, 403, 404].includes(error.status)) {
        chatSpacesRef.current = {};
      }
      if (error.status === 404 && onReloadServer) {
        onReloadServer();
        return;
      }
      setData({ ...empty(), loading: false, error });
      setDetail(null);
    } finally {
      if (reading.current === controller) reading.current = null;
    }
  }, [actorId, serverId, readDetail, onReloadServer]);

  useEffect(() => {
    disposed.current = false;
    load();
    return () => {
      disposed.current = true;
      reading.current?.abort();
      selecting.current?.abort();
      mutation.current?.abort();
    };
  }, [load]);

  // Automatic background polling for server/channels list & transient startup error recovery.
  useEffect(() => {
    if (busy || uncertain || acceptedChange) return undefined;
    const pollMs = data.error && ![401, 403, 404].includes(data.error.status) ? 3500 : 12000;
    const trigger = () => {
      if (typeof document !== 'undefined' && document.visibilityState === 'hidden') return;
      void load(true);
    };
    const timer = window.setInterval(trigger, pollMs);
    window.addEventListener('focus', trigger);
    document.addEventListener('visibilitychange', trigger);
    return () => {
      window.clearInterval(timer);
      window.removeEventListener('focus', trigger);
      document.removeEventListener('visibilitychange', trigger);
    };
  }, [load, busy, uncertain, acceptedChange, data.error]);

  const allowed = Boolean(data.server && !data.loading && !busy && !uncertain && !acceptedChange);
  const canCreate = data.server?.effectivePermissions.includes('manage_channels');
  const createDialogOpen = showCreateModal || Boolean(pending) || Boolean(pendingState.error);

  async function select(id) {
    if (!allowed) return;
    selectedId.current = id;
    selecting.current?.abort();
    const controller = new AbortController();
    selecting.current = controller;
    setDetail({ loading: true });
    setNotice(null);
    try {
      const result = await readDetail(data.server, id, controller.signal);
      if (!controller.signal.aborted && !disposed.current) setDetail(result);
    } catch (error) {
      if (controller.signal.aborted || disposed.current) return;
      delete chatSpacesRef.current[id];
      delete activeTabsRef.current[id];
      purgeChannelPages(window.localStorage, actorId, serverId, id);
      setDetail(null);
      selectedId.current = null;
      setNotice({ error: true, text: 'Không mở được phòng.', detail: error.message });
      if ([401, 403, 404].includes(error.status)) {
        chatSpacesRef.current = {};
        activeTabsRef.current = {};
        setData({ ...empty(), loading: false, error });
      }
    }
  }

  async function perform(action, body = null) {
    if (!allowed || mutation.current) return;
    selecting.current?.abort();
    setDetail((old) => (old?.loading || old?.membersLoading ? null : old));
    const controller = new AbortController();
    mutation.current = controller;
    let timedOut = false;
    const timer = setTimeout(() => { timedOut = true; controller.abort(); }, 15000);
    setBusy(true);
    setNotice(null);
    setErrors({});
    try {
      const result = await action(controller.signal);
      if (controller.signal.aborted || disposed.current) return;
      if (body) {
        clearPendingChannel(window.sessionStorage, actorId, serverId, body.clientOperationId);
        setPendingState({ body: null });
        const nextCat = assignChannelCategory(window.localStorage, serverId, [result.id, result.name], targetCategoryId);
        setCategoryState(nextCat);
        setName('');
        setTopic('');
        setShowCreateModal(false);
        selectedId.current = result.id;
      }
      setNotice({ text: 'Đã lưu thay đổi.' });
      await load();
    } catch (error) {
      if (disposed.current || (controller.signal.aborted && !timedOut)) return;
      if (error.status === 202 && error.problem?.operationId) {
        setAcceptedChange(error.problem.operationId);
        setUncertain(true);
        try { savePendingPolicy(window.sessionStorage, actorId, serverId, error.problem.operationId); }
        catch { /* Keep accepted reference in memory; never replay mutation. */ }
        setNotice({ text: 'Yêu cầu đã được tiếp nhận và đang xử lý. Kiểm tra tiến trình trước khi lưu thay đổi tiếp.' });
        return;
      }
      const cancelled = error.problem?.errorCode === 'CHANNEL_CREATION_CANCELLED';
      const known = body && (error.status === 400 || error.problem?.errorCode === 'NAME_CONFLICT' || cancelled);
      if (known) {
        try { clearPendingChannel(window.sessionStorage, actorId, serverId, body.clientOperationId); setPendingState({ body: null }); }
        catch (failure) { setPendingState({ body, error: failure }); }
        setErrors(error.problem?.errors || {});
      } else if (!body) setUncertain(true);
      setNotice({
        error: true,
        text: cancelled ? 'Yêu cầu tạo phòng đã hủy. Dữ liệu nhập được giữ lại; bấm Tạo phòng để thử bằng yêu cầu mới.'
          : body && !known ? 'Chưa xác nhận được kết quả tạo phòng. Hãy kiểm tra yêu cầu đã lưu trước khi tạo yêu cầu khác.'
            : !body ? 'Hãy kiểm tra kết quả hiện tại trước khi lưu lại.' : error.message,
        detail: timedOut ? 'Kết nối đã quá thời gian chờ.' : error.message,
      });
      if ([401, 403, 404].includes(error.status)) {
        chatSpacesRef.current = {};
        setData({ ...empty(), loading: false, error });
        setDetail(null);
      }
    } finally {
      clearTimeout(timer);
      if (mutation.current === controller) mutation.current = null;
      if (!disposed.current) setBusy(false);
    }
  }

  async function applyDiscordPack(roomsToCreate) {
    if (!allowed || !canCreate || mutation.current || !roomsToCreate.length) return;
    selecting.current?.abort();
    const controller = new AbortController();
    mutation.current = controller;
    setBusy(true);
    setNotice(null);
    let firstCreatedId = null;
    let createdCount = 0;
    try {
      for (const room of roomsToCreate) {
        const body = {
          clientOperationId: operationId(window.crypto),
          name: room.name,
          topic: room.topic || '',
        };
        try {
          const created = await createChannel(
            actorId,
            serverId,
            body,
            controller.signal,
            data.server?.myMembership?.membershipId,
          );
          if (!firstCreatedId) firstCreatedId = created.id;
          const catMap = {
            'THÔNG TIN & BẮT ĐẦU': 'info',
            'KÊNH TRÒ CHUYỆN': 'chat',
            'HOẠT ĐỘNG & HỖ TRỢ': 'support',
          };
          const resolvedCatId = catMap[room.category] || 'chat';
          setCategoryState(assignChannelCategory(window.localStorage, serverId, [created.id, created.name], resolvedCatId));
          createdCount++;
        } catch (err) {
          if (err.problem?.errorCode === 'NAME_CONFLICT') continue;
          throw err;
        }
      }
      if (controller.signal.aborted || disposed.current) return;
      if (firstCreatedId) selectedId.current = firstCreatedId;
      setPackModalState((s) => ({ ...s, open: false }));
      setNotice({ text: `Đã tạo tự động ${createdCount} kênh từ mẫu danh sách phòng.` });
      await load();
    } catch (error) {
      if (controller.signal.aborted || disposed.current) return;
      setNotice({ error: true, text: 'Chưa tạo trọn vẹn bộ phòng mẫu.', detail: error.message });
      await load();
    } finally {
      if (mutation.current === controller) mutation.current = null;
      if (!disposed.current) setBusy(false);
    }
  }

  async function reconcileCreation(body, signal, allowReplay = false) {
    let status;
    try { status = await getChannelOperation(actorId, serverId, body.clientOperationId, signal); }
    catch (error) {
      if (error.status === 404) {
        if (allowReplay) return createChannel(actorId, serverId, body, signal, data.server?.myMembership?.membershipId);
        throw Object.assign(new Error('Chưa tìm thấy kết quả. Bạn có thể chủ động gửi lại yêu cầu đã lưu.'), {
          status: 503, problem: { errorCode: 'OPERATION_OUTCOME_UNKNOWN' },
        });
      }
      throw error;
    }
    if (status.phase === 'completed' && status.resourceId) return getChannel(actorId, serverId, status.resourceId, signal);
    const cancelled = status.phase === 'cancelled';
    throw Object.assign(new Error(cancelled ? 'Yêu cầu đã hủy.' : 'Yêu cầu vẫn đang được đối chiếu. Hãy kiểm tra lại sau.'), {
      status: cancelled ? 409 : 503,
      problem: { errorCode: cancelled ? 'CHANNEL_CREATION_CANCELLED' : 'OPERATION_OUTCOME_UNKNOWN' },
    });
  }

  function submit(event) {
    event.preventDefault();
    if (!allowed || !canCreate || pendingState.error || mutation.current) return;
    if (pending) { perform((signal) => reconcileCreation(pending, signal), pending); return; }
    const checked = validateChannelInput({ name, topic });
    setErrors(checked.errors);
    if (Object.keys(checked.errors).length) return;
    let body;
    try {
      body = { clientOperationId: operationId(window.crypto), ...checked.data };
      savePendingChannel(window.sessionStorage, actorId, serverId, body);
      setPendingState({ body });
    } catch (error) {
      setNotice({ error: true, text: error.message });
      return;
    }
    perform((signal) => createChannel(actorId, serverId, body, signal, data.server?.myMembership?.membershipId), body);
  }

  function openCreateWithTemplate(tpl = null, categoryId = null) {
    setErrors({});
    if (categoryId) setTargetCategoryId(categoryId);
    if (tpl && !pending) {
      setName(tpl.name);
      setTopic(tpl.topic);
    } else if (!tpl && !pending) {
      setName('');
      setTopic('');
    }
    setShowCreateModal(true);
  }

  function handleCreateCategory(event) {
    event.preventDefault();
    const { state: nextState, created } = addServerCategory(window.localStorage, serverId, newCategoryName);
    if (!created) return;
    setCategoryState(nextState);
    setCollapsedCats((prev) => ({ ...prev, [created.id]: false }));
    setTargetCategoryId(created.id);
    setNewCategoryName('');
    setShowCategoryForm(false);
  }

  function toggleCategory(catId) {
    setCollapsedCats((prev) => ({ ...prev, [catId]: !prev[catId] }));
  }

  async function more() {
    if (!allowed || !data.nextCursor) return;
    reading.current?.abort();
    selecting.current?.abort();
    const controller = new AbortController();
    reading.current = controller;
    setDetail((old) => (old?.loading || old?.membersLoading ? null : old));
    setData((old) => ({ ...old, loading: true }));
    try {
      const page = await getChannels(actorId, serverId, { cursor: data.nextCursor, signal: controller.signal });
      if (controller.signal.aborted || disposed.current) return;
      setData((old) => ({
        ...old,
        loading: false,
        nextCursor: page.nextCursor,
        items: [...new Map([...old.items, ...page.items].map((item) => [item.id, item])).values()],
      }));
    } catch (error) {
      if (!controller.signal.aborted && !disposed.current) {
        setData({ ...empty(), loading: false, error });
        setDetail(null);
      }
    }
  }

  async function moreMembers() {
    if (!allowed || !detail?.nextCursor) return;
    const id = selectedId.current;
    selecting.current?.abort();
    const controller = new AbortController();
    selecting.current = controller;
    setDetail((old) => ({ ...old, membersLoading: true }));
    try {
      const page = await getMembers(actorId, serverId, { cursor: detail.nextCursor, signal: controller.signal });
      if (controller.signal.aborted || disposed.current || selectedId.current !== id) return;
      setDetail((old) => ({
        ...old,
        membersLoading: false,
        nextCursor: page.nextCursor,
        members: [...new Map([...old.members, ...page.items].map((member) => [member.membership.userId, member])).values()],
      }));
    } catch (error) {
      if (controller.signal.aborted || disposed.current) return;
      setDetail(null);
      setNotice({ error: true, text: 'Không tải được danh sách thành viên.', detail: error.message });
    }
  }

  async function inspectAcceptedChange() {
    try {
      const status = await getAccessChange(actorId, serverId, acceptedChange);
      if (status.phase === 'fencing') { setNotice({ text: 'Thay đổi vẫn đang chờ xác nhận. Chưa công bố quyền mới.' }); return; }
      clearPendingPolicy(window.sessionStorage, actorId, serverId, acceptedChange);
      setAcceptedChange(null);
      await load();
      setNotice({ text: status.phase === 'committed' ? 'Thay đổi đã hoàn tất.' : 'Thay đổi đã hủy vì quyền hoặc dữ liệu đã thay đổi. Hãy kiểm tra lại.' });
    } catch (error) {
      setNotice({ error: true, text: 'Chưa kiểm tra được tiến trình.', detail: error.message });
    }
  }

  const activeServer = data.server || initialServer;
  const groupedCategories = groupChannelsByCategory(data.items, categoryState);
  const visibleCategories = canCreate
    ? groupedCategories
    : groupedCategories.filter((cat) => cat.items.length > 0);
  const displayUser = author?.displayName || author?.username || 'Tài khoản';
  const isServerOwner = Boolean(activeServer && activeServer.ownerUserId === actorId);
  const serverPermissions = activeServer?.effectivePermissions || [];
  const isServerAdmin = Boolean(isServerOwner || serverPermissions.length > 0);

  return (
    <main className="community-stage channel-workspace-stage" aria-busy={data.loading || busy}>
      <div className="community-channel-layout channel-app-grid" style={{ '--channel-sidebar-width': `${sidebarWidth}px` }}>
        <aside className="community-section channel-sidebar" aria-label="Danh sách phòng">
          <div className="discord-server-header">
            <div className="discord-server-header__top">
              <div className="discord-server-header__titles">
                <h1>Phòng cộng đồng</h1>
                <h2 className="discord-server-name">{activeServer?.name || 'Đang đồng bộ…'}</h2>
              </div>
              {activeServer && (
                <button
                  type="button"
                  className="btn btn--secondary btn-sm discord-settings-trigger"
                  onClick={() => {
                    setShowServerPermissions(false);
                    setShowServerSettings(true);
                  }}
                  aria-label="Cài đặt trang"
                  title="Xem thông tin máy chủ, tư cách thành viên và quản lý vai trò"
                >
                  <span aria-hidden="true">⚙</span>
                </button>
              )}
            </div>

            <div className="discord-server-subnav">
              <button
                type="button"
                className="discord-back-link"
                onClick={onBack}
              >
                {backLabel}
              </button>
            </div>
          </div>

          <div className="channel-sidebar__scroll">
            {data.server && !data.items.length && (
              <div className="channel-sidebar__empty">
                <p>Chưa có phòng bạn được phép xem.</p>
              </div>
            )}

            {data.server && canCreate && (
              <div className="discord-category-toolbar">
                <span>DANH MỤC PHÒNG</span>
                <button
                  type="button"
                  className="discord-add-category-btn"
                  disabled={!allowed}
                  onClick={() => setShowCategoryForm((v) => !v)}
                  aria-label="Tạo danh mục mới"
                >
                  {showCategoryForm ? 'Đóng' : '+ Danh mục'}
                </button>
              </div>
            )}

            {data.server && canCreate && showCategoryForm && (
              <form className="discord-inline-category-form" onSubmit={handleCreateCategory}>
                <input
                  type="text"
                  aria-label="Tên danh mục mới"
                  placeholder="Ví dụ: Thông tin bắt đầu…"
                  value={newCategoryName}
                  onChange={(e) => setNewCategoryName(e.target.value)}
                  maxLength={60}
                  autoFocus
                />
                <button type="submit" className="btn btn--primary btn-sm" disabled={!newCategoryName.trim()}>
                  Tạo
                </button>
              </form>
            )}

            {data.server && (
              <div className="community-channel-list">
                {visibleCategories.map((cat) => {
                  const isCollapsed = Boolean(collapsedCats[cat.id]);
                  return (
                    <div className="discord-category-group" key={cat.id}>
                      <div className="discord-category-row">
                        <button
                          type="button"
                          className="discord-category-toggle"
                          onClick={() => toggleCategory(cat.id)}
                          aria-expanded={!isCollapsed}
                        >
                          <span className={`discord-category-chevron${isCollapsed ? ' is-collapsed' : ''}`} aria-hidden="true">
                            ▾
                          </span>
                          <span>{cat.label}</span>
                        </button>
                        {canCreate && (
                          <button
                            type="button"
                            className="discord-category-add"
                            disabled={!allowed}
                            onClick={() => openCreateWithTemplate(null, cat.id)}
                            title={`Tạo phòng trong ${cat.label}`}
                            aria-label={`Tạo phòng trong ${cat.label}`}
                          >
                            +
                          </button>
                        )}
                      </div>

                      {!isCollapsed && cat.items.map((channel) => {
                        const isActive = detail?.channel?.id === channel.id;
                        return (
                          <article className={`community-channel${isActive ? ' is-active' : ''}`} key={channel.id}>
                            <button
                              type="button"
                              className="channel-nav-btn"
                              disabled={!allowed}
                              onClick={() => select(channel.id)}
                              aria-label={`Mở phòng ${channel.name}`}
                              aria-current={isActive ? 'true' : undefined}
                            >
                              <span className="channel-nav-btn__prefix" aria-hidden="true">
                                {channel.kind === 'text' ? '#' : '🔊'}
                              </span>
                              <span className="channel-nav-btn__name">{channel.name}</span>
                            </button>
                          </article>
                        );
                      })}

                      {!isCollapsed && canCreate && cat.items.length === 0 && (
                        <button
                          type="button"
                          className="discord-empty-cat-add"
                          disabled={!allowed}
                          onClick={() => openCreateWithTemplate(null, cat.id)}
                        >
                          + Tạo phòng trong mục này
                        </button>
                      )}
                    </div>
                  );
                })}
              </div>
            )}

            {data.nextCursor && (
              <button className="btn btn--secondary btn-sm channel-load-more" onClick={more} disabled={!allowed}>
                Xem thêm phòng
              </button>
            )}
          </div>

          <div className="discord-sidebar-footer">
            <div className="discord-sync-bar">
              {acceptedChange && (
                <button className="btn btn--secondary btn-sm" onClick={inspectAcceptedChange} disabled={busy}>
                  Kiểm tra tiến trình thay đổi
                </button>
              )}
              {uncertain && (
                <button className="btn btn--primary btn-sm" onClick={load} disabled={busy || data.loading}>
                  Kiểm tra kết quả
                </button>
              )}
              <button className="btn btn--secondary btn-sm discord-reload-btn" onClick={load} disabled={busy || data.loading}>
                Tải lại phòng và quyền
              </button>
            </div>

            <div className="discord-user-dock">
              <div className="discord-user-dock__profile">
                <span className="chat-avatar discord-user-dock__avatar" aria-hidden="true">
                  {initials(displayUser)}
                </span>
                <div className="discord-user-dock__meta">
                  <strong>{displayUser}</strong>
                  {author?.username && <small>@{author.username}</small>}
                </div>
              </div>
              {onOpenUserSettings && (
                <button
                  type="button"
                  className="discord-user-dock__settings"
                  aria-label="Cài đặt tài khoản"
                  title="Cài đặt tài khoản"
                  onClick={onOpenUserSettings}
                >
                  ⚙️
                </button>
              )}
            </div>
          </div>
        </aside>

        <ChatSidebarResize width={sidebarWidth} onChange={setSidebarWidth} label="Chỉnh độ rộng danh sách phòng" />

        <section className="community-section community-channel-detail channel-main-panel">
          {(data.loading || data.error || (notice && !createDialogOpen) || pendingState.error) && (
            <div className="channel-pinned-banners">
              {data.loading && <p className="channel-inline-status" role="status">Đang tải phòng…</p>}
              {data.error && (
                <div className="community-notice" role="alert">
                  <h2>Không tải được phòng</h2>
                  <p>{data.error.message}</p>
                </div>
              )}
              {notice && !createDialogOpen && (
                <div className="community-notice channel-toast-banner" role={notice.error ? 'alert' : 'status'}>
                  <p>{notice.text}</p>
                  {notice.detail && <p>{notice.detail}</p>}
                </div>
              )}
              {pendingState.error && <p role="alert">{pendingState.error.message}</p>}
            </div>
          )}

          {detail?.loading && <p className="channel-inline-status channel-opening-status" role="status">Đang mở phòng…</p>}

          {data.server && (detail?.channel ? (
            <ChannelEditor
              key={detail.channel.id}
              actorId={actorId}
              author={author}
              serverId={serverId}
              membershipId={data.server?.myMembership?.membershipId}
              chatSpacesRef={chatSpacesRef}
              activeTabsRef={activeTabsRef}
              onOpenProfile={onOpenProfile}
              notify={notify}
              onChannelUnavailable={load}
              detail={detail}
              allowed={allowed && !detail.membersLoading}
              canEdit={canCreate}
              onQuickCreateChannel={(tpl) => openCreateWithTemplate(tpl)}
              onOpenDiscordPacks={() => setPackModalState({ open: true, packId: DISCORD_CHANNEL_PACKS[0].id })}
              onUpdate={(body) => perform((signal) => updateChannel(actorId, serverId, detail.channel.id, body, signal, data.server?.myMembership?.membershipId))}
              onDelete={() => perform(async (signal) => {
                const { id, version } = detail.channel;
                await deleteChannel(actorId, serverId, id, version, signal, data.server?.myMembership?.membershipId);
                delete chatSpacesRef.current[id];
                delete activeTabsRef.current[id];
                purgeChannelPages(window.localStorage, actorId, serverId, id);
                selectedId.current = null;
              })}
              onAccess={(body) => perform((signal) => replaceChannelAccess(actorId, serverId, detail.channel.id, body, signal, data.server?.myMembership?.membershipId))}
              onMoreMembers={moreMembers}
            />
          ) : !detail?.loading && (
            <div className="channel-stage-scroll">
              <div className="channel-welcome-stage">
                <span className="channel-welcome-stage__mark" aria-hidden="true">#</span>
                <h2>Chào mừng đến {data.server.name}</h2>
                <p>
                  {data.items.length === 0 && canCreate
                    ? 'Cộng đồng mới chưa có phòng nào. Hãy chọn nhanh một mẫu bộ phòng bên dưới để khởi tạo hàng loạt, hoặc tự tạo phòng & danh mục theo ý bạn.'
                    : 'Chọn một phòng ở thanh danh mục bên trái để bắt đầu trò chuyện.'}
                </p>

                {data.items.length === 0 && canCreate && (
                  <>
                    <div className="channel-welcome-cta-row">
                      <button
                        type="button"
                        className="btn btn--primary"
                        disabled={!allowed}
                        onClick={() => openCreateWithTemplate(null, 'chat')}
                      >
                        + Tạo phòng tùy ý
                      </button>
                      <button
                        type="button"
                        className="btn btn--secondary"
                        disabled={!allowed}
                        onClick={() => setShowCategoryForm(true)}
                      >
                        + Tạo danh mục mới
                      </button>
                    </div>

                    <div className="channel-welcome-block">
                      <p className="eyebrow">MẪU BỘ PHÒNG KHỞI TẠO NHANH CHO CỘNG ĐỒNG MỚI</p>
                      <div className="discord-welcome-packs">
                        {DISCORD_CHANNEL_PACKS.map((pack) => (
                          <button
                            key={pack.id}
                            type="button"
                            className="discord-welcome-pack-card"
                            disabled={!allowed}
                            onClick={() => setPackModalState({ open: true, packId: pack.id })}
                          >
                            <div className="discord-welcome-pack-card__head">
                              <span className="discord-welcome-pack-card__icon" aria-hidden="true">{pack.icon}</span>
                              <div>
                                <strong>{pack.title}</strong>
                                <small>{pack.channels.length} kênh phân mục sẵn</small>
                              </div>
                            </div>
                            <p>{pack.subtitle}</p>
                            <div className="discord-welcome-pack-card__tags">
                              {pack.channels.slice(0, 4).map((ch) => (
                                <span key={ch.name}>#{ch.name}</span>
                              ))}
                            </div>
                          </button>
                        ))}
                      </div>
                    </div>
                  </>
                )}

                {data.items.length > 0 && (
                  <div className="channel-welcome-block">
                    <p className="eyebrow">VÀO NHANH PHÒNG HIỆN CÓ</p>
                    <div className="channel-quick-cards">
                      {data.items.slice(0, 4).map((ch) => (
                        <button
                          key={ch.id}
                          type="button"
                          className="channel-quick-card"
                          disabled={!allowed}
                          onClick={() => select(ch.id)}
                        >
                          <strong>#{ch.name}</strong>
                          <span>{ch.topic || 'Nhấn để mở trò chuyện & các trang mẫu trong phòng'}</span>
                        </button>
                      ))}
                    </div>
                  </div>
                )}
              </div>
            </div>
          ))}
        </section>
      </div>

      {canCreate && createDialogOpen && (
        <div
          className="community-modal-backdrop"
          role="presentation"
          onClick={() => { if (!pending && !busy) setShowCreateModal(false); }}
        >
          <div
            className="community-modal-dialog"
            role="dialog"
            aria-modal="true"
            aria-label="Tạo phòng văn bản"
            onClick={(e) => e.stopPropagation()}
          >
            <header className="community-modal-header">
              <div>
                <p className="eyebrow">PHÒNG TRÒ CHUYỆN MỚI</p>
                <h2>Tạo phòng văn bản</h2>
              </div>
              {!pending && (
                <button
                  type="button"
                  className="btn btn--secondary btn-sm"
                  disabled={busy}
                  onClick={() => setShowCreateModal(false)}
                  aria-label="Đóng tạo phòng"
                >
                  ✕
                </button>
              )}
            </header>

            {notice && (
              <div className="community-notice" role={notice.error ? 'alert' : 'status'}>
                <p>{notice.text}</p>
                {notice.detail && <p>{notice.detail}</p>}
              </div>
            )}

            <form className="community-channel-create" onSubmit={submit} noValidate>
              {pending && (
                <p role="status" className="channel-pending-hint">
                  Có yêu cầu tạo chưa được xác nhận. Kiểm tra kết quả của yêu cầu đã lưu.
                </p>
              )}
              {!pending && (
                <div className="channel-template-picker">
                  <span className="channel-template-picker__label">Gợi ý tạo nhanh (tùy chọn)</span>
                  <div className="channel-template-chips">
                    {QUICK_CHANNEL_TEMPLATES.map((tpl) => (
                      <button
                        key={tpl.id}
                        type="button"
                        className={`channel-template-chip${name === tpl.name ? ' is-selected' : ''}`}
                        onClick={() => {
                          setName(tpl.name);
                          setTopic(tpl.topic);
                        }}
                      >
                        <span aria-hidden="true">{tpl.icon}</span>
                        <span>{tpl.label}</span>
                      </button>
                    ))}
                  </div>
                </div>
              )}

              <label htmlFor="community-channel-create-category">Danh mục chứa phòng</label>
              <select
                id="community-channel-create-category"
                value={targetCategoryId}
                onChange={(event) => setTargetCategoryId(event.target.value)}
                disabled={!allowed}
              >
                {groupedCategories.map((cat) => (
                  <option key={cat.id} value={cat.id}>{cat.label}</option>
                ))}
              </select>

              <label htmlFor="community-channel-create-name">Tên phòng mới</label>
              <input
                id="community-channel-create-name"
                placeholder="Ví dụ: thao-luan-chung"
                value={name}
                onChange={(event) => setName(event.target.value)}
                disabled={!allowed || Boolean(pending) || Boolean(pendingState.error)}
                aria-invalid={Boolean(errors.name)}
              />
              {errors.name && <p role="alert" className="channel-field-error">{errors.name.join(' ')}</p>}

              <label htmlFor="community-channel-create-topic">Chủ đề phòng mới</label>
              <textarea
                id="community-channel-create-topic"
                placeholder="Mô tả ngắn gọn mục đích của phòng (không bắt buộc)…"
                value={topic}
                onChange={(event) => setTopic(event.target.value)}
                disabled={!allowed || Boolean(pending) || Boolean(pendingState.error)}
                aria-invalid={Boolean(errors.topic)}
              />
              {errors.topic && <p role="alert" className="channel-field-error">{errors.topic.join(' ')}</p>}

              <div className="community-modal-actions">
                <button className="btn btn--primary" disabled={!allowed || Boolean(pendingState.error)} type="submit">
                  {busy ? 'Đang lưu…' : pending ? 'Kiểm tra tạo phòng' : 'Tạo phòng'}
                </button>
                {pending && (
                  <button
                    className="btn btn--secondary"
                    disabled={!allowed || Boolean(pendingState.error)}
                    type="button"
                    onClick={() => perform((signal) => reconcileCreation(pending, signal, true), pending)}
                  >
                    Gửi lại yêu cầu đã lưu
                  </button>
                )}
              </div>
            </form>
          </div>
        </div>
      )}

      {canCreate && packModalState.open && !createDialogOpen && (
        <DiscordChannelPackModal
          existingChannels={data.items}
          busy={busy}
          initialPackId={packModalState.packId}
          onApplyPack={applyDiscordPack}
          onClose={() => setPackModalState((s) => ({ ...s, open: false }))}
        />
      )}

      {showServerSettings && activeServer && !createDialogOpen && (
        <div
          className="community-modal-backdrop"
          role="presentation"
          onClick={() => setShowServerSettings(false)}
        >
          <div
            className="community-modal-dialog server-settings-dialog"
            role="dialog"
            aria-modal="true"
            aria-label="Cài đặt trang cộng đồng"
            onClick={(e) => e.stopPropagation()}
          >
            <header className="community-modal-header server-settings-modal-header">
              <div>
                <p className="eyebrow">CÀI ĐẶT MÁY CHỦ</p>
                <h2>Cài đặt trang · {activeServer.name}</h2>
              </div>
              <button
                type="button"
                className="btn btn--secondary btn-sm"
                onClick={() => setShowServerSettings(false)}
                aria-label="Đóng cài đặt trang"
              >
                ✕
              </button>
            </header>

            <div className="server-settings-body">
              <div className="server-settings-hero">
                <span className="community-emblem community-emblem--large" aria-hidden="true">
                  {initials(activeServer.name)}
                </span>
                <div className="server-settings-hero__copy">
                  <div className="server-settings-hero__title-row">
                    <h3>{activeServer.name}</h3>
                    <div className="community-badges">
                      <span>{activeServer.visibility === 'private' ? 'Riêng tư' : 'Công khai'}</span>
                      {activeServer.visibility === 'public' && (
                        <span>{activeServer.joinMode === 'approval' ? 'Chờ duyệt tham gia' : 'Tham gia ngay'}</span>
                      )}
                    </div>
                  </div>
                  <p className="community-description">{activeServer.description || 'Chưa có mô tả cho cộng đồng này.'}</p>
                </div>
              </div>

              <section className="server-settings-section">
                <h3>Tư cách của bạn</h3>
                <div className="server-settings-grid">
                  <div className="server-settings-stat">
                    <span className="server-settings-stat__label">Trạng thái</span>
                    <span className="community-status-pill is-highlight">
                      {activeServer.myMembership?.status === 'active' ? 'Đang tham gia' : 'Thành viên'}
                    </span>
                  </div>
                  <div className="server-settings-stat">
                    <span className="server-settings-stat__label">Vai trò</span>
                    <span className="community-status-pill">
                      {isServerOwner ? 'Bạn là chủ sở hữu.' : isServerAdmin ? 'Quản trị viên' : 'Bạn là thành viên.'}
                    </span>
                  </div>
                  {activeServer.myMembership?.joinedAt && (
                    <div className="server-settings-stat">
                      <span className="server-settings-stat__label">Ngày tham gia</span>
                      <span className="community-status-pill is-muted">
                        Tham gia từ {new Date(activeServer.myMembership.joinedAt).toLocaleDateString('vi-VN')}
                      </span>
                    </div>
                  )}
                </div>
              </section>

              {isServerAdmin && (
                <section className="server-settings-section server-permissions-accordion">
                  <button
                    type="button"
                    className="server-permissions-toggle"
                    aria-expanded={showServerPermissions}
                    onClick={() => setShowServerPermissions((prev) => !prev)}
                  >
                    <div className="server-permissions-toggle__title">
                      <span>Quyền quản lý hiện tại</span>
                      <small>{serverPermissions.length} quyền</small>
                    </div>
                    <span
                      className={`server-permissions-chevron${showServerPermissions ? ' is-open' : ''}`}
                      aria-hidden="true"
                    >
                      ^
                    </span>
                  </button>

                  {showServerPermissions && (
                    <div className="server-permissions-body">
                      {serverPermissions.length ? (
                        <ul className="community-permission-chips">
                          {serverPermissions.map((code) => (
                            <li key={code}>{permissionLabels[code] || 'Quyền quản lý khác'}</li>
                          ))}
                        </ul>
                      ) : (
                        <p className="community-help">Bạn chưa được cấp quyền quản lý.</p>
                      )}
                    </div>
                  )}
                </section>
              )}
            </div>

            <div className="community-modal-actions server-settings-footer">
              {(isServerOwner || activeServer.effectivePermissions.some((code) => ['manage_join_mode', 'review_join_requests', 'manage_invites'].includes(code))) && onSettings && (
                <button
                  type="button"
                  className="btn btn--secondary"
                  onClick={() => {
                    setShowServerSettings(false);
                    onSettings();
                  }}
                >
                  Thiết lập và tiếp nhận thành viên
                </button>
              )}
              {isServerOwner && onManage && (
                <button
                  type="button"
                  className="btn btn--primary"
                  onClick={() => {
                    setShowServerSettings(false);
                    onManage();
                  }}
                >
                  Quản lý vai trò và thành viên
                </button>
              )}
              <button
                type="button"
                className="btn btn--secondary"
                disabled={data.loading || busy}
                onClick={() => (onReloadServer ? onReloadServer() : load())}
              >
                Tải lại chi tiết
              </button>
              <button
                type="button"
                className="btn btn--secondary"
                onClick={() => setShowServerSettings(false)}
              >
                Đóng
              </button>
            </div>
          </div>
        </div>
      )}
    </main>
  );
}

function ChannelEditor({
  actorId,
  author,
  serverId,
  membershipId,
  chatSpacesRef,
  activeTabsRef,
  onOpenProfile,
  notify,
  onChannelUnavailable,
  detail,
  allowed,
  canEdit,
  onQuickCreateChannel,
  onOpenDiscordPacks,
  onUpdate,
  onDelete,
  onAccess,
  onMoreMembers,
}) {
  const { channel, acl, roles = [], members = [] } = detail;
  const [connectionState, setConnectionState] = useState('connecting');
  const [confirmDelete, setConfirmDelete] = useState(false);
  const hasSettings = Boolean(canEdit || acl);

  const [activeTab, setActiveTabState] = useState(() => {
    const saved = activeTabsRef.current[channel.id];
    if (saved === 'settings' && !hasSettings) return 'chat';
    return saved || 'chat';
  });
  function setActiveTab(nextTab) {
    activeTabsRef.current[channel.id] = nextTab;
    setActiveTabState(nextTab);
  }

  const [showBurger, setShowBurger] = useState(false);
  const [pages, setPages] = useState(() =>
    loadChannelPages(window.localStorage, actorId, serverId, channel.id, channel.name, channel.topic || ''),
  );

  const [editing, setEditing] = useState(false);
  const [name, setName] = useState(channel.name);
  const [topic, setTopic] = useState(channel.topic || '');
  const [errors, setErrors] = useState({});
  const [defaultView, setDefaultView] = useState(acl?.defaultView || 'allow');
  const [roleEffects, setRoleEffects] = useState(() =>
    Object.fromEntries((acl?.roleOverrides || []).map((entry) => [entry.roleId, entry.effect])),
  );
  const [memberEffects, setMemberEffects] = useState(acl?.memberOverrides || []);
  const [memberChoice, setMemberChoice] = useState('');

  useEffect(() => {
    setEditing(false);
    setName(channel.name);
    setTopic(channel.topic || '');
    setErrors({});
  }, [channel]);

  useEffect(() => {
    setDefaultView(acl?.defaultView || 'allow');
    setRoleEffects(Object.fromEntries((acl?.roleOverrides || []).map((entry) => [entry.roleId, entry.effect])));
    setMemberEffects(acl?.memberOverrides || []);
    setMemberChoice('');
  }, [acl]);

  function edit(event) {
    event.preventDefault();
    if (!allowed || !canEdit) return;
    const checked = validateChannelInput({ name, topic });
    setErrors(checked.errors);
    if (!Object.keys(checked.errors).length) {
      onUpdate({ expectedVersion: channel.version, name: checked.data.name, topic: checked.data.topic });
    }
  }

  function access(event) {
    event.preventDefault();
    if (!allowed || !acl) return;
    onAccess({
      expectedAccessVersion: acl.accessVersion,
      defaultView,
      roleOverrides: Object.entries(roleEffects)
        .filter(([, effect]) => effect !== 'inherit')
        .map(([roleId, effect]) => ({ roleId, effect })),
      memberOverrides: memberEffects,
    });
  }

  function addMember() {
    const member = members.find((item) => item.membership.userId === memberChoice);
    if (!member || !allowed || memberEffects.some((item) => item.userId === memberChoice)) return;
    setMemberEffects((old) => [
      ...old,
      { userId: memberChoice, membershipId: member.membership.membershipId, effect: 'allow' },
    ]);
    setMemberChoice('');
  }

  const label = (userId) => {
    const user = members.find((member) => member.membership.userId === userId)?.user;
    return user ? `${user.displayName} (${user.username})` : `Thành viên ${userId.slice(0, 8)}`;
  };

  function handleAddTemplatePage(templateKey, options) {
    const { pages: next, created } = addChannelPageFromTemplate(
      window.localStorage,
      actorId,
      serverId,
      channel.id,
      pages,
      templateKey,
      options,
    );
    setPages(next);
    setActiveTab(created.id);
    setShowBurger(false);
  }

  function handleUpdatePage(pageId, patch) {
    setPages((prev) => updateChannelPage(window.localStorage, actorId, serverId, channel.id, prev, pageId, patch));
  }

  function handleToggleChecklist(pageId, itemId) {
    setPages((prev) => toggleChecklistItem(window.localStorage, actorId, serverId, channel.id, prev, pageId, itemId));
  }

  function handleAddChecklist(pageId, text) {
    setPages((prev) => addChecklistItem(window.localStorage, actorId, serverId, channel.id, prev, pageId, text));
  }

  function handleAddResource(pageId, item) {
    setPages((prev) => addResourceItem(window.localStorage, actorId, serverId, channel.id, prev, pageId, item));
  }

  function handleRemovePage(pageId) {
    setPages((prev) => removeChannelPage(window.localStorage, actorId, serverId, channel.id, prev, pageId));
    if (activeTab === pageId) setActiveTab('chat');
  }

  function handleUnavailable() {
    purgeChannelPages(window.localStorage, actorId, serverId, channel.id);
    onChannelUnavailable?.();
  }

  const activePage = pages.find((p) => p.id === activeTab) || null;
  const activeFeatureLabel = activePage
    ? `${activePage.icon} ${activePage.title}`
    : activeTab === 'settings'
      ? '⚙️ Cài đặt & Quyền'
      : null;

  return (
    <div className="channel-detail-shell">
      <header className="channel-room-header">
        <div className="channel-room-header__identity">
          <span className="channel-room-hash" aria-hidden="true">
            {channel.kind === 'text' ? '#' : '🔊'}
          </span>
          <div className="chat-header__title-line">
            <h2 title={channel.name}>{channel.name}</h2>
            {channel.kind === 'text' && <ConnectionIndicator className="channel-chat-status" state={connectionState} />}
          </div>
          <span className="channel-room-divider" aria-hidden="true" />
          <p className="community-description channel-room-topic">
            {channel.topic || 'Chưa có chủ đề.'}
          </p>
        </div>

        <div className="channel-room-header__actions">
          {activeFeatureLabel && (
            <>
              <span className="channel-active-feature-pill">{activeFeatureLabel}</span>
              <button
                type="button"
                className="btn btn--secondary btn-sm channel-return-chat-btn"
                onClick={() => setActiveTab('chat')}
              >
                ← Trò chuyện
              </button>
            </>
          )}
          <button
            type="button"
            className={`channel-burger-btn${showBurger ? ' is-open' : ''}`}
            onClick={() => setShowBurger(true)}
            aria-label="Menu chức năng phòng"
            title="Tìm và thêm chức năng cho phòng chat"
          >
            <span aria-hidden="true">☰</span>
          </button>
        </div>
      </header>

      <div className="channel-tab-stage channel-tab-stage--chat" hidden={activeTab !== 'chat'}>
        <ChannelChat
          actorId={actorId}
          author={author}
          serverId={serverId}
          membershipId={membershipId}
          channel={channel}
          spacesRef={chatSpacesRef}
          onOpenProfile={onOpenProfile}
          notify={notify}
          onConnectionState={setConnectionState}
          onChannelUnavailable={handleUnavailable}
        />
      </div>

      {activePage && (
        <div className="channel-tab-stage channel-tab-stage--scroll is-animated" key={activePage.id}>
          <ChannelPageView
            page={activePage}
            onUpdatePage={handleUpdatePage}
            onToggleChecklist={handleToggleChecklist}
            onAddChecklist={handleAddChecklist}
            onAddResource={handleAddResource}
            onRemovePage={handleRemovePage}
          />
        </div>
      )}

      {hasSettings && activeTab === 'settings' && (
        <div className="channel-tab-stage channel-tab-stage--scroll channel-settings-stage is-animated">
          {canEdit && (
            <div className="channel-settings-card">
              <div className="channel-settings-card__head">
                <div>
                  <h3>Thông tin phòng</h3>
                  <p className="community-help">Cập nhật tên hiển thị và chủ đề mô tả của phòng.</p>
                </div>
                <button
                  className="btn btn--secondary btn-sm"
                  disabled={!allowed}
                  type="button"
                  onClick={() => setEditing((value) => !value)}
                >
                  {editing ? 'Hủy sửa thông tin' : 'Sửa thông tin phòng'}
                </button>
              </div>

              {editing && (
                <form className="community-channel-editor" onSubmit={edit} noValidate>
                  <label htmlFor="community-channel-edit-name">Tên phòng</label>
                  <input
                    id="community-channel-edit-name"
                    disabled={!allowed}
                    value={name}
                    onChange={(event) => setName(event.target.value)}
                  />
                  {errors.name && <p role="alert" className="channel-field-error">{errors.name.join(' ')}</p>}

                  <label htmlFor="community-channel-edit-topic">Chủ đề</label>
                  <textarea
                    id="community-channel-edit-topic"
                    disabled={!allowed}
                    value={topic}
                    onChange={(event) => setTopic(event.target.value)}
                  />
                  {errors.topic && <p role="alert" className="channel-field-error">{errors.topic.join(' ')}</p>}

                  <button className="btn btn--primary" disabled={!allowed} type="submit">
                    Lưu thông tin phòng
                  </button>
                </form>
              )}
              {channel.kind === 'text' && (
                <div className="channel-settings-delete">
                  {confirmDelete ? <>
                    <p>Xóa phòng “{channel.name}” cho toàn bộ thành viên?</p>
                    <div className="channel-settings-actions">
                      <button className="btn btn--danger" type="button" disabled={!allowed} onClick={onDelete}>Xác nhận xóa phòng</button>
                      <button className="btn btn--secondary" type="button" onClick={() => setConfirmDelete(false)}>Hủy</button>
                    </div>
                  </> : <button className="btn btn--danger" type="button" disabled={!allowed}
                    onClick={() => setConfirmDelete(true)}>Xóa phòng</button>}
                </div>
              )}
            </div>
          )}

          {acl && (
            <form className="community-access-editor channel-settings-card" onSubmit={access}>
              <div className="channel-settings-card__head">
                <div>
                  <h2>Quyền xem phòng</h2>
                  <p className="community-help">
                    Từ chối giữa các vai trò thắng; ngoại lệ cá nhân áp dụng sau cùng. Chủ sở hữu vẫn xem được khi đủ điều kiện tài khoản.
                  </p>
                </div>
              </div>

              <label htmlFor="community-channel-default-view">Quyền xem mặc định</label>
              <select
                id="community-channel-default-view"
                value={defaultView}
                onChange={(event) => setDefaultView(event.target.value)}
                disabled={!allowed}
              >
                <option value="allow">Cho phép mọi thành viên</option>
                <option value="deny">Giới hạn</option>
              </select>

              <fieldset disabled={!allowed}>
                <legend>Ngoại lệ vai trò</legend>
                {roles.map((role) => (
                  <label className="community-access-choice" key={role.id}>
                    {role.name}
                    <select
                      aria-label={`Quyền xem của vai trò ${role.name}`}
                      value={roleEffects[role.id] || 'inherit'}
                      onChange={(event) => setRoleEffects((old) => ({ ...old, [role.id]: event.target.value }))}
                    >
                      <option value="inherit">Kế thừa</option>
                      <option value="allow">Cho phép</option>
                      <option value="deny">Từ chối</option>
                    </select>
                  </label>
                ))}
              </fieldset>

              <fieldset disabled={!allowed}>
                <legend>Ngoại lệ thành viên</legend>
                {memberEffects.map((entry) => (
                  <div className="community-access-choice" key={entry.userId}>
                    <label>
                      {label(entry.userId)}
                      <select
                        aria-label={`Quyền xem của thành viên ${label(entry.userId)}`}
                        value={entry.effect}
                        onChange={(event) =>
                          setMemberEffects((old) =>
                            old.map((item) => (item.userId === entry.userId ? { ...item, effect: event.target.value } : item)),
                          )}
                      >
                        <option value="allow">Cho phép</option>
                        <option value="deny">Từ chối</option>
                      </select>
                    </label>
                    <button
                      className="btn btn--secondary btn-sm"
                      type="button"
                      aria-label={`Gỡ ngoại lệ ${label(entry.userId)}`}
                      onClick={() => setMemberEffects((old) => old.filter((item) => item.userId !== entry.userId))}
                    >
                      Gỡ ngoại lệ
                    </button>
                  </div>
                ))}

                <label htmlFor="community-channel-member-choice">Thành viên thêm ngoại lệ</label>
                <div className="channel-member-override-row">
                  <select
                    id="community-channel-member-choice"
                    value={memberChoice}
                    onChange={(event) => setMemberChoice(event.target.value)}
                  >
                    <option value="">Chọn thành viên</option>
                    {members
                      .filter((member) => !memberEffects.some((entry) => entry.userId === member.membership.userId))
                      .map((member) => (
                        <option key={member.membership.userId} value={member.membership.userId} disabled={!member.user}>
                          {label(member.membership.userId)}
                        </option>
                      ))}
                  </select>
                  <button className="btn btn--secondary" type="button" disabled={!memberChoice} onClick={addMember}>
                    Thêm ngoại lệ
                  </button>
                </div>
              </fieldset>

              <div className="channel-settings-actions">
                {detail.nextCursor && (
                  <button className="btn btn--secondary" type="button" onClick={onMoreMembers} disabled={!allowed}>
                    Xem thêm thành viên
                  </button>
                )}
                <button className="btn btn--primary" type="submit" disabled={!allowed}>
                  Lưu quyền xem
                </button>
              </div>
            </form>
          )}
        </div>
      )}

      {showBurger && (
        <ChannelBurgerDrawer
          channelName={channel.name}
          activeView={activeTab}
          pages={pages}
          hasSettings={hasSettings}
          canCreateChannel={Boolean(canEdit)}
          onSelectView={setActiveTab}
          onAddTemplatePage={handleAddTemplatePage}
          onQuickCreateChannel={onQuickCreateChannel}
          onOpenDiscordPacks={onOpenDiscordPacks}
          onClose={() => setShowBurger(false)}
        />
      )}
    </div>
  );
}
