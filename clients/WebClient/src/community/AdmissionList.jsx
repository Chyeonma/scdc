import React, { useEffect, useRef, useState } from 'react';

export function AdmissionList({ title, load, revision = 0, children, statusFilter = false, onLoaded }) {
  const [state, setState] = useState({ items: [], loading: true });
  const [status, setStatus] = useState('pending');
  const [attempt, setAttempt] = useState(0);
  const active = useRef(null);
  async function read(cursor = null) {
    active.current?.abort();
    const controller = new AbortController(); active.current = controller;
    setState(previous => ({ ...previous, loading: true, error: null }));
    try {
      const page = await load({ cursor, status: statusFilter && status !== 'all' ? status : null, signal: controller.signal });
      if (controller.signal.aborted) return;
      setState(previous => ({ items: cursor ? [...previous.items, ...page.items] : page.items, nextCursor: page.nextCursor, loading: false }));
      onLoaded?.();
    } catch (error) {
      if (!controller.signal.aborted) setState(previous => ({ ...previous, loading: false, error }));
    }
  }
  useEffect(() => {
    setState({ items: [], loading: true }); read();
    return () => active.current?.abort();
  }, [load, revision, status, attempt]);
  return <section className="community-section" aria-busy={state.loading}>
    <div className="community-heading"><h2>{title}</h2>
      {statusFilter && <label>Trạng thái <select value={status} onChange={event => setStatus(event.target.value)}>
        <option value="pending">Đang chờ</option><option value="all">Tất cả</option>
      </select></label>}
      <button className="btn btn--secondary" disabled={state.loading} onClick={() => setAttempt(n => n + 1)}>Tải lại {title.toLowerCase()}</button>
    </div>
    {state.loading && <p role="status">Đang tải…</p>}
    {state.error && <p role="alert">Không tải được danh sách. {state.error.message}</p>}
    {!state.loading && !state.error && !state.items.length && <p>Chưa có mục nào.</p>}
    {state.items.map(item => <article className="admission-row" key={item.id}>{children(item)}</article>)}
    {state.nextCursor && !state.error && <button className="btn btn--secondary" disabled={state.loading} onClick={() => read(state.nextCursor)}>Xem thêm</button>}
  </section>;
}
