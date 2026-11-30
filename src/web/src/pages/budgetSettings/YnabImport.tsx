import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../../api';
import type { Budget, ImportKindCounts, ImportPlanChoice, ImportReport } from '../../api/types';
import { monthTitle } from '../../dates';
import { IMPORT_ITEM_GROUPS, L } from '../../labels';
import { formatMoney } from '../../money';
import { keys } from '../../queries';
import { Dialog } from '../../ui/Dialog';

export const IMPORT_TITLE = 'Import from YNAB';

/**
 * Budget settings' "Import from YNAB" (SPEC 4.11), for administrators: a button that opens the three-step dialog. The
 * server remains the authority on who may import and into which budget.
 */
export function YnabImportSection({ budget }: { budget: Budget }) {
  const [open, setOpen] = useState(false);
  return (
    <section aria-labelledby="import-title">
      <div className="sechead">
        <h2 id="import-title">{IMPORT_TITLE}</h2>
        <p>
          Bring this budget's accounts, categories, transactions and allocations across from a budget in YNAB. Nothing is changed in YNAB.
          Run it again during the changeover month to bring across what changed there since.
        </p>
      </div>
      <div className="btnrow" style={{ marginTop: 0 }}>
        <button type="button" className="btn blue" onClick={() => setOpen(true)}>{IMPORT_TITLE}</button>
      </div>
      {/* Keyed by budget, so nothing from one budget's dialog carries over to another. */}
      {open && <ImportDialog key={budget.id} budget={budget} onClose={() => setOpen(false)} />}
    </section>
  );
}

type Step = 'start' | 'preview' | 'stopped' | 'done';
/** The report on screen and the option it was previewed with: Apply sends exactly these. */
interface Shown { report: ImportReport; replace: boolean }

const STEP_NAMES = ['Token and budget', 'Preview', 'Done'] as const;
const stepNumber = (s: Step) => (s === 'start' ? 1 : s === 'done' ? 3 : 2);

/** A refusal worth sending again as it is (YNAB unreachable or busy, or no answer at all): the token stays in its field. */
const isRetry = (e: unknown) => !(e instanceof ApiError) || e.status === 502 || e.status === 503;

/**
 * The token lives only in its own field, an uncontrolled password input: it is read from the field when a button is
 * pressed and passed straight to the request function. It is never in React state, a query or mutation, the address or
 * storage, and the field is emptied on close, after Apply and on any refusal that is not a retry. Every call goes to the
 * budget on screen (`budget.id` from the budget list).
 */
