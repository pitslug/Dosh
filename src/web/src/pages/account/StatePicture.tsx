import type { TransactionBase } from '../../api/types';
import { stateMark } from './stateMark';

/** A row's state as a picture, where it cannot be pressed: for someone who may only view, and on a row open for editing. */
export function StatePicture({ t }: { t: Pick<TransactionBase, 'state' | 'needsApproval'> }) {
  const { className, symbol, words } = stateMark(t);
  return <span className={className} role="img" title={words} aria-label={words}>{symbol}</span>;
}
