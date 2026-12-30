import React from 'react';
import './backdrop.css';

// Decoration has no focus targets or pointer handlers and never changes call/chat state.
export function ThemeBackdrop({ inside = false }) {
  return <div className={`theme-backdrop${inside ? ' theme-backdrop--inside' : ''}`} aria-hidden="true">
    <div className="theme-backdrop__art" />
    <div className="theme-backdrop__light" />
    <div className="theme-backdrop__dust" />
    <div className="theme-backdrop__shade" />
  </div>;
}
