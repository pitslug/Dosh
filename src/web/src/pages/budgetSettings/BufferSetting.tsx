import { useId, useState } from 'react';
import { api, errorText } from '../../api';
import type { Budget, CategoryGroup, CategoryItem, Id } from '../../api/types';
import { BUFFER_TEXT } from '../../labels';
import { today } from '../../clock';
import { toIsoMonth } from '../../dates';
import { useBudget, useCategories, useInvalidatePlan } from '../../queries';
import { fullCategoryName } from '../../register/lists';
import { useToast } from '../../ui/Toast';
import { InfoTip } from '../../ui/InfoTip';

const NEW = 'new';

/**
 * What the chooser lists, by group: shown categories and line items with no need of any kind, no line items of their own,
 * not payment categories, and always the one nominated now, even one holding line items, so it can be cleared. This only
 * chooses what to offer; the server decides.
 */
function offered(groups: CategoryGroup[]): { group: CategoryGroup; items: { id: Id; label: string }[] }[] {
  const canBe = (c: CategoryItem, parentHidden: boolean) => c.isMonthlyBuffer || (!c.isHidden && !parentHidden && c.need === null && c.kind === 'normal');
  return groups.map((g) => ({
    group: g,
    items: g.categories.flatMap((c) => (c.items.length
      ? [...(c.isMonthlyBuffer ? [{ id: c.id, label: fullCategoryName(g.name, c.name) }] : []), ...c.items.filter((i) => canBe(i, c.isHidden)).map((i) => ({ id: i.id, label: fullCategoryName(g.name, i.name, c.name) }))]
      : canBe(c, false) ? [{ id: c.id, label: fullCategoryName(g.name, c.name) }] : [])),
  })).filter((x) => x.items.length > 0);
}

/**
 * Budget settings' Monthly buffer (owner, 2 December 2026; mockups/buffer.html, settings states). Choosing a category
 * nominates it with `PATCH /categories/{id}`; None clears the current one; Create a new category makes one with the
 * ordinary create call and then nominates it, so if the second call is refused the new category stays and the server's
 * words show. A refusal shows under the chooser, which is marked invalid. Writes go to the budget on screen.
 */
