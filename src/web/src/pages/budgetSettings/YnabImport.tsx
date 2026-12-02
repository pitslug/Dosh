import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../../api';
import type { Budget, ImportKindCounts, ImportPaymentCategoryChoice, ImportPlanChoice, ImportReport } from '../../api/types';
import { monthTitle } from '../../dates';
import { IMPORT_ITEM_GROUPS, L } from '../../labels';
import { formatMoney } from '../../money';
import { keys, refreshAfterWrite } from '../../queries';
import { Dialog } from '../../ui/Dialog';
import { APPLY_TIMEOUT_MS, applyRequest, type Shown } from './importApply';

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

const STEP_NAMES = ['Token and budget', 'Preview', 'Done'] as const;
const stepNumber = (s: Step) => (s === 'start' ? 1 : s === 'done' ? 3 : 2);

/** A choice of payment category the server no longer offers: recovered from by previewing again with none (SPEC 4.11). */
const CHOICE_REFUSED = 'payment-choice-refused';
export const CHOICES_GONE = 'Those payment category choices no longer fit what is in YNAB. Choose again.';

/** 409 refusals that are worth sending again as they are. */
const RETRY_409 = new Set(['import-busy', 'try-again']);
/** 502 refusals that sending again will not mend. A 502 with no code (YNAB unreachable) is a retry. */
const FINAL_502 = new Set(['source-unreadable', 'source-too-large']);

/**
 * A refusal worth sending again as it is: the token stays in its field. No answer at all, YNAB unreachable, its hourly
 * limit, another import running, or a clash. Anything else empties the field (`plan-changed` is handled before this).
 */
function isRetry(e: unknown): boolean {
  if (!(e instanceof ApiError)) return true;
  if (e.status === 503) return true;
  if (e.status === 502) return !FINAL_502.has(e.code ?? '');
  if (e.status === 409) return RETRY_409.has(e.code ?? '');
  return false;
}

/**
 * The token lives only in its own field, an uncontrolled password input: it is read from the field when a button is
 * pressed and passed straight to the request function. It is never in React state, a query or mutation, the address or
 * storage. The field is emptied on close, after Apply, on any refusal that is not a retry, and whenever it leaves the
 * page for any reason (its callback ref empties it). Every call goes to the budget on screen (`budget.id` from the list).
 */
