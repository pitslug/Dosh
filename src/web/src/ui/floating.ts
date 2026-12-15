// The register's floating surfaces (its lists, calendar and row menu): where they sit and when they close.
import { useEffect, useRef } from 'react';

/** Runs `then` after the page has drawn the next frame (or soon, where there are no frames). */
function afterNextFrame(then: () => void): () => void {
  let done = false;
  const run = () => { if (!done) { done = true; then(); } };
  const raf = typeof requestAnimationFrame === 'function' ? requestAnimationFrame(() => requestAnimationFrame(run)) : null;
  const timer = setTimeout(run, 40);
  return () => { done = true; if (raf !== null && typeof cancelAnimationFrame === 'function') cancelAnimationFrame(raf); clearTimeout(timer); };
}

/**
 * Places a floating surface under its box, the box's width or `minWidth` if wider, or above it when there is more room
 * there (mockups/register.html, placePop). Fixed to the window, so the register's scroll area never clips it.
 */
export function placeUnder(box: HTMLElement, pop: HTMLElement, minWidth: number | null) {
  const r = box.getBoundingClientRect();
  const below = innerHeight - r.bottom - 12, above = r.top - 12;
  if (minWidth !== null) {
    pop.style.width = `${Math.max(r.width, minWidth)}px`;
    pop.style.maxHeight = `${Math.min(320, Math.max(below, above))}px`;
  }
  const w = pop.offsetWidth, h = pop.offsetHeight;
  pop.style.left = `${Math.max(8, Math.min(r.left, innerWidth - w - 8))}px`;
  pop.style.top = `${h <= below || below >= above ? r.bottom + 2 : r.top - 2 - h}px`;
}

/**
 * Moves a fixed surface by the difference between where its style places it and where it is drawn. Its coordinates are the
 * window's, but an ancestor with a transform or containment (a size container, such as the budget page's `.hlbar`) becomes
 * its containing block and offsets it. A surface not laid out (no size, as in jsdom) is left alone.
 */
export function keepFixedInPlace(pop: HTMLElement) {
  const r = pop.getBoundingClientRect();
  if (r.width === 0 && r.height === 0) return;
  const left = parseFloat(pop.style.left), top = parseFloat(pop.style.top);
  if (Number.isFinite(left)) pop.style.left = `${left - (r.left - left)}px`;
  if (Number.isFinite(top)) pop.style.top = `${top - (r.top - top)}px`;
}

/**
 * Closes a floating surface when the page really scrolls (not the popup itself) or the window is resized. Listening
 * starts a frame after opening, so scrolls that come from the page laying itself out as the row opens never count.
 */
export function useCloseOnScroll(open: boolean, popup: () => HTMLElement | null, close: () => void) {
  const closeRef = useRef(close);
  closeRef.current = close;
  const popupRef = useRef(popup);
  popupRef.current = popup;
  useEffect(() => {
    if (!open) return;
    const onScroll = (e: Event) => { const p = popupRef.current(); if (!(p && e.target instanceof Node && p.contains(e.target))) closeRef.current(); };
    const onResize = () => closeRef.current();
    const cancel = afterNextFrame(() => { document.addEventListener('scroll', onScroll, true); window.addEventListener('resize', onResize); });
    return () => { cancel(); document.removeEventListener('scroll', onScroll, true); window.removeEventListener('resize', onResize); };
  }, [open]);
}
