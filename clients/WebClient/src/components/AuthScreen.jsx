import React, { useEffect, useRef, useState } from 'react';
import { login, register, forgotPassword, resendVerification } from '../api.js';
import { AuthLayout } from './AuthLayout.jsx';

export function AuthScreen({ notify, entry, onAuthenticated }) {
  const [mode, setMode] = useState(entry?.mode || 'login');
  const [email, setEmail] = useState(entry?.email || '');
  const [notice, setNotice] = useState(entry?.notice || '');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState('');
  const [resendAvailableAt, setResendAvailableAt] = useState(0);
  const [recoveryAvailableAt, setRecoveryAvailableAt] = useState(0);
  const [, tick] = useState(0);
  const busy = useRef(false);
  const remaining = Math.max(0, Math.ceil((resendAvailableAt - Date.now()) / 1000));
  const recoveryRemaining = Math.max(0, Math.ceil((recoveryAvailableAt - Date.now()) / 1000));

  useEffect(() => {
    const until = Math.max(resendAvailableAt, recoveryAvailableAt);
    if (!until) return;
    const timer = setInterval(() => {
      tick(value => value + 1);
      if (Date.now() >= until) clearInterval(timer);
    }, 250);
    return () => clearInterval(timer);
  }, [resendAvailableAt, recoveryAvailableAt]);

  function navigate(next) {
    if (busy.current) return;
    setMode(next); setError(''); setNotice('');
  }

  async function submit(e, action) {
    e.preventDefault();
    if (busy.current) return;
    const form = new FormData(e.currentTarget);
    busy.current = true; setSubmitting(true); setError(''); setNotice('');
    try { await action(form); }
    catch (err) { setError(err.message || 'Chưa thực hiện được yêu cầu. Hãy thử lại.'); }
    finally { busy.current = false; setSubmitting(false); }
  }

  async function handleLogin(form) {
    const identifier = form.get('login').trim();
    try {
      await login({ login: identifier, password: form.get('password') });
      onAuthenticated?.();
      notify?.('success', 'Đăng nhập thành công.');
    } catch (err) {
      if (err.problem?.errorCode === 'Identity.EmailNotVerified') {
        setEmail(identifier.includes('@') ? identifier : '');
        setMode('pending');
        setNotice('Bạn cần xác minh email trước khi đăng nhập.');
      } else throw err;
    }
  }

  async function handleRegister(form) {
    const address = form.get('email').trim();
    await register({ username: form.get('username').trim(), displayName: form.get('displayName').trim(),
      email: address, password: form.get('password') });
    setEmail(address); setMode('pending'); setResendAvailableAt(Date.now() + 60_000);
    setNotice('Tài khoản đã được tạo. Hãy kiểm tra email và mở liên kết xác minh.');
  }

  async function handleForgot(form) {
    if (Date.now() < recoveryAvailableAt) return;
    const address = form.get('email').trim();
    await forgotPassword(address);
    setEmail(address);
    setRecoveryAvailableAt(Date.now() + 60_000);
    setNotice('Yêu cầu đã được tiếp nhận. Nếu email đủ điều kiện, bạn sẽ nhận được liên kết đặt lại mật khẩu.');
  }

  async function handleResend(form) {
    if (Date.now() < resendAvailableAt) return;
    const address = form.get('email').trim();
    await resendVerification(address);
    setEmail(address); setResendAvailableAt(Date.now() + 60_000);
    setNotice('Yêu cầu đã được tiếp nhận. Nếu email đủ điều kiện, hệ thống sẽ gửi liên kết xác minh.');
  }

  const titles = { login: 'Chào mừng trở lại!', register: 'Tạo tài khoản mới', forgot: 'Khôi phục mật khẩu', pending: 'Kiểm tra email xác minh' };
  return <AuthLayout>
    <span className="eyebrow">CHÀO MỪNG ĐẾN VỚI SCDC</span>
    <h2>{titles[mode]}</h2>
    <div className="auth-tabs">
      <button type="button" className={mode === 'login' ? 'is-active' : ''} disabled={submitting} onClick={() => navigate('login')}>Đăng nhập</button>
      <button type="button" className={mode === 'register' ? 'is-active' : ''} disabled={submitting} onClick={() => navigate('register')}>Đăng ký</button>
    </div>
    {notice && <p className="auth-desc" role="status">{notice}</p>}
    {error && <div className="auth-error-banner" role="alert">{error}</div>}
    {mode === 'login' && <form className="auth-form" onSubmit={e => submit(e, handleLogin)}>
      <label className="form-group"><span>USERNAME HOẶC EMAIL</span>
        <input name="login" autoComplete="username" placeholder="alice hoặc alice@example.local" required autoFocus />
      </label>
      <label className="form-group">
        <div className="label-with-link"><span>MẬT KHẨU</span>
          <button type="button" className="link-btn" disabled={submitting} onClick={() => navigate('forgot')}>Quên mật khẩu?</button>
        </div>
        <input name="password" type="password" autoComplete="current-password" placeholder="••••••••" required />
      </label>
      <button className="btn btn--primary btn--full btn--lg" disabled={submitting}>{submitting ? 'Đang xác thực...' : 'Đăng nhập'}</button>
      <button type="button" className="link-btn" disabled={submitting} onClick={() => navigate('pending')}>Chưa nhận được email xác minh?</button>
    </form>}
    {mode === 'register' && <form className="auth-form" onSubmit={e => submit(e, handleRegister)}>
      <div className="form-row">
        <label className="form-group"><span>USERNAME</span>
          <input name="username" placeholder="mikalz" pattern="[A-Za-z0-9_.]{3,32}" autoComplete="username" required autoFocus />
        </label>
        <label className="form-group"><span>TÊN HIỂN THỊ</span>
          <input name="displayName" placeholder="Mikal" maxLength={64} required />
        </label>
      </div>
      <label className="form-group"><span>EMAIL</span>
        <input name="email" type="email" autoComplete="email" placeholder="you@example.com" required />
      </label>
      <label className="form-group"><span>MẬT KHẨU (TỐI THIỂU 8 KÝ TỰ)</span>
        <input name="password" type="password" autoComplete="new-password" minLength={8} maxLength={128} required />
      </label>
      <button className="btn btn--primary btn--full btn--lg" disabled={submitting}>{submitting ? 'Đang tạo tài khoản...' : 'Tạo tài khoản'}</button>
    </form>}
    {mode === 'forgot' && <form className="auth-form" onSubmit={e => submit(e, handleForgot)}>
      <p className="auth-desc">Nhập địa chỉ email của bạn để yêu cầu liên kết đặt lại mật khẩu.</p>
      <label className="form-group"><span>EMAIL ĐÃ ĐĂNG KÝ</span>
        <input name="email" type="email" autoComplete="email" defaultValue={email} required autoFocus />
      </label>
      <button className="btn btn--primary btn--full btn--lg" disabled={submitting || recoveryRemaining > 0}>
        {submitting ? 'Đang gửi yêu cầu...' : recoveryRemaining > 0 ? `Yêu cầu lại sau ${recoveryRemaining} giây` : 'Gửi liên kết khôi phục'}
      </button>
    </form>}
    {mode === 'pending' && <form className="auth-form" onSubmit={e => submit(e, handleResend)}>
      <p className="auth-desc">Mở liên kết trong email để xác minh. Nếu chưa nhận được thư, kiểm tra thư rác hoặc yêu cầu gửi lại.</p>
      <label className="form-group"><span>EMAIL CẦN XÁC MINH</span>
        <input name="email" type="email" autoComplete="email" defaultValue={email} required autoFocus />
      </label>
      <button className="btn btn--primary btn--full btn--lg" disabled={submitting || remaining > 0}>
        {submitting ? 'Đang tiếp nhận...' : remaining > 0 ? `Gửi lại sau ${remaining} giây` : 'Gửi lại email xác minh'}
      </button>
      <button type="button" className="link-btn" disabled={submitting} onClick={() => navigate('forgot')}>Khôi phục mật khẩu</button>
    </form>}
  </AuthLayout>;
}
