import { useEffect, useRef, useState } from 'react';
import { useLocation } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText, useFixtures } from '../api';
import type { Account, BankAccountChoice, BankFeedLinkView } from '../api/types';
import {
  BANK_FEED_CONNECTED, BANK_FEED_RECONNECTED, bankLabel, canPull, choiceKey, connectReturnTo, errorWords, FEED_NONE, FEED_OWN, feedTimeText,
  ignoreHeldEnter, safeToLeaveFor, SYNC_NOT_UPDATED, UNSAFE_ADDRESS, type FeedFor,
} from '../bankFeed/logic';
import { leaveFor } from '../bankFeed/leave';
import type { KeptForm } from '../bankFeed/keptForm';
import { now } from '../clock';
import { formatMoney } from '../money';
import { keys, moneyKeys, refreshAfterWrite } from '../queries';
import { useToast } from '../ui/Toast';

const FEED_CONNECT = 'connect';

/** What a return from openfeed said, for the box to show, and what was typed in the dialog before leaving, for it to fill back in. */
export interface FeedReturn { connected: boolean; error: string | null; kept?: KeptForm | null }

/**
 * The account dialog's Bank feed box (docs/SPEC.md 4.18, "Web client"; mockups/assets/common.js `feedBoxHtml`): an admin's,
 * on an open account that takes a feed. The dialog holds the choice, the start date and the bank accounts list (read only when
 * needed, `onWantList`) and saves them with the rest of the form; the box's own actions (Connect a bank…, Reconnect, Sync now)
 * act at once. Every state's words and figures are the server's. `budgetId` is the dialog's, from the data on screen.
 */
