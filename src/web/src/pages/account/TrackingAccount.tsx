import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../../api';
import type { Account, TrackingKind, Valuation, ValuationEdit, ValuationHistoryRow } from '../../api/types';
import { today } from '../../clock';
import { monthShortYear, shortDateYear, toIso } from '../../dates';
import { moneyEntry } from '../../loanSimulator/form';
import { pctOne } from '../../loanSimulator/words';
import { formatMoney, parseAmountEntry } from '../../money';
import { keys, refreshAfterWrite, useValuations } from '../../queries';
import { useMayEdit } from '../../budgets/access';
import { InfoTip } from '../../ui/InfoTip';
import { useToast } from '../../ui/Toast';
import { ValueChart } from './ValueChart';

const KIND: Record<TrackingKind, string> = { property: 'Property', super: 'Super', investment: 'Investment', other: 'Other' };
/** The words for text no parser can read; everything else is the server's to judge. */
export const ENTER_DATE = 'Enter the date of the valuation.';
export const ENTER_VALUE = 'Enter the value, such as 780,000.00.';
export const ONE_A_DAY_NOTE = 'One valuation a day. The value holds until the next one.';
/** The refusal codes that name a box (SPEC 4.29). A refusal with no code, or another, marks none. */
const BOX_OF_CODE: Record<string, Box> = { valuation_date_taken: 'date', valuation_date_after_today: 'date', valuation_below_zero: 'value' };

type Box = 'date' | 'value';
/**
 * The add row (`id` null) or the row being edited, with what it was opened from; a refusal's words and the box they name.
 * `n` is raised by every opening, so an answer for a row closed since is never applied to the row open now.
 */
interface Edit { n: number; id: string | null; from: Valuation | null; date: string; value: string; err: string; errAt: Box | null }

/** Which box a refusal names, from its code alone, never its words. */
const boxOf = (e: unknown): Box | null => (e instanceof ApiError && e.code ? BOX_OF_CODE[e.code] ?? null : null);

const signed = (cents: number) => (cents > 0 ? '+' : '') + formatMoney(cents);
const growthWords = (bp: number) => (bp > 0 ? '+' : '') + pctOne(bp);
const trend = (cents: number | null) => (cents === null ? '' : cents > 0 ? ' up' : cents < 0 ? ' down' : '');

/**
 * A tracking account (docs/SPEC.md 4.29, mockups/tracking.html): its valuations as a history, like an account's register,
 * with the change and growth between them and a chart of the value over time. It is never part of the budget. Every figure
 * is the server's (`GET /accounts/{id}/valuations`); the page lays them out and works none of them out. Someone who may not change
 * the budget has the history with no Add, Edit or Delete (SPEC 4.39).
 */
