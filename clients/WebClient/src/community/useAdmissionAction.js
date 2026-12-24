import { useEffect, useRef, useState } from 'react';

// One command at a time, no automatic replay. Unclear outcomes block further
// mutations until a successful GET reconciliation or an explicit keyed retry.
export function useAdmissionAction() {
  const [state, setState] = useState({ busy: false, uncertain: false, message: '' });
  const active = useRef(null), mounted = useRef(false);
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; active.current?.abort(); }; }, []);
  async function perform(action, success, { retry = false } = {}) {
    if (active.current || state.uncertain && !retry) return;
    const controller = new AbortController(); active.current = controller;
    let timedOut = false;
    const timer = setTimeout(() => { timedOut = true; controller.abort(); }, 15000);
    setState({ busy: true, uncertain: false, message: '' });
    try {
      const value = await action(controller.signal);
      if (!mounted.current || controller.signal.aborted) return;
      await success?.(value);
      if (mounted.current) setState({ busy: false, uncertain: false, message: 'Đã hoàn tất.' });
    } catch (error) {
      if (!mounted.current || controller.signal.aborted && !timedOut) return;
      setState({ busy: false, uncertain: true, message: `Chưa xác nhận được kết quả. Tải lại để kiểm tra trước khi thao tác tiếp. ${timedOut ? 'Kết nối quá thời gian chờ.' : error.message}` });
    } finally { clearTimeout(timer); if (active.current === controller) active.current = null; }
  }
  return { ...state, perform, reconciled: () => { if (!active.current) setState({ busy: false, uncertain: false, message: '' }); } };
}
