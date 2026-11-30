import React, { useCallback, useEffect, useRef, useState } from 'react';
import { api } from '../api.js';
import { getServer } from './api.js';
import { operationId } from './pendingCreate.js';
import { readPendingAdmission, savePendingAdmission, clearPendingAdmission } from './pendingAdmission.js';
import { AdmissionList } from './AdmissionList.jsx';
import { useAdmissionAction } from './useAdmissionAction.js';
import { updateServer, updateJoinMode, listJoinRequests, decideJoinRequest, listInvites, createInvite, copyInvite,
  revokeInvite, listMemberInvitations, createMemberInvitation, decideMemberInvitation,
  admissionStatuses, admissionReasons, invitationAvailability } from './admissionApi.js';

const date = value => value ? new Date(value).toLocaleString('vi-VN') : 'Không hết hạn';
function Status({ item }) {
  return <p>{admissionStatuses[item.status] || item.status}{item.reason && <> · {admissionReasons[item.reason] || item.reason}</>}</p>;
}

export function CommunityAdmission({ actorId, serverId, onBack }) {
  const [state, setState] = useState({ loading: true });
  const [revision, setRevision] = useState(0);
  const [form, setForm] = useState({ name: '', description: '', visibility: 'public', joinMode: 'immediate' });
  const action = useAdmissionAction();
  const reader = useRef(null);
  const reload = useCallback(async () => {
    reader.current?.abort(); const controller = new AbortController(); reader.current = controller;
    setState({ loading: true });
    try {
      const server = await getServer(actorId, serverId, controller.signal);
      if (controller.signal.aborted) return;
      setState({ server, loading: false });
      setForm({ name: server.name, description: server.description || '', visibility: server.visibility, joinMode: server.joinMode });
      setRevision(value => value + 1); action.reconciled();
    } catch (error) { if (!controller.signal.aborted) setState({ error, loading: false }); }
  }, [actorId, serverId]);
  useEffect(() => { reload(); return () => reader.current?.abort(); }, [reload]);
  const server = state.server;
  const owner = server?.ownerUserId === actorId;
  const has = permission => Boolean(owner || server?.effectivePermissions?.includes(permission));
  const epoch = server?.myMembership?.membershipId;
  const disabled = state.loading || action.busy || action.uncertain || !epoch;
  const requestLoader = useCallback(options => listJoinRequests(actorId, serverId, options), [actorId, serverId]);
  const change = field => event => setForm(previous => ({ ...previous, [field]: event.target.value }));
  return <main className="community-stage admission-page">
    <div className="community-actions"><button className="btn btn--secondary" onClick={onBack}>← Chi tiết cộng đồng</button>
      <button className="btn btn--secondary" disabled={state.loading || action.busy} onClick={reload}>Tải lại và kiểm tra kết quả</button></div>
    <h1>Thiết lập và tiếp nhận thành viên</h1>
    {state.loading && <p role="status">Đang tải quyền hiện tại…</p>}
    {state.error && <p role="alert">Không thể quản lý cộng đồng. {state.error.message}</p>}
    {action.message && <p role="status">{action.message}</p>}
    {server && <>
      <h2>{server.name}</h2>
      {owner && <form className="community-section admission-form" onSubmit={event => {
        event.preventDefault();
        if (form.visibility === 'private' && server.visibility === 'public'
          && !window.confirm('Chuyển sang riêng tư sẽ hủy tất cả yêu cầu tham gia đang chờ. Tiếp tục?')) return;
        action.perform(signal => updateServer(actorId, serverId, { expectedVersion: server.version,
          name: form.name, description: form.description || null, visibility: form.visibility }, signal, epoch), reload);
      }}>
        <h2>Thông tin cộng đồng</h2><p>Chỉ chủ sở hữu được sửa thông tin và phạm vi hiển thị.</p>
        <label>Tên cộng đồng<input required minLength={2} maxLength={100} value={form.name} onChange={change('name')} disabled={disabled} /></label>
        <label>Mô tả<textarea maxLength={1000} value={form.description} onChange={change('description')} disabled={disabled} /></label>
        <label>Phạm vi hiển thị<select value={form.visibility} onChange={change('visibility')} disabled={disabled}>
          <option value="public">Công khai</option><option value="private">Riêng tư</option></select></label>
        <button className="btn btn--primary" disabled={disabled}>Lưu thông tin</button>
      </form>}
      {has('manage_join_mode') && <form className="community-section admission-form" onSubmit={event => {
        event.preventDefault(); action.perform(signal => updateJoinMode(actorId, serverId,
          { expectedVersion: server.version, joinMode: form.joinMode }, signal, epoch), reload);
      }}><h2>Cách tham gia</h2><label>Chế độ tham gia<select aria-label="Chế độ tham gia" value={form.joinMode} onChange={change('joinMode')} disabled={disabled}>
        <option value="immediate">Tham gia ngay</option><option value="approval">Cần người quản lý duyệt</option></select></label>
        <p>Cộng đồng riêng tư yêu cầu lời mời. Đổi chế độ không tự duyệt các yêu cầu đang chờ.</p>
        <button className="btn btn--primary" disabled={disabled}>Lưu cách tham gia</button></form>}
      {has('review_join_requests') && <AdmissionList title="Yêu cầu tham gia" load={requestLoader} revision={revision} statusFilter>
        {request => <><p>Người gửi: <code>{request.userId}</code></p><Status item={request} /><p>Gửi lúc {date(request.createdAt)}</p>
          {request.status === 'pending' && <div className="community-actions">
            <button className="btn btn--primary" disabled={disabled || server.visibility !== 'public'} onClick={() => action.perform(
              signal => decideJoinRequest(actorId, serverId, request, 'approve', signal, epoch), reload)}>Duyệt</button>
            <button className="btn btn--secondary" disabled={disabled} onClick={() => action.perform(
              signal => decideJoinRequest(actorId, serverId, request, 'reject', signal, epoch), reload)}>Từ chối yêu cầu</button>
          </div>}</>}
      </AdmissionList>}
      {has('manage_invites') && <InvitationManagement key={serverId} actorId={actorId} server={server} revision={revision} />}
      {!owner && !['manage_join_mode', 'review_join_requests', 'manage_invites'].some(has) && <p>Bạn chưa được cấp quyền quản lý phần này.</p>}
    </>}
  </main>;
}

