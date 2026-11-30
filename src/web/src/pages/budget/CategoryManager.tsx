import { useState, type FormEvent } from 'react';
import { api, errorText, type BudgetApi } from '../../api';
import type { Category, CategoryGroup, CategoryItem } from '../../api/types';
import { reorderChanges } from '../../budget/reorder';
import { L } from '../../labels';
import { useCategories, useInvalidatePlan } from '../../queries';
import { Dialog } from '../../ui/Dialog';
import { useToast } from '../../ui/Toast';

type Run = (work: () => Promise<unknown>, done: string) => Promise<boolean>;

/** A one-line box with an Add button: a new group, category or line item. */
function AddInline({ label, onAdd, onCancel, autoFocus }: { label: string; onAdd: (name: string) => Promise<boolean>; onCancel?: () => void; autoFocus?: boolean }) {
  const [name, setName] = useState('');
  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!name.trim()) return;
    if (await onAdd(name.trim())) setName('');
  }
  return (
    <form className="addline" onSubmit={(e) => void submit(e)}>
      <input aria-label={label} placeholder={label} value={name} autoFocus={autoFocus} onChange={(e) => setName(e.target.value)}
        onKeyDown={(e) => { if (e.key === 'Escape' && onCancel) { e.stopPropagation(); onCancel(); } }} />
      <button type="submit" className="btn ghost" disabled={!name.trim()}>Add</button>
      {onCancel && <button type="button" className="btn ghost" onClick={onCancel}>Cancel</button>}
    </form>
  );
}

function NameCell({ name, renaming, onRename, onCancel }: { name: string; renaming: boolean; onRename: (v: string) => void; onCancel: () => void }) {
  const [value, setValue] = useState(name);
  if (!renaming) return <span className="mname">{name}</span>;
  return (
    <form className="mname" onSubmit={(e) => { e.preventDefault(); if (value.trim()) onRename(value.trim()); }}>
      <input aria-label={`New name for ${name}`} value={value} autoFocus onChange={(e) => setValue(e.target.value)}
        onKeyDown={(e) => { if (e.key === 'Escape') { e.stopPropagation(); onCancel(); } }} />
      <button type="submit" className="btn ghost">Save</button>
    </form>
  );
}

interface LineProps {
  item: CategoryItem | Category;
  siblings: readonly (CategoryItem | Category)[];
  index: number;
  run: Run;
  b: BudgetApi;
  child?: boolean;
  onAddItem?: () => void;
}

function CategoryLine({ item, siblings, index, run, b, child, onAddItem }: LineProps) {
  const [renaming, setRenaming] = useState(false);
  const [confirming, setConfirming] = useState(false);
  const payment = item.kind !== 'normal';
  const move = (dir: -1 | 1) => run(async () => {
    for (const c of reorderChanges(siblings, index, dir)) await b.updateCategory(c.id, { sortOrder: c.sortOrder });
  }, `${item.name} moved`);
  return (
    <li className={'mrow' + (child ? ' child' : '') + (item.isHidden ? ' hidden' : '')}>
      <NameCell name={item.name} renaming={renaming} onCancel={() => setRenaming(false)}
        onRename={(name) => void run(() => b.updateCategory(item.id, { name }), `Renamed to ${name}`).then((ok) => ok && setRenaming(false))} />
      {item.isHidden && <small>hidden</small>}
      {payment && <small>payment category</small>}
      <span className="acts">
        {confirming ? (
          <>
            <span role="alert">Delete {item.name}?</span>
            <button type="button" className="btn" onClick={() => void run(() => b.deleteCategory(item.id), `${item.name} deleted`).then(() => setConfirming(false))}>Yes, delete</button>
            <button type="button" className="btn ghost" onClick={() => setConfirming(false)}>Keep</button>
          </>
        ) : (
          <>
            <button type="button" className="btn ghost sm" aria-label={`Move ${item.name} up`} disabled={index === 0} onClick={() => void move(-1)}>↑</button>
            <button type="button" className="btn ghost sm" aria-label={`Move ${item.name} down`} disabled={index === siblings.length - 1} onClick={() => void move(1)}>↓</button>
            <button type="button" className="btn ghost sm" onClick={() => setRenaming(true)} aria-label={`Rename ${item.name}`}>Rename</button>
            <button type="button" className="btn ghost sm" aria-label={`${item.isHidden ? 'Show' : 'Hide'} ${item.name}`}
              onClick={() => void run(() => b.updateCategory(item.id, { isHidden: !item.isHidden }), `${item.name} ${item.isHidden ? 'shown' : 'hidden'}`)}>
              {item.isHidden ? 'Show' : 'Hide'}
            </button>
            {onAddItem && !payment && <button type="button" className="btn ghost sm" onClick={onAddItem} aria-label={`Add a line item to ${item.name}`}>+ Line item</button>}
            <button type="button" className="btn ghost sm" onClick={() => setConfirming(true)} aria-label={`Delete ${item.name}`}>Delete</button>
          </>
        )}
      </span>
    </li>
  );
}

