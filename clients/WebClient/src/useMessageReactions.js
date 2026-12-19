import { useEffect, useRef, useState } from 'react';
import { api } from './api.js';

const EMPTY = {};

export function useMessageReactions(path, actorId, rows) {
  const scope = path && actorId ? `${actorId}:${path}` : null;
  const ids = rows.filter(row => row.id && !row.deletedAt).map(row => row.id).join(',');
  const [result, setResult] = useState(null);
  const [busy, setBusy] = useState(null);
  const [error, setError] = useState(null);
  const pending = useRef(new Map());
  const revision = useRef(0);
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
    async function refresh() {
      if (document.visibilityState === 'hidden' || request || pending.current.size) return;
      const controller = new AbortController();
      request = controller;
      const snapshot = revision.current;
      try {
        const reactions = {};
        for (let start = 0; start < messageIds.length; start += 100) {
          const query = new URLSearchParams();
          messageIds.slice(start, start + 100).forEach(id => query.append('ids', id));
          const batch = await api(`${path}/reactions?${query}`, { actorId, signal: controller.signal });
          Object.assign(reactions, batch);
        }
        if (!controller.signal.aborted && snapshot === revision.current) setResult({ scope, reactions });
      } catch {
        // A failed refresh keeps the counts already shown.
      } finally {
        request = null;
      }
    }
    refreshNow.current = refresh;
    void refresh();
    const timer = window.setInterval(refresh, 8000);
    return () => {
      window.clearInterval(timer);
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
