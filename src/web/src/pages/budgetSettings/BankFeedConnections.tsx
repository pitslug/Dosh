import { useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { api, ApiError, errorText } from '../../api';
import type { BankConnection } from '../../api/types';
import { feedDayText, ignoreHeldEnter } from '../../bankFeed/logic';
import { keys, refreshAfterWrite, useBankConnections } from '../../queries';
import { useToast } from '../../ui/Toast';

/**
 * Budget settings' Bank feed connections (docs/SPEC.md 4.18, "Web client"; mockups/budget-settings.html), for an admin:
 * each connection's institutions, its state in the server's words, since when, and the accounts linked through it, with
 * Remove connection, which asks first. A bank account is chosen in an account's own dialog, not here.
 */
export function BankFeedConnections({ budgetId }: { budgetId: string }) {
  const { data: connections, error } = useBankConnections(budgetId);
  const qc = useQueryClient();
  const toast = useToast();
  const [asking, setAsking] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<{ id: string; text: string } | null>(null);
  const title = useRef<HTMLHeadingElement>(null);
  const [focus, setFocus] = useState<string | null>(null);
  // Kept until the element exists (a question's buttons draw with it; the title after a removal's refresh).
  useEffect(() => {
    if (!focus) return;
    const el = focus === 'title' ? title.current : document.getElementById(focus);
    if (el) { el.focus(); setFocus(null); }
  }, [focus, connections, asking]);

  // An asked question whose connection is gone (removed elsewhere) closes.
  if (asking && connections && !connections.some((c) => c.id === asking)) setAsking(null);

  async function remove(c: BankConnection) {
    if (busy) return;
    setBusy(true);
    setProblem(null);
    try {
      await api.forBudget(budgetId).removeBankConnection(c.id);
      setAsking(null);
      // The connection's links go with it: the accounts' feeds and the side panel's dots change too.
      await refreshAfterWrite(qc, budgetId, [keys.bankFeedAll(budgetId), keys.accounts(budgetId)]);
      toast('Connection removed. Transactions already brought in stay.');
      setFocus('title');
    } catch (e) {
      if (e instanceof ApiError && e.status === 404) {
        // Removed meanwhile (another tab, another admin): the end is the same, said once the list shows it.
        setAsking(null);
        await refreshAfterWrite(qc, budgetId, [keys.bankFeedAll(budgetId), keys.accounts(budgetId)]);
        toast('That connection was already removed.');
        setFocus('title');
      } else {
        setProblem({ id: c.id, text: errorText(e) });
        void qc.invalidateQueries({ queryKey: keys.bankConnections(budgetId) });
      }
    } finally {
      setBusy(false);
    }
  }

  const ask = (id: string) => { setProblem(null); setAsking(id); setFocus(`fc-keep-${id}`); };
  const keep = (id: string) => { setAsking(null); setFocus(`fc-rm-${id}`); };
  const names = (c: BankConnection) => c.links.map((l) => l.accountName);

  return (
    <section aria-labelledby="fc-title">
      <div className="sechead">
        <h2 id="fc-title" tabIndex={-1} ref={title}>Bank feed connections</h2>
        <p>Each connection is one person’s sharing at openfeed with this budget. Choose which bank account feeds an account in that account’s settings, from the pencil beside it.</p>
      </div>
      {error && <p className="err" role="alert">{errorText(error)}</p>}
      {connections && connections.length === 0 && (
        <p className="note">No banks are connected. Connect one from an account’s settings: choose Connect a bank… under Bank feed.</p>
      )}
      {connections && connections.length > 0 && (
        <div className="blist">
          {connections.map((c) => {
            const pill = c.state === 'working' ? 'on' : c.state === 'notUpdating' ? 'warn' : 'over';
            const linked = names(c);
            return (
              <div className="bcard" key={c.id} id={`fc-${c.id}`}>
                <header><h2>{c.institutions.length ? c.institutions.join(', ') : 'Bank connection'}</h2><span className={`pill ${pill}`}>{c.stateWords}</span></header>
                <p className="note">Since {feedDayText(c.since)}. {linked.length ? `Linked: ${linked.join(', ')}.` : 'No accounts linked.'}</p>
                {problem?.id === c.id && <p className="err" role="alert">{problem.text}</p>}
                {asking === c.id ? (
                  <div className="warnbox" role="group" aria-labelledby={`fc-q-${c.id}`}>
                    <p id={`fc-q-${c.id}`}>
                      <b>Remove this connection?</b>{' '}
                      {linked.length ? `The bank feed${linked.length === 1 ? '' : 's'} of ${linked.join(' and ')} stop${linked.length === 1 ? 's' : ''}. ` : ''}
                      Transactions already brought in stay. To stop the sharing at openfeed too, revoke it in openfeed’s dashboard.
                    </p>
                    <div className="btnrow" style={{ marginTop: 0 }}>
                      {/* The second click of a double click on the first Remove connection would land here: only a single click removes. */}
                      <button type="button" className="btn blue sm" disabled={busy} onKeyDown={ignoreHeldEnter} onClick={(e) => { if (e.detail <= 1) void remove(c); }}>Remove connection</button>
                      <button type="button" className="btn ghost sm" id={`fc-keep-${c.id}`} onClick={() => keep(c.id)}>Keep it</button>
                    </div>
                  </div>
                ) : (
                  <div className="btnrow" style={{ marginTop: 8 }}>
                    <button type="button" className="btn ghost sm" id={`fc-rm-${c.id}`} onKeyDown={ignoreHeldEnter} onClick={() => ask(c.id)}>Remove connection</button>
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}
    </section>
  );
}
