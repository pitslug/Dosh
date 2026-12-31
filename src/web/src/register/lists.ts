// The register's own lists for the Payee and Category boxes (owner, 1 December 2026; mockups/register.html): what each
// list shows, in sections, for what has been typed. Pure, so the order and the filtering are tested without a browser.
import type { CategoryGroup, CategoryKind, Id } from '../api/types';
import { findOption, looksLikeTransfer, type Choice, type EntryOption, type PayeeOption } from './entry';

/**
 * A category's full name (owner, 1 December 2026): "Group: Category", or "Group: Category: Line item" for a line item.
 * A payment category keeps its own name, as Unallocated, Split and Transfer do. One helper for the Category box's
 * answers (`entryOptions` is given these as labels), the list's rows and the register's Category column.
 */
export function fullCategoryName(group: string, name: string, parent?: string, kind: CategoryKind = 'normal'): string {
  return kind !== 'normal' ? name : [group, parent, name].filter((s) => s !== undefined && s !== '').join(': ');
}

/** Every leaf category's full name by id, hidden ones included: the register's Category column names a row's in full. */
export function categoryNames(groups: CategoryGroup[]): Map<Id, string> {
  const names = new Map<Id, string>();
  for (const g of groups) {
    for (const c of g.categories) {
      if (c.items.length) for (const i of c.items) names.set(i.id, fullCategoryName(g.name, i.name, c.name, i.kind));
      else names.set(c.id, fullCategoryName(g.name, c.name, undefined, c.kind));
    }
  }
  return names;
}

/**
 * One row of an open list. An option puts `label` in the box when it is chosen and shows `text`, with `figure` (cents)
 * beside it when there is one; a sub-heading (a category that has line items) and a note cannot be chosen. A `pinned`
 * option (Split under the Category list) is drawn beneath the part of the list that scrolls, always in view, as the
 * listbox's last option, whatever was typed.
 */
export type ListItem =
  | { kind: 'option'; label: string; text: string; figure?: number; indent?: boolean; add?: boolean; name?: string; pinned?: boolean }
  | { kind: 'sub'; text: string }
  | { kind: 'note'; text: string };
/** A section of a list: its heading, or none (a separator before it). */
export interface ListSection { head: string | null; items: ListItem[] }
export type ListOption = Extract<ListItem, { kind: 'option' }>;

const lower = (s: string) => s.toLowerCase();
/** Whether an answer matches what was typed since the list opened (null: nothing yet), anywhere in its words, case ignored. */
export const matchesQuery = (label: string, q: string | null): boolean => q === null || lower(label).includes(lower(q.trim()));

export const NO_ACCOUNT = 'No account by that name';
export const TRANSFER_KEEPS_ACCOUNT = 'A transfer keeps an account as its payee';

/**
 * The Payee list: payments and transfers, then payees. A typed name that names no answer is offered last as a new payee,
 * `Add "…"`, except words that read like a payment or transfer, and on a stored transfer (`mustExist`), which keeps an
 * account as its payee: those get a note instead, and the row's own refusal stands.
 */
export function payeeSections(options: PayeeOption[], q: string | null, { mustExist = false }: { mustExist?: boolean } = {}): ListSection[] {
  const item = (o: PayeeOption): ListItem => ({ kind: 'option', label: o.label, text: o.label, ...(o.payee && { name: o.payee.name }) });
  const sections: ListSection[] = [
    { head: 'Payments and transfers', items: options.filter((o) => o.transfer && matchesQuery(o.label, q)).map(item) },
    { head: 'Payees', items: options.filter((o) => !o.transfer && matchesQuery(o.label, q)).map(item) },
  ];
  const typed = (q ?? '').trim();
  if (typed && !findOption(options, typed)) {
    sections.push({
      head: null,
      items: [looksLikeTransfer(typed) ? { kind: 'note', text: NO_ACCOUNT }
        : mustExist ? { kind: 'note', text: TRANSFER_KEEPS_ACCOUNT }
          : { kind: 'option', label: typed, text: `Add "${typed}"`, add: true }],
    });
  }
  return sections;
}

/**
 * The Category list, from the Category box's own answers (`options`, the row's hidden category included):
 * Suggested (`suggested`, in order, shown in full), Income with Unallocated, then each group as a heading with its
 * categories, a category that has line items as a sub-heading with its items indented beneath, then Split where the
 * answers include it, pinned beneath the list whatever was typed (owner, 2 December 2026). Within a group a row shows its own name; the box takes the full label. A split line (`line`) is
 * offered categories only. `figure` gives what is Available beside an answer, or undefined for none.
 */
