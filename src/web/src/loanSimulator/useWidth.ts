import { useEffect, useRef, useState } from 'react';

/** The box's own width, so the chart's text keeps its size; a fixed width where nothing can measure it (tests). */
export function useWidth() {
  const ref = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(720);
  useEffect(() => {
    const el = ref.current;
    if (!el || typeof ResizeObserver === 'undefined') return;
    const ro = new ResizeObserver(() => { if (el.clientWidth) setWidth(Math.max(300, Math.round(el.clientWidth))); });
    ro.observe(el);
    return () => ro.disconnect();
  }, []);
  return { ref, width };
}