function ImportDialog({ budget: b, onClose }: { budget: Budget; onClose: () => void }) {
  const qc = useQueryClient();
  const tokenRef = useRef<HTMLInputElement>(null);
  const [hasToken, setHasToken] = useState(false);
  const [step, setStep] = useState<Step>('start');
  const [plans, setPlans] = useState<ImportPlanChoice[] | null>(null);
  const [planId, setPlanId] = useState<string | null>(null);
  // Known once a preview says this budget was imported before: only that plan is offered again, as the server refuses others.
  const [sourcePlanId, setSourcePlanId] = useState<string | null>(null);
  const [shown, setShown] = useState<Shown | null>(null);
  const [stop, setStop] = useState('');
  const [problem, setProblem] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);
  // Set synchronously, so a second click before the first answer sends nothing.
  const inFlight = useRef(false);
  // A new step, or a plan-changed notice, starts at the top of the dialog, where it is announced.
  const top = useRef<HTMLHeadingElement>(null);
  useEffect(() => { top.current?.scrollIntoView?.({ block: 'nearest' }); }, [step, notice]);

  const target = api.forBudget(b.id);
  const token = () => tokenRef.current?.value ?? '';
  const clearToken = () => {
    if (tokenRef.current) tokenRef.current.value = '';
    setHasToken(false);
  };
  const close = () => { clearToken(); onClose(); };
  const planName = plans?.find((p) => p.id === planId)?.name ?? '';
  const offered = plans?.filter((p) => sourcePlanId === null || p.id === sourcePlanId) ?? null;

  async function run(work: () => Promise<void>) {
    if (inFlight.current) return;
    inFlight.current = true;
    setBusy(true);
    setProblem('');
    setNotice('');
    try {
      await work();
    } catch (e) {
      if (!isRetry(e)) {
        clearToken();
        // The button pressed is now disabled; the empty field is where the next step starts.
        tokenRef.current?.focus();
      }
      setProblem(errorText(e));
    } finally {
      inFlight.current = false;
      setBusy(false);
    }
  }

  const findPlans = () => run(async () => {
    const list = await target.ynabPlans(token());
    setPlans(list);
    setPlanId((current) => (list.some((p) => p.id === current) ? current : list.length === 1 ? list[0]?.id ?? null : null));
  });

  const preview = (replace: boolean) => run(async () => {
    if (!planId) return;
    try {
      const report = await target.ynabPreview({ token: token(), planId, ...(replace ? { replaceAllocations: true } : {}) });
      setShown({ report, replace });
      if (!report.firstImport) setSourcePlanId(planId);
      setStep('preview');
    } catch (e) {
      if (e instanceof ApiError && e.code === 'import-stopped') {
        clearToken();
        setStop(e.message);
        setStep('stopped');
        return;
      }
      throw e;
    }
  });

  const apply = () => run(async () => {
    if (!shown || !planId) return;
    try {
      const result = await target.ynabApply({
        token: token(), planId, planHash: shown.report.planHash, ...(shown.replace ? { replaceAllocations: true } : {}),
      });
      clearToken();
      setShown({ report: result, replace: shown.replace });
      setStep('done');
      void qc.invalidateQueries({ queryKey: keys.b(b.id) });
    } catch (e) {
      // Nothing was applied: the new report replaces the old, and only a fresh Apply sends its hash.
      if (e instanceof ApiError && e.code === 'plan-changed' && e.problem?.report) {
        setShown({ report: e.problem.report, replace: shown.replace });
        setNotice(e.message);
        return;
      }
      throw e;
    }
  });

  function back() {
    setStep('start');
    setShown(null);
    setStop('');
    setProblem('');
    setNotice('');
  }

  const showToken = step === 'start' || step === 'preview';
  const error = problem ? <p className="err" role="alert">{problem}</p> : null;
  const now = stepNumber(step);

  // The token field keeps one place among the dialog's children in steps 1 and 2, so moving between them keeps it.
  let before: ReactNode;
  let after: ReactNode;
  if (step === 'start') {
    before = <p className="note">Bring {b.name} across from a budget in YNAB. This only reads from YNAB and changes nothing there.</p>;
    after = (
      <>
        {offered && (offered.length === 0
          ? <p className="note">This token can read no budget in YNAB that can be imported.</p>
          : (
            <fieldset className="plans">
              <legend>Which budget in YNAB to bring in</legend>
              {offered.map((p) => (
                <label key={p.id}>
                  <input type="radio" name="imp-plan" value={p.id} checked={p.id === planId} onChange={() => setPlanId(p.id)} />
                  <span><b>{p.name}</b>{p.firstMonth && p.lastMonth && <small>{monthTitle(p.firstMonth.slice(0, 7))} to {monthTitle(p.lastMonth.slice(0, 7))}</small>}</span>
                </label>
              ))}
            </fieldset>
          ))}
        {error}
        <div className="btnrow">
          {offered && offered.length > 0
            ? <>
              <button type="button" className="btn blue" disabled={busy || !hasToken || !planId} onClick={() => void preview(false)}>Preview</button>
              <button type="button" className="btn ghost" disabled={busy || !hasToken} onClick={() => void findPlans()}>Look again</button>
            </>
            : <button type="button" className="btn blue" disabled={busy || !hasToken} onClick={() => void findPlans()}>Find my budgets</button>}
          <button type="button" className="btn ghost" onClick={close}>Cancel</button>
        </div>
      </>
    );
  } else if (step === 'preview' && shown) {
    before = (
      <>
        <p className="note">{`From ${planName} in YNAB. Nothing has been imported yet.`}</p>
        {!shown.report.firstImport && (
          <>
            <p className="warnbox">{`This budget was brought in from ${planName} before. This run brings across what changed in YNAB since, and leaves alone anything changed or reconciled here.`}</p>
            <label className="check">
              <input type="checkbox" checked={shown.replace} disabled={busy} onChange={(e) => void preview(e.target.checked)} />
              <span>Also replace allocations with YNAB's<small className="note" style={{ display: 'block' }}>Every month's allocations are replaced with YNAB's. Leave it off to keep the allocations made here.</small></span>
            </label>
          </>
        )}
        {notice && <p className="failbox" role="alert">{notice}</p>}
        <ReportView report={shown.report} />
      </>
    );
    after = (
      <>
        {error}
        <div className="btnrow">
          <button type="button" className="btn blue" disabled={busy || !hasToken} onClick={() => void apply()}>Apply import</button>
          <button type="button" className="btn ghost" disabled={busy} onClick={back}>Back</button>
          <button type="button" className="btn ghost" onClick={close}>Cancel</button>
        </div>
      </>
    );
  } else if (step === 'stopped') {
    before = (
      <div className="failbox" role="alert">
        <p><b>This budget in YNAB cannot be imported.</b></p>
        <p>{stop}</p>
        <p>Nothing was imported.</p>
      </div>
    );
    after = (
      <div className="btnrow">
        <button type="button" className="btn ghost" onClick={back}>Back</button>
        <button type="button" className="btn ghost" onClick={close}>Close</button>
      </div>
    );
  } else {
    before = (
      <>
        <p className="okbox" role="status">{`Imported from ${planName} in YNAB.`}</p>
        {shown && <ReportView report={shown.report} />}
      </>
    );
    after = <div className="btnrow"><button type="button" className="btn blue" onClick={close}>Close</button></div>;
  }

  return (
    <Dialog label={IMPORT_TITLE} onClose={close} wide>
      <h2 ref={top}>{IMPORT_TITLE}</h2>
      <ol className="isteps">
        {STEP_NAMES.map((name, i) => (
          <li key={name} className={i + 1 < now ? 'done' : undefined} aria-current={i + 1 === now ? 'step' : undefined}>
            <span className="snum" aria-hidden="true">{i + 1}</span>{name}
          </li>
        ))}
      </ol>
      {before}
      {showToken && (
        <div className="field sm">
          <label htmlFor="imp-token">YNAB personal access token</label>
          <input
            id="imp-token" ref={tokenRef} type="password" autoComplete="off" spellCheck={false}
            onChange={(e) => setHasToken(e.target.value.trim() !== '')}
          />
          <small>Make one in YNAB's settings and paste it here. It is used for this import only and is never kept.</small>
        </div>
      )}
      {after}
    </Dialog>
  );
}

