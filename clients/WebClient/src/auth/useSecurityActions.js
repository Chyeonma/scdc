import { useCallback, useRef, useState } from 'react';
import { changePassword, clearRevokedSessionIfCurrent, clearSessionIfCurrent, getRevocationStatus, getSessions, logoutAll, revokeSession, sessionStore } from '../api.js';

const operationId = value => /^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(value || '') ? value : null;

export function useSecurityActions({ actorId, notify, onAuthRequired }) {
  const [sessions, setSessions] = useState([]);
  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState('');
  const [busy, setBusy] = useState(false);
  const [pending, setPending] = useState(null);
  const [error, setError] = useState('');
  const lock = useRef(false), pendingRef = useRef(null), loadVersion = useRef(0);
  const remember = value => { pendingRef.current = value; setPending(value); };

  const loadSessions = useCallback(async () => {
    const version = ++loadVersion.current;
    setLoading(true); setLoadError('');
    try {
      const list = await getSessions({ actorId });
      if (!Array.isArray(list)) throw new Error('Invalid session list');
      if (version === loadVersion.current) setSessions(list);
      return list;
    } catch {
      if (version === loadVersion.current) setLoadError('Không tải được danh sách phiên. Hãy thử kiểm tra lại.');
      return null;
    } finally { if (version === loadVersion.current) setLoading(false); }
  }, [actorId]);

  async function complete(action) {
    const current = sessionStore.getSnapshot();
    if (current && current.user?.id !== actorId) return;
    if (action.kind === 'password' || action.kind === 'logout-all') clearSessionIfCurrent(action.original);
    else if (action.kind === 'revoke') clearRevokedSessionIfCurrent(action.sessionId, action.original);
    remember(null); setError('');
    const notice = action.kind === 'password' ? 'Mật khẩu đã được đổi.'
      : action.kind === 'logout-all' ? 'Các phiên trước đó đã được đăng xuất.' : 'Phiên đăng nhập đã kết thúc.';
    if (!sessionStore.getSnapshot()) onAuthRequired?.({ mode: 'login', notice: notice + ' Hãy đăng nhập lại.' });
    else { notify?.('success', notice); await loadSessions(); }
  }

  async function execute(kind, request, target = {}) {
    if (lock.current || pendingRef.current) return { state: 'blocked' };
    lock.current = true; setBusy(true); setError('');
    const action = { kind, ...target, original: sessionStore.getSnapshot() };
    try {
      await request(); await complete(action);
      return { state: 'completed' };
    } catch (err) {
      const current = sessionStore.getSnapshot();
      if (current && current.user?.id !== actorId) return { state: 'rejected' };
      if ([400, 401, 403, 404, 409, 429].includes(err.status)) {
        setError(err.message || 'Yêu cầu bị từ chối. Hãy kiểm tra lại.');
        return { state: 'rejected' };
      }
      remember({ ...action, phase: err.status === 202 ? 'pending' : 'uncertain', operationId: operationId(err.problem?.operationId) });
      return { state: err.status === 202 ? 'pending' : 'uncertain' };
    } finally { lock.current = false; setBusy(false); }
  }

  async function checkPending() {
    const action = pendingRef.current;
    if (!action || lock.current) return;
    lock.current = true; setBusy(true); setError('');
    try {
      if (action.operationId) {
        const status = await getRevocationStatus(action.operationId, { actorId });
        if (status.phase === 'committed') await complete(action);
        else if (status.phase !== 'fencing') setError('Chưa xác nhận yêu cầu đã hoàn tất. Hãy kiểm tra lại hoặc đăng xuất máy này.');
      } else if (action.kind === 'revoke') {
        const list = await loadSessions();
        if (list && !list.some(item => item.id === action.sessionId)) await complete(action);
        else setError('Chưa xác nhận phiên đã kết thúc. Không tự gửi lại yêu cầu thu hồi.');
      } else {
        setError('Chưa có đủ thông tin để xác nhận. Bạn có thể đăng xuất máy này và thử đăng nhập lại.');
      }
    } catch (err) {
      setError([401, 403].includes(err.status) ? 'Phiên này không còn quyền đối chiếu. Hãy đăng xuất máy này và đăng nhập lại.'
        : 'Chưa đối chiếu được kết quả. Hãy thử kiểm tra lại.');
    } finally { lock.current = false; setBusy(false); }
  }

  return { sessions, loading, loadError, busy, pending, error, loadSessions, checkPending,
    blocked: busy || Boolean(pending),
    changePassword: (current, next) => execute('password', () => changePassword(current, next, { actorId })),
    revoke: item => execute('revoke', () => revokeSession(item.id, { actorId }), { sessionId: item.id, isCurrent: item.isCurrent }),
    logoutAll: () => execute('logout-all', () => logoutAll({ actorId })),
  };
}
