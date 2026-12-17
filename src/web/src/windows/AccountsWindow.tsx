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
 * under Closed with Edit… only (reopening is in the dialog); and Add account, at the top. ↑ and ↓ save at once with one PUT
 * /accounts/order: the group's open accounts as the window shows them, this one moved one place. While an order is on its way
 * every ↑ and ↓ is aria-disabled and does nothing until the accounts are read again, because the next order is worked out
 * from the list on screen; an end is aria-disabled too, never disabled, so the focus stays. Edit… and Add account open the
 * frame's one account dialog over the window, which gives the focus back to the button pressed; when a write in the dialog
 * moved the account to another group (a close, a reopen, a change of kind), its Edit… in its new place takes the focus,
 * never the page behind the window.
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
  // The account whose dialog was opened from here, while the focus may still need to follow its Edit… to a new place.
  const root = useRef<HTMLDivElement>(null);
  const follow = useRef<string | null>(null);
  const [closedTick, setClosedTick] = useState(0);
  useEffect(() => {
    const id = follow.current;
    if (!id || document.querySelector('.veil')) return;
    const active = document.activeElement;
    if (active && active !== document.body && active.isConnected) return;
    [...(root.current?.querySelectorAll<HTMLElement>('button[data-edit]') ?? [])].find((b) => b.dataset.edit === id)?.focus();
  }, [accounts, closedTick]);

  async function move(acc: Account, list: readonly Account[], index: number, dir: -1 | 1) {
    const ids = movedOrder(list, index, dir);
    if (!ids || orderingNow.current) return;
    const from = list.map((a) => a.id);
    follow.current = null;
    orderingNow.current = true;
    setOrdering(true);
    setRefused(null);
    try {
      await api.forBudget(acc.budgetId).orderAccounts({ group: acc.group, ids, from });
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
    <div ref={root} style={{ display: 'contents' }}>
      {/* At the top (owner, 17 December 2026): never below the list, past many closed accounts. */}
      {addAccount && (
        <p><button type="button" className="btn ghost" aria-haspopup="dialog" onKeyDown={noRepeat}
          onClick={opening(() => { follow.current = null; addAccount(); })}>Add account</button></p>
      )}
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
                  <button type="button" className="btn ghost sm" aria-label={`Edit ${a.name}`} aria-haspopup="dialog" data-edit={a.id} onKeyDown={noRepeat}
                    onClick={opening(() => { follow.current = a.id; editAccount(a.id, () => setClosedTick((n) => n + 1)); })}>Edit…</button>
                </span>
                {refused?.at === a.id && <p className="err" role="alert">{refused.text}</p>}
              </li>
            ))}
          </ul>
        </div>
      ))}
    </div>
  );
}
