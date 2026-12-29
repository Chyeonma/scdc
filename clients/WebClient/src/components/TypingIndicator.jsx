import React, { useCallback, useEffect, useRef, useState } from 'react';

export function useTypingUsers(scope, actorId) {
  const timers = useRef(new Map());
  const [users, setUsers] = useState([]);

  const clearTyping = useCallback(userId => {
    clearTimeout(timers.current.get(userId));
    timers.current.delete(userId);
    setUsers(current => current.includes(userId) ? current.filter(id => id !== userId) : current);
  }, []);

  const resetTyping = useCallback(() => {
    timers.current.forEach(clearTimeout);
    timers.current.clear();
    setUsers([]);
  }, []);

  useEffect(() => {
    resetTyping();
    return () => {
      timers.current.forEach(clearTimeout);
      timers.current.clear();
    };
  }, [scope, actorId, resetTyping]);

  const receiveTyping = useCallback(({ userId }) => {
    if (!userId || userId === actorId) return;
    clearTimeout(timers.current.get(userId));
    timers.current.set(userId, setTimeout(() => clearTyping(userId), 4600));
    setUsers(current => current.includes(userId) ? current : [...current, userId]);
  }, [actorId, clearTyping]);

  return { users, clearTyping, resetTyping, receiveTyping };
}

export function TypingIndicator({ users, rows, peer }) {
  const name = users.length === 1
    ? (peer?.id === users[0] ? peer : rows.find(row => row.author?.id === users[0])?.author)
    : null;
  const subject = name?.displayName || name?.username
    || (users.length === 1 ? 'Có người' : `${users.length} người`);
  return <div className="chat-typing" role="status">
    {users.length > 0 && <>
      <span className="chat-typing__dots" aria-hidden="true"><i /><i /><i /></span>
      <span>{subject} đang nhắn tin…</span>
    </>}
  </div>;
}
