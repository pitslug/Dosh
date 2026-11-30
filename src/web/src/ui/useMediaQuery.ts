import { useCallback, useSyncExternalStore } from 'react';

/** The width at which the stylesheet switches to the phone layout (`@media (max-width: 760px)` in the mock-up's CSS). */
export const PHONE_QUERY = '(max-width: 760px)';

/** Whether a media query matches now, kept up to date as the window changes. False where matchMedia is missing. */
export function useMediaQuery(query: string): boolean {
  const subscribe = useCallback((onChange: () => void) => {
    if (typeof window.matchMedia !== 'function') return () => undefined;
    const list = window.matchMedia(query);
    list.addEventListener('change', onChange);
    return () => list.removeEventListener('change', onChange);
  }, [query]);
  return useSyncExternalStore(subscribe, () => typeof window.matchMedia === 'function' && window.matchMedia(query).matches, () => false);
}
