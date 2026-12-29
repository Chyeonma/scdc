import { useEffect, useRef, useState } from 'react';
import { api } from './api.js';

const EMPTY = {};
const FALLBACK_POLL_MS = 30_000;
const RECENT_POLL_WINDOW = 100;

export function useMessageReactions(path, actorId, rows) {
  const scope = path && actorId ? `${actorId}:${path}` : null;
  const ids = rows.filter(row => row.id && !row.deletedAt).map(row => row.id).join(',');
  const [result, setResult] = useState(null);
  const [busy, setBusy] = useState(null);
  const [error, setError] = useState(null);
  const pending = useRef(new Map());
  const revision = useRef(0);
  const loadedScopeIds = useRef({ scope: null, ids: new Set() });
  const refreshNow = useRef(null);

  useEffect(() => {
    const requests = pending.current;
    return () => {
      for (const request of requests.values()) request.abort();
      requests.clear();
    };
  }, [scope]);

  useEffect(() => {
    if (!scope || !ids) return;
    let request;
    const messageIds = ids.split(',');
    if (loadedScopeIds.current.scope !== scope) {
      loadedScopeIds.current = { scope, ids: new Set() };
    }

    async function fetchBatches(targetIds, replaceSubset = false) {
      if (!targetIds.length || document.visibilityState === 'hidden' || request || pending.current.size) return;
      const controller = new AbortController();
      request = controller;
      const snapshot = revision.current;
      try {
        const fetched = {};
        for (let start = 0; start < targetIds.length; start += 100) {
          const query = new URLSearchParams();
          targetIds.slice(start, start + 100).forEach(id => query.append('ids', id));
          const batch = await api(`${path}/reactions?${query}`, { actorId, signal: controller.signal });
          Object.assign(fetched, batch);
        }
        if (!controller.signal.aborted && snapshot === revision.current) {
          for (const id of targetIds) loadedScopeIds.current.ids.add(id);
          setResult(previous => {
            if (replaceSubset && previous?.scope === scope) {
              const merged = { ...previous.reactions };
              for (const id of targetIds) {
                if (Object.hasOwn(fetched, id)) merged[id] = fetched[id];
                else delete merged[id];
              }
              return { scope, reactions: merged };
            }
            return { scope, reactions: fetched };
          });
        }
      } catch {
        // A failed refresh keeps the counts already shown.
      } finally {
        request = null;
      }
    }

    refreshNow.current = (targetId) => {
      if (targetId) return fetchBatches([targetId], true);
      return fetchBatches(messageIds.slice(-RECENT_POLL_WINDOW), true);
    };

    const missingIds = messageIds.filter(id => !loadedScopeIds.current.ids.has(id));
    if (missingIds.length) {
      void fetchBatches(missingIds, loadedScopeIds.current.ids.size > 0);
    }

    const pollRecent = () => {
      void fetchBatches(messageIds.slice(-RECENT_POLL_WINDOW), true);
    };
    const timer = window.setInterval(pollRecent, FALLBACK_POLL_MS);
    const onWake = () => {
      if (document.visibilityState === 'visible') pollRecent();
    };
    window.addEventListener('focus', onWake);
    document.addEventListener('visibilitychange', onWake);
    return () => {
      window.clearInterval(timer);
      window.removeEventListener('focus', onWake);
      document.removeEventListener('visibilitychange', onWake);
      request?.abort();
      refreshNow.current = null;
    };
  }, [scope, path, actorId, ids]);

  const values = result?.scope === scope ? result.reactions : EMPTY;

  async function toggle(row, emoji) {
    if (!scope || !row.id || row.deletedAt || row.author?.id === actorId || pending.current.has(row.id)) return;
    const controller = new AbortController();
    pending.current.set(row.id, controller);
    revision.current++;
    setBusy({ scope, ids: new Set(pending.current.keys()) });
    setError(null);
    try {
      const added = !values[row.id]?.some(item => item.emoji === emoji && item.reactedByMe);
      const updated = await api(`${path}/${encodeURIComponent(row.id)}/reactions?${new URLSearchParams({ emoji })}`, {
        method: added ? 'PUT' : 'DELETE', actorId, signal: controller.signal, retry: false,
      });
      if (controller.signal.aborted) return;
      setResult(previous => ({ scope, reactions: {
        ...(previous?.scope === scope ? previous.reactions : EMPTY), [row.id]: updated,
      } }));
    } catch {
      if (!controller.signal.aborted) setError({ scope, text: 'Không lưu được cảm xúc. Hãy thử lại.' });
    } finally {
      if (pending.current.get(row.id) === controller) {
        pending.current.delete(row.id);
        revision.current++;
        setBusy({ scope, ids: new Set(pending.current.keys()) });
      }
    }
  }

  return {
    values, toggle, refreshNow,
    busy: busy?.scope === scope ? busy.ids : null,
    error: error?.scope === scope ? error.text : null,
  };
}
