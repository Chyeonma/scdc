import React, { useCallback, useEffect, useRef, useState } from 'react';
import { AuthScreen } from '../components/AuthScreen.jsx';
import { getOwnMembership } from './api.js';
import { previewInvite, joinInvite } from './admissionApi.js';
import { useAdmissionAction } from './useAdmissionAction.js';

function SignedInInvitation({ actorId, link, onLeave }) {
  const [state, setState] = useState({ loading: true });
  const [membership, setMembership] = useState(null);
  const action = useAdmissionAction(), reader = useRef(null), preview = useRef(null);
  const reload = useCallback(async () => {
    reader.current?.abort(); const controller = new AbortController(); reader.current = controller;
    setState(previous => ({ ...previous, loading: true, error: null }));
    try {
      // Reconcile a lost join response even if its final use exhausted the link.
      if (preview.current) {
        try {
          const own = await getOwnMembership(actorId, preview.current.server.id, controller.signal);
          if (!controller.signal.aborted && own.status === 'active') {
            setMembership(own); setState({ preview: preview.current, loading: false }); action.reconciled(); return;
          }
        } catch (error) { if (error.status !== 404) throw error; }
      }
      const value = await previewInvite(actorId, link.token, controller.signal);
      if (!controller.signal.aborted) { preview.current = value; setState({ preview: value, loading: false }); action.reconciled(); }
    } catch (error) { if (!controller.signal.aborted) setState({ error, loading: false }); }
  }, [actorId, link]);
  useEffect(() => { reload(); return () => reader.current?.abort(); }, [reload]);
  return <main className="community-stage invitation-landing"><h1>Lời mời tham gia cộng đồng</h1>
    {state.loading && <p role="status">Đang kiểm tra lời mời…</p>}
    {state.error && <p role="alert">{state.error.status === 404 || ['INVITE_INVALID', 'INVITE_EXHAUSTED'].includes(state.error.problem?.errorCode)
      ? 'Link không hợp lệ, đã hết hạn, hết lượt hoặc bị thu hồi.' : state.error.message}</p>}
    {state.preview && <><h2>{state.preview.server.name}</h2><p>{state.preview.server.description}</p>
      <p>Hết hạn: {state.preview.expiresAt ? new Date(state.preview.expiresAt).toLocaleString('vi-VN') : 'Không hết hạn'} · Lượt còn lúc xem trước: {state.preview.remainingUses ?? 'Không giới hạn'}</p>
      <p>Xem lời mời chưa làm bạn trở thành thành viên và không giữ trước lượt tham gia.</p>
      {!membership && <button className="btn btn--primary" disabled={state.loading || action.busy || action.uncertain} onClick={() => action.perform(
        signal => joinInvite(actorId, link.token, signal), value => setMembership(value))}>Đồng ý tham gia</button>}
    </>}
    {action.message && <p role="status">{action.message}</p>}
    {membership && <><p role="status">Bạn đang là thành viên.</p><button className="btn btn--primary" onClick={() => onLeave(membership.serverId)}>Mở cộng đồng</button></>}
    <div className="community-actions"><button className="btn btn--secondary" onClick={reload} disabled={state.loading || action.busy}>Kiểm tra kết quả lời mời</button>
      <button className="btn btn--secondary" onClick={() => onLeave()}>Về ứng dụng</button></div>
  </main>;
}

export function InvitationLanding({ session, link, onLeave }) {
  if (!link.token) return <main className="community-stage"><h1>Link mời không hợp lệ</h1><p>Mở lại đường dẫn đầy đủ do người mời gửi.</p>
    <button className="btn btn--secondary" onClick={() => onLeave()}>Về ứng dụng</button></main>;
  if (!session) return <><p className="invitation-signin">Đăng nhập để xem và nhận lời mời. Sau đó bạn có thể chọn tham gia.</p><AuthScreen /></>;
  return <SignedInInvitation key={session.user.id} actorId={session.user.id} link={link} onLeave={onLeave} />;
}
