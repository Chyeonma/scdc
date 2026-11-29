import React, { useRef, useState } from 'react';
import { resetPassword } from '../api.js';
import { AuthLayout } from './AuthLayout.jsx';

export function PasswordResetScreen({ link, onLeave }) {
  const busy = useRef(false);
  const [phase, setPhase] = useState(link.token ? 'ready' : 'invalid');
  const [password, setPassword] = useState('');
  const [confirmation, setConfirmation] = useState('');
  const [error, setError] = useState('');
  const [fields, setFields] = useState({});
  const [submitting, setSubmitting] = useState(false);
  const passwordError = Object.entries(fields).filter(([key]) => key.toLowerCase() === 'newpassword').flatMap(([, values]) => values).join(' ');

  async function submit(event) {
    event.preventDefault();
    if (busy.current || !link.token || phase !== 'ready') return;
    setError(''); setFields({});
    if (password !== confirmation) { setFields({ confirmPassword: ['Mật khẩu xác nhận không khớp.'] }); return; }
    busy.current = true; setSubmitting(true);
    try {
      await resetPassword(link.token, password);
      onLeave({ mode: 'login', notice: 'Mật khẩu đã được đặt lại. Hãy đăng nhập bằng mật khẩu mới; nếu email chưa xác minh, bạn vẫn cần xác minh email.' });
    } catch (err) {
      if (err.problem?.errorCode === 'Identity.InvalidOrExpiredToken') {
        link.token = null; setPhase('invalid');
      } else if (err.status === 400) {
        setFields(err.problem?.errors || {});
        setError(err.message || 'Mật khẩu chưa hợp lệ. Hãy kiểm tra lại.');
      } else {
        link.token = null;
        setPassword(''); setConfirmation('');
        setPhase(err.status === 202 ? 'pending' : 'uncertain');
      }
    } finally { busy.current = false; setSubmitting(false); }
  }

  return <AuthLayout>
    <h2>Đặt lại mật khẩu</h2>
    {phase === 'invalid' && <p role="alert">Liên kết không còn sử dụng được. Hãy yêu cầu một liên kết mới.</p>}
    {phase === 'pending' && <p role="status">Yêu cầu đang được xử lý. Chưa xác nhận đặt lại mật khẩu hoàn tất. Bạn có thể đến đăng nhập để kiểm tra bằng mật khẩu mới.</p>}
    {phase === 'uncertain' && <p role="alert">Chưa xác định được kết quả đặt lại mật khẩu. Hãy thử đăng nhập bằng mật khẩu mới hoặc yêu cầu liên kết mới.</p>}
    {phase === 'ready' && <form className="auth-form" onSubmit={submit}>
      <p className="auth-desc">Nhập mật khẩu mới. Sau khi hoàn tất, các phiên cũ sẽ không còn sử dụng được.</p>
      {error && <p role="alert" className="auth-error-banner">{error}</p>}
      <label className="form-group"><span>MẬT KHẨU MỚI</span>
        <input name="newPassword" type="password" autoComplete="new-password" required minLength={8} maxLength={128}
          value={password} onChange={e => setPassword(e.target.value)} disabled={submitting}
          aria-invalid={Boolean(passwordError)} aria-describedby={passwordError ? 'reset-password-error' : undefined} />
      </label>
      {passwordError && <p id="reset-password-error" role="alert">{passwordError}</p>}
      <label className="form-group"><span>XÁC NHẬN MẬT KHẨU MỚI</span>
        <input name="confirmPassword" type="password" autoComplete="new-password" required minLength={8} maxLength={128}
          value={confirmation} onChange={e => setConfirmation(e.target.value)} disabled={submitting}
          aria-invalid={Boolean(fields.confirmPassword)} aria-describedby={fields.confirmPassword ? 'reset-confirm-error' : undefined} />
      </label>
      {fields.confirmPassword && <p id="reset-confirm-error" role="alert">{fields.confirmPassword.join(' ')}</p>}
      <button className="btn btn--primary btn--full" disabled={submitting}>{submitting ? 'Đang xử lý...' : 'Đặt lại mật khẩu'}</button>
    </form>}
    <button className="link-btn" disabled={submitting} onClick={() => onLeave({ mode: 'forgot' })}>Yêu cầu liên kết đặt lại mới</button>
    <button className="link-btn" disabled={submitting} onClick={() => onLeave({ mode: 'login' })}>Đến đăng nhập</button>
  </AuthLayout>;
}
