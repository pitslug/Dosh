import { useEffect, useRef, useState, type KeyboardEvent, type MouseEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../api';
import type { Account } from '../api/types';
import { movedOrder } from '../budget/reorder';
import { ACCOUNT_GROUP_LABEL } from '../labels';
import { keys, refreshAfterWrite, useAccounts } from '../queries';
import { groupAccounts } from '../shell/accountGroups';
import { useAddAccount, useEditAccount } from '../shell/editAccount';
import { useToast } from '../ui/Toast';

/**
 * The Accounts window (docs/SPEC.md 4.32; owner, 17 December 2026, over a line in the account dialog; mockups/assets/windows.js).
 * Open accounts under the side panel's group headings, in its order and words, each with ↑, ↓ and Edit…; closed accounts last
 * under Closed with Edit… only (reopening is in the dialog); and Add account. ↑ and ↓ save at once with one PUT
 * /accounts/order: the group's open accounts as the window shows them, this one moved one place. While an order is on its way
 * every ↑ and ↓ is aria-disabled and does nothing until the accounts are read again, because the next order is worked out
 * from the list on screen; an end is aria-disabled too, never disabled, so the focus stays. Edit… and Add account open the
 * frame's one account dialog over the window, which gives the focus back to the button pressed.
 */
export function AccountsWindow({ budgetId }: { budgetId: string }) {
  const { data: accounts, error } = useAccounts(budgetId);
  const editAccount = useEditAccount();
  const addAccount = useAddAccount();
  const qc = useQueryClient();
  const toast = useToast();
  const [ordering, setOrdering] = useState(false);
  const orderingNow = useRef(false);
  const [refused, setRefused] = useState<{ at: string; text: string } | null>(null);
  const mounted = useRef(true);
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);

  async function move(acc: Account, list: readonly Account[], index: number, dir: -1 | 1) {
    const ids = movedOrder(list, index, dir);
    if (!ids || orderingNow.current) return;
    orderingNow.current = true;
    setOrdering(true);
    setRefused(null);
    try {
      await api.forBudget(acc.budgetId).orderAccounts({ group: acc.group, ids });
      toast(`${acc.name} moved`);
    } catch (e) {
      if (mounted.current) setRefused({ at: acc.id, text: errorText(e) });
    } finally {
      // The side panel, this window and the reports' account lists follow the new order once read again.
      await refreshAfterWrite(qc, acc.budgetId, [keys.accounts(acc.budgetId), keys.reportsAll(acc.budgetId)]);
      orderingNow.current = false;
      if (mounted.current) setOrdering(false);
    }
  }
  /** A held key's repeat moves nothing. */
  const noRepeat = (e: KeyboardEvent<HTMLButtonElement>) => { if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault(); };
  /** The dialog gives the focus back to what had it when it opened, so the button pressed takes it first. */
  const opening = (open: () => void) => (e: MouseEvent<HTMLButtonElement>) => { e.currentTarget.focus(); open(); };

  if (error) return <p className="err" role="alert">{error.message}</p>;
  if (!accounts) return <p aria-busy="true">Loading</p>;
  return (
    <>
      <p className="note">The order here is the side panel's.</p>
      {groupAccounts(accounts).map(({ group, accounts: list }) => (
        // A group of controls, not a landmark.
        <div key={group} className="mgroup" role="group" aria-label={ACCOUNT_GROUP_LABEL[group]}>
          <div className="mrow head"><span className="mname">{ACCOUNT_GROUP_LABEL[group]}</span></div>
          <ul>
            {list.map((a, i) => (
              <li key={a.id} className="mrow">
                <span className="mname">{a.name}</span>
                <span className="acts">
                  {group !== 'closed' && (
                    <>
                      <button type="button" className="btn ghost sm" aria-label={`Move ${a.name} up`} aria-disabled={ordering || i === 0 || undefined}
                        onKeyDown={noRepeat} onClick={() => void move(a, list, i, -1)}>↑</button>
                      <button type="button" className="btn ghost sm" aria-label={`Move ${a.name} down`} aria-disabled={ordering || i === list.length - 1 || undefined}
                        onKeyDown={noRepeat} onClick={() => void move(a, list, i, 1)}>↓</button>
                    </>
                  )}
                  <button type="button" className="btn ghost sm" aria-label={`Edit ${a.name}`} aria-haspopup="dialog"
                    onClick={opening(() => editAccount(a.id))}>Edit…</button>
                </span>
                {refused?.at === a.id && <p className="err" role="alert">{refused.text}</p>}
              </li>
            ))}
          </ul>
        </div>
      ))}
      {addAccount && <p><button type="button" className="btn ghost" aria-haspopup="dialog" onClick={opening(addAccount)}>Add account</button></p>}
    </>
  );
}
