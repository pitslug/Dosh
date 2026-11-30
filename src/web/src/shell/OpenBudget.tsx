import { useState, type FormEvent } from 'react';
import { Navigate, useLocation, useNavigate, useParams } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../api';
import type { Budget } from '../api/types';
import { accountPath, budgetPath, budgetToOpen, lastBudget, type BudgetPage } from '../budgets/paths';
import { keys, useBudgets, useMe } from '../queries';

/** What a member with no budget is told (SPEC 4.10). */
export const NO_BUDGET_TEXT = 'You have not been given a budget yet. Ask an admin.';

/**
 * `/`, `/budget` and `/accounts` open a budget (SPEC 4.10): the one last opened in this browser if GET /budgets still
 * lists it, otherwise the first by name, keeping any query (such as `?month=`). With no budget at all, a member is
 * told to ask an administrator and an administrator can create one. An old `/accounts/{accountId}` link opens that
 * account in the chosen budget (or says there is no such account there).
 */
export function OpenBudget({ page }: { page: BudgetPage }) {
  const me = useMe().data;
  const budgets = useBudgets();
  const { search } = useLocation();
  const { accountId } = useParams();

  if (budgets.error) return <main className="shell top"><p className="pane pad" role="alert">{budgets.error.message}</p></main>;
  // While the list is being read again (after a budget went away, say), wait for it rather than open a stale choice.
  if (!budgets.data || budgets.isFetching || !me) return <main className="shell top" aria-busy="true" />;
  const target = budgetToOpen(budgets.data, lastBudget());
  if (target) return <Navigate to={(accountId ? accountPath(target.id, accountId) : budgetPath(target.id, page)) + search} replace />;
  return <NoBudget isAdmin={me.isAdmin} />;
}

function NoBudget({ isAdmin }: { isAdmin: boolean }) {
  return (
    <main className="shell top">
      <section className="pane pad nobudgetpage" aria-labelledby="nb-title">
        {isAdmin ? <CreateFirst /> : (
          <>
            <h1 id="nb-title">No budget yet</h1>
            <p>{NO_BUDGET_TEXT}</p>
            <p className="note">Settings and Sign out are in the bar above.</p>
          </>
        )}
      </section>
    </main>
  );
}

function CreateFirst() {
  const qc = useQueryClient();
  const navigate = useNavigate();
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  async function create(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setProblem('');
    try {
      const b = await api.createBudget(name.trim());
      qc.setQueryData<Budget[]>(keys.budgets, (old) => [...(old ?? []), b]);
      void qc.invalidateQueries({ queryKey: keys.budgets });
      navigate(budgetPath(b.id), { replace: true });
    } catch (err) {
      setProblem(errorText(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <h1 id="nb-title">Create a budget</h1>
      <p>There are no budgets here yet. A budget is a separate set of accounts, categories and transactions; it starts empty.</p>
      <form className="inline" style={{ maxWidth: 460 }} onSubmit={(e) => void create(e)}>
        <input id="nb-name" aria-label="Name of the budget" value={name} autoComplete="off" autoFocus onChange={(e) => setName(e.target.value)} />
        <button type="submit" className="btn blue" disabled={busy || !name.trim()}>Create a budget</button>
      </form>
      {problem && <p className="err" role="alert">{problem}</p>}
    </>
  );
}
