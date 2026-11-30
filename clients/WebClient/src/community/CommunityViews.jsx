import React, { useEffect, useRef, useState } from 'react';
import { getServer, getOwnMembership, joinServer } from './api.js';
import { myJoinRequest, decideJoinRequest, admissionStatuses, admissionReasons } from './admissionApi.js';
import { permissionLabels } from './permissionConfig.js';
import { initials } from '../components/ServerRail.jsx';

export { permissionLabels } from './permissionConfig.js';
function Badges({ server }) {
  return <div className="community-badges">
    <span>{server.visibility === 'private' ? 'Riêng tư' : 'Công khai'}</span>
    {server.visibility === 'public' && <span>{server.joinMode === 'approval' ? 'Chờ duyệt tham gia' : 'Tham gia ngay'}</span>}
  </div>;
}
export function CommunityCard({ server, onSelect }) {
  return <article className="community-card">
    <div className="community-card__identity">
      <span className="community-emblem" aria-hidden="true">{initials(server.name)}</span>
      <div><h2>{server.name}</h2><Badges server={server} /></div>
    </div>
    <p className="community-description">{server.description || 'Chưa có mô tả.'}</p>
    <button className="btn btn--secondary community-card__open" onClick={() => onSelect(server.id)}
      aria-label={`Xem ${server.name}`}>Xem cộng đồng <span aria-hidden="true">→</span></button>
  </article>;
}

export function CommunityList({ list, onSelect, onCreate, onDiscover, onInvitations }) {
  return <main className="community-stage" aria-busy={list.loading}>
    <header className="community-heading">
      <div><h1>Cộng đồng của tôi</h1><p>Các cộng đồng bạn đang tham gia.</p></div>
      <div className="community-actions">
        <button className="btn btn--secondary" onClick={onInvitations}>Hộp lời mời</button>
        <button className="btn btn--secondary community-discover-shortcut" onClick={onDiscover}>Khám phá cộng đồng</button>
        <button className="btn btn--secondary" onClick={list.reload} disabled={list.loading}>Tải lại danh sách</button>
        <button className="btn btn--primary" onClick={onCreate}>Tạo cộng đồng</button>
      </div>
    </header>
    {list.loading && <p role="status">Đang tải cộng đồng…</p>}
    {list.error && <div className="community-notice" role="alert">
      <p>Không tải được danh sách. {list.error.message}</p>
      <button className="btn btn--secondary" onClick={list.reload}>Tải lại từ đầu</button>
    </div>}
    {!list.loading && !list.error && !list.items.length && <div className="community-empty">
      <span aria-hidden="true">◎</span><h2>Bạn chưa tham gia cộng đồng nào</h2>
      <p>Khám phá cộng đồng công khai hoặc tạo không gian của bạn.</p>
      <button className="btn btn--primary" onClick={onCreate}>Tạo cộng đồng đầu tiên</button>
    </div>}
    <div className="community-grid">
      {list.items.map(server => <CommunityCard key={server.id} server={server} onSelect={onSelect} />)}
    </div>
    {list.nextCursor && <button className="btn btn--secondary community-more" onClick={list.loadMore} disabled={list.loading}>Xem thêm cộng đồng</button>}
  </main>;
}