export function TrackingAccount({ account }: { account: Account }) {
  const { data: h, error } = useValuations(account.budgetId, account.id);
  const mayEdit = useMayEdit();
  const [edit, setEdit] = useState<Edit | null>(null);
  const [asking, setAsking] = useState<ValuationHistoryRow | null>(null);
  const [problem, setProblem] = useState('');
  const [focusTo, setFocusTo] = useState<{ to: Box | 'add' | 'yes'; n: number } | null>(null);
  const saving = useRef(false);
  const opened = useRef(0);
  const editRef = useRef(edit);
  editRef.current = edit;
  const refs = { date: useRef<HTMLInputElement>(null), value: useRef<HTMLInputElement>(null), add: useRef<HTMLButtonElement>(null), yes: useRef<HTMLButtonElement>(null) };
  const qc = useQueryClient();
  const toast = useToast();
  // Writes go to the account's own budget, from the server's answer (SPEC 4.10).
  const b = api.forBudget(account.budgetId);
  // A valuation moves the account's value, and Net worth and Balance over time with it.
  const refresh = () => refreshAfterWrite(qc, account.budgetId, [keys.valuations(account.budgetId, account.id), keys.accounts(account.budgetId), keys.reportsAll(account.budgetId)]);
  const focus = (to: Box | 'add' | 'yes') => setFocusTo((f) => ({ to, n: (f?.n ?? 0) + 1 }));
  useEffect(() => { if (focusTo) refs[focusTo.to].current?.focus(); }, [focusTo]); // eslint-disable-line react-hooks/exhaustive-deps

  function openRow(row: ValuationHistoryRow | null) {
    setAsking(null);
    setProblem('');
    const n = ++opened.current;
    setEdit(row
      ? { n, id: row.id, from: { id: row.id, date: row.date, amountCents: row.amountCents }, date: row.date, value: moneyEntry(row.amountCents), err: '', errAt: null }
      : { n, id: null, from: null, date: toIso(today()), value: '', err: '', errAt: null });
    focus('value');
  }
  function closeRow() {
    setEdit(null);
    focus('add');
  }
  // A row being edited, or asked about, that another write has deleted goes with it.
  const ids = h ? new Set(h.valuations.map((v) => v.id)) : null;
  const editGone = !!ids && !!edit?.id && !ids.has(edit.id);
  const askGone = !!ids && !!asking && !ids.has(asking.id);
  // The row or question is no longer drawn by then, so focus that was in it has gone to nothing: it is moved deliberately to
  // + Add valuation. Focus anywhere else is left where it is.
  const focusLost = () => !document.activeElement || document.activeElement === document.body;
  useEffect(() => {
    if (!editGone) return;
    const had = focusLost();
    setEdit(null);
    if (had) focus('add');
  }, [editGone]);
  useEffect(() => {
    if (!askGone) return;
    const had = focusLost();
    setAsking(null);
    if (had) focus('add');
  }, [askGone]);
  const refuse = (err: string, errAt: Box) => {
    setEdit((e) => (e ? { ...e, err, errAt } : e));
    focus(errAt);
  };

  async function save() {
    const e = edit;
    if (!e || saving.current) return;
    if (!e.date) return refuse(ENTER_DATE, 'date');
    const cents = e.value.trim() ? parseAmountEntry(e.value.trim(), e.from?.amountCents ?? 0) : null;
    if (cents === null) return refuse(ENTER_VALUE, 'value');
    let saved: Valuation;
    saving.current = true;
    try {
      if (e.from === null) saved = await b.addValuation(account.id, { date: e.date, amountCents: cents });
      else {
        // Only what changed from the row it was opened from; a field left out stays as stored.
        const body: ValuationEdit = {};
        if (e.date !== e.from.date) body.date = e.date;
        if (cents !== e.from.amountCents) body.amountCents = cents;
        if (body.date === undefined && body.amountCents === undefined) { closeRow(); return; }
        saved = await b.editValuation(e.from.id, body);
      }
    } catch (err) {
      // Marked only on the row that was saved, if it is still open; otherwise said in a toast.
      if (editRef.current?.n !== e.n) { toast(errorText(err)); return; }
      const box = boxOf(err);
      setEdit((now) => (now && now.n === e.n ? { ...now, err: errorText(err), errAt: box } : now));
      if (box) focus(box);
      return;
    } finally {
      saving.current = false;
    }
    if (editRef.current?.n === e.n) closeRow();
    toast(`Valuation of ${shortDateYear(saved.date)} saved.`);
    await refresh();
  }

  async function remove(row: ValuationHistoryRow) {
    setAsking(null);
    focus('add');
    try {
      await b.deleteValuation(row.id);
    } catch (err) {
      setProblem(errorText(err));
      return;
    }
    toast(`Valuation of ${shortDateYear(row.date)} deleted.`);
    await refresh();
  }

  /** Enter and Space on a button are the button's own (useRegisterList's rule); a held one does nothing. */
  const leftToButton = (e: KeyboardEvent) => {
    if ((e.key !== 'Enter' && e.key !== ' ') || !(e.target instanceof HTMLButtonElement)) return false;
    if (e.repeat) e.preventDefault();
    return true;
  };
  const onRowKey = (e: KeyboardEvent) => {
    if (leftToButton(e)) return;
    if (e.key === 'Enter') { e.preventDefault(); if (!e.repeat) void save(); }
    else if (e.key === 'Escape') { e.preventDefault(); if (!e.repeat) closeRow(); }
  };
  // While Delete asks, only Enter, Escape and Tab act (the register's Delete key rule).
  const onAskKey = (e: KeyboardEvent) => {
    if (e.key === 'Tab' || leftToButton(e)) return;
    e.preventDefault();
    if (e.repeat || !asking) return;
    if (e.key === 'Enter') void remove(asking);
    else if (e.key === 'Escape') { setAsking(null); focus('add'); }
  };

  const setBox = (k: 'date' | 'value', v: string) => setEdit((e) => (e ? { ...e, [k]: v } : e));
  const editRow = (e: Edit) => (
    <tr className="editing" key={e.id ?? 'new'} onKeyDown={onRowKey}>
      <td><input type="date" ref={refs.date} aria-label="Date" min="1900-01-01" max="2999-12-31" value={e.date}
        aria-invalid={e.errAt === 'date' ? true : undefined} onChange={(ev) => setBox('date', ev.target.value)} /></td>
      <td className="n"><input ref={refs.value} aria-label="Value" inputMode="decimal" autoComplete="off" placeholder="0.00" value={e.value}
        aria-invalid={e.errAt === 'value' ? true : undefined} onChange={(ev) => setBox('value', ev.target.value)} /></td>
      <td /><td />
      <td className="acts">
        <button type="button" className="btn sm" onClick={() => void save()}>Save</button>{' '}
        <button type="button" className="btn ghost sm" onClick={closeRow}>Cancel</button>
      </td>
    </tr>
  );

  const kind = KIND[account.trackingKind ?? 'other'] ?? 'Other';
  const rows = h?.valuations ?? [];
  const words = edit?.err || problem;

  return (
    <div className="col trk">
      <header className="acct-head">
        <div className="titlerow"><div><h1 tabIndex={-1}>{account.name}</h1><small>{kind}. Tracking account, not in the budget.</small></div></div>
        {h && (
          <div className="sum">
            <div className="fact"><span>Value</span><b>{formatMoney(h.valueCents)}</b>
              <small>{h.latestDate ? `Latest valuation, ${shortDateYear(h.latestDate)}` : 'No valuation dated today or earlier'}</small></div>
            <div className="fact"><span>Change in 12 months</span><b>{h.yearChangeCents === null ? '–' : signed(h.yearChangeCents)}</b>
              <small>{h.yearAgo ? `From ${formatMoney(h.yearAgo.valueCents)} on ${shortDateYear(h.yearAgo.date)}` : 'No valuation a year ago'}</small></div>
            <div className="fact"><span>Growth a year</span><b>{h.growthBp === null ? '–' : pctOne(h.growthBp)}</b>
              <small>{h.growthBp !== null && h.growthSince ? `On average since ${monthShortYear(h.growthSince)}`
                : rows.length < 2 ? 'Needs two valuations' : 'Cannot be worked out from these valuations'}</small></div>
          </div>
        )}
      </header>
      {error && <p className="err" role="alert">{error.message}</p>}
      {h && <>
        <section className="pane card">
          <div className="cardhead"><h2>Value over time</h2><small>{rows.length} {rows.length === 1 ? 'valuation' : 'valuations'}</small></div>
          {rows.length > 0 && <ValueChart name={account.name} today={toIso(today())}
            points={[...rows].reverse().map((v) => ({ date: v.date, cents: v.amountCents }))} />}
        </section>
        <section className="pane card" aria-label="Valuations">
          {mayEdit && <div className="bar">
            <button type="button" ref={refs.add} className="btn blue sm" disabled={edit !== null} onClick={() => openRow(null)}
              // It takes the focus after a save, a cancel or a delete: a held Enter or Space must not open a row again.
              onKeyDown={(e) => { if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault(); }}>+ Add valuation</button>
            {asking && (
              <span className="ask" role="alertdialog" aria-labelledby="val-ask" onKeyDown={onAskKey}>
                <span id="val-ask">Delete the valuation of {shortDateYear(asking.date)}?</span>
                <button type="button" ref={refs.yes} className="btn sm" onClick={() => void remove(asking)}>Delete</button>
                <button type="button" className="btn ghost sm" onClick={() => { setAsking(null); focus('add'); }}>Cancel</button>
              </span>
            )}
          </div>}
          <table>
            <thead>
              <tr>
                <th>Date</th><th className="n">Value</th><th className="n">Change</th>
                <th className="n">Growth a year{' '}
                  <InfoTip label="About growth a year">
                    <span>How fast the value grew between this valuation and the one before, as a yearly rate.</span>
                    <span>The figure at the top is the same, from the first valuation to the latest.</span>
                  </InfoTip>
                </th>
                <th>{mayEdit && <span className="sr-only">Actions</span>}</th>
              </tr>
            </thead>
            <tbody>
              {mayEdit && edit && edit.id === null && editRow(edit)}
              {rows.map((r, i) => {
                if (mayEdit && edit && edit.id === r.id) return editRow(edit);
                const date = shortDateYear(r.date), cls = trend(r.changeCents);
                return (
                  <tr key={r.id}>
                    <td>{date}{i === 0 && <span className="tag">latest</span>}</td>
                    <td className="n"><b>{formatMoney(r.amountCents)}</b></td>
                    <td className={'n' + cls}>{r.changeCents === null ? 'First valuation' : signed(r.changeCents)}</td>
                    <td className={'n' + cls}>{r.growthBp === null ? '–' : growthWords(r.growthBp)}</td>
                    <td className="acts">
                      {mayEdit && <><button type="button" className="linkbtn" aria-label={`Edit the valuation of ${date}`} onClick={() => openRow(r)}>Edit</button>
                      <button type="button" className="linkbtn" aria-label={`Delete the valuation of ${date}`}
                        onClick={() => { setEdit(null); setProblem(''); setAsking(r); focus('yes'); }}>Delete</button></>}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
          {words && <p className="err" role="alert">{words}</p>}
          <p className="note">{ONE_A_DAY_NOTE}</p>
        </section>
      </>}
    </div>
  );
}

