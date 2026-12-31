import type { TransactionBase } from '../../api/types';
import { STATE_TEXT } from '../../labels';
import { PadlockIcon } from '../../ui/icons';

/** How a row's state is drawn: its class, what is in the circle, and its words. */
export function stateMark(t: Pick<TransactionBase, 'state' | 'needsApproval'>) {
  const shown = t.needsApproval ? 'toApprove' : t.state;
  return {
    className: 'st ' + { uncleared: 'u', toApprove: 'a', cleared: 'c', reconciled: 'r' }[shown],
    symbol: shown === 'reconciled' ? <PadlockIcon /> : shown === 'toApprove' ? null : '✓',
    words: STATE_TEXT[shown],
  };
}