function ImportDialog({ budget: b, onClose }: { budget: Budget; onClose: () => void }) {
  const qc = useQueryClient();
  const tokenEl = useRef<HTMLInputElement | null>(null);
  const tokenRef = useCallback((node: HTMLInputElement | null) => {
    if (node) { tokenEl.current = node; return; }
    if (tokenEl.current) tokenEl.current.value = '';
    tokenEl.current = null;
  }, []);
  const [hasToken, setHasToken] = useState(false);
  const [step, setStep] = useState<Step>('start');
  const [plans, setPlans] = useState<ImportPlanChoice[] | null>(null);
  const [chosen, setChosen] = useState<string | null>(null);
  // The plan this budget was imported from: from the budget list, or learnt from a preview that says it is a re-run.
  // Once known, no other plan is offered, as the server refuses any other.
  const listedSource = b.importSourceId ?? null;
  const [learntSource, setLearntSource] = useState<string | null>(null);
  const knownSource = listedSource ?? learntSource;
  const [shown, setShown] = useState<Shown | null>(null);
  const [stop, setStop] = useState('');
  const [problem, setProblem] = useState('');
  const [notice, setNotice] = useState('');
  // The choices sent no longer fitted, so the preview was made again with none: said above the chooser.
  const [choicesGone, setChoicesGone] = useState(false);
  // Apply was sent and no answer came: it may or may not have been applied, so only a fresh preview is offered.
  const [lost, setLost] = useState(false);
  const [busy, setBusy] = useState(false);
  const [applying, setApplying] = useState(false);
  // Set synchronously, so a second click before the first answer sends nothing, and nothing closes mid-Apply.
  const inFlight = useRef(false);
  const applyingNow = useRef(false);

  // Each new step, a plan-changed notice appearing and a lost answer move the focus to the heading, where reading
  // starts; the button that was pressed has gone or must not take a second press unread. A notice or warning being
  // cleared (as the next request starts) moves nothing.
  const heading = useRef<HTMLHeadingElement>(null);
  const seen = useRef({ step, notice, lost });
  useEffect(() => {
    const was = seen.current;
    seen.current = { step, notice, lost };
    const appeared = (notice !== '' && notice !== was.notice) || (lost && !was.lost);
    if (was.step !== step || appeared) heading.current?.focus();
  }, [step, notice, lost]);

  const target = api.forBudget(b.id);
  const token = () => tokenEl.current?.value ?? '';
  const clearToken = () => {
    if (tokenEl.current) tokenEl.current.value = '';
    setHasToken(false);
  };
  const close = () => {
    if (applyingNow.current) return;
    clearToken();
    onClose();
  };
  const offered = plans?.filter((p) => knownSource === null || p.id === knownSource) ?? null;

  async function run(work: () => Promise<void>) {
    if (inFlight.current) return;
    inFlight.current = true;
    setBusy(true);
    setProblem('');
    setNotice('');
    setChoicesGone(false);
    try {
      await work();
    } catch (e) {
      if (!isRetry(e)) {
        clearToken();
        // The button pressed is now disabled; the empty field is where the next step starts.
        tokenEl.current?.focus();
      }
      setProblem(errorText(e));
    } finally {
      inFlight.current = false;
      setBusy(false);
    }
  }

  function stopped(message: string) {
    clearToken();
    setStop(message);
    setShown(null);
    setStep('stopped');
  }

  async function previewOf(planId: string, planName: string, replace: boolean, choices: ImportPaymentCategoryChoice[] = []) {
    try {
      const report = await target.ynabPreview({
        token: token(), planId, ...(replace ? { replaceAllocations: true } : {}), ...(choices.length > 0 ? { paymentCategories: choices } : {}),
      });
      setShown({ report, planId, planName, replace, choices });
      setLost(false);
      if (!report.firstImport) setLearntSource(planId);
      setStep('preview');
    } catch (e) {
      if (e instanceof ApiError && e.code === 'import-stopped') { stopped(e.message); return; }
      if (e instanceof ApiError && e.code === CHOICE_REFUSED && choices.length > 0) { await choicesNoLongerFit(planId, planName, replace); return; }
      throw e;
    }
  }

  /** The token stays; the choices go, and the same plan is previewed again at once with none. */
  async function choicesNoLongerFit(planId: string, planName: string, replace: boolean) {
    await previewOf(planId, planName, replace, []);
    setChoicesGone(true);
  }

  const findPlans = () => run(async () => {
    const list = await target.ynabPlans(token());
    setPlans(list);
    setChosen((current) => (list.some((p) => p.id === current) ? current : list.length === 1 ? list[0]?.id ?? null : null));
  });

  const previewChosen = () => run(async () => {
    const plan = plans?.find((p) => p.id === chosen);
    if (plan) await previewOf(plan.id, plan.name, false);
  });

  /** A budget that names its source goes from the token straight to that plan's preview, if the token can read it. */
  const previewSource = () => run(async () => {
    if (!listedSource) return;
    const list = await target.ynabPlans(token());
    const plan = list.find((p) => p.id === listedSource);
    if (!plan) {
      clearToken();
      tokenEl.current?.focus();
      setProblem(`This token cannot read the budget in YNAB that ${b.name} was brought in from. Use a token from the YNAB account it came from.`);
      return;
    }
    setPlans(list);
    await previewOf(plan.id, plan.name, false);
  });

  /**
   * The same plan again, with the options given. The tick box and Preview again after a lost answer keep the choices on
   * screen: if that Apply landed they are already in effect and change nothing; if it did not, they still apply.
   */
  const previewAgain = (replace: boolean, choices: ImportPaymentCategoryChoice[]) => run(async () => {
    if (shown) await previewOf(shown.planId, shown.planName, replace, choices);
  });

  /** A payment category chosen (or '' for none) for one account: the whole set, as the report on screen has it, with this change. */
  const choosePayment = (accountId: string, categoryId: string) => {
    if (!shown) return;
    const choices = shown.report.paymentChoices
      .map((c) => ({ accountId: c.accountId, categoryId: c.accountId === accountId ? categoryId : c.categoryId ?? '' }))
      .filter((c) => c.categoryId !== '');
    void previewAgain(shown.replace, choices);
  };

  /**
   * Everything cached for the budget, through the shared refresh after a write (register reads begun before the apply
   * are cancelled first), and the budget list, which then names the plan the budget came from.
   */
  const refreshAfterApply = () => {
    void refreshAfterWrite(qc, b.id, [keys.b(b.id)]);
    void qc.invalidateQueries({ queryKey: keys.budgets });
  };

  const apply = () => run(async () => {
    if (!shown) return;
    applyingNow.current = true;
    setApplying(true);
    // A connection that hangs must not hold the dialog open for ever: after the timeout the request is abandoned and
    // treated as no answer (it may or may not have been applied), which also lets the dialog close.
    const giveUp = new AbortController();
    const timer = setTimeout(() => giveUp.abort(), APPLY_TIMEOUT_MS);
    try {
      const result = await target.ynabApply(applyRequest(shown, token()), giveUp.signal);
      clearToken();
      setShown({ ...shown, report: result });
      setStep('done');
      refreshAfterApply();
    } catch (e) {
      // Nothing was applied: the new report replaces the old, and only a fresh Apply sends its hash.
      if (e instanceof ApiError && e.code === 'plan-changed' && e.problem?.report) {
        setShown({ ...shown, report: e.problem.report });
        setNotice(e.message);
        return;
      }
      if (e instanceof ApiError && e.code === 'import-stopped') { stopped(e.message); return; }
      if (e instanceof ApiError && e.code === CHOICE_REFUSED) { await choicesNoLongerFit(shown.planId, shown.planName, shown.replace); return; }
      if (!(e instanceof ApiError)) {
        // It may have been applied: read everything again, as after one that was.
        setLost(true);
        refreshAfterApply();
        return;
      }
      throw e;
    } finally {
      clearTimeout(timer);
      applyingNow.current = false;
      setApplying(false);
    }
  });

  function back() {
    setStep('start');
    setShown(null);
    setStop('');
    setProblem('');
    setNotice('');
    setLost(false);
  }

  const showToken = step === 'start' || step === 'preview';
  const error = problem ? <p className="err" role="alert">{problem}</p> : null;
  const now = stepNumber(step);
  const canGoBack = listedSource === null;
  const cancel = <button type="button" className="btn ghost" disabled={applying} onClick={close}>Cancel</button>;

  // The token field keeps one place among the dialog's children in steps 1 and 2, so moving between them keeps it.
  let before: ReactNode;
  let after: ReactNode;
  if (step === 'start' && listedSource) {
    before = <p className="note">{`${b.name} was brought in from a budget in YNAB before. Paste a token for that YNAB account to see what changed there since.`}</p>;
    after = (
      <>
        {error}
        <div className="btnrow">
          <button type="button" className="btn blue" disabled={busy || !hasToken} onClick={() => void previewSource()}>Preview</button>
          {cancel}
        </div>
      </>
    );
  } else if (step === 'start') {
    before = <p className="note">Bring {b.name} across from a budget in YNAB. This only reads from YNAB and changes nothing there.</p>;
    after = (
      <>
        {offered && (offered.length === 0
          ? <p className="note">This token can read no budget in YNAB that can be imported.</p>
          : (
            <fieldset className="plans" disabled={busy}>
              <legend>Which budget in YNAB to bring in</legend>
              {offered.map((p) => (
                <label key={p.id}>
                  <input type="radio" name="imp-plan" value={p.id} checked={p.id === chosen} disabled={busy} onChange={() => setChosen(p.id)} />
                  <span><b>{p.name}</b>{p.firstMonth && p.lastMonth && <small>{monthTitle(p.firstMonth.slice(0, 7))} to {monthTitle(p.lastMonth.slice(0, 7))}</small>}</span>
                </label>
              ))}
            </fieldset>
          ))}
        {error}
        <div className="btnrow">
          {offered && offered.length > 0
            ? <>
              <button type="button" className="btn blue" disabled={busy || !hasToken || !chosen} onClick={() => void previewChosen()}>Preview</button>
              <button type="button" className="btn ghost" disabled={busy || !hasToken} onClick={() => void findPlans()}>Look again</button>
            </>
            : <button type="button" className="btn blue" disabled={busy || !hasToken} onClick={() => void findPlans()}>Find my budgets</button>}
          {cancel}
        </div>
      </>
    );
  } else if (step === 'preview' && shown) {
    before = (
      <>
        <p className="note">{`From ${shown.planName} in YNAB. Nothing has been imported yet.`}</p>
        {!shown.report.firstImport && (
          <>
            <p className="warnbox">{`This budget was brought in from ${shown.planName} before. This run brings across what changed in YNAB since, and leaves alone anything changed or reconciled here.`}</p>
            <label className="check">
              <input type="checkbox" checked={shown.replace} disabled={busy || lost} onChange={(e) => void previewAgain(e.target.checked, shown.choices)} />
              <span>Also replace allocations with YNAB's<small className="note" style={{ display: 'block' }}>Every month's allocations are replaced with YNAB's. Leave it off to keep the allocations made here.</small></span>
            </label>
          </>
        )}
        {notice && <p className="failbox" role="alert">{notice}</p>}
        {lost && <p className="warnbox" role="alert">No answer came back, so the import may or may not have been applied. Preview again to see where things stand.</p>}
        <PaymentChooser report={shown.report} disabled={busy || lost || !hasToken} gone={choicesGone} onChoose={choosePayment} />
        <ReportView report={shown.report} />
      </>
    );
    after = (
      <>
        <UnbalancedWarning report={shown.report} />
        {error}
        <div className="btnrow">
          {lost
            ? <button type="button" className="btn blue" disabled={busy || !hasToken} onClick={() => void previewAgain(shown.replace, shown.choices)}>Preview again</button>
            : <button type="button" className="btn blue" disabled={busy || !hasToken} onClick={() => void apply()}>Apply import</button>}
          {canGoBack && <button type="button" className="btn ghost" disabled={busy} onClick={back}>Back</button>}
          {cancel}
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
        <p className="okbox" role="status">{`Imported from ${shown?.planName ?? ''} in YNAB.`}</p>
        {shown && <UnbalancedWarning report={shown.report} />}
        {shown && <ReportView report={shown.report} />}
      </>
    );
    after = <div className="btnrow"><button type="button" className="btn blue" onClick={close}>Close</button></div>;
  }

  return (
    <Dialog label={IMPORT_TITLE} onClose={close} wide>
      <h2 ref={heading} tabIndex={-1}>{IMPORT_TITLE}</h2>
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
            id="imp-token" ref={tokenRef} type="password" autoComplete="off" spellCheck={false} readOnly={busy}
            onChange={(e) => setHasToken(e.target.value.trim() !== '')}
          />
          <small>Make one in YNAB's settings and paste it here. It is used for this import only and is never kept.</small>
        </div>
      )}
      {after}
    </Dialog>
  );
}

