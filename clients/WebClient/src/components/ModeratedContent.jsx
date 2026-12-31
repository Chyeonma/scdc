import React, { useEffect, useRef, useState } from 'react';
import { messageMedia } from '../api.js';

export const moderationErrors = {
  CONFIRMATION_REQUIRED: 'Nội dung có thể nhạy cảm. Bạn có muốn gửi kèm cảnh báo?',
  CONTENT_REJECTED: 'Không thể gửi nội dung này. Hãy kiểm tra lại tin nhắn hoặc ảnh.',
  MODERATION_UNAVAILABLE: 'Dịch vụ kiểm duyệt chưa sẵn sàng. Hãy kiểm tra kết nối AI trước khi gửi lại.',
  INVALID_IMAGE: 'Ảnh không hợp lệ. Hãy chọn ảnh tĩnh JPG, PNG hoặc WebP tối đa 2 MB.',
};

export function guarded(row) {
  return row?.moderation === 'WARN' || row?.moderation === 'HIDE';
}

export function hasImage(row) {
  return row?.moderation === 'IMAGE' || row?.moderation === 'HIDE';
}

export function ImagePicker({ disabled, onPick }) {
  const input = useRef(null);
  function pick(e) {
    const file = e.target.files?.[0];
    e.target.value = '';
    if (!file) return;
    if (!['image/jpeg', 'image/png', 'image/webp'].includes(file.type) || !file.size || file.size > 2097152) {
      onPick(null, 'Chọn ảnh JPG, PNG hoặc WebP tối đa 2 MB.');
      return;
    }
    const reader = new FileReader();
    reader.onload = () => onPick({ name: file.name, data: reader.result.split(',')[1] });
    reader.onerror = () => onPick(null, 'Không đọc được ảnh. Hãy chọn lại.');
    reader.readAsDataURL(file);
  }
  return <>
    <input type="file" hidden aria-label="Chọn ảnh" ref={input} accept="image/jpeg,image/png,image/webp" onChange={pick} />
    <button type="button" className="chat-tool" disabled={disabled} aria-label="Đính kèm ảnh" title="Đính kèm ảnh"
      onClick={() => input.current.click()}>
      <svg width="21" height="21" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" aria-hidden="true">
        <rect x="3" y="4" width="18" height="16" rx="3"/><circle cx="9" cy="10" r="2"/>
        <path d="m4 18 5-4 3 2 5-6 4 5"/>
      </svg>
    </button>
  </>;
}

export function ModeratedContent({ row, group, actorId, serverId }) {
  const [revealed, setRevealed] = useState(false);
  const [feedback, setFeedback] = useState('');
  const [jpeg, setJpeg] = useState(null);
  const [attempt, retry] = useState(0);
  const warning = guarded(row);
  const visible = !warning || revealed;
  const fetchImage = hasImage(row) && visible && !row.deletedAt;
  const { id, version } = row;
  const conversationId = serverId ? row.channelId : row.conversationId;
  useEffect(() => {
    if (!fetchImage) return;
    const controller = new AbortController();
    setJpeg(null);
    messageMedia(conversationId, id, { group, serverId, expectedActorId: actorId, signal: controller.signal })
      .then(result => { if (!controller.signal.aborted) setJpeg(result.jpeg || false); })
      .catch(() => { if (!controller.signal.aborted) setJpeg(false); });
    return () => controller.abort();
  }, [fetchImage, conversationId, id, actorId, group, serverId, attempt]);

  async function report() {
    setFeedback('Đang gửi…');
    try {
      await messageMedia(conversationId, id, { group, serverId, expectedActorId: actorId, version });
      setFeedback('Đã gửi phản hồi');
    } catch { setFeedback('Thử gửi lại phản hồi'); }
  }

  return <div className={`dm-text-content${row.deletedAt ? ' is-deleted' : ''}`}>
    {warning && <div className="dm-warning">
      <strong>{hasImage(row) ? 'Ảnh hoặc chú thích có thể nhạy cảm' : 'Tin nhắn có thể gây khó chịu'}</strong>
      <button type="button" aria-expanded={revealed} onClick={() => setRevealed(!revealed)}>{revealed ? 'Ẩn lại' : 'Xem nội dung'}</button>
      <button type="button" onClick={report} disabled={feedback === 'Đang gửi…' || feedback === 'Đã gửi phản hồi'}>{feedback || 'Gửi phản hồi'}</button>
    </div>}
    {visible && <>{row.content ?? 'Tin nhắn đã bị xóa.'}
      {fetchImage && (jpeg ? <img className="dm-photo" src={'data:image/jpeg;base64,' + jpeg} alt="Ảnh đính kèm" />
        : jpeg === false ? <button type="button" onClick={() => retry(attempt + 1)}>Tải lại ảnh</button>
          : <small role="status"> Đang tải ảnh…</small>)}
    </>}
  </div>;
}
