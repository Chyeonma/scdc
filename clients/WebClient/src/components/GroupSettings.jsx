import React, { useEffect, useRef, useState } from 'react';
import { deleteGroupConversation, renameGroupConversation } from '../api.js';

export function GroupSettings({ group, actorId, onClose, onRenamed, onDeleted }) {
  const dialog = useRef(null);
  const pending = useRef(null);
  const expectedName = useRef(group.name);
  const [name, setName] = useState(group.name);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const owner = group.ownerUserId === actorId;

  useEffect(() => {
    dialog.current?.showModal();
    return () => pending.current?.abort();
  }, []);

  async function save(deleting) {
    if (!owner || pending.current) return;
    const request = new AbortController();
    pending.current = request;
    setError('');
    setBusy(true);
    try {
      if (deleting) {
        await deleteGroupConversation(group.id, actorId, request.signal);
        if (!request.signal.aborted) onDeleted(group.id);
      } else {
        const updated = await renameGroupConversation(group.id, { name: name.trim(), expectedName: expectedName.current }, actorId, request.signal);
        if (!request.signal.aborted) onRenamed(updated);
      }
    } catch (failure) {
      if (!request.signal.aborted) {
        setError(failure.status === 409
          ? 'Tên nhóm đã thay đổi. Hãy mở lại cài đặt rồi thử lại.'
          : failure.message || 'Không thể cập nhật nhóm.');
      }
    } finally {
      pending.current = null;
      if (!request.signal.aborted) setBusy(false);
    }
  }

  return <dialog ref={dialog} className="group-settings-dialog" aria-label="Cài đặt nhóm" onCancel={event => {
    event.preventDefault();
    if (!busy) onClose();
  }}>
    <header className="group-settings-dialog__header">
      <h2>Cài đặt nhóm</h2>
      <button className="chat-tool" type="button" aria-label="Đóng cài đặt nhóm" onClick={onClose} disabled={busy}>×</button>
    </header>
    <form className="group-settings-dialog__form" onSubmit={event => { event.preventDefault(); void save(false); }}>
      <label className="form-group">
        <span>Tên nhóm</span>
        <input value={name} onChange={event => setName(event.target.value)} required maxLength={100} readOnly={!owner} disabled={busy || confirmDelete} />
      </label>
      <p>{group.memberCount} thành viên{owner ? ' · Bạn là chủ nhóm' : ' · Chủ nhóm có quyền sửa và xóa'}</p>
      {error && <p role="alert">{error}</p>}
      {owner && !confirmDelete && <div className="group-settings-dialog__actions">
        <button className="chat-primary" type="submit" disabled={busy || !name.trim() || name.trim() === group.name}>Lưu tên nhóm</button>
        <button className="btn btn--danger" type="button" disabled={busy} onClick={() => setConfirmDelete(true)}>Xóa nhóm</button>
      </div>}
      {confirmDelete && <div className="group-settings-dialog__confirm">
        <p>Xóa nhóm “{group.name}” cho tất cả thành viên?</p>
        <div className="group-settings-dialog__actions">
          <button className="btn btn--danger" type="button" disabled={busy} onClick={() => void save(true)}>Xác nhận xóa nhóm</button>
          <button className="btn btn--secondary" type="button" disabled={busy} onClick={() => setConfirmDelete(false)}>Hủy</button>
        </div>
      </div>}
    </form>
  </dialog>;
}
