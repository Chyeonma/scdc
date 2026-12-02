import React, { useSyncExternalStore } from 'react';
import { EDITABLE_COLOURS, THEME_PRESETS } from './palette.js';
import { themeStore } from './themeStore.js';
import { THEME_BACKDROPS } from './backdrops.js';

export function AppearanceSettings() {
  const theme = useSyncExternalStore(themeStore.subscribe, themeStore.getSnapshot);
  const preset = theme.preset;
  return <div className="appearance-settings">
    <div className="appearance-heading">
      <span className="appearance-eyebrow">BẢNG MÀU ĐANG DÙNG</span>
      <h3>{preset.name}</h3>
      <p>{preset.description} Nền: {THEME_BACKDROPS[preset.id].name}.</p>
    </div>
    <fieldset className="appearance-presets">
      <legend>Chọn mẫu màu từ PDF</legend>
      <p className="appearance-help">10 mẫu màu và nền có chiều sâu, áp dụng ngay cho ứng dụng.</p>
      <div className="appearance-preset-grid">
        {THEME_PRESETS.map(item => <label key={item.id} className="appearance-preset" data-selected={preset.id === item.id}
          style={{ '--preset-canvas': item.colours.canvas, '--preset-accent': item.colours.accent,
            '--preset-scene': `url("${THEME_BACKDROPS[item.id].image}")` }}>
          <input type="radio" name="appearance-preset" value={item.id} aria-label={item.name}
            checked={preset.id === item.id} onChange={() => themeStore.selectPreset(item.id)} />
          <span className="appearance-preset__name"><small>{item.number}</small><strong>{item.title}</strong></span>
          <span className="appearance-preset__scene" aria-hidden="true" />
          <span className="appearance-preset__swatches" aria-hidden="true">
            {item.swatches.map((colour, index) => <i key={index} style={{ backgroundColor: colour }} />)}
          </span>
          <span className="appearance-preset__state">{preset.id === item.id ? '✓ Đang dùng' : `Mẫu ${item.number}`}</span>
        </label>)}
      </div>
    </fieldset>
    <label className="appearance-motion">
      <span><strong>Hiệu ứng nền chuyển động</strong><small>Chuyển động nhẹ; tự dừng khi hệ thống bật giảm chuyển động.</small></span>
      <input type="checkbox" role="switch" aria-label="Hiệu ứng nền chuyển động" checked={theme.motion}
        onChange={event => themeStore.setMotion(event.target.checked)} />
    </label>
    <div className="appearance-preview" aria-label="Xem trước màu cuộc trò chuyện">
      <div className="appearance-preview__rail"><i /><i /><i /></div>
      <div className="appearance-preview__messages">
        <span className="appearance-preview__incoming">Tin nhắn nhận</span>
        <span className="appearance-preview__outgoing">Tin nhắn của bạn</span>
      </div>
    </div>
    <p className="appearance-help">Mẫu và màu tự chỉnh được lưu trên trình duyệt này. Mỗi mẫu giữ màu tự chỉnh riêng khi chuyển qua lại.</p>
    <div className="appearance-colours">
      {EDITABLE_COLOURS.map(field => <label key={field.key} className="appearance-colour">
        <input type="color" aria-label={field.label} value={theme.colours[field.key]}
          onChange={event => themeStore.update(field.key, event.target.value)} />
        <span>{field.label}<small>{theme.colours[field.key].toUpperCase()}</small></span>
      </label>)}
    </div>
    <div className="appearance-footer">
      <button type="button" className="btn btn--secondary" onClick={themeStore.reset}>Khôi phục màu mẫu {preset.number}</button>
      <span role="status">{!theme.saved ? 'Màu đã áp dụng. Trình duyệt chưa lưu được lựa chọn.'
        : theme.customized ? 'Đã lưu màu tùy chỉnh.' : `Đang dùng màu của mẫu ${preset.number}.`}</span>
    </div>
  </div>;
}