function InvitationManagement({ actorId, server, revision }) {
  const serverId = server.id, epoch = server.myMembership.membershipId;
  const [expires, setExpires] = useState('604800'), [maxUses, setMaxUses] = useState('');
  const [localRevision, setLocalRevision] = useState(0), [link, setLink] = useState('');
  const [notice, setNotice] = useState('');
  const [pending, setPending] = useState(() => {
    try { return { link: readPendingAdmission(window.sessionStorage, actorId, serverId, 'link'), member: readPendingAdmission(window.sessionStorage, actorId, serverId, 'member') }; }
    catch (error) { return { error }; }
  });
  const action = useAdmissionAction();
  const disabled = action.busy || action.uncertain || Boolean(pending.error);
  const [search, setSearch] = useState(''), [users, setUsers] = useState([]), [recipient, setRecipient] = useState(null), [searchBusy, setSearchBusy] = useState(false);
  const reader = useRef(null);
  useEffect(() => () => reader.current?.abort(), []);
  useEffect(() => { setLink(''); }, [revision]);
  const linkLoader = useCallback(options => listInvites(actorId, serverId, options), [actorId, serverId]);
  const memberLoader = useCallback(options => listMemberInvitations(actorId, serverId, options), [actorId, serverId]);
  function refresh() { setLocalRevision(value => value + 1); }
  function remember(kind, body) {
    savePendingAdmission(window.sessionStorage, actorId, serverId, kind, body);
    setPending(previous => ({ ...previous, [kind]: body })); return body;
  }
  function forget(kind) {
    clearPendingAdmission(window.sessionStorage, actorId, serverId, kind);
    setPending(previous => ({ ...previous, [kind]: null }));
  }
  function issue(kind) {
    let body;
    try {
      body = pending[kind] || remember(kind, kind === 'link'
        ? { clientOperationId: operationId(window.crypto), expiresInSeconds: expires === 'none' ? null : Number(expires), maxUses: maxUses === '' ? null : Number(maxUses) }
        : { clientOperationId: operationId(window.crypto), recipientUserId: recipient?.id });
    } catch (error) { setNotice(error.message); return; }
    const create = kind === 'link' ? createInvite : createMemberInvitation;
    action.perform(async signal => {
      try { return await create(actorId, serverId, body, signal, epoch); }
      catch (error) { if (error.status === 400) forget(kind); throw error; }
    }, result => {
      forget(kind); if (kind === 'link') setLink(result.inviteUrl || '');
      else { setRecipient(null); setUsers([]); setSearch(''); }
      refresh();
    }, { retry: Boolean(pending[kind]) });
  }
  async function searchRecipients(event) {
    event.preventDefault(); reader.current?.abort(); const controller = new AbortController(); reader.current = controller;
    setSearchBusy(true); setUsers([]); setRecipient(null); setNotice('');
    try {
      const result = await api(`/users/search?${new URLSearchParams({ q: search, limit: '20' })}`, { actorId, signal: controller.signal });
      if (!controller.signal.aborted) { setUsers(result.items.filter(user => user.id !== actorId)); if (!result.items.length) setNotice('Không tìm thấy người dùng.'); }
    } catch (error) { if (!controller.signal.aborted) setNotice(error.message); }
    finally { if (!controller.signal.aborted) setSearchBusy(false); }
  }
  async function showLink(invite) {
    action.perform(signal => copyInvite(actorId, serverId, invite.id, signal), async value => {
      setLink(value.inviteUrl);
      try { await navigator.clipboard.writeText(value.inviteUrl); setNotice('Đã sao chép link mời.'); }
      catch { setNotice('Chọn và sao chép đường dẫn bên dưới.'); }
    });
  }
  return <>
    <section className="community-section admission-form"><h2>Tạo link mời</h2>
      <p>Link dùng được cho cộng đồng công khai và riêng tư, bỏ qua bước xin duyệt.</p>
      {pending.error && <p role="alert">{pending.error.message}</p>}
      {notice && <p role="status">{notice}</p>}{action.message && <p role="status">{action.message}</p>}
      <form className="admission-form" onSubmit={event => { event.preventDefault(); issue('link'); }}>
        <label>Hạn dùng<select value={expires} disabled={disabled || Boolean(pending.link)} onChange={event => setExpires(event.target.value)}>
          <option value="3600">1 giờ</option><option value="86400">1 ngày</option><option value="604800">7 ngày</option><option value="none">Không hết hạn</option></select></label>
        <label>Số lượt tối đa (để trống nếu không giới hạn)<input type="number" min="1" max="2147483647" step="1" value={maxUses}
          disabled={disabled || Boolean(pending.link)} onChange={event => setMaxUses(event.target.value)} /></label>
        {pending.link && <p>Đang giữ yêu cầu cũ: {pending.link.expiresInSeconds === null ? 'không hết hạn' : `${pending.link.expiresInSeconds / 3600} giờ`}; {pending.link.maxUses ?? 'không giới hạn'} lượt.</p>}
        <button className="btn btn--primary" disabled={action.busy || Boolean(pending.error) || action.uncertain && !pending.link}>{pending.link ? 'Thử lại yêu cầu tạo link' : 'Tạo link mời'}</button>
      </form>
      {link && <label>Đường dẫn mời (chỉ hiển thị trong phiên này)<input aria-label="Đường dẫn mời" readOnly value={link} onFocus={event => event.target.select()} /></label>}
    </section>
    <AdmissionList title="Link mời" load={linkLoader} revision={`${revision}:${localRevision}`} onLoaded={action.reconciled}>
      {invite => <><p>{invitationAvailability(invite)} · Đã dùng {invite.useCount}/{invite.maxUses ?? '∞'} lượt</p><p>Hết hạn: {date(invite.expiresAt)}</p>
        <div className="community-actions"><button className="btn btn--secondary" disabled={disabled || invitationAvailability(invite) !== 'Còn hiệu lực'} onClick={() => showLink(invite)}>Sao chép link</button>
          {!invite.revokedAt && <button className="btn btn--secondary" disabled={disabled} onClick={() => {
            if (window.confirm('Thu hồi link này? Người đã tham gia vẫn là thành viên.')) action.perform(signal => revokeInvite(actorId, serverId, invite, signal, epoch), () => { setLink(''); refresh(); });
          }}>Thu hồi link</button>}</div></>}
    </AdmissionList>
    {(server.visibility === 'private' || pending.member) && <section className="community-section admission-form"><h2>Mời đích danh</h2><p>Lời mời có hạn 7 ngày; người nhận phải đồng ý mới tham gia.</p>
      <form className="admission-form" onSubmit={searchRecipients}><label>Tìm tài khoản<input required minLength={2} maxLength={64} value={search} onChange={event => setSearch(event.target.value)} disabled={disabled || Boolean(pending.member)} /></label>
        <button className="btn btn--secondary" disabled={disabled || searchBusy || Boolean(pending.member)}>Tìm người nhận</button></form>
      <div className="community-actions">{users.map(user => <button key={user.id} className="btn btn--secondary" aria-pressed={recipient?.id === user.id} disabled={disabled}
        onClick={() => setRecipient(user)}>{user.displayName || user.username} (@{user.username})</button>)}</div>
      {recipient && <p>Người nhận: {recipient.displayName || recipient.username}</p>}
      {pending.member && <p>Đang giữ yêu cầu mời tài khoản {pending.member.recipientUserId}.</p>}
      <button className="btn btn--primary" disabled={action.busy || Boolean(pending.error) || !pending.member && (action.uncertain || !recipient)} onClick={() => issue('member')}>
        {pending.member ? 'Thử lại yêu cầu mời đích danh' : 'Gửi lời mời đích danh'}</button>
    </section>}
    <AdmissionList title="Lời mời đã gửi" load={memberLoader} revision={`${revision}:${localRevision}`} statusFilter>
      {invitation => <><p>Người nhận: <code>{invitation.recipientUserId}</code></p><Status item={invitation} /><p>Hết hạn: {date(invitation.expiresAt)}</p>
        {invitation.status === 'pending' && <button className="btn btn--secondary" disabled={disabled} onClick={() => action.perform(
          signal => decideMemberInvitation(actorId, serverId, invitation, 'cancel', signal, epoch), refresh)}>Hủy lời mời</button>}</>}
    </AdmissionList>
  </>;
}

