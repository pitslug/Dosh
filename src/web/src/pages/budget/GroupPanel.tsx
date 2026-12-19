import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { api, errorText } from '../../api';
import type { BudgetGroup, BudgetMonth } from '../../api/types';
import { groupHideAsk, hiddenEntries, hideReturnedWords, type GroupHideAsk } from '../../budget/logic';
import type { WriteTarget } from '../../budget/target';
import { GROUP_TEXT } from '../../labels';
import { useInvalidatePlan } from '../../queries';
import { useMayEdit } from '../../budgets/access';
import { useToast } from '../../ui/Toast';
import { useHideGroup } from './useHide';
import { GroupBox, type GroupPanelState } from './GroupBox';

type PanelState = GroupPanelState;

const tidy = (s: string) => s.trim().split(/\s+/).filter(Boolean).join(' ');
const groupRowOf = (id: string) => document.querySelector<HTMLElement>(`tr.group[data-group="${id}"]`);
const groupButtonOf = (id: string) => document.querySelector<HTMLElement>(`tr.group[data-group="${id}"] .gnm`);

/**
 * The group panel (owner, 4 December 2026; mockups/hidden.html, "Group panel"): a group's name on its heading is a button that
 * opens a small box under it, in the name panel's frame: the group's name in a box (OK or Enter saves a rename; Escape or Cancel
 * closes), Hide while the group shows a category, and Delete only while it holds no category at all and is not the card and loan
 * payment group. Hide saves a typed name first, then hides every shown category with the money rules of hiding one: overspent
 * ones are named and nothing is sent; money this month or allocated later asks once with the server's totals, and "Return to
 * Unallocated, then hide" is one write (`POST /budget/{month}/hide-group`, one undo step); otherwise it hides at once. Delete is
 * `DELETE /category-groups/{id}`. Every refusal shows the server's words in the box. `data` is the budget as the server sent it
 * (hidden categories included), `target` the month on screen that writes go to.
 */
