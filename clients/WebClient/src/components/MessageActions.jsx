import React, { useId, useLayoutEffect, useRef, useState } from 'react';

const emojiOptions = [
  ['👍', 'Thích'], ['❤️', 'Yêu thích'], ['😂', 'Haha'], ['😮', 'Bất ngờ'], ['😢', 'Buồn'],
  ['😡', 'Tức giận'], ['🔥', 'Ấn tượng'], ['🎉', 'Chúc mừng'], ['🙌', 'Tuyệt vời'], ['👀', 'Đang xem'],
];

function placePopup(popup, anchor) {
  const view = window.visualViewport;
  const margin = 8;
  const gap = 6;
  const left = (view?.offsetLeft ?? 0) + margin;
  const top = (view?.offsetTop ?? 0) + margin;
  const right = left + (view?.width ?? window.innerWidth) - 2 * margin;
  const bottom = top + (view?.height ?? window.innerHeight) - 2 * margin;
  const bounds = anchor.getBoundingClientRect();
  popup.style.maxWidth = `${Math.max(0, right - left)}px`;
  popup.style.maxHeight = `${Math.max(0, bottom - top)}px`;
  const { width, height } = popup.getBoundingClientRect();
  const spaceBelow = bottom - bounds.bottom - gap;
  const spaceAbove = bounds.top - gap - top;
  const below = height <= spaceBelow || spaceBelow >= spaceAbove;
  const visibleHeight = Math.max(0, Math.min(height, below ? spaceBelow : spaceAbove));
  popup.style.maxHeight = `${visibleHeight}px`;
  popup.style.left = `${Math.max(left, Math.min(bounds.right - width, right - width))}px`;
  popup.style.top = `${below ? bounds.bottom + gap : bounds.top - gap - visibleHeight}px`;
}

export function MessageReactions({ values = [], onReact, busy }) {
  return values.map(({ emoji, count, reactedByMe }) => {
    const name = emojiOptions.find(([item]) => item === emoji)?.[1] || emoji;
    return onReact
      ? <button key={emoji} type="button" className="chat-reaction-count" aria-label={`${name}, ${count} lượt`}
        aria-pressed={reactedByMe} disabled={busy} onClick={() => onReact(emoji)}>{emoji} {count}</button>
      : <span key={emoji} className="chat-reaction-count" aria-label={`${name}, ${count} lượt`}>{emoji} {count}</span>;
  });
}