export function CommunityInvitations({ actorId, onBack, onSelect }) {
  const [revision, setRevision] = useState(0);
  const action = useAdmissionAction();
  const load = useCallback(options => listMemberInvitations(actorId, null, options), [actorId]);
  return <main className="community-stage"><button className="btn btn--secondary" onClick={onBack}>← Cộng đồng của tôi</button>
    <h1>Hộp lời mời cộng đồng</h1>{action.message && <p role="status">{action.message}</p>}
    <AdmissionList title="Lời mời của tôi" load={load} revision={revision} statusFilter onLoaded={action.reconciled}>
      {invitation => <><h3>{invitation.server.name}</h3><p>{invitation.server.description}</p><Status item={invitation} /><p>Hết hạn: {date(invitation.expiresAt)}</p>
        {invitation.status === 'pending' && <div className="community-actions">
          <button className="btn btn--primary" disabled={action.busy || action.uncertain} onClick={() => action.perform(
            signal => decideMemberInvitation(actorId, null, invitation, 'accept', signal), () => { setRevision(n => n + 1); onSelect(invitation.server.id); })}>Nhận lời mời</button>
          <button className="btn btn--secondary" disabled={action.busy || action.uncertain} onClick={() => action.perform(
            signal => decideMemberInvitation(actorId, null, invitation, 'reject', signal), () => setRevision(n => n + 1))}>Từ chối lời mời</button>
        </div>}
        {invitation.status === 'accepted' && <button className="btn btn--secondary" onClick={() => onSelect(invitation.server.id)}>Xem cộng đồng</button>}</>}
    </AdmissionList>
  </main>;
}
