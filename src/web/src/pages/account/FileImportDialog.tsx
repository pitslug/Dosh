import { useEffect, useRef, useState, type DragEvent, type MouseEvent } from 'react';
import { api, ApiError, errorText } from '../../api';
import type { Account, BankFileColumns, BankFileDateOrder, FileImportPreview } from '../../api/types';
import { numericDate } from '../../dates';
import { formatMoney } from '../../money';
import { useInvalidateMoney } from '../../queries';
import { Dialog } from '../../ui/Dialog';
import { useToast } from '../../ui/Toast';
import { ignoreHeldEnter } from '../../bankFeed/logic';
import {
  bringBack, choicesOf, COLUMN_CHOICE_NAME, COLUMN_CHOICES, columnsFrom, columnsLine, DATE_ORDERS, FILE_IMPORT_TEXT as T, importButton,
  importCount, importedToast, listedNote, newCount, newSpan, nothingAtAll, nothingLine, readsLine, restLine, shownWidth,
  type ColumnChoice, type ColumnOptions,
} from './fileImport';

/** The refusal of an import whose plan no longer holds: nothing was written, so the file is previewed again. */
const CHANGED = 'file_import_changed';
/** How long an import may go unanswered before the dialog gives up on it and says it may or may not have happened. */
export const FILE_IMPORT_TIMEOUT_MS = 2 * 60 * 1000;

type Step = 'choose' | 'columns' | 'preview';
/** The preview on screen and the columns it was asked with (only when the person changed them): Import sends exactly these. */
interface Shown { preview: FileImportPreview; columns: BankFileColumns | undefined }

/**
 * Bank file import (docs/SPEC.md 4.31 "Web"; mockups/register.html, "Bank file import"): choose or drop a file; a CSV the account
 * has no columns for opens the columns, each change previewing again; then the preview and Import. The file is held only here,
 * in a ref, from the moment it is chosen until the dialog closes, and is sent when a button is pressed: never in state, a query,
 * context, storage or the address. Every figure, date and problem is the server's.
 */
