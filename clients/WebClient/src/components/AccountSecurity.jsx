import React, { useState } from 'react';

export function SecurityOperationStatus({ security }) {
  return <>
    {security.pending && <section className="security-card" aria-label="Kết quả yêu cầu bảo mật">
      <div role="status">{security.pending.phase === 'pending' ? 'Yêu cầu đang được xử lý. Chưa xác nhận hoàn tất.'
        : 'Chưa xác định được kết quả yêu cầu. Không có yêu cầu nào được tự gửi lại.'}</div>
      <button className="btn btn--secondary" disabled={security.busy} onClick={security.checkPending}>
        {security.busy ? 'Đang kiểm tra...' : 'Kiểm tra kết quả'}
      </button>
    </section>}
    {security.error && <p className="auth-error-banner" role="alert">{security.error}</p>}
  </>;
}

export function PasswordSettings({ security }) {
  const [current, setCurrent] = useState(''), [next, setNext] = useState(''), [confirmation, setConfirmation] = useState('');
  const [error, setError] = useState('');
  async function submit(event) {
    event.preventDefault(); setError('');
    if (next !== confirmation) { setError('Mật khẩu xác nhận không khớp.'); return; }
    const result = await security.changePassword(current, next);
    if (result?.state !== 'rejected' && result?.state !== 'blocked') { setCurrent(''); setNext(''); setConfirmation(''); }
  }
  return <form className="settings-form" onSubmit={submit} aria-label="Đổi mật khẩu">
    <h3>Đổi mật khẩu tài khoản</h3>
    {error && <p role="alert">{error}</p>}
    <label className="form-group"><span>Mật khẩu hiện tại</span>
      <input name="currentPassword" type="password" autoComplete="current-password" value={current} onChange={e => setCurrent(e.target.value)} required maxLength={128} disabled={security.blocked} />
    </label>
    <label className="form-group"><span>Mật khẩu mới (Tối thiểu 8 ký tự)</span>
      <input name="newPassword" type="password" autoComplete="new-password" value={next} onChange={e => setNext(e.target.value)} required minLength={8} maxLength={128} disabled={security.blocked} />
    </label>
    <label className="form-group"><span>Xác nhận mật khẩu mới</span>
      <input name="confirmPassword" type="password" autoComplete="new-password" value={confirmation} onChange={e => setConfirmation(e.target.value)} required minLength={8} maxLength={128} disabled={security.blocked} />
    </label>
    <div className="form-actions"><button className="btn btn--primary" disabled={security.blocked}>{security.busy ? 'Đang cập nhật...' : 'Cập nhật mật khẩu'}</button></div>
  </form>;
}

export function SessionSettings({ security }) {
  return <div className="settings-sections">
    <div className="sessions-header-action">
      <p>Danh sách các thiết bị hiện đang đăng nhập vào tài khoản của bạn.</p>
      <button type="button" className="btn btn--danger btn-sm" disabled={security.blocked} onClick={() => {
        if (confirm('Đăng xuất tất cả thiết bị, bao gồm thiết bị này?')) security.logoutAll();
      }}>Đăng xuất tất cả thiết bị</button>
    </div>
    <button type="button" className="btn btn--secondary" disabled={security.loading || security.busy} onClick={security.loadSessions}>Tải lại phiên</button>
    <div className="sessions-list">
      {security.loading && <p role="status">Đang tải phiên đăng nhập…</p>}
      {security.loadError && <p role="alert">{security.loadError} <button type="button" onClick={security.loadSessions}>Thử lại</button></p>}
      {!security.loading && !security.loadError && !security.sessions.length && <p>Không có phiên đang hoạt động.</p>}
      {security.sessions.map(item => <div className="session-card" key={item.id} data-session-id={item.id}>
        <span className="session-icon">💻</span>
        <div className="session-info"><strong>{item.deviceName || 'Thiết bị không xác định'}</strong>
          <small>IP: {item.lastSeenIp || 'Không có thông tin'}</small>
          <small>Hoạt động gần nhất: {new Date(item.lastSeenAt).toLocaleString('vi-VN')}</small>
        </div>
        {item.isCurrent && <span className="current-badge">Thiết bị này</span>}
        <button type="button" className="btn btn--secondary btn-sm" disabled={security.blocked} onClick={() => security.revoke(item)}>
          {item.isCurrent ? 'Đăng xuất phiên này' : 'Thu hồi'}
        </button>
      </div>)}
    </div>
  </div>;
}