const COUNT_ROWS: [string, keyof ImportReport['counts']][] = [
  ['Accounts', 'accounts'], ['Category groups', 'categoryGroups'], [L.categories, 'categories'], ['Transactions', 'transactions'], ['Allocations', 'allocations'],
];
const COUNT_COLUMNS: [string, keyof ImportKindCounts][] = [['New', 'created'], ['Changed', 'updated'], ['Removed', 'deleted'], ['Left alone', 'leftAlone']];

/** The report in the app's own words: counts, the balances check, Available for information, and the listed items in groups. */
function ReportView({ report: r }: { report: ImportReport }) {
  // Each item goes under the first group that takes it; the last group takes anything.
  const groups = IMPORT_ITEM_GROUPS.map((g) => ({ title: g.title, items: r.items.filter((item) => IMPORT_ITEM_GROUPS.find((x) => x.takes(item.code)) === g) }));
  const differing = r.balances.filter((x) => x.hereCents !== x.sourceCents);
  return (
    <>
      <div className="ipart">
        <h3>{r.applied ? 'What was done' : 'What the import will do'}</h3>
        <table className="icounts" aria-label="Counts by kind">
          <thead><tr><th scope="col">Kind</th>{COUNT_COLUMNS.map(([t]) => <th key={t} scope="col">{t}</th>)}</tr></thead>
          <tbody>
            {COUNT_ROWS.map(([name, kind]) => (
              <tr key={kind}>
                <th scope="row">{name}</th>
                {COUNT_COLUMNS.map(([t, col]) => <td key={t} className={r.counts[kind][col] ? undefined : 'zero'}>{r.counts[kind][col]}</td>)}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <div className="ipart">
        <h3>Balances</h3>
        {differing.length === 0
          ? <p className="okbox">{r.applied ? "Every account's balance here matches YNAB." : "Every account's balance here will match YNAB."}</p>
          : (
            <>
              <p className="note">These accounts {r.applied ? 'differ' : 'will differ'} from YNAB, because of what was done here.</p>
              <ul className="ilines">
                {differing.map((x) => (
                  <li key={x.account}>
                    <span>{x.account}</span>
                    <span>{formatMoney(x.hereCents)} here, {formatMoney(x.sourceCents)} in YNAB</span>
                    {x.causes.length > 0 && <small>{x.causes.join('; ')}</small>}
                  </li>
                ))}
              </ul>
            </>
          )}
      </div>
      <div className="ipart">
        <h3>{L.available} this month</h3>
        <p className="note">For information only: the two apps treat cards and overspending differently, so some categories differ.</p>
        {r.available.length === 0
          ? <p className="note">Every category's {L.available} matches YNAB.</p>
          : (
            <ul className="ilines">
              {r.available.map((x) => (
                <li key={x.category}><span>{x.category}</span><span>{formatMoney(x.hereCents)} here, {formatMoney(x.sourceCents)} in YNAB</span></li>
              ))}
            </ul>
          )}
      </div>
      {r.items.length > 0 && (
        <div className="ipart">
          <h3>Things to know</h3>
          {groups.filter((g) => g.items.length > 0).map((g) => (
            <details key={g.title} className="igroup" open={g.items.length <= 5}>
              <summary>{g.title}<span className="count">{g.items.length}</span></summary>
              <ul>{g.items.map((item, i) => <li key={i}>{item.text}</li>)}</ul>
            </details>
          ))}
        </div>
      )}
    </>
  );
}