function GroupBlock({ group, groups, index, run, b }: { group: CategoryGroup; groups: CategoryGroup[]; index: number; run: Run; b: BudgetApi }) {
  const [renaming, setRenaming] = useState(false);
  const [addingTo, setAddingTo] = useState<string | null>(null);
  const move = (dir: -1 | 1) => run(async () => {
    for (const c of reorderChanges(groups, index, dir)) await b.updateCategoryGroup(c.id, { sortOrder: c.sortOrder });
  }, `${group.name} moved`);
  return (
    <section className="mgroup" aria-label={`${L.group} ${group.name}`}>
      <div className="mrow head">
        <NameCell name={group.name} renaming={renaming} onCancel={() => setRenaming(false)}
          onRename={(name) => void run(() => b.updateCategoryGroup(group.id, { name }), `Renamed to ${name}`).then((ok) => ok && setRenaming(false))} />
        <span className="acts">
          <button type="button" className="btn ghost sm" aria-label={`Move group ${group.name} up`} disabled={index === 0} onClick={() => void move(-1)}>↑</button>
          <button type="button" className="btn ghost sm" aria-label={`Move group ${group.name} down`} disabled={index === groups.length - 1} onClick={() => void move(1)}>↓</button>
          <button type="button" className="btn ghost sm" onClick={() => setRenaming(true)} aria-label={`Rename group ${group.name}`}>Rename</button>
        </span>
      </div>
      <ul>
        {group.categories.map((c, ci) => (
          <li key={c.id} className="mcat">
            <ul>
              <CategoryLine item={c} siblings={group.categories} index={ci} run={run} b={b} onAddItem={() => setAddingTo(c.id)} />
              {c.items.map((it, ii) => <CategoryLine key={it.id} item={it} siblings={c.items} index={ii} run={run} b={b} child />)}
            </ul>
            {addingTo === c.id && (
              <AddInline label={`New line item in ${c.name}`} autoFocus onCancel={() => setAddingTo(null)}
                onAdd={(name) => run(() => b.createCategory({ groupId: group.id, parentId: c.id, name }), `${name} added to ${c.name}`)} />
            )}
          </li>
        ))}
      </ul>
      <AddInline label={`New category in ${group.name}`} onAdd={(name) => run(() => b.createCategory({ groupId: group.id, name }), `${name} added`)} />
    </section>
  );
}

/**
 * Add, rename, reorder, hide and delete groups, categories and line items. The
 * server decides what may be deleted or hidden; its reason is shown when it refuses.
 * There is no way to delete a group: the API has no endpoint for it.
 */
/** `budgetId` is the budget whose figures are on screen; every change goes to it. */
export function CategoryManager({ budgetId, onClose }: { budgetId: string; onClose: () => void }) {
  const { data: groups, error: loadError } = useCategories(budgetId);
  const b = api.forBudget(budgetId);
  const [error, setError] = useState('');
  const invalidate = useInvalidatePlan();
  const toast = useToast();

  const run: Run = async (work, done) => {
    setError('');
    try {
      await work();
      toast(done);
      return true;
    } catch (e) {
      setError(errorText(e));
      return false;
    } finally {
      await invalidate(budgetId);
    }
  };

  return (
    <Dialog label={L.categories} onClose={onClose} wide>
      <h2>{L.categories}</h2>
      <p className="note">Money is allocated to a category, or to its line items when it has some. Hidden categories stay in the totals but leave the list.</p>
      {error && <p className="err" role="alert">{error}</p>}
      {loadError && <p className="err" role="alert">{loadError.message}</p>}
      {groups?.map((g, gi) => <GroupBlock key={g.id} group={g} groups={groups} index={gi} run={run} b={b} />)}
      <AddInline label="New group, such as Bills or Living" onAdd={(name) => run(() => b.createCategoryGroup({ name }), `${name} added`)} />
      <div className="btnrow"><button type="button" className="btn ghost" onClick={onClose}>Done</button></div>
    </Dialog>
  );
}
