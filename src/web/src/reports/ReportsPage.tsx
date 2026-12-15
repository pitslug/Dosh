import { useEffect, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { Navigate, useLocation, useNavigate, useParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { api, errorText } from '../api';
import type { Account, IsoDate, ReportAnswers, ReportFilters, ReportTab } from '../api/types';
import { DEFAULT_REPORT_TAB, isReportTab, REPORT_TABS, reportsPath } from '../budgets/paths';
import { useBudgetId } from '../budgets/scope';
import { shortDate, shortDateYear } from '../dates';
import { ACCOUNT_GROUP_LABEL } from '../labels';
import { keys, useAccounts } from '../queries';
import { groupAccounts } from '../shell/accountGroups';
import { Balances } from './Balances';
import { atMonth, filtersOf, forTab, one, searchOf, withAccounts, withBy, withDate, withFocus, withMonth, withRange } from './filters';
import { NetWorth } from './NetWorth';
import { Nothing } from './parts';
import { ProfitLoss } from './ProfitLoss';
import { Spending } from './Spending';
import { DEFAULT_RANGE, RANGE_OPTIONS, REPORT_TEXT, TAB_LABEL } from './words';

/** "1 Jan to 10 Dec 2026", the dates the server answered. */
function spanText(from: IsoDate, to: IsoDate): string {
  if (from === to) return shortDateYear(from);
  return `${from.slice(0, 4) === to.slice(0, 4) ? shortDate(from) : shortDateYear(from)} to ${shortDateYear(to)}`;
}

/** The side panel's order: open accounts by group, then closed ones. */
const panelOrder = (accounts: Account[]) => groupAccounts(accounts).flatMap((g) => g.accounts);

/**
 * The reports (docs/SPEC.md 4.28; mockups/reports.html): `/b/{budgetId}/reports/{tab}`, `/reports` opening Net worth.
 * The filters live in the address under the API's own names and are sent as they are; every figure, total, share, average,
 * date and change comes from the server's answer, and the page sums nothing.
 */
export function ReportsPage() {
  const budgetId = useBudgetId();
  const { tab } = useParams();
  const { search } = useLocation();
  if (!isReportTab(tab)) return <Navigate to={reportsPath(budgetId, DEFAULT_REPORT_TAB, search)} replace />;
  return <Reports key={budgetId} budgetId={budgetId} tab={tab} search={search} />;
}

function Reports({ budgetId, tab, search }: { budgetId: string; tab: ReportTab; search: string }) {
  const navigate = useNavigate();
  const filters = useMemo(() => filtersOf(tab, search), [tab, search]);
  const { data: accounts } = useAccounts(budgetId);
  const query = useQuery({
    queryKey: keys.report(budgetId, tab, filters),
    // Kept with the filters it answers, so what is drawn is worded by the read it came from, not the address.
    queryFn: async ({ signal }) => ({ asked: filters, report: await api.forBudget(budgetId).getReport(tab, filters, signal) }),
    // The answer on screen stays while the next filters load, but only one of this tab: another tab's answer has another shape.
    placeholderData: (previous, previousQuery) => (previousQuery?.queryKey[1] === budgetId && previousQuery.queryKey[3] === tab ? previous : undefined),
  });
  const answer = query.error ? undefined : query.data?.report;
  const asked = query.data?.asked ?? filters;
  const refusal = query.error ? errorText(query.error) : '';
  const go = (f: ReportFilters, to: ReportTab = tab) => navigate(reportsPath(budgetId, to, searchOf(f)));

  const tabsRef = useRef<HTMLDivElement>(null);
  const toTab = (t: ReportTab, focus = false) => {
    go(forTab(filters, t), t);
    if (focus) setTimeout(() => tabsRef.current?.querySelector<HTMLButtonElement>(`#tab-${t}`)?.focus());
  };
  const onTabKey = (e: KeyboardEvent) => {
    if (e.key !== 'ArrowRight' && e.key !== 'ArrowLeft') return;
    e.preventDefault();
    const i = REPORT_TABS.indexOf(tab), n = REPORT_TABS.length;
    toTab(REPORT_TABS[(i + (e.key === 'ArrowRight' ? 1 : n - 1)) % n] ?? tab, true);
  };

  let report;
  if (refusal) report = <div className="failbox" role="alert">{refusal}</div>;
  else if (!answer) report = null;
  else if (!answer.accountIds.length) report = <Nothing>{REPORT_TEXT.chooseAccount}</Nothing>;
  else report = <Report tab={tab} answer={answer} filters={filters} asked={asked} go={go} />;

  return (
    <div className="col rep">
      <header className="rephead"><h1>Reports</h1></header>
      <div className="rtabs" role="tablist" aria-label="Reports" ref={tabsRef}>
        {REPORT_TABS.map((t) => (
          <button key={t} type="button" role="tab" id={`tab-${t}`} aria-controls="report" aria-selected={tab === t} tabIndex={tab === t ? 0 : -1}
            onClick={() => toTab(t)} onKeyDown={onTabKey}>{TAB_LABEL[t]}</button>
        ))}
      </div>
      <Filters tab={tab} filters={filters} answer={answer} accounts={accounts ?? []} go={go} />
      {answer?.cut && <p className="note cutnote">{REPORT_TEXT.cut}</p>}
      <div className="rbody" id="report" role="tabpanel" aria-labelledby={`tab-${tab}`} aria-busy={query.isFetching || undefined}>{report}</div>
    </div>
  );
}

function Report({ tab, answer, filters, asked, go }: {
  tab: ReportTab; answer: ReportAnswers[ReportTab]; filters: ReportFilters; asked: ReportFilters; go: (f: ReportFilters) => void;
}) {
  // The answer is of this tab: the query key and the placeholder both hold to the tab.
  if (tab === 'profit-loss') return <ProfitLoss r={answer as ReportAnswers['profit-loss']} />;
  if (tab === 'net-worth') return <NetWorth r={answer as ReportAnswers['net-worth']} />;
  // By category or by payee as the figures shown were read, which a read on its way can differ from.
  if (tab === 'spending') {
    return <Spending r={answer as ReportAnswers['spending']} byPayee={one(asked.by) === 'payee'}
      onFocus={(key) => go(withFocus(filters, key))} onMonth={(month) => go(withMonth(filters, month))}
      onSetMonth={(month) => go(atMonth(filters, month))} />;
  }
  return <Balances r={answer as ReportAnswers['balances']} span={spanText(answer.from, answer.to)} />;
}

/** The filters row: the dates, the accounts picker, Spending's by, and the dates the server answered. */
function Filters({ tab, filters, answer, accounts, go }: {
  tab: ReportTab; filters: ReportFilters; answer: ReportAnswers[ReportTab] | undefined; accounts: Account[]; go: (f: ReportFilters) => void;
}) {
  const [open, setOpen] = useState(false);
  const anchor = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    if (!open) return;
    const away = (e: MouseEvent) => { if (!anchor.current?.contains(e.target as Node)) setOpen(false); };
    document.addEventListener('mousedown', away);
    return () => document.removeEventListener('mousedown', away);
  }, [open]);
  const ordered = panelOrder(accounts);
  // The ticks follow the address when it names the accounts, so a click while a read is on its way builds on the one before
  // it; left out, they show what the server used.
  const named = one(filters.accounts);
  const used = new Set(named !== undefined ? named.split(',').filter(Boolean) : answer?.accountIds ?? []);
  const known = named !== undefined || !!answer;
  const label = !known ? '' : used.size === 0 ? 'None' : used.size === ordered.length ? 'All'
    : used.size === 1 ? ordered.find((a) => used.has(a.id))?.name ?? '1 account' : `${used.size} of ${ordered.length}`;
  const range = one(filters.range) || DEFAULT_RANGE;
  const custom = range === 'custom';
  const pick = (ids: string[]) => go(withAccounts(filters, ids));

  return (
    <div className="rfilters" role="group" aria-label="Filters">
      <label className="inl" htmlFor="f-range">Dates
        <select id="f-range" value={range} onChange={(e) => go(withRange(filters, e.target.value, answer ? { from: answer.from, to: answer.to } : null))}>
          {RANGE_OPTIONS.map(([v, t]) => <option key={v} value={v}>{t}</option>)}
        </select>
      </label>
      {custom && (['from', 'to'] as const).map((which) => (
        <label key={which} className="inl" htmlFor={`f-${which}`}>{which === 'from' ? 'From' : 'To'}
          <input type="date" id={`f-${which}`} value={one(filters[which]) ?? ''}
            onChange={(e) => go(withDate(filters, which, e.target.value))} />
        </label>
      ))}
      {/* The list is a group of boxes, not a menu: Escape anywhere in it (its button included), the focus moving elsewhere and a press outside close it. */}
      <div className="anchor" ref={anchor}
        onKeyDown={(e) => { if (e.key === 'Escape' && open) { e.preventDefault(); setOpen(false); button.current?.focus(); } }}
        // Closes only when the focus moves to something outside. A press on a name's words, a heading or padding blurs to
        // nothing first (relatedTarget null), and the list must stay for that click; clicking away is the mousedown handler's.
        onBlur={(e) => { const to = e.relatedTarget; if (open && to instanceof Node && !e.currentTarget.contains(to)) setOpen(false); }}>
        <button type="button" ref={button} className="pickbtn" aria-expanded={open} aria-controls="acct-menu"
          onClick={() => setOpen((o) => !o)}>Accounts: <b>{label}</b><i aria-hidden="true">▾</i></button>
        {open && (
          <div className="acctmenu" id="acct-menu" role="group" aria-label="Accounts">
            <div className="allnone">
              <button type="button" className="btn ghost sm" onClick={() => pick(ordered.map((a) => a.id))}>All</button>
              <button type="button" className="btn ghost sm" onClick={() => pick([])}>None</button>
            </div>
            {groupAccounts(accounts).map((g) => (
              <div key={g.group} role="group" aria-labelledby={`acct-h-${g.group}`}>
                <h3 id={`acct-h-${g.group}`}>{ACCOUNT_GROUP_LABEL[g.group]}</h3>
                {g.accounts.map((a) => (
                  <label key={a.id} className="check">
                    <input type="checkbox" checked={used.has(a.id)} disabled={!known}
                      onChange={(e) => pick(ordered.filter((x) => (x.id === a.id ? e.target.checked : used.has(x.id))).map((x) => x.id))} />
                    {a.name}
                  </label>
                ))}
              </div>
            ))}
          </div>
        )}
      </div>
      {tab === 'spending' && (
        <div className="seg" role="group" aria-label="Spending by">
          {(['category', 'payee'] as const).map((v) => (
            <button key={v} type="button" aria-pressed={(one(filters.by) === 'payee' ? 'payee' : 'category') === v} onClick={() => go(withBy(filters, v))}>
              {v === 'category' ? 'By category' : 'By payee'}
            </button>
          ))}
        </div>
      )}
      {answer && <span className="span">{spanText(answer.from, answer.to)}</span>}
    </div>
  );
}
