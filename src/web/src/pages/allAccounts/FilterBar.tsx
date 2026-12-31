import { useMemo, useRef, useState, type KeyboardEvent } from 'react';
import type { Account, CategoryGroup, PayeeDetail } from '../../api/types';
import { today } from '../../clock';
import { DATE_ENTRY_HELP, numericDate, parseDateEntry } from '../../dates';
import { ACCOUNT_GROUP_LABEL, L } from '../../labels';
import { filtersOn, QUICK_RANGES, quickRange, rangeOf, type AllAccountsFilters, type QuickRange } from '../../register/allAccounts';
import { entryOptions, findOption, type EntryOption } from '../../register/entry';
import { categorySections, fullCategoryName, matchesQuery, type ListSection } from '../../register/lists';
import { CloseIcon } from '../../ui/icons';
import { Seg } from '../../ui/Seg';
import { DateBox } from '../account/DateBox';
import { EntryCombo } from '../account/EntryCombo';

export const NO_CATEGORY_TEXT = 'No category';
export const NEEDS_ATTENTION_TEXT = 'Needs attention';
export const HIDE_TRANSFERS_TEXT = 'Hide transfers';
/** The rows the AI assistant changed and nobody has checked (SPEC 4.42): `category=assistant`. */
export const CHANGED_BY_ASSISTANT_TEXT = 'Changed by the assistant';
/**
 * A filter whose id the lists do not hold (the server answers `filter_not_found`): it is still applied, so its box says
 * so, tinted with its clear button, rather than looking empty.
 */
export const NOT_FOUND_TEXT = 'Not in this budget';

/**
 * One filter box (mockups/all-accounts.html): the register's list box at a fixed width. It shows its filter's words while
 * it is not being typed in; text it could not read is not a filter, so leaving the box puts the words back. Choosing an
 * answer sets the filter; Enter in an emptied box clears it; an active box is tinted with its own clear button.
 */
function FilterBox({ label, width, shown, placeholder, sections, onChoose, onClear, listLabel, minWidth }: {
  label: string; width: string; shown: string; placeholder: string; sections: (q: string | null) => ListSection[];
  onChoose: (label: string) => void; onClear: () => void; listLabel: string; minWidth: number;
}) {
  const [typing, setTyping] = useState<string | null>(null);
  const on = !!shown;
  const keys = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'Enter' && typing !== null && !typing.trim() && !e.repeat) { e.preventDefault(); setTyping(null); onClear(); }
  };
  return (
    <span className={`fbox ${width}${on ? ' on' : ''}`}>
      <EntryCombo ownEnter aria-label={label} placeholder={placeholder} title={on ? `${label}: ${shown}` : undefined} listLabel={listLabel} minWidth={minWidth}
        value={typing ?? shown} onType={setTyping} onChoose={(v) => { setTyping(null); onChoose(v); }} sections={sections}
        onKeyDown={keys} onBlur={() => setTyping(null)} />
      {on && <button type="button" className="fx" aria-label={`Clear the ${label.toLowerCase()} filter`} onClick={onClear}><CloseIcon /></button>}
    </span>
  );
}

/** A date filter: the register's Date box and calendar. A day taken from it sets that end; From never ends up after To. */
function DateFilter({ label, value, onSet, onClear, onRefused }: {
  label: 'From' | 'To'; value: string; onSet: (iso: string) => void; onClear: () => void; onRefused: (text: string) => void;
}) {
  const [typing, setTyping] = useState<string | null>(null);
  const [invalid, setInvalid] = useState(false);
  const typed = useRef('');
  const on = !!value;
  const shown = value ? numericDate(value) : '';
  return (
    <span className={`fbox w-date${on ? ' on' : ''}`}>
      <DateBox ownEnter aria-label={label} placeholder={label} value={typing ?? shown} today={today()} aria-invalid={invalid || undefined}
        title={on ? `${label}: ${shown}` : undefined}
        onType={(v) => { typed.current = v; setInvalid(false); setTyping(v); }}
        onPicked={() => { const iso = parseDateEntry(typed.current, today()); setTyping(null); if (iso) onSet(iso); }}
        onUnreadable={() => { setInvalid(true); onRefused(DATE_ENTRY_HELP); }}
        onBlur={() => { if (!invalid) setTyping(null); }} />
      {on && <button type="button" className="fx" aria-label={`Clear the ${label.toLowerCase()} filter`} onClick={onClear}><CloseIcon /></button>}
    </span>
  );
}

/**
 * All accounts' filter bar (mockups/all-accounts.html), one line: Category (with No category, Needs attention, Changed by
 * the assistant while the server counts any (`assistantCount`, SPEC 4.42), and Unallocated, hidden categories too), Payee, Account, From and To with the quick ranges, Hide transfers between accounts
 * (owner, 2 December 2026), and Clear filters. Every change goes to `onChange`, which keeps the filters in the address.
 */
