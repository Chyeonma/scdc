import React, { useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { getAccessToken, sessionStore } from '../api.js';
import { validateDmText } from '../dmTextPolicy.js';
import { initials } from '../components/ServerRail.jsx';
import { ImagePicker, ModeratedContent, guarded, hasImage, moderationErrors } from '../components/ModeratedContent.jsx';
import { MessageActions, MessageReactions } from '../components/MessageActions.jsx';
import { TypingIndicator, useTypingUsers } from '../components/TypingIndicator.jsx';
import { useMessageReactions } from '../useMessageReactions.js';
import {
  deleteChannelMessage,
  editChannelMessage,
  getChannelMessages,
  sendChannelMessage,
} from './api.js';
import { createChannelRealtime } from './channelRealtime.js';
import {
  DEFAULT_CHANNEL_CHAT_MODE,
  createChannelChatSource,
  createChannelOperation,
  describeChannelChatError,
  describeChannelRevocation,
  emptyChannelSpaceState,
  isChannelAccessLost,
  mergeChannelLatestPage,
  mergeChannelMessages,
  recoverChannelHistory,
  sendChannelOperation,
} from './channelChatState.js';

const dayFormat = new Intl.DateTimeFormat('vi-VN', { dateStyle: 'full' });
const timeFormat = new Intl.DateTimeFormat('vi-VN', { hour: '2-digit', minute: '2-digit' });

function messageDay(value) {
  const time = Date.parse(value);
  return Number.isFinite(time) ? dayFormat.format(time) : null;
}

const checkDraft = ({ draft, image }) => validateDmText(image && !draft.trim() ? '[Ảnh]' : draft);

const validationMessages = {
  CONTENT_EMPTY: 'Nhập nội dung tin nhắn có ký tự hiển thị.',
  CONTENT_INVALID: 'Nội dung chứa Unicode không hợp lệ hoặc ký tự NUL.',
  CONTENT_TOO_LONG: 'Nội dung vượt quá giới hạn 2.000 đơn vị UTF-16.',
};

const defaultApiAdapter = {
  getChannelMessages,
  sendChannelMessage,
  editChannelMessage,
  deleteChannelMessage,
};

export function ChannelChat({
  actorId,
  author,
  serverId,
  membershipId = null,
  channel,
  spacesRef,
  mode = DEFAULT_CHANNEL_CHAT_MODE,
  source: injectedSource = null,
  onOpenProfile,
  notify,
  onConnectionState,
  onChannelUnavailable,
}) {
  const channelId = channel.id;
  const { users: typingUsers, clearTyping, resetTyping, receiveTyping } = useTypingUsers(channelId, actorId);
  const source = useMemo(
    () => injectedSource || createChannelChatSource({ mode, apiAdapter: defaultApiAdapter }),
    [injectedSource, mode],
  );
  const [, setVersion] = useState(0);
  const [connectionState, setConnectionState] = useState('offline');
  useEffect(() => {
    onConnectionState?.(source.mode === 'mock' ? 'online' : connectionState);
  }, [source.mode, connectionState, onConnectionState]);
  const active = useRef(true);
  const realtime = useRef(null);
  const requests = useRef(new Set());
  const historyRequest = useRef(null);
  const historyGeneration = useRef(0);
  const inFlightLatest = useRef(null);
  const locked = useRef(new Map());
  const timeline = useRef(null);
  const composer = useRef(null);
  const scrollChange = useRef(null);
  const lastChannelId = useRef(null);
  const currentChannelRef = useRef(channelId);
  currentChannelRef.current = channelId;
  const atLatest = useRef(true);
  const composing = useRef(false);
  const [showLatest, setShowLatest] = useState(false);

  const readSpace = (id) => spacesRef.current[id] || emptyChannelSpaceState();
  const state = readSpace(channelId);
  const reactionPath = source.mode === 'api' && channel.kind === 'text' && !state.unavailable
    ? `/servers/${encodeURIComponent(serverId)}/channels/${encodeURIComponent(channelId)}/messages` : null;
  const reactions = useMessageReactions(reactionPath, actorId, state.rows);
  const validation = checkDraft(state);

  const updateSpace = (id, updater) => {
    const nextState = updater(readSpace(id));
    spacesRef.current = { ...spacesRef.current, [id]: nextState };
    if (active.current) setVersion((v) => v + 1);
  };

  function purgeChannel(id, message, meta = null) {
    spacesRef.current = {
      ...spacesRef.current,
      [id]: {
        ...emptyChannelSpaceState(),
        unavailable: true,
        unavailableKind: meta?.kind || 'unavailable',
        unavailableTitle: meta?.title || 'Phòng không khả dụng',
        unavailableMessage: message || meta?.message || 'Phòng không còn khả dụng hoặc bạn không còn quyền xem phòng này.',
      },
    };
    if (active.current) setVersion((v) => v + 1);
  }

  const handleRealtimeMessage = (targetChannel, event) => {
    const msg = event.message;
    if (msg.author?.id === actorId && locked.current.get(targetChannel) === msg.clientMessageId) {
      locked.current.delete(targetChannel);
    }
    updateSpace(targetChannel, (s) => {
      const pendingRow = s.rows.find(
        (r) => !r.id && r.author?.id === actorId && r.clientMessageId === msg.clientMessageId,
      );
      const unchangedDraft = pendingRow?.operation
        && (s.draftRevision || 0) === pendingRow.operation.draftRevision
        && validateDmText(s.draft).content === pendingRow.operation.content;
      return {
        ...s,
        draft: unchangedDraft ? '' : s.draft,
          image: unchangedDraft ? null : s.image,
          confirmSend: unchangedDraft ? false : s.confirmSend,
        edit: msg.deletedAt && s.edit?.id === msg.id ? null : s.edit,
        deleting: msg.deletedAt && s.deleting?.id === msg.id ? null : s.deleting,
        rows: mergeChannelMessages(s.rows, [msg]),
      };
    });
  };

  useEffect(() => {
    active.current = true;
    if (source.mode === 'mock' || channel.kind !== 'text') {
      realtime.current = null;
      const unsubscribe = source.mode === 'mock' && channel.kind === 'text' && typeof source.subscribeEvents === 'function'
        ? source.subscribeEvents((event) => {
          if (!active.current) return;
          if (event.type === 'message' && event.message) {
            clearTyping(event.message.author?.id);
            handleRealtimeMessage(event.channelId || channelId, event);
          } else if (event.type === 'revoked') {
            const target = event.channelId || channelId;
            if (target === currentChannelRef.current) {
              historyGeneration.current++;
              historyRequest.current?.abort();
            }
            const info = describeChannelRevocation(event.reason);
            purgeChannel(target, info.message, info);
          }
        })
        : null;
      return () => {
        active.current = false;
        unsubscribe?.();
        historyRequest.current?.abort();
        requests.current.forEach((req) => req.abort());
        requests.current.clear();
      };
    }
    const live = createChannelRealtime({
      getToken: getAccessToken,
      isCurrent: () => active.current && sessionStore.getSnapshot()?.user?.id === actorId,
      onState: (status) => {
        if (active.current && status === 'offline') resetTyping();
        if (active.current) setConnectionState(status);
      },
      onProblem: (problem) => {
        if (!active.current) return;
        if (problem.status === 404 || problem.errorCode === 'RESOURCE_NOT_FOUND') {
          historyGeneration.current++;
          historyRequest.current?.abort();
          purgeChannel(problem.channelId, 'Phòng không còn khả dụng hoặc bạn đã mất quyền xem phòng này.');
        } else if (problem.status === 403 || problem.errorCode === 'ACCOUNT_ACCESS_DENIED') {
          historyGeneration.current++;
          historyRequest.current?.abort();
          purgeChannel(problem.channelId, 'Tài khoản cần xác minh email chính trước khi đọc hoặc gửi tin nhắn phòng.');
        }
      },
      onRevoked: (event) => {
        if (!active.current) return;
        historyGeneration.current++;
        historyRequest.current?.abort();
        if (event.reason === 'session_revoked') {
          requests.current.forEach((req) => req.abort());
          spacesRef.current = {};
          sessionStore.clear();
          return;
        }
        const target = event.channelId || channelId;
        const info = describeChannelRevocation(event.reason);
        purgeChannel(target, info.message, info);
      },
      onSessionRevoked: (event) => {
        historyGeneration.current++;
        historyRequest.current?.abort();
        requests.current.forEach((req) => req.abort());
        if (event?.scope === 'user' || event?.reason === 'account_unavailable') {
          spacesRef.current = {
            [channelId]: {
              ...emptyChannelSpaceState(),
              unavailable: true,
              unavailableMessage: 'Tài khoản không còn đủ điều kiện truy cập hoặc email chính chưa xác minh.',
            },
          };
          if (active.current) setVersion((v) => v + 1);
          return;
        }
        spacesRef.current = {};
        sessionStore.clear();
      },
    });
    realtime.current = live;
    return () => {
      active.current = false;
      void live.stop();
      historyRequest.current?.abort();
      requests.current.forEach((req) => req.abort());
      requests.current.clear();
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [actorId, source, channel.kind]);

  useEffect(() => {
    if (channel.kind !== 'text') return undefined;
    inFlightLatest.current = null;
    if (source.mode === 'mock') {
      void loadHistory(false);
    } else {
      if (!readSpace(channelId).historyLoaded) {
        void loadHistory(false);
      }
      void realtime.current?.select(
        { serverId, channelId, membershipId },
        {
          loadHistory: () => loadHistory(false, { silent: readSpace(channelId).historyLoaded }),
          onMessage: (event) => {
            clearTyping(event.message.author?.id);
            handleRealtimeMessage(channelId, event);
          },
          onTyping: receiveTyping,
          onReactionsChanged: (event) => void reactions.refreshNow.current?.(event?.messageId),
        },
      );
    }
    return () => {
      historyGeneration.current++;
      inFlightLatest.current = null;
      historyRequest.current?.abort();
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [actorId, serverId, channelId, membershipId, source, channel.kind]);

  // Automatic background polling: fast recovery if initial load/realtime failed,
  // plus gentle delta sync when idle so users never have to hit F5 or click Reload manually.
  useEffect(() => {
    if (source.mode === 'mock' || channel.kind !== 'text' || state.unavailable) return undefined;
    const poll = (requireRecoveryOnly) => {
      if (typeof document !== 'undefined' && document.visibilityState === 'hidden') return;
      const cached = readSpace(channelId);
      if (cached.unavailable || cached.historyLoading || cached.mutationBusy || locked.current.has(channelId)) return;
      const needsRecovery = !cached.historyLoaded || Boolean(cached.historyError) || connectionState !== 'online';
      if (requireRecoveryOnly && !needsRecovery) return;
      if (connectionState === 'offline' && realtime.current && !inFlightLatest.current) {
        void realtime.current.select(
          { serverId, channelId, membershipId },
          {
            loadHistory: () => loadHistory(false, { silent: true }),
            onMessage: (event) => handleRealtimeMessage(channelId, event),
          },
        );
        return;
      }
      void loadHistory(false, { silent: true });
    };

    const recoveryTimer = window.setInterval(() => poll(true), 3000);
    const deltaTimer = window.setInterval(() => poll(false), 10000);
    const onWake = () => poll(false);
    window.addEventListener('focus', onWake);
    document.addEventListener('visibilitychange', onWake);
    return () => {
      window.clearInterval(recoveryTimer);
      window.clearInterval(deltaTimer);
      window.removeEventListener('focus', onWake);
      document.removeEventListener('visibilitychange', onWake);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [actorId, serverId, channelId, membershipId, source, channel.kind, state.unavailable, connectionState]);

  useLayoutEffect(() => {
    const node = timeline.current;
    if (!node) return;
    const change = scrollChange.current;
    const switched = lastChannelId.current !== channelId;
    lastChannelId.current = channelId;
    if (change?.id === channelId && change?.older) {
      node.scrollTop = change.top + node.scrollHeight - change.height;
    } else if (switched || change?.id === channelId || atLatest.current) {
      node.scrollTop = node.scrollHeight;
    }
    scrollChange.current = null;
    trackScroll();
  }, [state.rows, state.historyError, state.unavailable, channelId]);

  function trackScroll() {
    const node = timeline.current;
    if (!node?.clientHeight) return;
    const distance = node.scrollHeight - node.scrollTop - node.clientHeight;
    atLatest.current = distance < 80;
    setShowLatest(distance > 220);
  }

  function isSameSessionActor() {
    if (source.mode === 'mock') return true;
    return sessionStore.getSnapshot()?.user?.id === actorId;
  }

  async function loadHistory(older, { silent = false } = {}) {
    const targetChannel = channelId;
    const cached = readSpace(targetChannel);
    if (!targetChannel || cached.unavailable || (older && (!cached.nextCursor || cached.historyLoading))) {
      return false;
    }
    if (!older && inFlightLatest.current
      && inFlightLatest.current.channelId === targetChannel
      && inFlightLatest.current.generation === historyGeneration.current) {
      return inFlightLatest.current.promise;
    }
    if (silent && cached.historyLoading) return false;

    historyRequest.current?.abort();
    const generation = ++historyGeneration.current;
    const request = new AbortController();
    historyRequest.current = request;
    requests.current.add(request);
    const beforeScroll = older && timeline.current
      ? { top: timeline.current.scrollTop, height: timeline.current.scrollHeight }
      : null;

    if (!silent) {
      updateSpace(targetChannel, (s) => ({ ...s, historyLoading: true, historyError: null }));
    }

    const execute = async () => {
      try {
        const current = () => active.current && !request.signal.aborted
          && generation === historyGeneration.current && isSameSessionActor();

        if (!older && cached.historyLoaded) {
          const done = await recoverChannelHistory({
            cache: cached,
            isCurrent: current,
            read: (params) => source.getMessages(actorId, serverId, targetChannel, { ...params, signal: request.signal }),
            merge: (items) => {
              if (items.some((m) => m.author?.id === actorId && m.clientMessageId === locked.current.get(targetChannel))) {
                locked.current.delete(targetChannel);
              }
              updateSpace(targetChannel, (s) => ({ ...s, rows: mergeChannelMessages(s.rows, items) }));
            },
            progress: (patch) => updateSpace(targetChannel, (s) => ({ ...s, ...patch })),
          });
          if (!done || !current()) return false;
          updateSpace(targetChannel, (s) => ({ ...s, historyLoading: false, historyError: null }));
          return true;
        }

        const page = await source.getMessages(actorId, serverId, targetChannel, {
          before: older ? cached.nextCursor : null,
          signal: request.signal,
        });
        if (!current()) return false;
        const node = timeline.current;
        scrollChange.current = {
          id: targetChannel,
          older,
          top: beforeScroll?.top ?? node?.scrollTop ?? 0,
          height: beforeScroll?.height ?? node?.scrollHeight ?? 0,
        };
        updateSpace(targetChannel, (s) => ({
          ...s,
          rows: older ? mergeChannelMessages(s.rows, page.items) : mergeChannelLatestPage(s.rows, page),
          nextCursor: page.nextCursor,
          resumeCursor: older ? s.resumeCursor : page.resumeCursor,
          throughSequence: page.throughSequence,
          historyLoading: false,
          historyLoaded: true,
          historyError: null,
          failedOlder: false,
        }));
        return true;
      } catch (error) {
        if (!active.current || request.signal.aborted || generation !== historyGeneration.current) return false;
        if (isChannelAccessLost(error)) {
          const described = describeChannelChatError(error);
          purgeChannel(targetChannel, described.message, {
            kind: described.unavailableKind,
            title: described.unavailableTitle,
          });
          return false;
        }
        if (beforeScroll) scrollChange.current = { id: targetChannel, older: true, ...beforeScroll };
        const described = describeChannelChatError(error);
        updateSpace(targetChannel, (s) => ({
          ...s,
          historyLoading: false,
          historyError: described.message,
          historyErrorCode: described.code,
          failedOlder: older,
        }));
        return false;
      } finally {
        requests.current.delete(request);
      }
    };

    if (!older) {
      const promise = execute().finally(() => {
        if (inFlightLatest.current?.promise === promise) inFlightLatest.current = null;
      });
      inFlightLatest.current = { channelId: targetChannel, generation, promise };
      return promise;
    }
    return execute();
  }

  function pickImage(image, error) {
    updateSpace(channelId, s => ({
      ...s, image, validationError: error, confirmSend: false,
      draftRevision: (s.draftRevision || 0) + 1,
    }));
  }

  async function send(existingRow = null, confirmed = false) {
    const targetChannel = channelId;
    const current = readSpace(targetChannel);
    if (!targetChannel || current.unavailable || locked.current.has(targetChannel)) return;
    if (!existingRow && validation.error) {
      updateSpace(targetChannel, (s) => ({
        ...s,
        validationError: validationMessages[validation.error] || 'Nội dung tin nhắn không hợp lệ.',
      }));
      return;
    }

    const operation = existingRow
      ? existingRow.operation
      : Object.freeze({
          ...createChannelOperation(actorId, serverId, targetChannel, validation.content, current.draftRevision || 0),
          image: current.image?.data,
          confirmed: confirmed || undefined,
        });
    if (!operation || operation.actorId !== actorId || operation.channelId !== targetChannel || operation.serverId !== serverId) {
      return;
    }

    locked.current.set(targetChannel, operation.clientMessageId);
    if (!existingRow) scrollChange.current = { id: targetChannel };
    const request = new AbortController();
    requests.current.add(request);

    const optimisticAuthor = author || { id: actorId, username: 'ban', displayName: 'Bạn' };
    updateSpace(targetChannel, (s) => ({
      ...s,
      validationError: null,
      rows: existingRow
        ? s.rows.map((row) => (!row.id && row.author?.id === actorId && row.clientMessageId === operation.clientMessageId
          ? { ...row, status: 'sending', error: null, nonRetryable: false }
          : row))
        : [
          ...s.rows,
          {
            clientMessageId: operation.clientMessageId,
            content: operation.content,
            author: optimisticAuthor,
            operation,
            status: 'sending',
          },
        ],
    }));

    try {
      const response = await sendChannelOperation(
        operation,
        (act, srv, ch, clientId, body, opts) => source.sendMessage(act, srv, ch, clientId, body, { ...opts, author: optimisticAuthor, image: operation.image, confirmed: operation.confirmed }),
        { signal: request.signal },
      );
      if (!active.current || request.signal.aborted || !isSameSessionActor()) return;
      updateSpace(targetChannel, (s) => {
        const unchangedDraft = (s.draftRevision || 0) === operation.draftRevision
          && checkDraft(s).content === operation.content;
        return {
          ...s,
          draft: unchangedDraft ? '' : s.draft,
          image: unchangedDraft ? null : s.image,
          confirmSend: unchangedDraft ? false : s.confirmSend,
          rows: mergeChannelMessages(s.rows, [response]),
        };
      });
    } catch (error) {
      if (!active.current || request.signal.aborted || !isSameSessionActor()) return;
      if (isChannelAccessLost(error)) {
        const described = describeChannelChatError(error);
        purgeChannel(targetChannel, described.message, {
          kind: described.unavailableKind,
          title: described.unavailableTitle,
        });
        return;
      }
      const code = error?.problem?.errorCode || error?.errorCode;
      if (Object.hasOwn(moderationErrors, code)) {
        updateSpace(targetChannel, (s) => ({
          ...s,
          rows: s.rows.filter(row => row.id || row.clientMessageId !== operation.clientMessageId),
          validationError: moderationErrors[code],
          confirmSend: code === 'CONFIRMATION_REQUIRED' && (s.draftRevision || 0) === operation.draftRevision,
        }));
        return;
      }
      const described = describeChannelChatError(error);
      updateSpace(targetChannel, (s) => ({
        ...s,
        rows: s.rows.map((row) => (!row.id && row.author?.id === actorId && row.clientMessageId === operation.clientMessageId
          ? { ...row, status: 'error', error: described.message, errorCode: described.code, nonRetryable: described.nonRetryable }
          : row)),
      }));
    } finally {
      if (locked.current.get(targetChannel) === operation.clientMessageId) {
        locked.current.delete(targetChannel);
      }
      requests.current.delete(request);
    }
  }

  function discardFailedRow(clientMessageId) {
    updateSpace(channelId, (s) => ({
      ...s,
      rows: s.rows.filter((row) => !(!row.id && row.author?.id === actorId && row.clientMessageId === clientMessageId)),
    }));
    composer.current?.focus();
  }

  function quoteMessage(row, name) {
    const text = row.content.replace(/\s+/g, ' ').trim();
    const excerpt = Array.from(text).slice(0, 120).join('');
    const quote = `> ${name}: ${excerpt}${excerpt.length < text.length ? '…' : ''}\n\n`;
    updateSpace(channelId, s => ({
      ...s,
      draft: quote + s.draft,
      draftRevision: (s.draftRevision || 0) + 1,
      validationError: null,
    }));
    composer.current?.focus();
  }

  async function mutate(row, deleting) {
    const targetChannel = channelId;
    const current = readSpace(targetChannel);
    if (row.author?.id !== actorId || !row.id || current.unavailable || current.mutationBusy) return;

    const edit = current.edit;
    const deleteState = current.deleting;
    const checked = deleting ? null : validateDmText(edit?.text);
    if (checked?.error) {
      updateSpace(targetChannel, (s) => ({
        ...s,
        mutationError: validationMessages[checked.error] || 'Nội dung tin nhắn không hợp lệ.',
      }));
      return;
    }

    const expectedVersion = deleting ? deleteState?.version : edit?.version;
    if (!expectedVersion) return;

    const request = new AbortController();
    requests.current.add(request);
    updateSpace(targetChannel, (s) => ({ ...s, mutationBusy: row.id, mutationError: null }));

    try {
      const response = deleting
        ? await source.deleteMessage(actorId, serverId, targetChannel, row.id, expectedVersion, { signal: request.signal })
        : await source.editMessage(actorId, serverId, targetChannel, row.id, checked.content, expectedVersion, { signal: request.signal, confirmed: edit.confirmed });

      if (!active.current || request.signal.aborted || !isSameSessionActor()) return;
      updateSpace(targetChannel, (s) => ({
        ...s,
        rows: mergeChannelMessages(s.rows, [response]),
        edit: null,
        deleting: null,
        mutationError: null,
      }));
    } catch (error) {
      if (!active.current || request.signal.aborted || !isSameSessionActor()) return;
      if (isChannelAccessLost(error)) {
        const described = describeChannelChatError(error);
        purgeChannel(targetChannel, described.message, {
          kind: described.unavailableKind,
          title: described.unavailableTitle,
        });
        return;
      }
      const code = error?.problem?.errorCode || error?.errorCode;
      const described = describeChannelChatError(error);
      updateSpace(targetChannel, (s) => ({
        ...s,
        mutationError: moderationErrors[code] || described.message,
        edit: !deleting && s.edit === edit && code === 'CONFIRMATION_REQUIRED'
          ? { ...edit, confirmed: true } : s.edit,
      }));
      if ((code === 'VERSION_CONFLICT' || code === 'MESSAGE_DELETED') && currentChannelRef.current === targetChannel) {
        await loadHistory(false);
        if (!active.current || !isSameSessionActor()) return;
        updateSpace(targetChannel, (s) => ({
          ...s,
          edit: null,
          deleting: null,
          mutationError: 'Tin đã thay đổi. Đã tải bản hiện tại; hãy kiểm tra trước khi sửa hoặc xóa tiếp.',
        }));
      }
    } finally {
      requests.current.delete(request);
      if (active.current) {
        updateSpace(targetChannel, (s) => ({ ...s, mutationBusy: null }));
      }
    }
  }

  if (channel.kind !== 'text') {
    return <section className="community-channel-chat" aria-label="Tin nhắn phòng">
      <p role="status">Phòng thoại không hỗ trợ lịch sử tin nhắn văn bản.</p>
    </section>;
  }

  if (state.unavailable) {
    return <section className="community-channel-chat" aria-label="Tin nhắn phòng">
      <div className="community-notice channel-chat-unavailable" role="status" data-unavailable-kind={state.unavailableKind || 'unavailable'}>
        <h3>{state.unavailableTitle || 'Phòng không khả dụng'}</h3>
        <p>{state.unavailableMessage}</p>
        {onChannelUnavailable && (
          <button type="button" className="btn btn--secondary" onClick={onChannelUnavailable}>
            Tải lại danh sách phòng
          </button>
        )}
      </div>
    </section>;
  }

  const busy = state.rows.some((row) => row.status === 'sending');
  const unresolved = state.rows.some((row) => row.status === 'error');

  return <section className="community-channel-chat" aria-label={`Trò chuyện phòng ${channel.name}`}>
    <div className="channel-chat-toolbar">
      <button
        type="button"
        className="btn btn--secondary channel-chat-reload"
        disabled={state.historyLoading}
        onClick={() => {
          if (source.mode !== 'mock' && connectionState === 'offline' && realtime.current) {
            void realtime.current.select(
              { serverId, channelId, membershipId },
              {
                loadHistory: () => loadHistory(false),
                onMessage: (event) => handleRealtimeMessage(channelId, event),
              },
            );
          } else {
            void loadHistory(false);
          }
        }}
      >
        ↻ Tải lại tin nhắn
      </button>
    </div>

    <div className="channel-chat-body">
      <div
        className="chat-timeline dm-text-timeline channel-chat-timeline"
        ref={timeline}
        onScroll={trackScroll}
        aria-label="Lịch sử tin nhắn phòng"
      >
        {state.nextCursor && (
          <button
            className="chat-load-older"
            type="button"
            disabled={state.historyLoading}
            onClick={() => void loadHistory(true)}
          >
            Tải tin cũ hơn
          </button>
        )}

        {state.mutationError && (
          <p className="chat-notice" role="alert">{state.mutationError}</p>
        )}
        {reactions.error && <p className="chat-notice" role="alert">{reactions.error}</p>}

        {state.historyError && (
          <div className="chat-notice" role="alert">
            <span>Không tải được lịch sử: {state.historyError}</span>
            <button
              type="button"
              onClick={() => void loadHistory(
                state.historyErrorCode === 'CURSOR_INVALID' || state.historyErrorCode === 'ACCESS_CHANGED'
                  ? false
                  : state.failedOlder,
              )}
            >
              Thử tải lại
            </button>
          </div>
        )}

        {state.rows.length === 0 && !state.historyError && (
          <div className="timeline-empty chat-empty channel-chat-empty">
            <span className="chat-empty__mark" aria-hidden="true">#</span>
            {state.historyLoaded ? (
              <>
                <h3>Chưa có tin nhắn trong #{channel.name}</h3>
                <p>Hãy gửi tin nhắn đầu tiên để bắt đầu trao đổi.</p>
              </>
            ) : (
              <p role="status">Đang tải tin nhắn phòng…</p>
            )}
          </div>
        )}

        <div className="chat-message-list">
          {state.rows.map((row, index) => {
            const mine = row.author?.id === actorId;
            const actionable = Boolean(row.id) && !row.deletedAt;
            const react = actionable && !mine && reactionPath ? emoji => void reactions.toggle(row, emoji) : undefined;
            const reactionValues = reactions.values[row.id];
            const reactionBusy = reactions.busy?.has(row.id);
            const name = row.author?.displayName || row.author?.username || 'Thành viên';
            const unavailableAuthor = row.author?.availability === 'unavailable';
            const day = messageDay(row.createdAt);
            const newDay = day && day !== messageDay(state.rows[index - 1]?.createdAt);
            return (
              <React.Fragment key={row.id || `${row.author?.id}:${row.clientMessageId}`}>
                {newDay && <div className="chat-day"><span>{day}</span></div>}
                <article
                  className={`dm-text-message channel-chat-message${mine ? ' is-own' : ''}`}
                  data-status={row.status}
                  data-message-id={row.id}
                  data-sequence={row.sequence}
                  data-version={row.version}
                >
                  {row.author && (
                    onOpenProfile ? (
                      <button
                        className="chat-avatar chat-avatar-button"
                        type="button"
                        aria-label={`Xem hồ sơ ${name}`}
                        onClick={() => onOpenProfile(row.author)}
                      >
                        {initials(name)}
                      </button>
                    ) : (
                      <span className="chat-avatar" aria-hidden="true">{initials(name)}</span>
                    )
                  )}
                  <div className="chat-message-body">
                    <div className="chat-message-meta">
                      <strong>{mine ? 'Bạn' : name}</strong>
                      {unavailableAuthor && <small>(Tài khoản không khả dụng)</small>}
                      {day && <time dateTime={row.createdAt}>{timeFormat.format(Date.parse(row.createdAt))}</time>}
                      {row.editedAt && !row.deletedAt && <small>Đã sửa</small>}
                    </div>
                    <ModeratedContent key={row.version} row={row} actorId={actorId} serverId={serverId} />
                    {(actionable || mine || row.status !== 'sent') && (
                      <div className="chat-message-footer">
                        {actionable && <MessageReactions values={reactionValues} onReact={react} busy={reactionBusy} />}
                        {(mine || row.status !== 'sent') && <small role="status" className="chat-send-state">
                          {row.status === 'sent'
                            ? 'Đã gửi'
                            : row.status === 'sending'
                              ? 'Đang gửi…'
                              : `Gửi chưa xác nhận: ${row.error}`}
                        </small>}
                        {row.status === 'error' && !row.nonRetryable && (
                          <button type="button" disabled={busy} onClick={() => void send(row)}>
                            Thử gửi lại
                          </button>
                        )}
                        {row.status === 'error' && (
                          <button type="button" disabled={busy} onClick={() => discardFailedRow(row.clientMessageId)}>
                            Bỏ tin lỗi
                          </button>
                        )}
                        {actionable && (
                          <MessageActions
                            content={guarded(row) ? undefined : row.content}
                            notify={notify}
                            own={mine}
                            onReply={mine || guarded(row) ? undefined : () => quoteMessage(row, name)}
                            replyLabel="Trích dẫn để trả lời"
                            onReact={react}
                            reactions={reactionValues}
                            reactionBusy={reactionBusy}
                            mutationBusy={Boolean(state.mutationBusy)}
                            onEdit={mine && !hasImage(row) ? () => updateSpace(channelId, (s) => ({
                              ...s,
                              edit: { id: row.id, text: row.content ?? '', version: row.version },
                              deleting: null,
                              mutationError: null,
                            })) : undefined}
                            onDelete={mine ? () => updateSpace(channelId, (s) => ({
                              ...s,
                              deleting: { id: row.id, version: row.version },
                              edit: null,
                              mutationError: null,
                            })) : undefined}
                          />
                        )}
                      </div>
                    )}
                    {state.edit && state.edit.id === row.id && !row.deletedAt && (
                      <div className="dm-message-editor">
                        <textarea
                          aria-label="Sửa nội dung tin nhắn"
                          autoFocus
                          value={state.edit.text}
                          disabled={Boolean(state.mutationBusy)}
                          onChange={(event) => updateSpace(channelId, (s) => ({
                            ...s,
                            edit: { ...s.edit, text: event.target.value, confirmed: undefined },
                            mutationError: null,
                          }))}
                          onKeyDown={(event) => {
                            if (event.key === 'Escape') {
                              event.preventDefault();
                              updateSpace(channelId, (s) => ({ ...s, edit: null, mutationError: null }));
                            }
                          }}
                        />
                        <button type="button" disabled={Boolean(state.mutationBusy)} onClick={() => void mutate(row, false)}>
                          {state.edit.confirmed ? 'Lưu kèm cảnh báo' : 'Lưu thay đổi'}
                        </button>
                        <button
                          type="button"
                          disabled={Boolean(state.mutationBusy)}
                          onClick={() => updateSpace(channelId, (s) => ({ ...s, edit: null, mutationError: null }))}
                        >
                          Hủy sửa
                        </button>
                      </div>
                    )}
                    {state.deleting && state.deleting.id === row.id && !row.deletedAt && (
                      <div role="alertdialog" aria-label="Xác nhận xóa tin nhắn">
                        <p>Xóa tin nhắn này? Mọi người trong phòng sẽ thấy dòng Tin nhắn đã bị xóa.</p>
                        <button type="button" disabled={Boolean(state.mutationBusy)} onClick={() => void mutate(row, true)}>
                          Xác nhận xóa
                        </button>
                        <button
                          type="button"
                          disabled={Boolean(state.mutationBusy)}
                          onClick={() => updateSpace(channelId, (s) => ({ ...s, deleting: null, mutationError: null }))}
                        >
                          Hủy xóa
                        </button>
                      </div>
                    )}
                  </div>
                </article>
              </React.Fragment>
            );
          })}
        </div>
      </div>

      {showLatest && (
        <button
          className="chat-jump"
          type="button"
          onClick={() => {
            if (timeline.current) timeline.current.scrollTop = timeline.current.scrollHeight;
            trackScroll();
          }}
        >
          ↓ Tin mới nhất
        </button>
      )}
    </div>

    <div className="composer-container dm-text-composer channel-chat-composer">
      <TypingIndicator users={typingUsers} rows={state.rows} />
      {state.image && <div className="dm-image-draft">{state.image.name}
        <button type="button" disabled={busy} onClick={() => pickImage(null)}>Bỏ ảnh</button>
      </div>}
      <div className="chat-composer-row">
        {source.mode === 'api' && <ImagePicker key={channelId} disabled={busy} onPick={pickImage} />}
        <textarea
          aria-label="Nội dung tin nhắn phòng"
          aria-description="Enter để gửi, Shift+Enter để xuống dòng"
          ref={composer}
          rows={2}
          placeholder={`Nhắn tin trong #${channel.name}…`}
          value={state.draft}
          disabled={busy}
          onChange={(event) => {
            const draft = event.target.value;
            if (draft.trim()) realtime.current?.reportTyping(serverId, channelId);
            updateSpace(channelId, (s) => ({
              ...s,
              draft,
              draftRevision: (s.draftRevision || 0) + 1,
              validationError: null,
              confirmSend: false,
            }));
          }}
          onCompositionStart={() => { composing.current = true; }}
          onCompositionEnd={() => { composing.current = false; }}
          onKeyDown={(event) => {
            if (
              event.key === 'Enter'
              && !event.shiftKey
              && !composing.current
              && !event.nativeEvent.isComposing
              && event.nativeEvent.keyCode !== 229
              && !window.matchMedia?.('(pointer: coarse)').matches
            ) {
              event.preventDefault();
              void send();
            }
          }}
        />
        <div className="dm-composer-actions">
          <button className="chat-primary" type="button" disabled={busy} onClick={() => void send()}>
            {unresolved ? 'Gửi tin mới' : 'Gửi'} <span aria-hidden="true">↗</span>
          </button>
        </div>
      </div>
      {state.draft.length >= 1800 && (
        <small className={validation.error === 'CONTENT_TOO_LONG' ? 'chat-count--over' : 'chat-count'}>
          {validation.content?.length ?? state.draft.length}/2000
        </small>
      )}
      {state.confirmSend && <div className="dm-warning">
        <button type="button" disabled={busy} onClick={() => void send(null, true)}>Gửi kèm cảnh báo</button>
        <button type="button" disabled={busy} onClick={() => updateSpace(channelId, s => ({
          ...s, confirmSend: false, validationError: null,
        }))}>Quay lại sửa</button>
      </div>}
      {state.validationError && <p className="channel-chat-alert" role="alert">{state.validationError}</p>}
      {unresolved && !state.validationError && (
        <p className="channel-chat-hint" role="status">
          Có tin chưa xác nhận: bấm “Thử gửi lại” trên tin đó để gửi lại an toàn bằng cùng mã thao tác.
        </p>
      )}
    </div>
  </section>;
}