export function BufferSetting({ budget: b }: { budget: Budget }) {
  const { data: groups } = useCategories(b.id);
  const invalidate = useInvalidatePlan();
  const toast = useToast();
  const errId = useId();
  // The choice being made, until the server agrees and the lists are read again; null shows the current one.
  const [choice, setChoice] = useState<string | null>(null);
  const [problem, setProblem] = useState('');
  const [busy, setBusy] = useState(false);
  const [newName, setNewName] = useState('Monthly buffer');
  const [newGroup, setNewGroup] = useState<string | null>(null);
  // A category created here whose nomination was refused: Try again repeats only the nomination.
  const [retry, setRetry] = useState<string | null>(null);
  // Whether the nominated category is in effect is the budget read's word (SPEC 4.9).
  const { data: month } = useBudget(b.id, toIsoMonth(today()), 'month', 'now');
  // The setting keeps its place while the categories load.
  if (!groups) return <div className="setting" aria-busy="true"><div><h2>Monthly buffer <InfoTip label="About the monthly buffer"><span>{BUFFER_TEXT.chooserNote}</span></InfoTip></h2></div></div>;

  const current = groups.flatMap((g) => g.categories.flatMap((c) => [c, ...c.items])).find((c) => c.isMonthlyBuffer) ?? null;
  const value = choice ?? current?.id ?? '';
  // A new category never goes in a card or loan payment group (the server's payment_group_payments_only).
  const plainGroups = groups.filter((g) => g.systemKind === null);
  const group = newGroup ?? plainGroups[plainGroups.length - 1]?.id ?? '';
  const buffer = month?.budgetId === b.id ? month.buffer : null;
  const note = current && buffer && !buffer.inEffect && buffer.notInEffect && buffer.categoryId === current.id ? BUFFER_TEXT.notInEffect(buffer.notInEffect, current.name) : '';
  const budgetApi = api.forBudget(b.id);

  /** Runs a write; refreshes the budget page's reads and the category lists either way, since a create may have landed. */
  async function write(work: () => Promise<string>, picked: string) {
    setBusy(true);
    setProblem('');
    setChoice(picked);
    try {
      toast(await work());
      setChoice(null);
      setRetry(null);
    } catch (e) {
      setProblem(errorText(e));
    } finally {
      setBusy(false);
      await invalidate(b.id);
    }
  }

  function choose(v: string) {
    // One change at a time; the chooser keeps its focus meanwhile rather than being disabled.
    if (busy) return;
    setProblem('');
    setRetry(null);
    if (v === NEW) { setChoice(NEW); return; }
    if (v === '') {
      if (!current) { setChoice(null); return; }
      void write(async () => { await budgetApi.updateCategory(current.id, { isMonthlyBuffer: false }); return `${b.name} has no monthly buffer now`; }, '');
      return;
    }
    void write(async () => {
      const made = await budgetApi.updateCategory(v, { isMonthlyBuffer: true });
      return `${made.name} is the monthly buffer now`;
    }, v);
  }

  function nominateAgain(id: string) {
    if (busy) return;
    void write(async () => {
      const made = await budgetApi.updateCategory(id, { isMonthlyBuffer: true });
      return `${made.name} is the monthly buffer now`;
    }, id);
  }

  function create() {
    const name = newName.trim();
    void write(async () => {
      const made = await budgetApi.createCategory({ groupId: group, name });
      // The chooser shows the new category's refusal as its own from here on.
      setChoice(made.id);
      setRetry(made.id);
      await budgetApi.updateCategory(made.id, { isMonthlyBuffer: true });
      return `${made.name} is the monthly buffer now`;
    }, NEW);
  }

  return (
    <div className="setting">
      <div>
        <h2>
          <label htmlFor="bs-buffer">Monthly buffer</label>{' '}
          <InfoTip label="About the monthly buffer"><span>{BUFFER_TEXT.chooserNote}</span></InfoTip>
        </h2>
      </div>
      <div className="field sm">
        <select id="bs-buffer" value={value} onChange={(e) => choose(e.target.value)}
          aria-invalid={problem ? true : undefined} aria-describedby={problem ? errId : undefined}>
          <option value="">None</option>
          {offered(groups).map(({ group: g, items }) => (
            <optgroup key={g.id} label={g.name}>
              {items.map((i) => <option key={i.id} value={i.id}>{i.label}</option>)}
            </optgroup>
          ))}
          <option value={NEW}>Create a new category…</option>
        </select>
        {problem && <p className="err" id={errId} role="alert" style={{ marginTop: 6 }}>{problem}</p>}
        {problem && retry && value === retry && (
          <div className="btnrow" style={{ marginTop: 0 }}><button type="button" className="btn sm" onClick={() => nominateAgain(retry)}>Try again</button></div>
        )}
        {note && <p className="note">{note}</p>}
        <small>{BUFFER_TEXT.chooserRule}</small>
        {value === NEW && (
          <div className="newcat">
            <div className="field sm">
              <label htmlFor="bs-bufname">Name</label>
              <input id="bs-bufname" aria-label="Name of the new category" value={newName} autoComplete="off" onChange={(e) => setNewName(e.target.value)} />
            </div>
            <div className="field sm">
              <label htmlFor="bs-bufgroup">Group</label>
              <select id="bs-bufgroup" value={group} onChange={(e) => setNewGroup(e.target.value)}>
                {plainGroups.map((g) => <option key={g.id} value={g.id}>{g.name}</option>)}
              </select>
            </div>
            <div className="btnrow" style={{ marginTop: 0 }}>
              <button type="button" className="btn blue sm" disabled={busy || !newName.trim() || !group} onClick={create}>Create and use it</button>
            </div>
          </div>
        )}
      </div>
    </div>
  );
}