export function BankFeedBox({ budgetId, account, isNew, target, pick, onPick, start, onStart, error, onError, feedReturn, chosen, choices, loading, listError, onWantList, waiting = false, ownStart = '', onOwnStart, onLeave }: {
  budgetId: string;
  account: Account | undefined;
  isNew: boolean;
  /** Which dialog Connect's return reopens. */
  target: FeedFor;
  pick: string;
  onPick: (pick: string) => void;
  start: string;
  onStart: (start: string) => void;
  /** A refusal of Connect or of the save, shown in the box. */
  error: string;
  onError: (error: string) => void;
  feedReturn: FeedReturn | undefined;
  /** The listed bank account the choice names, once the list has it. */
  chosen: BankAccountChoice | undefined;
  choices: BankAccountChoice[] | undefined;
  /** The list is on its way from openfeed with nothing to choose from yet: the box says to wait. */
  loading: boolean;
  listError: Error | null;
  /** The box was used: the bank accounts are wanted. */
  onWantList: () => void;
  /** Back from a connect, the list is empty and is being read again. */
  waiting?: boolean;
  /** A linked account's start date, which Save moves earlier when it was changed. */
  ownStart?: string;
  onOwnStart?: (start: string) => void;
  /**
   * The page is about to go to openfeed, to come back to `target`'s dialog: the last moment to keep what was typed. False
   * when it may no longer go, because the dialog has closed or is being saved.
   */
  onLeave: (target: FeedFor) => boolean;
}) {
  const { pathname } = useLocation();
  const view = account?.bankFeed ?? null;
  const lost = view?.state === 'noLongerShared';
  // A working or stopped link is only kept or stopped here; one no longer shared may be pointed at another bank account.
  const listed = !view || lost;
  const [connecting, setConnecting] = useState(false);
  const select = useRef<HTMLSelectElement>(null);
  // Back from openfeed: the Bank account box takes the focus (after the dialog's own first focus, so this wins).
  useEffect(() => {
    if (!feedReturn) return;
    const t = setTimeout(() => select.current?.focus(), 0);
    return () => clearTimeout(t);
  }, [feedReturn]);
  // Back to the page itself, kept whole by the browser (its Back button): Connect is no longer on its way.
  useEffect(() => {
    const shown = (e: PageTransitionEvent) => { if (e.persisted) setConnecting(false); };
    window.addEventListener('pageshow', shown);
    return () => window.removeEventListener('pageshow', shown);
  }, []);

  async function connect() {
    if (connecting) return;
    onError('');
    setConnecting(true);
    try {
      // The address the dialog was opened on comes back from openfeed with which dialog to reopen, and nothing else.
      const { authorizationUrl } = await api.forBudget(budgetId).connectBank({ returnTo: connectReturnTo(pathname, target) });
      if (!safeToLeaveFor(authorizationUrl, window.location.origin, useFixtures)) {
        onError(UNSAFE_ADDRESS);
        setConnecting(false);
        return;
      }
      if (onLeave(target)) leaveFor(authorizationUrl);
      else setConnecting(false);
    } catch (e) {
      onError(errorText(e));
      setConnecting(false);
    }
  }

  function picked(value: string) {
    if (connecting) return;
    onError('');
    // Connect a bank… is an action, not a choice: the choice stays as it was, whatever Connect answers.
    if (value === FEED_CONNECT) { void connect(); return; }
    onPick(value);
  }

  const ownLabel = view ? `${bankLabel(view)}${lost ? ' (no longer shared)' : ''}` : '';
  // A connect from a link that still works was a reconnect; one from a lost link or no link lists accounts to choose.
  const connectedWords = view && !lost ? BANK_FEED_RECONNECTED : BANK_FEED_CONNECTED;
  const notice = feedReturn?.connected ? <div className="okbox" role="status">{connectedWords}</div>
    : errorWords(feedReturn?.error ?? null) ? <div className="failbox" role="alert">{errorWords(feedReturn?.error ?? null)}</div> : null;

  let below = null;
  if (view && lost && pick === FEED_OWN) {
    below = <p className="note">This account is no longer shared. Choose another bank account, connect the bank again, or choose None to stop the feed.</p>;
  } else if (view && account && pick === FEED_OWN) {
    below = <FeedState account={account} view={view} onReconnect={() => void connect()} connecting={connecting} start={ownStart} onStart={onOwnStart} />;
  } else if (view && pick === FEED_NONE) {
    below = <p className="note">Saving stops this account’s bank feed. The transactions it brought in stay.</p>;
  } else if (chosen) {
    below = (
      <>
        <div>
          {chosen.balanceUnavailable || chosen.currentCents === null
            ? <p className="note">The bank did not give a balance for this account just now.</p>
            : (
              <>
                <Figures current={chosen.currentCents} available={chosen.availableCents} limit={chosen.limitCents} currentLabel="Current balance" />
                {chosen.balanceReadAt && <small>Read {feedTimeText(chosen.balanceReadAt, now())}.</small>}
              </>
            )}
        </div>
        <div className="field sm">
          <label htmlFor="af-feedStart">Start date</label>
          <input id="af-feedStart" type="date" value={start} onChange={(e) => onStart(e.target.value)} />
          <small>Transactions the bank posted from this date come in, waiting for approval.</small>
        </div>
        <p className="note">{isNew || !account?.hasTransactions
          ? 'The starting balance comes from the bank, dated the day before the start date.'
          : `No starting balance is added; a reconcile settles any difference. ${account.group === 'loan'
            ? "Choose a date after your last transaction here, or the bank's will show twice."
            : 'Transactions typed here that the bank also sends will show twice.'}`}</p>
      </>
    );
  } else if (!view && !loading && choices && choices.length === 0) {
    below = waiting
      ? <p className="note" aria-live="polite">Waiting for the bank to list its accounts…</p>
      : <p className="note">No bank accounts to choose yet. Connect a bank to list its accounts.</p>;
  }

  return (
    <fieldset className="feedbox">
      <legend>Bank feed</legend>
      {notice}
      <div className="field sm">
        <label htmlFor="af-feedPick">Bank account</label>
        {/* aria-disabled while Connect is on its way, so the focus stays here. Using the box asks for the bank accounts. */}
        <select id="af-feedPick" ref={select} value={pick} aria-disabled={connecting || undefined}
          onFocus={listed ? onWantList : undefined} onMouseDown={listed ? onWantList : undefined} onChange={(e) => picked(e.target.value)}>
          {view && <option value={FEED_OWN}>{ownLabel}</option>}
          <option value={FEED_NONE}>None</option>
          {listed && loading && <option disabled>Loading bank accounts, please wait…</option>}
          {listed && (choices ?? []).map((c) => <option key={choiceKey(c)} value={choiceKey(c)}>{bankLabel(c)}</option>)}
          {listed && <option value={FEED_CONNECT}>Connect a bank…</option>}
        </select>
      </div>
      {error && <p className="err" role="alert">{error}</p>}
      {listed && listError && <p className="err" role="alert">{errorText(listError)}</p>}
      {below}
    </fieldset>
  );
}

