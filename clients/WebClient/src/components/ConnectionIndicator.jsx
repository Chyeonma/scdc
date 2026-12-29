import React from 'react';

const labels = {
  online: 'Đã kết nối cập nhật',
  connecting: 'Đang kết nối',
  recovering: 'Đang đồng bộ',
  offline: 'Mất kết nối',
};

export function ConnectionIndicator({ state, className = '' }) {
  const label = labels[state] || labels.offline;
  return <span className={`chat-connection-indicator ${className}`} data-state={state}
    role="status" aria-label={label} title={label}>
    {state === 'offline' && <span aria-hidden="true">{label}</span>}
  </span>;
}
