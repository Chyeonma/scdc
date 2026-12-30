import React, { useState, useEffect, useRef } from 'react';
import { initials } from './ServerRail.jsx';
import { updateMe, logout, sessionStore } from '../api.js';
import { useSecurityActions } from '../auth/useSecurityActions.js';
import { PasswordSettings, SecurityOperationStatus, SessionSettings } from './AccountSecurity.jsx';
import { AppearanceSettings } from '../theme/AppearanceSettings.jsx';
import { ThemeBackdrop } from '../theme/ThemeBackdrop.jsx';

export function UserSettingsModal({
  currentUser,
  onClose,
  onUserUpdated,
  notify,
  onAuthRequired,
}) {
  const [activeTab, setActiveTab] = useState('profile');
  const [displayName, setDisplayName] = useState(currentUser?.displayName || '');
  const [bio, setBio] = useState(currentUser?.bio || '');
  const [locale, setLocale] = useState(currentUser?.locale || 'vi-VN');
  const [timezone, setTimezone] = useState(currentUser?.timezone || 'Asia/Ho_Chi_Minh');
  const [savingProfile, setSavingProfile] = useState(false);
  const [profileError, setProfileError] = useState('');
  const profileBusy = useRef(false);
  const dialogRef = useRef(null);
  const closeRef = useRef(onClose);
  closeRef.current = onClose;
  useEffect(() => {
    const previous = document.activeElement;
    dialogRef.current?.querySelector('button')?.focus();
    const keyboard = event => {
      if (event.key === 'Escape') { event.preventDefault(); closeRef.current(); return; }
      if (event.key !== 'Tab') return;
      const elements = [...dialogRef.current.querySelectorAll('button:not(:disabled), input:not(:disabled), textarea:not(:disabled), select:not(:disabled), a[href]')]
        .filter(element => element.getClientRects().length);
      const first = elements[0], last = elements.at(-1);
      if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last?.focus(); }
      else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first?.focus(); }
    };
    document.addEventListener('keydown', keyboard);
    return () => { document.removeEventListener('keydown', keyboard); previous?.focus(); };
  }, []);

  const security = useSecurityActions({ actorId: currentUser?.id, notify, onAuthRequired });
  useEffect(() => {
    if (activeTab === 'sessions') security.loadSessions();
  }, [activeTab, security.loadSessions]);

  useEffect(() => {
    function closeOnEscape(event) {
      if (event.key === 'Escape' && !event.defaultPrevented) {
        event.preventDefault();
        onClose();
      }
    }
    window.addEventListener('keydown', closeOnEscape);
    return () => window.removeEventListener('keydown', closeOnEscape);
  }, [onClose]);

  async function handleSaveProfile(e) {
    e.preventDefault();
    if (profileBusy.current) return;
    profileBusy.current = true;
    setSavingProfile(true);
    setProfileError('');
    try {
      const updatedUser = await updateMe({
        displayName,
        bio,
        locale,
        timezone,
      }, { actorId: currentUser?.id });
      setDisplayName(updatedUser.displayName);
      setBio(updatedUser.bio || '');
      setLocale(updatedUser.locale);
      setTimezone(updatedUser.timezone);
      onUserUpdated?.(updatedUser);
      notify?.('success', 'Đã cập nhật hồ sơ thành công.');
    } catch (err) {
      setProfileError(err.message || 'Không thể cập nhật hồ sơ. Bản đang sửa vẫn được giữ.');
    } finally {
      profileBusy.current = false;
      setSavingProfile(false);
    }
  }

  async function handleLogout() {
    try {
      await logout();
      if (!sessionStore.getSnapshot()) onAuthRequired?.({ mode: 'login', notice: 'Máy này đã đăng xuất.' });
    } catch {
      if (!sessionStore.getSnapshot()) onAuthRequired?.({ mode: 'login', notice: 'Máy này đã đăng xuất. Chưa xác nhận phiên trên máy chủ đã kết thúc.' });
    }
  }

  return (
    <div ref={dialogRef} className="settings-overlay account-settings" role="dialog" aria-modal="true" aria-label="Cài đặt tài khoản">
      <ThemeBackdrop inside />
      <div className="settings-layout">
        {/* Settings Navigation Sidebar */}
        <aside className="settings-sidebar">
          <div className="settings-sidebar__group">
            <span className="settings-group-label">CÀI ĐẶT NGƯỜI DÙNG</span>
            <button
              type="button"
              className={`settings-nav-item ${activeTab === 'profile' ? 'is-active' : ''}`}
              onClick={() => setActiveTab('profile')}
            >
              👤 Hồ sơ của tôi
            </button>
            <button
              type="button"
              className={`settings-nav-item ${activeTab === 'security' ? 'is-active' : ''}`}
              onClick={() => setActiveTab('security')}
            >
              🔒 Bảo mật & Mật khẩu
            </button>
            <button
              type="button"
              className={`settings-nav-item ${activeTab === 'sessions' ? 'is-active' : ''}`}
              onClick={() => setActiveTab('sessions')}
            >
              💻 Phiên đăng nhập
            </button>
            <button
              type="button"
              className={`settings-nav-item ${activeTab === 'appearance' ? 'is-active' : ''}`}
              onClick={() => setActiveTab('appearance')}
            >
              🎨 Giao diện
            </button>
          </div>

          <div className="settings-sidebar__divider" />

          <div className="settings-sidebar__group">
            <button
              type="button"
              className="settings-nav-item settings-nav-item--danger"
              onClick={handleLogout}
            >
              🚪 Đăng xuất
            </button>
          </div>
        </aside>

        {/* Settings Content Main */}
        <main className="settings-content">
          <div className="settings-content__header">
            <h2>
              {activeTab === 'profile' && 'Hồ sơ của tôi'}
              {activeTab === 'security' && 'Bảo mật & Mật khẩu'}
              {activeTab === 'sessions' && 'Phiên đăng nhập'}
              {activeTab === 'appearance' && 'Tuỳ chỉnh Giao diện'}
            </h2>
            <button type="button" className="settings-close-btn" onClick={onClose} title="Đóng cài đặt (Esc)" aria-label="Đóng cài đặt">
              <span className="close-circle">✕</span>
              <kbd>ESC</kbd>
            </button>
          </div>

          <div className="settings-content__body" key={activeTab}>
            <SecurityOperationStatus security={security} />

            {/* Tab 1: Profile */}
            {activeTab === 'profile' && (
              <form className="settings-form settings-profile-form" onSubmit={handleSaveProfile}>
                {profileError && <p className="auth-error-banner" role="alert">{profileError}</p>}
                <div className="profile-preview-box">
                  <div className="avatar-wrapper avatar-wrapper--lg">
                    <span className="avatar avatar--lg">
                      {initials(displayName || currentUser?.username)}
                    </span>
                  </div>
                  <div>
                    <h3>{displayName || currentUser?.username}</h3>
                    <small>@{currentUser?.username}</small>
                  </div>
                </div>

                <label className="form-group"><span>Username (chỉ đọc)</span>
                  <input type="text" value={currentUser?.username || ''} readOnly />
                </label>
                <label className="form-group"><span>Email (chỉ đọc)</span>
                  <input type="email" value={currentUser?.email || ''} readOnly />
                </label>

                <label className="form-group settings-form__full">
                  <span>Tên hiển thị (Display Name)</span>
                  <input
                    type="text"
                    value={displayName}
                    onChange={(e) => setDisplayName(e.target.value)}
                    disabled={savingProfile}
                    required
                  />
                </label>

                <label className="form-group settings-form__full">
                  <span>Giới thiệu bản thân (Bio)</span>
                  <textarea
                    value={bio}
                    onChange={(e) => setBio(e.target.value)}
                    placeholder="Viết đôi dòng về bạn..."
                    disabled={savingProfile}
                    rows={3}
                  />
                </label>

                <label className="form-group"><span>Ngôn ngữ (Locale)</span>
                  <input type="text" value={locale} onChange={e => setLocale(e.target.value)}
                    required disabled={savingProfile} placeholder="vi-VN" />
                </label>

                <label className="form-group">
                  <span>Múi giờ (Timezone)</span>
                  <input
                    type="text"
                    value={timezone}
                    onChange={(e) => setTimezone(e.target.value)}
                    required
                    disabled={savingProfile}
                  />
                </label>

                <div className="form-actions">
                  <button type="submit" className="btn btn--primary" disabled={savingProfile}>
                    {savingProfile ? 'Đang lưu...' : 'Lưu thay đổi'}
                  </button>
                </div>
              </form>
            )}

            {activeTab === 'security' && <PasswordSettings security={security} />}
            {activeTab === 'sessions' && <SessionSettings security={security} />}

            {activeTab === 'appearance' && <AppearanceSettings />}
          </div>
        </main>
      </div>
    </div>
  );
}
