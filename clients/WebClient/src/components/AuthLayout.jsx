import React from 'react';

export function AuthLayout({ children }) {
  return <main className="auth-page">
    <section className="auth-story" aria-label="Giới thiệu SCDC">
      <div className="brand">
        <span className="brand__mark" aria-hidden="true">S</span>
        <div className="brand__copy"><strong>SCDC</strong><small>Simple chat, real connections.</small></div>
      </div>
      <div className="auth-story__content">
        <span className="eyebrow">YOUR COMMUNITY, ONE PLACE</span>
        <h1>Không gian riêng cho cộng đồng của bạn.</h1>
        <p>Tạo cộng đồng, giới thiệu điều bạn quan tâm và theo dõi các cộng đồng bạn đang tham gia trong cùng một nơi.</p>
        <div className="feature-row"><span>01</span><p>Tạo cộng đồng công khai hoặc riêng tư</p></div>
        <div className="feature-row"><span>02</span><p>Xem cộng đồng và tư cách thành viên của bạn</p></div>
        <div className="feature-row"><span>03</span><p>Quản lý tài khoản và các phiên đăng nhập</p></div>
      </div>
      <p className="auth-story__foot">SCDC • 2026</p>
    </section>
    <section className="auth-panel"><div className="auth-card">{children}</div></section>
  </main>;
}
