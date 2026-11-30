import { UNDO_TEXT } from '../labels';
import type { UndoButtonState, UndoControls } from '../shell/useUndoControls';
import { RedoIcon, UndoIcon } from './icons';

/**
 * The Undo and Redo buttons (SPEC 4.14). A button that cannot act is `aria-disabled` rather than `disabled`, so the focus
 * stays on it after an undo empties its stack or while one runs, and its title still says why.
 */
export function UndoButtons({ controls }: { controls: UndoControls }) {
  const button = (direction: 'undo' | 'redo', s: UndoButtonState) => (
    <button type="button" className="btn ghost ic" aria-disabled={!s.can} title={s.title}
      onClick={() => { if (s.can) controls.go(direction); }}>
      {direction === 'undo' ? <UndoIcon /> : <RedoIcon />}{direction === 'undo' ? UNDO_TEXT.undo : UNDO_TEXT.redo}
    </button>
  );
  return <>{button('undo', controls.undo)}{button('redo', controls.redo)}</>;
}
