import { useCallback, useEffect, useRef, useState } from 'react';

/** An element's id, or a function that finds the element (for one whose id cannot be made from its data). */
export type FocusTarget = string | (() => HTMLElement | null);

/**
 * Where the focus goes next: held as state, so asking for it renders even when nothing else changes (an answer equal to the
 * read lands without a render), and kept until the element exists (it may appear only with the next read). The component
 * whose own state change moves the focus asks for it, never a parent's render effect.
 */
export function useFocusTarget() {
  const target = useRef<FocusTarget | null>(null);
  const [, render] = useState(0);
  useEffect(() => {
    const t = target.current;
    const el = t === null ? null : typeof t === 'string' ? document.getElementById(t) : t();
    if (el) { target.current = null; el.focus(); }
  });
  return useCallback((t: FocusTarget) => { target.current = t; render((n) => n + 1); }, []);
}
