import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { api } from '../../api';
import type { CreateTransactionRequest, Transaction } from '../../api/types';
import { parseAmountEntry } from '../../money';
import { shortDate, toIso } from '../../dates';
import { today } from '../../clock';
import type { CategoryOption } from './categoryOptions';
import type { useRegisterActions } from './useRegisterActions';

/**
 * The new-transaction row. Payees used before are offered as you type, and
 * choosing one fills in the category it last had (brief 5.2). Enter saves,
 * Escape cancels.
 */
export function AddRow({ accountId, categories, actions, onDone }: {
  accountId: string; categories: CategoryOption[]; actions: ReturnType<typeof useRegisterActions>; onDone: (created?: Transaction) => void;
}) {
  const [payee, setPayee] = useState('');
  const [category, setCategory] = useState('');
  const [amount, setAmount] = useState('');
  const payeeRef = useRef<HTMLInputElement>(null);
  const amountRef = useRef<HTMLInputElement>(null);
  const saving = useRef(false);
  const { data: payees = [] } = useQuery({ queryKey: ['payees', payee.trim().toLowerCase()], queryFn: () => api.searchPayees(payee.trim()), placeholderData: (p) => p });

  useEffect(() => { payeeRef.current?.focus(); }, []);

  function choosePayee(value: string) {
    setPayee(value);
    const match = payees.find((p) => p.name.toLowerCase() === value.trim().toLowerCase());
    const remembered = match?.lastCategoryId ? categories.find((c) => c.value === match.lastCategoryId) : undefined;
    if (remembered) { setCategory(remembered.label); amountRef.current?.focus(); }
  }

  async function save() {
    if (saving.current) return;
    const cents = parseAmountEntry(amount || '0', 0);
    if (!payee.trim() || !cents) return void actions.run(async () => null, () => 'Enter a payee and an amount');
    const chosen = category.trim() ? categories.find((c) => c.label.toLowerCase() === category.trim().toLowerCase()) : undefined;
    if (category.trim() && !chosen) return void actions.run(async () => null, () => 'Choose a category from the list');
    const body: CreateTransactionRequest = {
      accountId, date: toIso(today()), amountCents: -cents, payeeName: payee.trim(),
      ...(chosen?.unallocated ? { isIncome: true } : chosen ? { categoryId: chosen.value } : {}),
    };
    saving.current = true;
    const created = await actions.run(() => api.createTransaction(body), () => 'Saved');
    saving.current = false;
    if (created) onDone(created);
  }

  const keys = (e: KeyboardEvent) => {
    e.stopPropagation();
    if (e.key === 'Enter') { e.preventDefault(); void save(); }
    else if (e.key === 'Escape') { e.preventDefault(); onDone(); }
  };

  return (
    <tr className="cur" onKeyDown={keys}>
      <td></td>
      <td>{shortDate(today())}</td>
      <td>
        <input ref={payeeRef} type="text" list="payees" autoComplete="off" placeholder="Payee, start typing" aria-label="Payee"
          value={payee} onChange={(e) => choosePayee(e.target.value)} />
        <datalist id="payees">{payees.map((p) => <option key={p.id} value={p.name} />)}</datalist>
      </td>
      <td>
        <input type="text" list="cats" autoComplete="off" placeholder="Category" aria-label="Category" value={category} onChange={(e) => setCategory(e.target.value)} />
        <datalist id="cats">{categories.map((c) => <option key={c.value} value={c.label} />)}</datalist>
      </td>
      <td className="hide-s"></td>
      <td><input ref={amountRef} type="text" placeholder="0.00" aria-label="Amount out" inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} /></td>
      <td></td>
      <td className="hide-s"><small>Enter saves, Esc cancels</small></td>
      <td></td>
    </tr>
  );
}
