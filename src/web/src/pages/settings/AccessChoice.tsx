import type { BudgetAccess, BudgetGrant, Id } from '../../api/types';
import { useBudgets } from '../../queries';
import { ACCESS_TEXT } from '../../settings/logic';

const withAccess = (given: readonly BudgetGrant[], budgetId: Id, access: BudgetAccess | null): BudgetGrant[] =>
  [...given.filter((g) => g.budgetId !== budgetId), ...(access ? [{ budgetId, access }] : [])].sort((a, b) => a.budgetId.localeCompare(b.budgetId));

/**
 * What a person, or an invite, may do in each budget (SPEC 4.39): No access, View only or Can edit. Choosing sends nothing; the
 * form's own button does. `disabled` while a request that holds the choice is on its way.
 */
export function AccessChoice({ idPrefix, legend, given, onChange, disabled }: {
  idPrefix: string; legend: string; given: readonly BudgetGrant[]; onChange: (given: BudgetGrant[]) => void; disabled: boolean;
}) {
  const { data: budgets, error } = useBudgets();
  if (error && !budgets) return <p className="err" role="alert">{error.message}</p>;
  if (!budgets) return <p aria-busy="true">Loading</p>;
  if (!budgets.length) return <p className="note">There are no budgets yet.</p>;
  return (
    <fieldset className="ticks access" disabled={disabled}>
      <legend>{legend}</legend>
      {budgets.map((b) => (
        <div key={b.id} className="accessrow">
          <label htmlFor={`${idPrefix}-${b.id}`}>{b.name}</label>
          <select id={`${idPrefix}-${b.id}`} value={given.find((g) => g.budgetId === b.id)?.access ?? ''}
            onChange={(e) => onChange(withAccess(given, b.id, e.target.value === 'view' || e.target.value === 'edit' ? e.target.value : null))}>
            <option value="">{ACCESS_TEXT.none}</option>
            <option value="view">{ACCESS_TEXT.view}</option>
            <option value="edit">{ACCESS_TEXT.edit}</option>
          </select>
        </div>
      ))}
    </fieldset>
  );
}