export function categorySections({ groups, options, suggested = [], q, line = false, figure = () => undefined }: {
  groups: CategoryGroup[]; options: EntryOption[]; suggested?: EntryOption[]; q: string | null; line?: boolean;
  figure?: (c: Choice) => number | undefined;
}): ListSection[] {
  const byId = new Map<Id, EntryOption>();
  for (const o of options) if (o.choice.kind === 'category') byId.set(o.choice.id, o);
  // Each category's own name, without its group's: typed exactly, it is the list's highlight.
  const ownName = new Map<Id, string>();
  for (const g of groups) for (const c of g.categories) for (const leaf of c.items.length ? c.items : [c]) ownName.set(leaf.id, leaf.name);
  const option = (o: EntryOption, text: string, indent = false): ListItem => {
    const f = figure(o.choice);
    const name = o.choice.kind === 'category' ? ownName.get(o.choice.id) : undefined;
    return { kind: 'option', label: o.label, text, ...(f !== undefined && { figure: f }), ...(indent && { indent }), ...(name !== undefined && { name }) };
  };
  // Within a group the row shows its words after the group's (and its category's) name; anything else as labelled.
  const own = (o: EntryOption, prefix: string) => (o.label.startsWith(prefix) ? o.label.slice(prefix.length) : o.label);
  const sections: ListSection[] = [];
  if (!line) {
    sections.push({ head: 'Suggested', items: suggested.filter((o) => matchesQuery(o.label, q)).map((o) => option(o, o.label)) });
    const income = options.find((o) => o.choice.kind === 'income');
    sections.push({ head: 'Income', items: income && matchesQuery(income.label, q) ? [option(income, income.label)] : [] });
  }
  for (const g of groups) {
    const items: ListItem[] = [];
    for (const c of g.categories) {
      if (c.items.length) {
        const kids = c.items.flatMap((i) => { const o = byId.get(i.id); return o && matchesQuery(o.label, q) ? [o] : []; });
        if (kids.length) items.push({ kind: 'sub', text: c.name }, ...kids.map((o) => option(o, own(o, `${g.name}: ${c.name}: `), true)));
      } else {
        const o = byId.get(c.id);
        if (o && matchesQuery(o.label, q)) items.push(option(o, own(o, `${g.name}: `)));
      }
    }
    sections.push({ head: g.name, items });
  }
  // Answers in no group (a hidden category the tree does not list) still appear, last.
  const placed = new Set(groups.flatMap((g) => g.categories.flatMap((c) => (c.items.length ? c.items : [c]).map((i) => i.id))));
  const loose = options.filter((o) => o.choice.kind === 'category' && !placed.has(o.choice.id) && matchesQuery(o.label, q));
  if (loose.length) sections.push({ head: null, items: loose.map((o) => option(o, o.label)) });
  const split = line ? undefined : options.find((o) => o.choice.kind === 'split');
  if (split) sections.push({ head: null, items: [{ kind: 'option', label: split.label, text: split.label, pinned: true }] });
  return sections;
}

/** The options of a list, in the order shown: a pinned one last. */
export const optionsOf = (sections: ListSection[]): ListOption[] => {
  const all = sections.flatMap((s) => s.items.filter((i): i is ListOption => i.kind === 'option'));
  return [...all.filter((o) => !o.pinned), ...all.filter((o) => o.pinned)];
};

/**
 * The option a list highlights once something is typed (owner review, 2 December 2026): an exact match of the typed text,
 * case ignored, to an answer's label or its own name (a payee's name, a category's name without its group); then an
 * answer whose label or own name starts with it; then the first match. `Add "…"` is never an exact or starting match, so
 * an existing payee's exact name is chosen over adding it again. A pinned answer, listed whatever was typed, comes first
 * when its whole label is typed and otherwise counts only where the typed text is in its words, so it is never the
 * highlight for text that names nothing. -1 when nothing is, and while nothing but
 * spaces is typed: text typed and then erased names no answer, so leaving or Enter chooses none.
 */
export function defaultHighlight(options: ListOption[], q: string): number {
  const t = lower(q.trim());
  if (!t) return -1;
  // A pinned answer's whole label typed (Split) is that answer, ahead of a category of the same own name, which is still
  // reached by its full name or the arrows: the box's text "Split" already reads as the split answer (`findOption`).
  const pinned = t ? options.findIndex((o) => o.pinned && lower(o.label) === t) : -1;
  if (pinned >= 0) return pinned;
  const words = (o: ListOption) => (o.add || (o.pinned && !matchesQuery(o.label, q)) ? [] : [o.label, o.name].filter((s): s is string => s !== undefined).map(lower));
  const exact = t ? options.findIndex((o) => words(o).includes(t)) : -1;
  if (exact >= 0) return exact;
  const starts = t ? options.findIndex((o) => words(o).some((w) => w.startsWith(t))) : -1;
  if (starts >= 0) return starts;
  return options.findIndex((o) => !o.pinned || matchesQuery(o.label, q));
}
