import React, { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { getAccessToken, getDirectMessages, sendDirectMessage, editDirectMessage, deleteDirectMessage, sessionStore } from '../api.js';
import { validateDmText } from '../dmTextPolicy.js';
import { mergeDmLatestPage, mergeDmMessages } from '../dmHistory.js';
import { MessageActions, MessageReactions } from './MessageActions.jsx';
import { TypingIndicator, useTypingUsers } from './TypingIndicator.jsx';
import { useMessageReactions } from '../useMessageReactions.js';
import { createDmOperation, sendDmOperation } from '../dmSendOperation.js';
import { createDmRealtime } from '../dmRealtime.js';
import { recoverDmHistory } from '../dmRecovery.js';
import { ModeratedContent, ImagePicker, guarded, hasImage } from './ModeratedContent.jsx';
import { initials } from './ServerRail.jsx';

const dayFormat = new Intl.DateTimeFormat('vi-VN', { dateStyle: 'full' });
const timeFormat = new Intl.DateTimeFormat('vi-VN', { hour: '2-digit', minute: '2-digit' });

function messageDay(value) {
  const time = Date.parse(value);
  return Number.isFinite(time) ? dayFormat.format(time) : null;
}

const errors = {
  CONFIRMATION_REQUIRED: 'Nội dung có thể nhạy cảm. Bạn có muốn gửi kèm cảnh báo?',
  CONTENT_REJECTED: 'Không thể gửi nội dung này. Hãy kiểm tra lại tin nhắn hoặc ảnh.',
  MODERATION_UNAVAILABLE: 'Chưa kiểm tra được nội dung. Hãy thử lại sau.',
  INVALID_IMAGE: 'Ảnh không hợp lệ. Hãy chọn ảnh tĩnh JPG, PNG hoặc WebP tối đa 2 MB.',
  CONTENT_EMPTY: 'Nhập nội dung có ký tự hiển thị.',
  CONTENT_INVALID: 'Nội dung chứa Unicode không hợp lệ hoặc NUL.',
  CONTENT_TOO_LONG: 'Nội dung vượt quá 2.000 đơn vị UTF-16.',
};

// Mounted once per actor. All drafts and operation states live only in memory.
export function DmChat({ actorId, author, conversation, groupMode, threadOpen, onStart, onOpenProfile, notify, onCommitted, onConnectionState }) {
  const [spaces, setSpaces] = useState({});
  const spacesRef = useRef({});
  const active = useRef(true);
  const requests = useRef(new Set());
  const locked = useRef(new Map());
  const historyRequest = useRef(null);
  const historyGeneration = useRef(0);
  const inFlightLatest = useRef(null);
  const timeline = useRef(null);
  const composer = useRef(null);
  const scrollChange = useRef(null);
  const lastThread = useRef(null);
  const atLatest = useRef(true);
  const [showLatest, setShowLatest] = useState(false);
  const realtime = useRef(null);
  const composing = useRef(false);
  const [connectionState, setConnectionState] = useState('offline');
  const [connectAttempt, setConnectAttempt] = useState(0);
  const id = conversation?.id;
  const { users: typingUsers, clearTyping, resetTyping, receiveTyping } = useTypingUsers(id, actorId);
  const group = conversation?.spaceType === 2;
  const selectedId = useRef(id); selectedId.current = id;
  const state = spaces[id] || { draft: '', rows: [] };
  const reactions = useMessageReactions(id ? `/${group ? 'group-conversations' : 'direct-conversations'}/${encodeURIComponent(id)}/messages` : null, actorId, state.rows);
  const validation = validateDmText(state.image && !state.draft.trim() ? '[Ảnh]' : state.draft);
  const peerUnavailable = conversation?.user?.availability === 'unavailable';
  const update = (space, change) => {
    const next = { ...spacesRef.current, [space]: change(spacesRef.current[space] || { draft: '', rows: [] }) };
    spacesRef.current = next; setSpaces(next);
  };

  useEffect(() => {
    active.current = true;
    const live = createDmRealtime({ getToken: getAccessToken,
      isCurrent: () => active.current && sessionStore.getSnapshot()?.user?.id === actorId,
      onState: status => {
        if (status === 'offline') resetTyping();
        setConnectionState(status);
        onConnectionState?.(status);
      },
      onProblem: problem => update(problem.conversationId, s => ({ ...s, realtimeError: problem.errorCode })),
      onRevoked: event => {
        historyGeneration.current++; historyRequest.current?.abort();
        resetTyping();
        if (event.scope === 'conversation') update(event.conversationId, () => ({ draft: '', rows: [], historyError: 'RESOURCE_NOT_FOUND' }));
        else {
          requests.current.forEach(request => request.abort()); spacesRef.current = {}; setSpaces({});
          sessionStore.clear();
        }
      },
    });
    realtime.current = live;
    return () => {
      active.current = false;
      void live.stop();
      requests.current.forEach(request => request.abort());
      requests.current.clear();
    };
  }, []);

  useEffect(() => {
    inFlightLatest.current = null;
    if (id && !spacesRef.current[id]?.historyLoaded) {
      void loadHistory(false);
    }
    void realtime.current?.select(id, {
      loadHistory: () => loadHistory(false, { silent: Boolean(spacesRef.current[id]?.historyLoaded) }),
      onMessage: event => {
        if (event.message.author?.id === actorId && locked.current.get(id) === event.message.clientMessageId) locked.current.delete(id);
        update(id, s => ({ ...s, rows: mergeDmMessages(s.rows, [event.message]) }));
        clearTyping(event.message.author?.id);
        onCommitted?.();
      },
      group,
      onTyping: receiveTyping,
      onLikesChanged: group ? (event) => void reactions.refreshNow.current?.(event?.messageId) : undefined,
      onReactionsChanged: (event) => void reactions.refreshNow.current?.(event?.messageId),
    });
    return () => {
      historyGeneration.current++;
      inFlightLatest.current = null;
      historyRequest.current?.abort();
    };
  }, [id, actorId, group, connectAttempt]);

  useEffect(() => {
    if (!id) return undefined;
    const poll = (recoveryOnly) => {
      if (typeof document !== 'undefined' && document.visibilityState === 'hidden') return;
      const cached = spacesRef.current[id];
      if (!cached || cached.historyLoading || cached.historyError === 'RESOURCE_NOT_FOUND' || locked.current.has(id)) return;
      const needsRecovery = !cached.historyLoaded || Boolean(cached.historyError) || connectionState !== 'online';
      if (recoveryOnly && !needsRecovery) return;
      void loadHistory(false, { silent: true });
    };
    const fastTimer = window.setInterval(() => poll(true), 3500);
    const steadyTimer = window.setInterval(() => poll(false), 12000);
    const onWake = () => poll(false);
    window.addEventListener('focus', onWake);
    document.addEventListener('visibilitychange', onWake);
    return () => {
      window.clearInterval(fastTimer);
      window.clearInterval(steadyTimer);
      window.removeEventListener('focus', onWake);
      document.removeEventListener('visibilitychange', onWake);
    };
  }, [id, actorId, group, connectionState]);
  useLayoutEffect(() => {
    const change = scrollChange.current;
    const node = timeline.current;
    if (!node) return;
    const switched = lastThread.current?.id !== id || lastThread.current?.open !== threadOpen;
    lastThread.current = { id, open: threadOpen };
    if (change?.id === id && change?.older) {
      node.scrollTop = change.top + node.scrollHeight - change.height;
    } else if (switched || change?.id === id || atLatest.current) {
      node.scrollTop = node.scrollHeight;
    }
    scrollChange.current = null;
    trackScroll();
  }, [state.rows, state.historyError, state.replyDraft?.id, id, threadOpen]);

  function trackScroll() {
    const node = timeline.current;
    if (!node?.clientHeight) return;
    const distance = node.scrollHeight - node.scrollTop - node.clientHeight;
    atLatest.current = distance < 80;
    setShowLatest(distance > 220);
  }

  async function loadHistory(older, { silent = false } = {}) {
    const space = id;
    const cached = spacesRef.current[space] || { rows: [] };
    if (!space || older && (!cached.nextCursor || cached.historyLoading)) return false;
    if (!older && inFlightLatest.current
      && inFlightLatest.current.space === space
      && inFlightLatest.current.generation === historyGeneration.current) {
      return inFlightLatest.current.promise;
    }
    if (silent && cached.historyLoading) return false;
    historyRequest.current?.abort();
    const generation = ++historyGeneration.current;
    const request = new AbortController(); historyRequest.current = request; requests.current.add(request);
    const beforeScroll = older && timeline.current ? { top: timeline.current.scrollTop, height: timeline.current.scrollHeight } : null;
    if (!silent) update(space, s => ({ ...s, historyLoading: true, historyError: null }));
    const execute = async () => {
      try {
        const current = () => active.current && !request.signal.aborted && generation === historyGeneration.current
          && sessionStore.getSnapshot()?.user?.id === actorId;
        if (!older && cached.historyLoaded) {
          const done = await recoverDmHistory({ cache: cached, isCurrent: current,
            read: parameters => getDirectMessages(space, { ...parameters, group, signal: request.signal, expectedActorId: actorId }),
            merge: items => {
              if (items.some(m => m.author?.id === actorId && m.clientMessageId === locked.current.get(space))) locked.current.delete(space);
              update(space, s => ({ ...s, rows: mergeDmMessages(s.rows, items) }));
            },
            progress: progress => update(space, s => ({ ...s, ...progress })),
          });
          if (!done || !current()) return false;
          update(space, s => ({ ...s, historyLoading: false, historyError: null, realtimeError: null }));
          return true;
        }
        const page = await getDirectMessages(space, { before: older ? cached.nextCursor : null,
          group, signal: request.signal, expectedActorId: actorId });
        if (!active.current || request.signal.aborted || generation !== historyGeneration.current
          || sessionStore.getSnapshot()?.user?.id !== actorId) return false;
        const node = timeline.current;
        scrollChange.current = { id: space, older, top: beforeScroll?.top ?? node?.scrollTop ?? 0,
          height: beforeScroll?.height ?? node?.scrollHeight ?? 0 };
        update(space, s => ({ ...s, rows: older ? mergeDmMessages(s.rows, page.items) : mergeDmLatestPage(s.rows, page),
          nextCursor: page.nextCursor, resumeCursor: older ? s.resumeCursor : page.resumeCursor,
          throughSequence: page.throughSequence, historyLoading: false, historyLoaded: true, historyError: null, realtimeError: null }));
        if (!older) realtime.current?.flush();
        return true;
      } catch (error) {
        if (!active.current || request.signal.aborted || generation !== historyGeneration.current) return;
        if (beforeScroll) scrollChange.current = { id: space, older: true, ...beforeScroll };
        update(space, s => ({ ...s, historyLoading: false, historyError: error?.problem?.errorCode
          || error?.errorCode || 'Không tải được lịch sử.', failedOlder: older }));
        return false;
      } finally { requests.current.delete(request); }
    };
    if (!older) {
      const promise = execute().finally(() => {
        if (inFlightLatest.current?.promise === promise) inFlightLatest.current = null;
      });
      inFlightLatest.current = { space, generation, promise };
      return promise;
    }
    return execute();
  }

  async function send(existing = null, confirmed = false) {
    if (!id || locked.current.has(id)) return;
    if (!existing && peerUnavailable) return;
    if (!existing && validation.error) {
      update(id, s => ({ ...s, validationError: errors[validation.error] })); return;
    }
    const space = id;
    const operation = existing ? existing.operation : Object.freeze({ ...createDmOperation(actorId, space, validation.content,
      state.draftRevision || 0, state.replyDraft?.id), image: state.image?.data, confirmed: confirmed || undefined });
    if (!operation || operation.actorId !== actorId || operation.conversationId !== space) return;
    locked.current.set(space, operation.clientMessageId);
    if (!existing) scrollChange.current = { id: space };
    const request = new AbortController(); requests.current.add(request);
    update(space, s => ({ ...s, validationError: null, confirmSend: false, rows: existing
      ? s.rows.map(row => !row.id && row.author?.id === actorId && row.clientMessageId === operation.clientMessageId
        ? { ...row, status: 'sending', error: null } : row)
      : [...s.rows, { clientMessageId: operation.clientMessageId, content: operation.content, author,
        reply: s.replyDraft, operation, status: 'sending' }] }));
    try {
      const response = await sendDmOperation(operation, (spaceId, clientId, content, options) =>
        sendDirectMessage(spaceId, clientId, content, { ...options, group, image: operation.image, confirmed: operation.confirmed }), { signal: request.signal });
      if (!active.current || request.signal.aborted || sessionStore.getSnapshot()?.user?.id !== actorId) return;
      update(space, s => {
        const sentDraft = (s.draftRevision || 0) === operation.draftRevision
          && validateDmText(s.image && !s.draft.trim() ? '[Ảnh]' : s.draft).content === operation.content;
        return { ...s, draft: sentDraft ? '' : s.draft, image: sentDraft ? null : s.image, replyDraft: sentDraft ? null : s.replyDraft,
          rows: mergeDmMessages(s.rows, [response]) };
      });
      onCommitted?.();
    } catch (error) {
      if (!active.current || request.signal.aborted || sessionStore.getSnapshot()?.user?.id !== actorId) return;
      const code = error?.problem?.errorCode || error?.errorCode;
      if (errors[code]) {
        update(space, s => ({ ...s, validationError: errors[code],
          confirmSend: code === 'CONFIRMATION_REQUIRED' && (s.draftRevision || 0) === operation.draftRevision,
          rows: s.rows.filter(row => row.id || row.clientMessageId !== operation.clientMessageId) }));
        return;
      }
      if (code === 'RESOURCE_NOT_FOUND') onCommitted?.();
      const detail = code === 'SEND_TIMEOUT' ? 'Quá 15 giây chờ phản hồi; tin có thể đã được lưu.'
        : error?.status === 401 ? 'Yêu cầu bị từ chối (401). Kiểm tra phiên trước khi thử gửi lại.'
        : code || 'Không xác nhận được kết quả gửi.';
      update(space, s => ({ ...s, rows: s.rows.map(row => !row.id && row.author?.id === actorId && row.clientMessageId === operation.clientMessageId
        ? { ...row, status: 'error', error: code === 'REPLY_TARGET_NOT_FOUND' ? 'Tin nhắn gốc hiện không khả dụng.' : detail } : row) }));
    } finally {
      if (locked.current.get(space) === operation.clientMessageId) locked.current.delete(space);
      requests.current.delete(request);
    }
  }
  async function mutate(row, deleting) {
    if (row.author?.id !== actorId || !row.id || state.mutationBusy) return;
    const edit = state.edit;
    const checked = deleting ? null : validateDmText(edit?.text);
    if (checked?.error) { update(id, s => ({ ...s, mutationError: errors[checked.error] })); return; }
    const space = id, request = new AbortController(); requests.current.add(request);
    update(space, s => ({ ...s, mutationBusy: row.id, mutationError: null }));
    try {
      const response = deleting
        ? await deleteDirectMessage(space, row.id, state.deleting.version, { group, signal: request.signal, expectedActorId: actorId })
        : await editDirectMessage(space, row.id, checked.content, edit.version, { group, confirmed: edit.confirmed, signal: request.signal, expectedActorId: actorId });
      if (!active.current || request.signal.aborted || sessionStore.getSnapshot()?.user?.id !== actorId) return;
      update(space, s => ({ ...s, rows: mergeDmMessages(s.rows, [response]), edit: null, deleting: null })); onCommitted?.();
    } catch (error) {
      if (!active.current || request.signal.aborted) return;
      const code = error?.problem?.errorCode || 'Không xác nhận được thay đổi. Hãy tải lại trước khi thử lại.';
      update(space, s => ({ ...s, mutationError: errors[code] || code,
        edit: code === 'CONFIRMATION_REQUIRED' && s.edit?.text === edit?.text ? { ...s.edit, confirmed: true } : s.edit }));
      if ((code === 'VERSION_CONFLICT' || code === 'MESSAGE_DELETED') && selectedId.current === space) {
        await loadHistory(false);
        update(space, s => ({ ...s, edit: null, deleting: null, mutationError: 'Tin đã thay đổi. Đã tải bản hiện tại; hãy kiểm tra trước khi sửa tiếp.' }));
      }
    } finally { requests.current.delete(request); if (active.current) update(space, s => ({ ...s, mutationBusy: null })); }
  }
  if (!conversation) return <div className="chat-timeline">
    <div className="timeline-empty chat-empty">
      <span className="chat-empty__mark" aria-hidden="true">{groupMode ? '#' : '@'}</span>
      <h2>{groupMode ? 'Bắt đầu với một nhóm' : 'Bắt đầu trò chuyện'}</h2>
      <p>{groupMode ? 'Chọn một nhóm hoặc tạo nhóm mới.' : 'Tìm một người để bắt đầu cuộc trò chuyện.'}</p>
      <button type="button" className="chat-primary" onClick={onStart}>{groupMode ? 'Tạo nhóm' : 'Tìm người nhận'}</button>
    </div>
  </div>;
  const busy = state.rows.some(row => row.status === 'sending');
  const unresolved = state.rows.some(row => row.status === 'error');
  function selectReply(row) {
    update(id, s => ({ ...s, replyDraft: {
      id: row.id, authorUserId: row.author?.id, authorName: row.author?.displayName || row.author?.username,
      content: guarded(row) ? 'Nội dung có cảnh báo' : row.content,
    }, draftRevision: (s.draftRevision || 0) + 1 }));
    composer.current?.focus();
  }
  return <>
    <div className="dm-history-actions">
        {connectionState === 'offline' && <button type="button" onClick={() => setConnectAttempt(n => n + 1)}>Kết nối lại</button>}
        <button type="button" className="chat-tool" aria-label="Làm mới tin nhắn" title="Làm mới tin nhắn"
          disabled={state.historyLoading} onClick={() => loadHistory(false)}>↻</button>
    </div>
    <div className="chat-thread">
      <div className="chat-timeline dm-text-timeline" ref={timeline} onScroll={trackScroll} aria-label={group ? 'Tin nhắn nhóm' : 'Tin nhắn trực tiếp'}>
        {state.nextCursor && <button className="chat-load-older" type="button" disabled={state.historyLoading} onClick={() => loadHistory(true)}>Tải tin cũ hơn</button>}
        {state.realtimeError && <p className="chat-notice" role="alert">Không mở được kết nối cập nhật ({state.realtimeError}).</p>}
        {state.mutationError && <p className="chat-notice" role="alert">{state.mutationError}</p>}
        {reactions.error && <p className="chat-notice" role="alert">{reactions.error}</p>}
        {state.historyError && <div className="chat-notice" role="alert">Không tải được lịch sử ({state.historyError}). Tin đang xem được giữ lại.
          <button type="button" onClick={() => loadHistory(state.historyError === 'CURSOR_INVALID' ? false : state.failedOlder)}>Thử tải lại</button></div>}
        {state.rows.length === 0 && !state.historyError && !state.realtimeError && <div className="timeline-empty chat-empty">
          <span className="chat-empty__mark" aria-hidden="true">{initials(conversation.name || conversation.user?.displayName)}</span>
          {state.historyLoaded ? <><h2>Chưa có tin nhắn</h2><p>Gửi lời chào để bắt đầu trò chuyện.</p></>
            : <p role="status">Đang tải tin nhắn…</p>}
        </div>}
        <div className="chat-message-list">
          {state.rows.map((row, index) => {
            const mine = row.author?.id === actorId;
            const actionable = row.id && !row.deletedAt;
            const react = actionable && !mine ? emoji => void reactions.toggle(row, emoji) : undefined;
            const reactionValues = reactions.values[row.id];
            const reactionBusy = reactions.busy?.has(row.id);
            const name = row.author?.displayName || row.author?.username || 'Người dùng';
            const day = messageDay(row.createdAt);
            const newDay = day && day !== messageDay(state.rows[index - 1]?.createdAt);
            const parent = row.reply && state.rows.find(candidate => candidate.id === row.reply.id);
            const replyName = row.reply && (parent?.author?.displayName || row.reply.authorName
              || state.rows.find(candidate => candidate.author?.id === row.reply.authorUserId)?.author?.displayName);
            const replyText = parent?.deletedAt || row.reply?.isDeleted ? 'Tin nhắn gốc đã bị xóa.' : guarded(parent) ? 'Nội dung có cảnh báo' : parent?.content ?? row.reply?.content;
            return <React.Fragment key={row.id || `${row.author?.id}:${row.clientMessageId}`}>
                {newDay && <div className="chat-day"><span>{day}</span></div>}
                <article className={`dm-text-message${mine ? ' is-own' : ''}`} data-status={row.status} data-message-id={row.id} data-sequence={row.sequence} data-version={row.version}>
                  {row.author && <button className="chat-avatar chat-avatar-button" type="button" aria-label={`Xem hồ sơ ${name}`}
                    onClick={() => onOpenProfile(row.author)}>{initials(name)}</button>}
                  <div className="chat-message-body">
                    <div className="chat-message-meta"><strong>{mine ? 'Bạn' : name}</strong>
                      {day && <time dateTime={row.createdAt}>{timeFormat.format(Date.parse(row.createdAt))}</time>}
                      {row.editedAt && !row.deletedAt && <small>Đã sửa</small>}
                    </div>
                    {row.reply && !row.deletedAt && <div className="chat-reply-preview">
                      <strong>{replyName || 'Tin nhắn gốc'}</strong>
                      <span>{replyText || 'Không có bản xem trước.'}</span>
                    </div>}
                    <ModeratedContent key={row.version} row={row} group={group} actorId={actorId} />
                    {(actionable || mine || row.status !== 'sent') && <div className="chat-message-footer">
                      {actionable && <MessageReactions values={reactionValues} onReact={react} busy={reactionBusy} />}
                      {(mine || row.status !== 'sent') && <small role="status" className="chat-send-state">{row.status === 'sent' ? 'Đã gửi' : row.status === 'sending' ? 'Đang gửi…' : `Gửi chưa được xác nhận: ${row.error}`}</small>}
                      {row.status === 'error' && <button type="button" disabled={busy} onClick={() => send(row)}>Thử gửi lại</button>}
                      {actionable && <MessageActions content={guarded(row) ? null : row.content} own={mine} notify={notify}
                        onReply={mine ? undefined : () => selectReply(row)}
                        onReact={react} reactions={reactionValues} reactionBusy={reactionBusy}
                        mutationBusy={Boolean(state.mutationBusy)}
                        onEdit={mine && !hasImage(row) ? () => update(id, s => ({ ...s,
                          edit: { id: row.id, text: row.content, version: row.version }, deleting: null, mutationError: null,
                        })) : undefined}
                        onDelete={mine ? () => update(id, s => ({ ...s,
                          deleting: { id: row.id, version: row.version }, edit: null, mutationError: null,
                        })) : undefined} />}
                    </div>}
                    {state.edit && state.edit.id === row.id && !row.deletedAt && <div className="dm-message-editor">
                      <textarea aria-label="Sửa nội dung tin nhắn" autoFocus value={state.edit.text} disabled={!!state.mutationBusy}
                        onChange={e => update(id, s => ({ ...s, edit: { ...s.edit, confirmed: undefined, text: e.target.value }, mutationError: null }))} />
                      <button type="button" disabled={!!state.mutationBusy} onClick={() => mutate(row, false)}>{state.edit.confirmed ? 'Lưu kèm cảnh báo' : 'Lưu thay đổi'}</button>
                      <button type="button" disabled={!!state.mutationBusy} onClick={() => update(id, s => ({ ...s, edit: null }))}>Hủy sửa</button>
                    </div>}
                    {state.deleting && state.deleting.id === row.id && !row.deletedAt && <div role="alertdialog" aria-label="Xác nhận xóa tin nhắn">
                      <p>Xóa tin nhắn này? Người trong hội thoại sẽ thấy thông báo tin nhắn đã bị xóa.</p>
                      <button type="button" disabled={!!state.mutationBusy} onClick={() => mutate(row, true)}>Xác nhận xóa</button>
                      <button type="button" disabled={!!state.mutationBusy} onClick={() => update(id, s => ({ ...s, deleting: null }))}>Hủy xóa</button>
                    </div>}
                  </div>
                </article>
              </React.Fragment>;
          })}
        </div>
      </div>
      {showLatest && <button className="chat-jump" type="button" onClick={() => {
        if (timeline.current) timeline.current.scrollTop = timeline.current.scrollHeight;
        trackScroll();
      }}>↓ Tin mới nhất</button>}
    </div>
    <div className="composer-container dm-text-composer">
      {state.replyDraft && <div className="chat-reply-draft">
        <div className="chat-reply-preview">
          <strong>Trả lời {state.replyDraft.authorName || 'tin nhắn'}</strong>
          <span>{state.replyDraft.content}</span>
        </div>
        <button type="button" className="chat-tool" aria-label="Hủy trả lời" onClick={() => update(id, s => ({
          ...s, replyDraft: null, draftRevision: (s.draftRevision || 0) + 1,
        }))}>×</button>
      </div>}
      <TypingIndicator users={typingUsers} rows={state.rows} peer={conversation.user} />
      {state.image && <div className="dm-image-draft">{state.image.name}
        <button type="button" disabled={busy} onClick={() => update(id, s => ({ ...s, image: null, confirmSend: false,
          draftRevision: (s.draftRevision || 0) + 1, validationError: null }))}>Bỏ ảnh</button>
      </div>}
      <div className="chat-composer-row">
      <ImagePicker key={id} disabled={busy || peerUnavailable} onPick={(image, error) => update(id, s => ({ ...s, image,
        confirmSend: false, validationError: error, draftRevision: (s.draftRevision || 0) + 1 }))} />
      <textarea aria-label="Nội dung tin nhắn" aria-description="Enter để gửi, Shift+Enter để xuống dòng" ref={composer} rows={1}
        placeholder={group ? 'Viết tin nhắn…' : `Nhắn tin cho ${conversation.user?.displayName || 'người nhận'}`}
        value={state.draft} disabled={busy || peerUnavailable} onChange={e => {
          const draft = e.target.value;
          update(id, s => ({ ...s, draft, confirmSend: false, draftRevision: (s.draftRevision || 0) + 1, validationError: null }));
          if (draft.trim()) realtime.current?.reportTyping(id);
        }}
        onCompositionStart={() => { composing.current = true; }} onCompositionEnd={() => { composing.current = false; }}
        onKeyDown={e => { if (e.key === 'Enter' && !e.shiftKey && !composing.current && !e.nativeEvent.isComposing && e.nativeEvent.keyCode !== 229 && !window.matchMedia('(pointer: coarse)').matches) { e.preventDefault(); send(); } }} />
      <div className="dm-composer-actions">
        <button className="chat-primary" type="button" disabled={busy || peerUnavailable} onClick={() => send()}>{unresolved ? 'Gửi tin mới' : 'Gửi'} <span aria-hidden="true">↗</span></button>
      </div>
      </div>
      {state.draft.length >= 1800 && <small className={validation.error === 'CONTENT_TOO_LONG' ? 'chat-count--over' : 'chat-count'}>
        {validation.content?.length ?? state.draft.length}/2000
      </small>}
      {unresolved && <button className="chat-composer-reset" type="button" disabled={busy} onClick={() => update(id, s => ({ ...s, draft: '', image: null, confirmSend: false,
        replyDraft: null, draftRevision: (s.draftRevision || 0) + 1, validationError: null }))}>Soạn tin mới</button>}
      {state.confirmSend && <div className="dm-warning">
        <button type="button" disabled={busy} onClick={() => send(null, true)}>Gửi kèm cảnh báo</button>
        <button type="button" onClick={() => update(id, s => ({ ...s, confirmSend: false, validationError: null }))}>Quay lại sửa</button>
      </div>}
      {state.validationError && <p role="alert">{state.validationError}</p>}
      {peerUnavailable && <p role="status">Người này hiện không nhận tin mới. Bạn vẫn có thể xem lịch sử và sửa/xóa tin của mình.</p>}
      {unresolved && <p role="alert">Chọn “Thử gửi lại” trên tin chưa xác nhận để tránh gửi trùng.</p>}
    </div>
  </>;
}
