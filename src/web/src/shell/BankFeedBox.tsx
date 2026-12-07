import { useState } from 'react';
import { useLocation } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { api, errorText } from '../api';
import type { Account, BankAccountChoice, BankFeedLinkView } from '../api/types';
import { BANK_FEED_CONNECTED, bankLabel, choiceKey, connectReturnTo, errorWords, FEED_NONE, FEED_OWN, feedTimeText, TOP_UP_URL, type FeedFor } from '../bankFeed/logic';
import { leaveFor } from '../bankFeed/leave';
import { now } from '../clock';
import { formatMoney } from '../money';
import { keys, refreshAfterWrite, useBankAccounts } from '../queries';
import { useBudgetId } from '../budgets/scope';
import { useToast } from '../ui/Toast';

const FEED_CONNECT = 'connect';

/** What a return from openfeed said, for the box to show. */
export interface FeedReturn { connected: boolean; error: string | null }

/**
 * The account dialog's Bank feed box (docs/SPEC.md 4.18, "Web client"; mockups/assets/common.js `feedBoxHtml`): an admin's,
 * on an open cash account or card. The dialog holds the choice and the start date and saves them with the rest of the form;
 * the box's own actions (Connect a bank…, Reconnect, Sync now) act at once. Every state's words and figures are the server's.
 */
export function BankFeedBox({ account, isNew, target, pick, onPick, start, onStart, error, onError, feedReturn, chosen }: {
  account: Account | undefined;
  isNew: boolean;
  /** Which dialog Connect's return reopens. */
  target: FeedFor;
  pick: string;
  onPick: (pick: string) => void;
  start: string;
  onStart: (start: string) => void;
  /** A refusal of Connect or of the save's link, shown in the box. */
  error: string;
  onError: (error: string) => void;
  feedReturn: FeedReturn | undefined;
  /** The listed bank account the choice names, once the list has it. */
  chosen: BankAccountChoice | undefined;
}) {
  const budgetId = useBudgetId();
  const { pathname } = useLocation();
  const view = account?.bankFeed ?? null;
  const lost = view?.state === 'noLongerShared';
  // A working or stopped link is only kept or stopped here; one no longer shared may be pointed at another bank account.
  const listed = !view || lost;
  const { data: choices, error: listError } = useBankAccounts(budgetId, listed);
  const [connecting, setConnecting] = useState(false);

  async function connect() {
    if (connecting) return;
    onError('');
    setConnecting(true);
    try {
      // The address the dialog was opened on comes back from openfeed with which dialog to reopen, and nothing else.
      const { authorizationUrl } = await api.forBudget(account?.budgetId ?? budgetId).connectBank({ returnTo: connectReturnTo(pathname, target) });
      leaveFor(authorizationUrl);
    } catch (e) {
      onError(errorText(e));
      setConnecting(false);
    }
  }

  function picked(value: string) {
    onError('');
    if (value === FEED_CONNECT) { onPick(FEED_NONE); void connect(); return; }
    onPick(value);
  }

  const ownLabel = lost ? 'Linked bank account (no longer shared)' : 'Linked bank account';
  const notice = feedReturn?.connected ? <div className="okbox" role="status">{BANK_FEED_CONNECTED}</div>
    : errorWords(feedReturn?.error ?? null) ? <div className="failbox" role="alert">{errorWords(feedReturn?.error ?? null)}</div> : null;

  let below = null;
  if (view && lost && pick === FEED_OWN) {
    below = <p className="note">This account is no longer shared. Choose another bank account, connect the bank again, or choose None to stop the feed.</p>;
  } else if (view && account && pick === FEED_OWN) {
    below = <FeedState account={account} view={view} onReconnect={() => void connect()} connecting={connecting} />;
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
          ? 'The starting balance comes from the bank: its current balance less the transactions brought in, dated the day before the start date.'
          : 'This account already has transactions, so no starting balance is added. If it differs from the bank, the next reconcile settles it. Transactions entered by hand that the bank also sends will show twice.'}</p>
      </>
    );
  } else if (!view && choices && choices.length === 0) {
    below = <p className="note">No bank accounts to choose yet. Connect a bank to list its accounts.</p>;
  }

  return (
    <fieldset className="feedbox">
      <legend>Bank feed</legend>
      {notice}
      <div className="field sm">
        <label htmlFor="af-feedPick">Bank account</label>
        <select id="af-feedPick" value={pick} disabled={connecting} onChange={(e) => picked(e.target.value)}>
          {view && <option value={FEED_OWN}>{ownLabel}</option>}
          <option value={FEED_NONE}>None</option>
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
 * `feedStateHtml`): Reconnect, a link to openfeed to top up, or Sync now while it can run. Not updating is amber; any other
 * state that is not working is red.
 */
function FeedState({ account, view, onReconnect, connecting }: { account: Account; view: BankFeedLinkView; onReconnect: () => void; connecting: boolean }) {
  const qc = useQueryClient();
  const toast = useToast();
  const [syncing, setSyncing] = useState(false);
  const [syncError, setSyncError] = useState('');

  async function sync() {
    if (syncing) return;
    setSyncing(true);
    setSyncError('');
    try {
      // The account's own budget, from the data on screen.
      const b = account.budgetId;
      await api.forBudget(b).syncBank(account.id);
      // A pull brings rows in: the registers and the budget may change as well as the account and its feed.
      await refreshAfterWrite(qc, b, [keys.accounts(b), keys.bankFeedAll(b), keys.registerAll(b), keys.budgetAll(b)]);
      toast('Bank feed updated');
    } catch (e) {
      setSyncError(errorText(e));
    } finally {
      setSyncing(false);
    }
  }

  const reconnect = view.state === 'reconnectNeeded' || view.state === 'sharingStopped';
  const canSync = view.state === 'working' || view.state === 'notUpdating';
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
      {syncError && <p className="err" role="alert">{syncError}</p>}
      {(reconnect || view.state === 'creditsOut' || canSync) && (
        <div className="btnrow" style={{ margin: 0 }}>
          {reconnect && <button type="button" className="btn blue sm" disabled={connecting} onClick={onReconnect}>Reconnect</button>}
          {view.state === 'creditsOut' && <a className="btn blue sm" href={TOP_UP_URL} target="_blank" rel="noopener">Top up at openfeed</a>}
          {canSync && <button type="button" className="btn ghost sm" disabled={syncing} onClick={() => void sync()}>Sync now</button>}
        </div>
      )}
    </>
  );
}
