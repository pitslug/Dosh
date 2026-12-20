import { UNDO_TEXT } from '../labels';
import type { UndoButtonState, UndoControls } from '../shell/useUndoControls';
import { RedoIcon, UndoIcon } from './icons';

/**
 * The Undo and Redo buttons (SPEC 4.14). A button that cannot act is `aria-disabled` rather than `disabled`, so the focus
 * stays on it after an undo empties its stack or while one runs, and its title still says why. `iconOnly` (the budget
 * page, SPEC 4.30) draws the arrows alone; the button keeps its name and its title.
 */
export function UndoButtons({ controls, iconOnly = false }: { controls: UndoControls; iconOnly?: boolean }) {
  if (!controls.offered) return null;
  const button = (direction: 'undo' | 'redo', s: UndoButtonState) => {
    const word = direction === 'undo' ? UNDO_TEXT.undo : UNDO_TEXT.redo;
    return (
      <button type="button" className="btn ghost ic" aria-disabled={!s.can} title={s.title} aria-label={iconOnly ? word : undefined}
        onClick={() => { if (s.can) controls.go(direction); }}>
        {direction === 'undo' ? <UndoIcon /> : <RedoIcon />}{iconOnly ? null : word}
      </button>
    );
  };
  return <>{button('undo', controls.undo)}{button('redo', controls.redo)}</>;
}
