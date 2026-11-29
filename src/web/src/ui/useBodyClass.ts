import { useEffect } from 'react';

/** Puts a class on <body> while the component is mounted (the CSS keys the fixed frame and Plan colours off it). */
export function useBodyClass(className: string, on = true): void {
  useEffect(() => {
    if (!on) return;
    document.body.classList.add(className);
    return () => document.body.classList.remove(className);
  }, [className, on]);
}