/** The bank's figures: current balance, available and (when the bank gives one) the limit. */
function Figures({ current, available, limit, currentLabel }: { current: number; available: number | null; limit: number | null; currentLabel: string }) {
  return (
    <dl className="feedfigs">
      <div><dt>{currentLabel}</dt><dd>{formatMoney(current)}</dd></div>
      {available !== null && <div><dt>Available</dt><dd>{formatMoney(available)}</dd></div>}
      {limit !== null && <div><dt>Limit</dt><dd>{formatMoney(limit)}</dd></div>}
    </dl>
  );
}

/**
 * A linked account's state, the bank's figures and the last sync, with one action for the state (mockups/assets/common.js
 * `feedStateHtml`): Reconnect, the server's link to top up openfeed credits, or Sync now while it can run. Not updating is
 * amber; any other state that is not working is red.
 */
function FeedState({ account, view, onReconnect, connecting, start, onStart }: {
  account: Account; view: BankFeedLinkView; onReconnect: () => void; connecting: boolean; start: string; onStart?: (start: string) => void;
}) {
  const qc = useQueryClient();
  const toast = useToast();
  const [syncing, setSyncing] = useState(false);
  const [syncNote, setSyncNote] = useState('');

  async function sync() {
    if (syncing) return;
    setSyncing(true);
    setSyncNote('');
    const before = view.lastSyncAt;
    try {
      // The account's own budget, from the data on screen.
      const b = account.budgetId;
      // The server answers the link view whether or not the pull ran, so the result is worded from the answer alone.
      const answer = await api.forBudget(b).syncBank(account.id);
      // A pull may bring rows in, so everything a transaction can change is read again, and the feed itself.
      await refreshAfterWrite(qc, b, [...moneyKeys(b), keys.bankFeedAll(b)]);
      if (answer.stopped) return; // The box shows the answer's own words.
      const newer = answer.lastSyncAt !== null && (before === null || Date.parse(answer.lastSyncAt) > Date.parse(before));
      if (newer) toast('Bank feed updated');
      else setSyncNote(SYNC_NOT_UPDATED);
    } catch (e) {
      setSyncNote(errorText(e));
    } finally {
      setSyncing(false);
    }
  }

  const reconnect = view.state === 'reconnectNeeded' || view.state === 'sharingStopped';
  const canSync = canPull(view);
  const bank = view.bank;
  return (
    <>
      <div>
        {!view.stopped ? <span className="pill on">{view.words}</span>
          : <div className={view.state === 'notUpdating' ? 'warnbox' : 'failbox'} role="status">{view.words}</div>}
      </div>
      {bank.unavailable || bank.currentCents === null
        ? <p className="note">The bank did not give a balance for this account just now.</p>
        : <Figures current={bank.currentCents} available={bank.availableCents} limit={bank.limitCents} currentLabel="Bank’s current balance" />}
      <p className="note">{view.lastSyncAt ? `Last synced ${feedTimeText(view.lastSyncAt, now())}.` : 'Not synced yet.'}</p>
      {(reconnect || (view.state === 'creditsOut' && view.topUpUrl) || canSync) && (
        <div className="btnrow" style={{ margin: 0 }}>
          {reconnect && (
            <button type="button" className="btn blue sm" aria-disabled={connecting || undefined} onKeyDown={ignoreHeldEnter}
              onClick={() => { if (!connecting) onReconnect(); }}>Reconnect</button>
          )}
          {view.state === 'creditsOut' && view.topUpUrl && <a className="btn blue sm" href={view.topUpUrl} target="_blank" rel="noopener">Top up at openfeed</a>}
          {canSync && <button type="button" className="btn ghost sm" disabled={syncing} onKeyDown={ignoreHeldEnter} onClick={() => void sync()}>Sync now</button>}
        </div>
      )}
      {syncNote && <p className="err" role="alert">{syncNote}</p>}
      {canSync && onStart && (
        <div className="field sm">
          <label htmlFor="af-feedOwnStart">Start date</label>
          <input id="af-feedOwnStart" type="date" value={start} onChange={(e) => onStart(e.target.value)} />
          <small>Move it earlier to bring in what the bank posted before it. The balance stays as it is.</small>
        </div>
      )}
    </>
  );
}
