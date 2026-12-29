import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';

export function isChannelMessageEvent(event, serverId, channelId) {
  const m = event?.message;
  return Boolean(
    event?.eventId
    && event.serverId === serverId
    && event.channelId === channelId
    && m?.channelId === channelId
    && m.id
    && m.clientMessageId
    && m.author?.id
    && typeof m.sequence === 'string' && /^[1-9]\d*$/.test(m.sequence)
    && typeof m.version === 'string' && /^[1-9]\d*$/.test(m.version),
  );
}

export function isChannelRevokedEvent(event, serverId, channelId, currentMembershipId = null) {
  if (!event?.eventId || event.serverId !== serverId) return false;
  if (event.channelId !== null && event.channelId !== channelId) return false;
  if (typeof event.membershipId !== 'string' || !event.membershipId) return false;
  if (!['permission_changed', 'membership_left', 'channel_deleted', 'session_revoked', 'account_unavailable'].includes(event.reason)) {
    return false;
  }
  if (currentMembershipId && event.membershipId !== currentMembershipId) return false;
  return true;
}

export function readChannelHubProblem(error) {
  const text = error?.message || '';
  try {
    const start = text.indexOf('{');
    const end = text.lastIndexOf('}');
    if (start < 0 || end <= start) return null;
    const problem = JSON.parse(text.slice(start, end + 1));
    return [400, 401, 403, 404, 409, 503].includes(problem.status) && typeof problem.errorCode === 'string'
      ? problem
      : null;
  } catch {
    return null;
  }
}

