import React, { useRef, useState } from 'react';
import { verifyEmail } from '../api.js';
import { AuthLayout } from './AuthLayout.jsx';

const invalidMessage = 'Liên kết không còn sử dụng được. Hãy yêu cầu một liên kết mới.';

export function EmailVerificationScreen({ link, onLeave }) {
  const busy = useRef(false);
  const [submitting, setSubmitting] = useState(false);
  const [invalid, setInvalid] = useState(!link.token);
  const [error, setError] = useState('');

  async function confirm() {
    if (busy.current || !link.token) return;
    busy.current = true;
    setSubmitting(true);
    setError('');
    try {
      await verifyEmail(link.token);
      onLeave({ mode: 'login', notice: 'Email đã được xác minh. Bạn có thể đăng nhập.' });
    } catch (err) {
      if (err.status === 400) {
        link.token = null;
        setInvalid(true);
      } else {
        setError('Chưa xác định được kết quả xác minh. Bạn có thể thử đăng nhập, hoặc bấm xác minh lại.');
      }
    } finally {
      busy.current = false;
      setSubmitting(false);
    }
  }

  return <AuthLayout>
    <h2>Xác minh email</h2>
    {invalid ? <p role="alert">{invalidMessage}</p>
      : <p className="auth-desc">Bấm Xác minh để hoàn tất xác minh email. Bạn sẽ đăng nhập sau bước này.</p>}
    {error && <p className="auth-error-banner" role="alert">{error}</p>}
    {!invalid && <button className="btn btn--primary btn--full" onClick={confirm} disabled={submitting}>
      {submitting ? 'Đang xác minh...' : 'Xác minh'}
    </button>}
    <button className="link-btn" disabled={submitting} onClick={() => onLeave({ mode: 'pending' })}>Yêu cầu lại email xác minh</button>
    <button className="link-btn" disabled={submitting} onClick={() => onLeave({ mode: 'login' })}>Đến đăng nhập</button>
  </AuthLayout>;
}