export function FilterBar({ filters, onChange, groups, payees, accounts, onRefused, loaded, assistantAny = false }: {
  filters: AllAccountsFilters; onChange: (patch: Partial<AllAccountsFilters>) => void; groups: CategoryGroup[]; payees: PayeeDetail[];
  accounts: Account[]; onRefused: (text: string) => void;
  /** The server counts rows the AI assistant changed that nobody has checked: the Show section offers them. */
  assistantAny?: boolean;
  /** Whether the categories and the payees have arrived, so an id they lack is known not to be in the budget. */
  loaded: { categories: boolean; payees: boolean };
}) {
  // Every category, hidden ones too ("(hidden)"), and Unallocated; each by its full name.
  const categoryOpts = useMemo((): EntryOption[] => {
    const leaves = groups.flatMap((g) => g.categories.flatMap((c) => (c.items.length ? c.items.map((i) => ({ i, parent: c.name })) : [{ i: c, parent: undefined }])
      .map(({ i, parent }) => ({ value: i.id, label: fullCategoryName(g.name, i.name, parent, i.kind) + (i.isHidden ? ' (hidden)' : ''), group: g.name }))));
    return entryOptions([{ value: 'income', label: L.unallocated, unallocated: true }, ...leaves]).filter((o) => o.choice.kind !== 'split');
  }, [groups]);
  const categoryLabel = filters.category === 'none' ? NO_CATEGORY_TEXT : filters.category === 'income' ? L.unallocated
    : filters.category === 'assistant' ? CHANGED_BY_ASSISTANT_TEXT
    : filters.category ? categoryOpts.find((o) => o.choice.kind === 'category' && o.choice.id === filters.category)?.label ?? (loaded.categories ? NOT_FOUND_TEXT : '')
      : filters.attention ? NEEDS_ATTENTION_TEXT : '';
  const categorySectionsFor = (q: string | null): ListSection[] => [
    { head: 'Show', items: [NO_CATEGORY_TEXT, NEEDS_ATTENTION_TEXT, ...(assistantAny ? [CHANGED_BY_ASSISTANT_TEXT] : [])].filter((t) => matchesQuery(t, q)).map((t) => ({ kind: 'option' as const, label: t, text: t })) },
    ...categorySections({ groups, options: categoryOpts, q }),
  ];
  function chooseCategory(label: string) {
    if (label === NO_CATEGORY_TEXT) return onChange({ category: 'none', attention: false });
    if (label === NEEDS_ATTENTION_TEXT) return onChange({ category: '', attention: true });
    if (label === CHANGED_BY_ASSISTANT_TEXT) return onChange({ category: 'assistant', attention: false });
    const o = findOption(categoryOpts, label);
    if (o?.choice.kind === 'income') onChange({ category: 'income', attention: false });
    else if (o?.choice.kind === 'category') onChange({ category: o.choice.id, attention: false });
  }

  const payeeShown = !filters.payeeId ? '' : payees.find((p) => p.id === filters.payeeId)?.name ?? (loaded.payees ? NOT_FOUND_TEXT : '');
  const payeeSectionsFor = (q: string | null): ListSection[] =>
    [{ head: L.payees, items: payees.filter((p) => matchesQuery(p.name, q)).map((p) => ({ kind: 'option' as const, label: p.name, text: p.name })) }];

  const open = accounts.filter((a) => !a.isClosed);
  const accountShown = !filters.accountId ? '' : accounts.find((a) => a.id === filters.accountId)?.name ?? NOT_FOUND_TEXT;
  const accountSectionsFor = (q: string | null): ListSection[] => [
    { head: null, items: matchesQuery('Any account', q) ? [{ kind: 'option' as const, label: 'Any account', text: 'Any account' }] : [] },
    ...(['cash', 'credit', 'loan', 'tracking'] as const).map((g) => ({
      head: ACCOUNT_GROUP_LABEL[g], items: open.filter((a) => a.group === g && matchesQuery(a.name, q)).map((a) => ({ kind: 'option' as const, label: a.name, text: a.name })),
    })),
  ];

  const now = today();
  const range = rangeOf(filters, now);
  const setFrom = (iso: string) => onChange(filters.to && iso > filters.to ? { from: iso, to: iso } : { from: iso });
  const setTo = (iso: string) => onChange(filters.from && iso < filters.from ? { from: iso, to: iso } : { to: iso });

  return (
    <div className="fbar" role="group" aria-label="Filter transactions">
      <FilterBox label={L.category} width="w-cat" shown={categoryLabel} placeholder="Any category" listLabel={L.categories} minWidth={300}
        sections={categorySectionsFor} onChoose={chooseCategory} onClear={() => onChange({ category: '', attention: false })} />
      <FilterBox label="Payee" width="w-payee" shown={payeeShown} placeholder="Any payee" listLabel={L.payees} minWidth={240}
        sections={payeeSectionsFor} onChoose={(v) => { const p = payees.find((x) => x.name === v); if (p) onChange({ payeeId: p.id }); }} onClear={() => onChange({ payeeId: '' })} />
      <FilterBox label="Account" width="w-acct" shown={accountShown} placeholder="Any account" listLabel={L.accounts} minWidth={200}
        sections={accountSectionsFor} onChoose={(v) => onChange({ accountId: open.find((a) => a.name === v)?.id ?? '' })} onClear={() => onChange({ accountId: '' })} />
      <span className="fdates">
        <DateFilter label="From" value={filters.from} onSet={setFrom} onClear={() => onChange({ from: '' })} onRefused={onRefused} />
        <span className="dash" aria-hidden="true">to</span>
        <DateFilter label="To" value={filters.to} onSet={setTo} onClear={() => onChange({ to: '' })} onRefused={onRefused} />
      </span>
      <Seg<QuickRange | ''> label="Dates" options={QUICK_RANGES} value={range ?? ''} onChange={(r) => { if (r) onChange(quickRange(r, now)); }} />
      <button type="button" className="btn ghost fclear" disabled={!filtersOn(filters)}
        onClick={() => onChange({ category: '', payeeId: '', accountId: '', from: '', to: '', search: '', attention: false, hideTransfers: false })}>Clear</button>
      <label className="fchk"><input type="checkbox" checked={filters.hideTransfers} onChange={(e) => onChange({ hideTransfers: e.target.checked })} />{HIDE_TRANSFERS_TEXT}</label>
    </div>
  );
}