// One transport per ChannelChat instance / actor. Switching channels awaits UnsubscribeChannel
// before the next SubscribeChannel; event buffering precedes both start and invoke; recovery is REST-only.
export function createChannelRealtime({
  getToken,
  isCurrent,
  onState,
  onRevoked,
  onSessionRevoked,
  onProblem,
  connection,
}) {
  const hub = connection || new HubConnectionBuilder()
    .withUrl('/hubs/chat', {
      accessTokenFactory: async () => {
        if (!isCurrent()) throw new Error('Actor changed');
        const token = await getToken();
        if (!isCurrent()) throw new Error('Actor changed');
        return token;
      },
    })
    .withAutomaticReconnect({
      nextRetryDelayInMilliseconds: (ctx) => Math.min(500 * 2 ** Math.min(ctx.previousRetryCount, 5), 10_000),
    })
    .configureLogging(LogLevel.None)
    .build();

  let selected = null;
  let subscribed = null;
  let closed = false;
  let transition = Promise.resolve();
  let retryTimer;
  let lastTypingAt = 0;

  const current = (target) => !closed && isCurrent() && selected === target;

  const schedule = (target) => {
    clearTimeout(retryTimer);
    retryTimer = setTimeout(() => {
      if (target && current(target)) {
        void select(
          { serverId: target.serverId, channelId: target.channelId, membershipId: target.membershipId },
          target,
        );
      }
    }, 1000);
  };

  const flush = () => {
    const target = selected;
    if (!target || !current(target)) return;
    target.ready = true;
    for (const event of target.buffer.values()) {
      target.onMessage(event);
    }
    target.buffer.clear();
  };

  hub.on('ChannelMessageChanged', (event) => {
    const target = selected;
    if (!target || !current(target) || !isChannelMessageEvent(event, target.serverId, target.channelId)) return;
    if (target.ready) {
      target.onMessage(event);
    } else {
      const previous = target.buffer.get(event.message.id);
      if (!previous || BigInt(previous.message.version) < BigInt(event.message.version)) {
        target.buffer.set(event.message.id, event);
      }
      if (target.buffer.size > 1000) {
        target.buffer.clear();
        selected = null;
        subscribed = null;
        onState?.('offline');
        void hub.stop();
      }
    }
  });

  hub.on('ChannelTyping', event => {
    const target = selected;
    if (!target || !current(target) || subscribed?.channelId !== target.channelId) return;
    if (event?.serverId === target.serverId && event.channelId === target.channelId
      && typeof event.userId === 'string' && event.userId) target.onTyping?.(event);
  });

  hub.on('MessageReactionsChanged', event => {
    const target = selected;
    if (!target || !current(target) || subscribed?.channelId !== target.channelId) return;
    if (event?.serverId === target.serverId && event.channelId === target.channelId && event.messageId)
      target.onReactionsChanged?.(event);
  });

  hub.on('ChannelAccessRevoked', (event) => {
    const target = selected;
    if (!target || !current(target)) return;
    if (!isChannelRevokedEvent(event, target.serverId, target.channelId, target.membershipId)) return;
    selected = null;
    subscribed = null;
    onState?.('offline');
    onRevoked?.(event);
    if (event.reason === 'session_revoked' || event.reason === 'account_unavailable') {
      void hub.stop();
    }
  });

  hub.on('AccessRevoked', (event) => {
    if (closed || !isCurrent() || !event || !['session', 'user'].includes(event.scope)) return;
    selected = null;
    subscribed = null;
    onState?.('offline');
    onSessionRevoked?.(event);
    void hub.stop();
  });

  hub.onclose(() => {
    subscribed = null;
    if (selected) {
      selected.ready = false;
      selected.buffer.clear();
    }
    if (!closed && isCurrent()) {
      onState?.('offline');
      if (typeof navigator === 'undefined' || navigator.onLine !== false) {
        schedule(selected);
      }
    }
  });

  const handleOffline = () => {
    if (closed || !isCurrent()) return;
    clearTimeout(retryTimer);
    subscribed = null;
    if (selected) {
      selected.ready = false;
      selected.buffer.clear();
    }
    onState?.('offline');
    void hub.stop()?.catch?.(() => {});
  };

  const handleOnline = () => {
    if (closed || !isCurrent() || !selected) return;
    clearTimeout(retryTimer);
    void select(
      { serverId: selected.serverId, channelId: selected.channelId, membershipId: selected.membershipId },
      selected,
    );
  };

  if (typeof window !== 'undefined' && typeof window.addEventListener === 'function') {
    window.addEventListener('offline', handleOffline);
    window.addEventListener('online', handleOnline);
  }

  hub.onreconnecting?.(() => {
    subscribed = null;
    if (selected) {
      selected.ready = false;
      selected.buffer.clear();
    }
    if (!closed && isCurrent()) onState?.('offline');
  });

  hub.onreconnected?.(() => {
    subscribed = null;
    if (selected && !closed && isCurrent()) {
      void select(
        { serverId: selected.serverId, channelId: selected.channelId, membershipId: selected.membershipId },
        selected,
      );
    }
  });

  function select(scope, { onMessage, loadHistory, onTyping, onReactionsChanged } = {}) {
    if (scope?.channelId !== selected?.channelId) lastTypingAt = 0;
    const target = scope?.serverId && scope?.channelId
      ? {
        serverId: scope.serverId,
        channelId: scope.channelId,
        membershipId: scope.membershipId || null,
        onMessage,
        loadHistory,
        onTyping,
        onReactionsChanged,
        ready: false,
        buffer: new Map(),
      }
      : null;
    selected = target;

    transition = transition.catch(() => {}).then(async () => {
      if (closed || !isCurrent() || selected !== target) return;
      try {
        if (subscribed) {
          await hub.invoke('UnsubscribeChannel', {
            serverId: subscribed.serverId,
            channelId: subscribed.channelId,
          });
          subscribed = null;
        }
        if (!target) {
          onState?.('offline');
          return;
        }
        onState?.('connecting');
        if (hub.state === HubConnectionState.Disconnected || hub.state === 'Disconnected') {
          await hub.start();
        }
        if (!current(target)) return;
        const ack = await hub.invoke('SubscribeChannel', {
          serverId: target.serverId,
          channelId: target.channelId,
        });
        if (ack?.serverId !== target.serverId || ack?.channelId !== target.channelId || ack?.subscribed !== true) {
          throw new Error('Channel subscription rejected');
        }
        subscribed = { serverId: target.serverId, channelId: target.channelId };
        if (!current(target)) return;
        onState?.('recovering');
        if (await target.loadHistory() && current(target)) {
          flush();
          onState?.('online');
        } else if (current(target)) {
          schedule(target);
        }
      } catch (error) {
        if (target && current(target)) {
          onState?.('offline');
          const problem = readChannelHubProblem(error);
          onProblem?.({
            serverId: target.serverId,
            channelId: target.channelId,
            status: problem?.status ?? null,
            errorCode: problem?.errorCode || 'REALTIME_UNAVAILABLE',
          });
          // REST remains available when transport is offline, but never load history after an explicit denial.
          if ((!problem || problem.status === 503) && error?.message !== 'Channel subscription rejected') {
            if (await target.loadHistory() && current(target)) {
              flush();
            }
            if (current(target)) {
              schedule(target);
            }
          }
        }
      }
    });
    return transition;
  }

  return {
    select,
    flush,
    reportTyping(serverId, channelId) {
      const target = selected;
      const now = Date.now();
      if (!target || !current(target) || subscribed?.serverId !== serverId || subscribed.channelId !== channelId
        || target.serverId !== serverId || target.channelId !== channelId
        || hub.state !== HubConnectionState.Connected || now - lastTypingAt < 2200) return;
      lastTypingAt = now;
      void hub.invoke('ReportChannelTyping', { serverId, channelId }).catch(() => {});
    },
    stop() {
      closed = true;
      clearTimeout(retryTimer);
      selected = null;
      subscribed = null;
      if (typeof window !== 'undefined' && typeof window.removeEventListener === 'function') {
        window.removeEventListener('offline', handleOffline);
        window.removeEventListener('online', handleOnline);
      }
      return hub.stop();
    },
  };
}