export function MessageActions({ content, notify, onReply, replyLabel = 'Trả lời', onReact, reactions = [], reactionBusy, own, onEdit, onDelete, mutationBusy }) {
  const [open, setOpen] = useState(null);
  const trigger = useRef(null);
  const reactionTrigger = useRef(null);
  const options = useRef(null);
  const optionsId = useId();

  useLayoutEffect(() => {
    if (!open) return;
    const popup = options.current;
    const anchor = (open === 'reactions' ? reactionTrigger : trigger).current;
    if (!popup || !anchor) return;

    if (!popup.matches(':popover-open')) popup.showPopover();
    const updatePosition = event => {
      if (event?.target instanceof Node && popup.contains(event.target)) return;
      placePopup(popup, anchor);
    };
    updatePosition();
    popup.querySelector('button:not(:disabled)')?.focus({ preventScroll: true });

    const observer = new IntersectionObserver(([entry]) => {
      if (!entry.isIntersecting) setOpen(null);
    });
    const dismissOutside = event => {
      if (!anchor.closest('.chat-message-actions')?.contains(event.target)) setOpen(null);
    };
    observer.observe(anchor);
    document.addEventListener('pointerdown', dismissOutside);
    window.addEventListener('scroll', updatePosition, true);
    window.addEventListener('resize', updatePosition);
    const viewport = window.visualViewport;
    viewport?.addEventListener('resize', updatePosition);
    viewport?.addEventListener('scroll', updatePosition);
    return () => {
      observer.disconnect();
      document.removeEventListener('pointerdown', dismissOutside);
      window.removeEventListener('scroll', updatePosition, true);
      window.removeEventListener('resize', updatePosition);
      viewport?.removeEventListener('resize', updatePosition);
      viewport?.removeEventListener('scroll', updatePosition);
    };
  }, [open]);

  function close() {
    setOpen(null);
  }

  async function copy() {
    try {
      await navigator.clipboard.writeText(content);
      notify?.('success', 'Đã sao chép tin nhắn.');
    } catch {
      notify?.('error', 'Không sao chép được tin nhắn.');
    }
  }

  return (
    <div className="chat-message-actions" onBlur={event => {
      if (!event.currentTarget.contains(event.relatedTarget)) close();
    }} onKeyDown={event => {
      if (!open || event.key !== 'Escape') return;
      event.stopPropagation();
      event.preventDefault();
      (open === 'reactions' ? reactionTrigger : trigger).current?.focus({ preventScroll: true });
      close();
    }}>
      <div role="group" aria-label="Thao tác tin nhắn" className="chat-message-action-bar">
        {onReact && (
          <button ref={reactionTrigger} type="button" title="Thả cảm xúc" aria-label="Thả cảm xúc"
            aria-expanded={open === 'reactions'} aria-controls={open === 'reactions' ? optionsId : undefined}
            onClick={() => open === 'reactions' ? close() : setOpen('reactions')}>
            <svg viewBox="0 0 24 24" aria-hidden="true">
              <circle cx="12" cy="12" r="9" />
              <path d="M8 14a4 4 0 0 0 8 0M9 9h.01M15 9h.01" />
            </svg>
          </button>
        )}
        {onReply && (
          <button type="button" title={replyLabel} aria-label={replyLabel} onClick={onReply}>
            <svg viewBox="0 0 24 24" aria-hidden="true">
              <path d="m10 6-6 6 6 6v-4c4.5 0 7.5 1 10 5 0-7-3.5-11-10-11z" />
            </svg>
          </button>
        )}
        <button ref={trigger} type="button" className={own ? 'chat-message-text-action' : undefined}
          title="Tùy chọn tin nhắn" aria-label="Tùy chọn tin nhắn"
          aria-expanded={open === 'options'} aria-controls={open === 'options' ? optionsId : undefined}
          onClick={() => open === 'options' ? close() : setOpen('options')}>
          {own ? 'Tùy chọn' : <svg viewBox="0 0 24 24" aria-hidden="true">
            <path d="M12 5h.01M12 12h.01M12 19h.01" strokeWidth="3" />
          </svg>}
        </button>
      </div>
      {open && (
        <div ref={options} id={optionsId} popover="manual" role="group"
          aria-label={open === 'reactions' ? 'Chọn cảm xúc' : 'Tùy chọn tin nhắn'}
          className={`chat-message-options${open === 'reactions' ? ' chat-reaction-picker' : ''}`}>
          {open === 'reactions' ? emojiOptions.map(([emoji, name]) => (
            <button key={emoji} type="button" title={name} aria-label={name} disabled={reactionBusy}
              aria-pressed={reactions.some(item => item.emoji === emoji && item.reactedByMe)}
              onClick={() => {
                reactionTrigger.current?.focus({ preventScroll: true });
                close();
                onReact(emoji);
              }}>{emoji}</button>
          )) : <>
            {typeof content === 'string' && <button type="button" onClick={copy}>Sao chép nội dung</button>}
            {onEdit && <button type="button" disabled={mutationBusy} onClick={() => {
              close();
              onEdit();
            }}>Sửa</button>}
            {onDelete && <button type="button" disabled={mutationBusy} onClick={() => {
              trigger.current?.focus({ preventScroll: true });
              close();
              onDelete();
            }}>Xóa</button>}
          </>}
        </div>
      )}
    </div>
  );
}
