import { useEffect, useRef, useState } from 'react';
import { BackHandler, Platform } from 'react-native';

/**
 * Going back (docs/SPEC.md 4.41, 4.44). On Android: Android's Back, through `BackHandler`, the newest listener first, as before.
 * On the web the back gesture of a home-screen app moves back in the page's history, and with none left closes it, so every
 * place that takes Back is a layer on one stack: opening a layer pushes a history entry, going back (`popstate`) closes the top
 * layer only, and a layer closed any other way (its X, a save) goes back itself, ignoring the `popstate` that causes. Only how
 * many layers are open counts, never an entry's state: entries a reload left belong to nothing, and going back over them, with
 * no layer open, closes nothing.
 *
 * A place that Back reached and that is still open afterwards (a sheet that went from its list to its form, or would not close)
 * takes a layer again, or the next Back would leave the page over it. A place that takes over from another in one step (the form,
 * then its payees) takes over its entry too, so nothing is left ahead for the browser's Forward to arrive at.
 */
interface Layer { back: () => void }
const stack: Layer[] = [];
let started = false;
/** History entries given back for layers closed some other way, not yet gone. */
let owed = 0;
/** `popstate`s still to come of our own going back, which close nothing. */
let ignoring = 0;

function onPop() {
  if (ignoring > 0) { ignoring -= 1; return; }
  stack.pop()?.back();
}

/** Run once, as the web page loads. */
export function startBack(): void {
  if (started || typeof window === 'undefined') return;
  started = true;
  window.addEventListener('popstate', onPop);
}

function push(layer: Layer) {
  startBack();
  stack.push(layer);
  if (owed > 0) { owed -= 1; return; } // the entry of a layer closed in this same step
  window.history.pushState({ layer: stack.length }, '');
}

/** A layer closed other than by going back: its entry goes, in one step for all that close together. */
function drop(layer: Layer) {
  const at = stack.indexOf(layer);
  if (at < 0) return; // closed by going back: its entry is gone already
  stack.splice(at, 1);
  owed += 1;
  if (owed > 1) return;
  queueMicrotask(() => {
    const n = owed;
    owed = 0;
    if (n === 0) return; // taken over
    ignoring += 1;
    window.history.go(-n);
  });
}

/** While `active`, Back calls `onBack` (which closes what is open). */
export function useBack(onBack: () => void, active = true): void {
  const latest = useRef(onBack);
  latest.current = onBack;
  const [taken, setTaken] = useState(0); // how often Back came here, on the web: still open after it, the layer is pushed again
  useEffect(() => {
    if (!active) return;
    if (Platform.OS !== 'web') {
      const back = BackHandler.addEventListener('hardwareBackPress', () => { latest.current(); return true; });
      return () => back.remove();
    }
    const layer: Layer = { back: () => { latest.current(); setTaken((n) => n + 1); } };
    push(layer);
    return () => drop(layer);
  }, [active, taken]);
}

/** For the tests only: forgets every layer, as a fresh page would. */
export function resetBackForTests(): void {
  stack.length = 0;
  owed = 0;
  ignoring = 0;
  if (started && typeof window !== 'undefined') window.removeEventListener('popstate', onPop);
  started = false;
}