export function useGroupPanel({ data, target }: { data: BudgetMonth | undefined; target: WriteTarget | null }): {
  name: (g: BudgetGroup) => ReactNode; panel: ReactNode; asking: boolean;
} {
  const mayEdit = useMayEdit();
  const [state, setStateRaw] = useState<PanelState | null>(null);
  const ref = useRef<PanelState | null>(null);
  const setState = (s: PanelState | null) => { ref.current = s; setStateRaw(s); };
  const busy = useRef(false);
  const toast = useToast();
  const invalidate = useInvalidatePlan();
  const hideGroup = useHideGroup();
  const dataRef = useRef(data);
  dataRef.current = data;
  const groupOf = (id: string) => dataRef.current?.groups.find((g) => g.id === id);
  const group = state ? groupOf(state.id) : undefined;
  const row = state ? groupRowOf(state.id) : null;
  // A panel whose group left the page (deleted, every category hidden, another budget) is gone, judged from the data, as
  // `visibleGroups` draws it; the focus, which was in the panel, goes on to the group's button or the Hidden control.
  const gone = state !== null && (!group || (group.categories.length > 0 && group.categories.every((c) => c.isHidden)));
  const goneId = gone ? state.id : null;
  useEffect(() => {
    if (!goneId) return;
    setState(null);
    setRefocus({ id: goneId });
  }, [goneId]);
  // Where the focus goes once the panel has gone: the group's button, or the table when the group left the page.
  const [refocus, setRefocus] = useState<{ id: string } | null>(null);
  useEffect(() => {
    if (!refocus) return;
    setRefocus(null);
    const now = document.activeElement;
    if (now && now !== document.body) return;
    (groupButtonOf(refocus.id) ?? document.querySelector<HTMLElement>('.hidbar button') ?? document.querySelector<HTMLElement>('[data-cat]'))?.focus();
  }, [refocus]);

  function close(keepFocus?: boolean) {
    const s = ref.current;
    setState(null);
    if (s && !keepFocus) setRefocus({ id: s.id });
  }
  /** Saves a typed name; the name it now has (also when nothing was typed), or null on a refusal, which stays under the box. */
  async function saveName(): Promise<string | null> {
    const s = ref.current;
    const g = s && groupOf(s.id);
    if (!s || !g || !data || busy.current) return null;
    const name = tidy(s.draft);
    if (name === g.name) return g.name;
    busy.current = true;
    try {
      // An emptied box is sent too, so the server's words say what is wrong.
      await api.forBudget(data.budgetId).updateCategoryGroup(g.id, { name });
      toast(`Renamed to ${name}`);
      return name;
    } catch (e) {
      if (ref.current?.id === s.id) setState({ ...ref.current, err: errorText(e) });
      return null;
    } finally {
      busy.current = false;
      await invalidate(data.budgetId);
    }
  }
  /** The hide: one write; its toast says what it returned and how many entries Hidden now has. */
  async function sendHide(name: string) {
    const s = ref.current;
    if (!s || !target || busy.current) return;
    busy.current = true;
    try {
      const { answer, refreshed } = await hideGroup(target, { id: s.id, name });
      setState(null);
      toast(hideReturnedWords(answer.returnedCents, answer.laterCents) + GROUP_TEXT.hidden(name, hiddenEntries(answer.month.groups).length));
      await refreshed;
      setRefocus({ id: s.id });
    } catch (e) {
      if (ref.current?.id === s.id) setState({ ...ref.current, err: errorText(e) });
    } finally {
      busy.current = false;
    }
  }
  async function pressHide() {
    const id = ref.current?.id;
    const name = await saveName();
    const g = id ? groupOf(id) : undefined;
    if (name === null || !g || ref.current?.id !== id) return;
    const ask = groupHideAsk(g);
    if (ask.kind === 'now') { await sendHide(name); return; }
    setState({ ...(ref.current as PanelState), step: 'ask', err: '' });
  }
  async function pressDelete() {
    const s = ref.current;
    const g = s && groupOf(s.id);
    if (!s || !g || !data || busy.current) return;
    busy.current = true;
    try {
      await api.forBudget(data.budgetId).deleteCategoryGroup(g.id);
      setState(null);
      toast(GROUP_TEXT.deleted(g.name));
      setRefocus({ id: g.id });
    } catch (e) {
      if (ref.current?.id === s.id) setState({ ...ref.current, err: errorText(e) });
    } finally {
      busy.current = false;
      await invalidate(data.budgetId);
    }
  }
  function toggle(g: BudgetGroup) {
    if (ref.current?.id === g.id) { close(); return; }
    setState({ id: g.id, draft: g.name, err: '', step: 'name', focusHide: false });
  }
  const button = useCallback(() => (ref.current ? groupButtonOf(ref.current.id) : null), []);

  const ask: GroupHideAsk | null = state?.step === 'ask' && group ? groupHideAsk(group) : null;
  // A question with nothing left to ask on a newer read goes back to the name box (its words, if any, as a toast).
  const askGone = state?.step === 'ask' && ask?.kind === 'now';
  const goneErr = askGone ? state.err : '';
  useEffect(() => {
    if (!askGone) return;
    if (goneErr) toast(goneErr);
    if (ref.current) setState({ ...ref.current, step: 'name', err: '', focusHide: true });
  }, [askGone, goneErr, toast]);

  const panel = mayEdit && state && group && row && !gone ? (
    <GroupBox key={`${state.id}|${state.step}|${state.focusHide}`} group={group} state={state} ask={ask} anchor={row} nameButton={button}
      onDraft={(draft) => ref.current && setState({ ...ref.current, draft, err: '' })}
      onOk={() => void saveName().then((saved) => { if (saved !== null && ref.current?.id === state.id) close(); })}
      onCancel={close}
      onBack={() => ref.current && setState({ ...ref.current, step: 'name', err: '', focusHide: true })}
      onHide={() => void pressHide()}
      onReturn={() => void sendHide(tidy(state.draft) || group.name)}
      onDelete={() => void pressDelete()} />
  ) : null;

  return {
    // A plain name for someone who may not change the budget (SPEC 4.39).
    name: (g) => (!mayEdit ? g.name : (
      <button type="button" className="gnm" aria-haspopup="dialog" aria-expanded={state?.id === g.id} title={GROUP_TEXT.nameButton}
        onClick={(e) => { e.stopPropagation(); toggle(g); }}>{g.name}</button>
    )),
    panel,
    asking: state?.step === 'ask',
  };
}