/**
 * One choice per new card or loan no category matched by name: none, or a YNAB category it would otherwise create, grouped
 * by the group it would have gone to. A category chosen for another account cannot be chosen again. The value shown is
 * the report's own, so the screen always says what the preview on screen was made with.
 */
function PaymentChooser({ report: r, disabled, gone, onChoose }: {
  report: ImportReport; disabled: boolean; gone: boolean; onChoose: (accountId: string, categoryId: string) => void;
}) {
  if (r.paymentChoices.length === 0) return null;
  const groups = [...new Set(r.paymentCandidates.map((c) => c.groupName))];
  const card = r.paymentChoices.some((c) => c.kind === 'card');
  return (
    <fieldset className="ipart ichoices">
      <legend>Payment categories</legend>
      {gone && <p className="warnbox" role="alert">{CHOICES_GONE}</p>}
      {r.paymentChoices.map((choice) => {
        const takenElsewhere = new Set(r.paymentChoices.filter((c) => c.accountId !== choice.accountId).map((c) => c.categoryId));
        const id = `imp-pay-${choice.accountId}`;
        return (
          <div key={choice.accountId} className="field sm">
            <label htmlFor={id}>{`${choice.accountName} (${choice.kind})`}</label>
            <select id={id} value={choice.categoryId ?? ''} disabled={disabled} onChange={(e) => onChoose(choice.accountId, e.target.value)}>
              <option value="">None: its payment category starts empty</option>
              {groups.map((g) => (
                <optgroup key={g} label={g}>
                  {r.paymentCandidates.filter((c) => c.groupName === g).map((c) => (
                    <option key={c.categoryId} value={c.categoryId} disabled={takenElsewhere.has(c.categoryId)}>
                      {c.hidden ? `${c.name} (hidden in YNAB)` : c.name}
                    </option>
                  ))}
                </optgroup>
              ))}
            </select>
          </div>
        );
      })}
      <p className="note">
        If you budgeted for this loan or card in an ordinary category in YNAB, choose it. Its transactions and allocations come across in the
        account's own payment category, so there is one place to fund it.
        {card && ' Card spending in it comes across without a category, waiting for you to choose one.'}
      </p>
    </fieldset>
  );
}

/**
 * Accounts whose transactions in YNAB do not add up to YNAB's balance, in the server's words: a warning, never a stop, so
 * Apply stays as it is. Shown just above Apply in the preview, and at the top of the result.
 */
function UnbalancedWarning({ report: r }: { report: ImportReport }) {
  if (r.unbalanced.length === 0) return null;
  return (
    <div className="warnbox" role="group" aria-label="Accounts that do not add up in YNAB">
      <p><b>{r.unbalanced.length === 1 ? "One account's transactions do not add up to its balance in YNAB." : `${r.unbalanced.length} accounts' transactions do not add up to their balances in YNAB.`}</b></p>
      <ul>{r.unbalanced.map((u) => <li key={u.accountId}>{u.text}</li>)}</ul>
    </div>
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
              <p className="note">These accounts {r.applied ? 'differ' : 'will differ'} from YNAB, for the reasons given.</p>
              <ul className="ilines">
                {differing.map((x, i) => (
                  <li key={i}>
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
              {r.available.map((x, i) => (
                <li key={i}><span>{x.category}</span><span>{formatMoney(x.hereCents)} here, {formatMoney(x.sourceCents)} in YNAB</span></li>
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