export function FileImportDialog({ account, onClose }: { account: Account; onClose: () => void }) {
  const target = api.forBudget(account.budgetId);
  const toast = useToast();
  const invalidate = useInvalidateMoney();
  const name = account.name;

  const file = useRef<Blob | null>(null);
  const input = useRef<HTMLInputElement>(null);
  const chooseButton = useRef<HTMLButtonElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const [step, setStep] = useState<Step>('choose');
  const [shown, setShown] = useState<Shown | null>(null);
  const [choices, setChoices] = useState<ColumnChoice[]>([]);
  const [options, setOptions] = useState<ColumnOptions>({ hasHeadings: false, dateOrder: 'dayMonthYear', reverseAmounts: false });
  // The selects made something no columns can carry (the mock-up's words); nothing is sent until they can.
  const [unsendable, setUnsendable] = useState('');
  // Whether the columns the server chose (before any change) were a guess: the columns step's note says which.
  const [serverGuessed, setServerGuessed] = useState(false);
  const [back, setBack] = useState(false);
  const [over, setOver] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [lost, setLost] = useState(false);
  // The newest preview request failed: what is on screen is an older answer than the selects, so nothing moves on from it.
  const [failed, setFailed] = useState(false);
  const previewAgain = useRef<HTMLButtonElement>(null);
  // Only the newest preview's answer lands; a press during an import does nothing, and nothing closes mid-import.
  const generation = useRef(0);
  const importing = useRef(false);

  useEffect(() => { chooseButton.current?.focus(); }, []);
  // An import with no answer: the button pressed has gone, so the focus goes to the one way on.
  useEffect(() => { if (lost) previewAgain.current?.focus(); }, [lost]);
  const seenStep = useRef(step);
  useEffect(() => {
    if (seenStep.current !== step) heading.current?.focus();
    seenStep.current = step;
  }, [step]);

  const close = () => { if (!importing.current) onClose(); };

  /**
   * Previews the file held, with `columns` when the person changed them. Every answer can move the step: a CSV whose columns
   * do not read (no plan) opens the columns, whichever request it answers; `first` also opens them for a guess.
   */
  async function preview(columns: BankFileColumns | undefined, first = false) {
    const body = file.current;
    if (!body) return;
    const mine = ++generation.current;
    setBusy(true);
    setError('');
    try {
      const p = await target.previewFileImport(account.id, { file: body, ...(columns ? { columns } : {}) });
      if (mine !== generation.current) return;
      setShown({ preview: p, columns });
      setFailed(false);
      setLost(false);
      setBack(false);
      if (!columns) {
        // The server chose the columns (saved or guessed): the selects start from them.
        setChoices(choicesOf(p.columns, shownWidth(p)));
        if (p.columns) setOptions({ hasHeadings: p.columns.hasHeadings, dateOrder: p.columns.dateOrder, reverseAmounts: p.columns.reverseAmounts });
        setServerGuessed(p.columnsGuessed);
        setUnsendable('');
      }
      const unreadable = p.format === 'csv' && (p.columnsProblem !== null || p.planHash === null);
      if (unreadable) setStep('columns');
      else if (first) setStep(p.format === 'csv' && p.columnsGuessed ? 'columns' : 'preview');
    } catch (e) {
      if (mine === generation.current) { setFailed(true); setError(errorText(e)); }
    } finally {
      if (mine === generation.current) setBusy(false);
    }
  }

  function take(f: File | undefined) {
    if (!f) return;
    file.current = f;
    void preview(undefined, true);
  }

  function startAgain() {
    generation.current++;
    file.current = null;
    if (input.current) input.current.value = '';
    setShown(null);
    setError('');
    setFailed(false);
    setBusy(false);
    setStep('choose');
  }

  /** A select or tick changed: the columns it makes are previewed at once, or the words say why they cannot be. */
  function change(nextChoices: ColumnChoice[], nextOptions: ColumnOptions) {
    setChoices(nextChoices);
    setOptions(nextOptions);
    const made = columnsFrom(nextChoices, nextOptions);
    if ('problem' in made) { generation.current++; setBusy(false); setUnsendable(made.problem); return; }
    setUnsendable('');
    void preview(made.columns);
  }

  async function runImport(e: MouseEvent<HTMLButtonElement>) {
    if (e.detail > 1 || importing.current || busy || failed || !shown?.preview.planHash) return;
    const p = shown.preview;
    if (importCount(p, back) === 0 || !file.current) return;
    importing.current = true;
    setBusy(true);
    setError('');
    // A connection that hangs must not hold the dialog open for ever: after the timeout the request is abandoned and treated
    // as no answer, which may or may not have been imported.
    const giveUp = new AbortController();
    const timer = setTimeout(() => giveUp.abort(), FILE_IMPORT_TIMEOUT_MS);
    try {
      const result = await target.importFile(account.id, { file: file.current, ...(shown.columns ? { columns: shown.columns } : {}), planHash: p.planHash ?? '', restoreDeleted: back }, giveUp.signal);
      importing.current = false;
      toast(importedToast(result));
      void invalidate(account.budgetId);
      onClose();
      return;
    } catch (x) {
      importing.current = false;
      if (x instanceof ApiError && x.code === CHANGED) {
        // Nothing was written: the server's words, and the file previewed again as it now stands.
        setBusy(false);
        await preview(shown.columns);
        setError(x.message);
        return;
      }
      if (!(x instanceof ApiError) || x.status >= 500) {
        // No answer, or one from a proxy or a server that failed: it may have been imported. Read every figure again, as after
        // one that was, and offer only a fresh preview.
        setLost(true);
        void invalidate(account.budgetId);
      } else {
        setError(x.message);
      }
      setBusy(false);
    } finally {
      clearTimeout(timer);
      importing.current = false;
    }
  }

  const alert = error ? <p className="warnbox" role="alert">{error}</p> : null;
  const p = shown?.preview ?? null;

  let title: string;
  let body;
  if (step === 'choose' || !p) {
    title = T.chooseTitle(name);
    const onDrop = (e: DragEvent<HTMLDivElement>) => { e.preventDefault(); setOver(false); take(e.dataTransfer.files[0]); };
    body = (
      <>
        <div className={'drop' + (over ? ' over' : '')} onDragOver={(e) => { e.preventDefault(); setOver(true); }} onDragLeave={() => setOver(false)} onDrop={onDrop}>
          <p>{T.drop}</p><p className="note">{T.or}</p>
          <input ref={input} type="file" accept=".csv,.ofx,.qfx,text/csv" hidden onChange={(e) => take(e.target.files?.[0])} />
          {/* aria-disabled, never disabled: the focus stays here while the file is read and after a refusal. */}
          <button type="button" className="btn" ref={chooseButton} aria-disabled={busy || undefined} onKeyDown={ignoreHeldEnter}
            onClick={() => { if (!busy) input.current?.click(); }}>{T.choose}</button>
        </div>
        <p className="note">{T.chooseNote(name)}</p>
        {busy && <p className="note" role="status">{T.checking}</p>}
        {alert}
        <div className="btnrow"><button type="button" className="btn ghost" onClick={close}>Cancel</button></div>
      </>
    );
  } else if (step === 'columns') {
    title = T.columnsTitle;
    const width = choices.length;
    const problem = unsendable || p.columnsProblem;
    const cantPreview = !!problem || busy || failed || !p.planHash;
    const cellsOf = (line: string[]) => Array.from({ length: width }, (_, i) => (i === width - 1 ? line.slice(i).join(', ') : line[i] ?? ''));
    body = (
      <>
        <p className="note">{serverGuessed ? T.guessed(name) : T.saved(name)}</p>
        <table className="cols">
          {/* As the mock-up: the text columns take the room the dates and amounts leave. */}
          <colgroup>{choices.map((c, i) => <col key={i} style={c === 'description' || c === 'note' ? undefined : { width: `${Math.min(22, Math.floor(60 / width))}%` }} />)}</colgroup>
          <thead><tr>{choices.map((c, i) => (
            <th key={i}>
              <select aria-label={`Column ${i + 1}`} value={c} onChange={(e) => change(choices.map((x, k) => (k === i ? e.target.value as ColumnChoice : x)), options)}>
                {COLUMN_CHOICES.map((x) => <option key={x} value={x}>{COLUMN_CHOICE_NAME[x]}</option>)}
              </select>
            </th>
          ))}</tr></thead>
          <tbody>{p.firstLines.map((line, r) => <tr key={r}>{cellsOf(line).map((v, i) => <td key={i} title={v}>{v}</td>)}</tr>)}</tbody>
        </table>
        <div className="opts">
          <label><input type="checkbox" checked={options.hasHeadings} onChange={(e) => change(choices, { ...options, hasHeadings: e.target.checked })} /> {T.headings}</label>
          <label>{T.dates} <select value={options.dateOrder} onChange={(e) => change(choices, { ...options, dateOrder: e.target.value as BankFileDateOrder })}>
            {DATE_ORDERS.map(([value, words]) => <option key={value} value={value}>{words}</option>)}
          </select></label>
          <label><input type="checkbox" checked={options.reverseAmounts} onChange={(e) => change(choices, { ...options, reverseAmounts: e.target.checked })} /> {T.reverse}</label>
        </div>
        <p className="note">{T.reverseNote}</p>
        {busy ? <p className="note" role="status">{T.checking}</p>
          : problem ? <p className="warnbox" role="alert">{problem}</p>
          : <p className="okbox">{readsLine(p)}</p>}
        {alert}
        <div className="btnrow">
          <button type="button" className="btn blue" aria-disabled={cantPreview || undefined} onKeyDown={ignoreHeldEnter}
            onClick={() => { if (!cantPreview) setStep('preview'); }}>Preview</button>
          <button type="button" className="btn ghost" onClick={startAgain}>Back</button>
          <button type="button" className="btn ghost" onClick={close}>Cancel</button>
        </div>
      </>
    );
  } else {
    const columnsNote = p.format === 'csv' && p.columns && (
      <p className="note">Columns: {columnsLine(p.columns)}{!p.columnsGuessed && !shown?.columns ? ', as last time' : ''}.{' '}
        <button type="button" className="linkbtn" aria-disabled={busy || undefined} onClick={() => { if (!busy) setStep('columns'); }}>Change columns</button></p>
    );
    const total = importCount(p, back);
    if (lost) {
      title = T.previewTitle(name);
      body = (
        <>
          <p className="warnbox" role="alert">{T.lost}</p>
          {alert}
          <div className="btnrow">
            <button type="button" className="btn blue" ref={previewAgain} aria-disabled={busy || undefined} onKeyDown={ignoreHeldEnter}
              onClick={() => { if (!busy) void preview(shown?.columns); }}>Preview again</button>
            <button type="button" className="btn ghost" onClick={close}>Close</button>
          </div>
        </>
      );
    } else if (nothingAtAll(p)) {
      title = T.nothingTitle;
      body = (
        <>
          <p>{nothingLine(p, name)}</p>
          {columnsNote}
          {alert}
          <div className="btnrow"><button type="button" className="btn" onClick={close}>Close</button></div>
        </>
      );
    } else {
      title = T.previewTitle(name);
      const cut = p.counts.deletedEarlier > p.deleted.length;
      body = (
        <>
          <p className="isum"><b>{newCount(p)}</b>{newSpan(p)} {restLine(p)}</p>
          {p.counts.deletedEarlier > 0 && (
            <div className="back">
              <label><input type="checkbox" checked={back} disabled={busy} onChange={(e) => setBack(e.target.checked)} /> {bringBack(p.counts.deletedEarlier)}</label>
              {back && (
                <>
                  <div className="newrows" tabIndex={0} aria-label={T.deletedLabel}>
                    <table><tbody>{p.deleted.map((r, i) => (
                      <tr key={i}><td>{numericDate(r.date)}</td><td title={r.payeeText}>{r.payeeText}</td><td>{formatMoney(r.amountCents)}</td></tr>
                    ))}</tbody></table>
                  </div>
                  {cut && <p className="note">{listedNote(p.deleted.length, p.counts.deletedEarlier)}</p>}
                </>
              )}
            </div>
          )}
          <p className="note">{T.waitingNote}</p>
          {columnsNote}
          {alert}
          <div className="btnrow">
            <button type="button" className="btn blue" aria-disabled={total === 0 || busy || failed || undefined} onKeyDown={ignoreHeldEnter}
              onClick={(e) => { if (total > 0) void runImport(e); }}>{importButton(total)}</button>
            <button type="button" className="btn ghost" onClick={close}>Cancel</button>
          </div>
        </>
      );
    }
  }

  return (
    <Dialog label={title} onClose={close} wide className="imp">
      <h2 tabIndex={-1} ref={heading}>{title}</h2>
      {body}
    </Dialog>
  );
}