export function CommunityDetail({ actorId, serverId, onBack, onJoined, onManage, onChannels, onSettings, backLabel = '← Cộng đồng của tôi' }) {
  const [attempt, setAttempt] = useState(0);
  const [state, setState] = useState({ loading: true });
  const [join, setJoin] = useState({ busy: false, uncertain: false, error: null });
  const mutation = useRef(null);
  const reconciling = useRef(false);
  useEffect(() => {
    const controller = new AbortController();
    setState({ loading: true });
    async function load() {
      let server = null;
      let request = null;
      try {
        try { request = (await myJoinRequest(actorId, serverId, controller.signal)).request; }
        catch (error) { if (error.status !== 404) throw error; }
        server = await getServer(actorId, serverId, controller.signal);
        let membership = server.myMembership;
        if (!membership) {
          try { membership = await getOwnMembership(actorId, serverId, controller.signal); }
          catch (error) { if (error.status !== 404) throw error; }
        }
        if (!controller.signal.aborted) {
          setState({ server, membership, request, loading: false });
          if (reconciling.current) {
            reconciling.current = false;
            setJoin({ busy: false, uncertain: false, error: null });
            if (membership?.status === 'active') onJoined?.();
          }
        }
      } catch (error) {
        if (controller.signal.aborted) return;
        if (error.status === 404) {
          try {
            const membership = await getOwnMembership(actorId, serverId, controller.signal);
            if (!controller.signal.aborted) {
              setState({ membership, request, unavailable: true, loading: false });
              reconciling.current = false;
              setJoin({ busy: false, uncertain: false, error: null });
            }
            return;
          } catch (membershipError) {
            if (controller.signal.aborted) return;
            if (membershipError.status !== 404) error = membershipError;
          }
        }
        if (!controller.signal.aborted) {
          setState({ error, request, loading: false });
          if (reconciling.current && error.status === 404) {
            reconciling.current = false; setJoin({ busy: false, uncertain: false, error: null });
          }
        }
      }
    }
    load();
    return () => { controller.abort(); mutation.current?.abort(); };
  }, [actorId, serverId, attempt, onJoined]);
  const { server, membership, loading, error } = state;
  const isDetail = server?.myMembership != null;
  const canJoin = !loading && !error && server?.visibility === 'public' && membership?.status !== 'active' && state.request?.status !== 'pending';
  function reload() {
    setState({ loading: true });
    setAttempt((value) => value + 1);
  }
  async function participate(cancel = false) {
    if ((!canJoin && !cancel) || join.busy || join.uncertain || mutation.current && !mutation.current.signal.aborted) return;
    const controller = new AbortController();
    mutation.current = controller;
    let timedOut = false;
    const timeout = setTimeout(() => { timedOut = true; controller.abort(); }, 15000);
    setJoin({ busy: true, uncertain: false, error: null });
    try {
      if (cancel) await decideJoinRequest(actorId, serverId, state.request, 'cancel', controller.signal);
      else await joinServer(actorId, serverId, controller.signal);
      if (controller.signal.aborted) return;
      reconciling.current = true;
      setJoin({ busy: false, uncertain: true, error: null });
      reload();
    } catch (failure) {
      if (controller.signal.aborted && !timedOut) return;
      reconciling.current = true;
      setJoin({ busy: false, uncertain: true, error: failure });
      // A known state conflict reloads only reads; an unclear result waits for explicit reconciliation.
      if (failure.status === 404 || failure.status === 409) reload();
    } finally {
      clearTimeout(timeout);
      if (mutation.current === controller) mutation.current = null;
    }
  }
  return <main className="community-stage" aria-busy={loading}>
    <div className="community-actions">
      <button className="btn btn--secondary" onClick={onBack}>{backLabel}</button>
      <button className="btn btn--secondary" onClick={reload} disabled={loading || join.busy}>Tải lại chi tiết</button>
    </div>
    {loading && <p role="status">Đang tải chi tiết…</p>}
    {error && <div className="community-notice" role="alert">
      <h1>{error.status === 404 ? 'Không thể xem cộng đồng này' : 'Không tải được cộng đồng'}</h1>
      <p>{error.status === 404 ? 'Cộng đồng không tồn tại hoặc bạn không có quyền xem.' : error.message}</p>
    </div>}
    {state.unavailable && <div className="community-notice"><h1>Không thể xem cộng đồng này</h1><p>Bạn không có quyền xem thông tin cộng đồng.</p></div>}
    {join.uncertain && !loading && <div className="community-notice" role="alert">
      <p>Chưa xác nhận được kết quả tham gia. Hãy kiểm tra tư cách hiện tại trước khi thử lại.</p>
      <button className="btn btn--secondary" onClick={reload}>Kiểm tra kết quả</button>
    </div>}
    {!loading && state.request && membership?.status !== 'active' && <section className="community-section">
      <h2>Yêu cầu tham gia của bạn</h2><p>{admissionStatuses[state.request.status]}</p>
      {state.request.reason && <p>{admissionReasons[state.request.reason] || state.request.reason}</p>}
      {state.request.status === 'pending' && <button className="btn btn--secondary" disabled={join.busy || join.uncertain} onClick={() => participate(true)}>Hủy yêu cầu tham gia</button>}
    </section>}
    {server && <>
      <header className="community-heading">
        <div className="community-card__identity">
          <span className="community-emblem community-emblem--large" aria-hidden="true">{initials(server.name)}</span>
          <div><h1>{server.name}</h1><Badges server={server} /></div>
        </div>
      </header>
      <section className="community-section"><h2>Giới thiệu</h2><p className="community-description">{server.description || 'Chưa có mô tả.'}</p></section>
    </>}
    {!loading && !error && <section className="community-section">
      <h2>Tư cách của bạn</h2>
      <p>{membership?.status === 'active' ? 'Đang tham gia' : membership?.status === 'left' ? 'Đã rời cộng đồng' : 'Bạn chưa tham gia cộng đồng này.'}</p>
      {canJoin && !join.uncertain && <button className="btn btn--primary" onClick={() => participate()} disabled={join.busy}>
        {join.busy ? 'Đang tham gia…' : server.joinMode === 'approval' ? 'Gửi yêu cầu tham gia' : 'Tham gia cộng đồng'}
      </button>}
      {server?.visibility === 'public' && server.joinMode === 'approval' && membership?.status !== 'active' &&
        <p>Cộng đồng này cần duyệt yêu cầu trước khi bạn trở thành thành viên.</p>}
      {membership && <p>Tham gia từ {new Date(membership.joinedAt).toLocaleDateString('vi-VN')}</p>}
      {isDetail && <>
        <p>{server.ownerUserId === actorId ? 'Bạn là chủ sở hữu.' : 'Bạn là thành viên.'}</p>
        <button className="btn btn--secondary" onClick={onChannels}>Xem phòng cộng đồng</button>
        {(server.ownerUserId === actorId || server.effectivePermissions.some(code => ['manage_join_mode', 'review_join_requests', 'manage_invites'].includes(code))) &&
          <button className="btn btn--secondary" onClick={onSettings}>Thiết lập và tiếp nhận thành viên</button>}
        {server.ownerUserId === actorId && <button className="btn btn--secondary" onClick={onManage}>Quản lý vai trò và thành viên</button>}
        <h3>Quyền quản lý hiện tại</h3>
        {server.effectivePermissions.length ? <ul>{server.effectivePermissions.map((code) =>
          <li key={code}>{permissionLabels[code] || 'Quyền quản lý khác'}</li>)}</ul> : <p>Bạn chưa được cấp quyền quản lý.</p>}
      </>}
    </section>}
  </main>;
}
