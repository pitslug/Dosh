import { useLayoutEffect, useRef } from 'react';
import type { Account } from '../../api/types';
import { FEED_STOPPED_MEMBER_TEXT, FEED_STOPPED_TEXT } from '../../bankFeed/logic';
import { useMayEdit } from '../../budgets/access';
import { useEditAccount } from '../../shell/editAccount';

/**
 * The strip at the top of an account's page while its bank feed has stopped (owner, 9 December 2026; docs/SPEC.md 4.18):
 * the flag that turns the side panel's dot red. An admin gets the server's words and a button to the account's dialog,
 * where Reconnect, Sync now and Top up are; a member is told an admin can fix it. It cannot be dismissed: it goes when
 * the feed works again. A closed account has none, since its dialog has no Bank feed box.
 */
export function FeedBanner({ account }: { account: Account }) {
  if (!account.bankFeedStopped || account.isClosed) return null;
  return (
    <div className="failbox feedstop" role="status">
      {account.bankFeed
        ? <><span><b>{FEED_STOPPED_TEXT}.</b> {account.bankFeed.words}</span><FixButton id={account.id} /></>
        : <span>{FEED_STOPPED_MEMBER_TEXT}</span>}
    </div>
  );
}

/** Only for someone who may change the budget (SPEC 4.39): the dialog it opens does. */
function FixButton(props: { id: string }) {
  return useMayEdit() ? <Fix {...props} /> : null;
}

function Fix({ id }: { id: string }) {
  const edit = useEditAccount();
  const button = useRef<HTMLButtonElement>(null);
  // The strip can go while its button holds the focus (the feed came right): the focus moves to the account's name.
  useLayoutEffect(() => {
    const held = button.current, title = held?.closest('.acct-head')?.querySelector('h1');
    return () => { if (held && document.activeElement === held) title?.focus(); };
  }, []);
  // Focused first, since not every browser focuses a button that is clicked: the dialog gives the focus back here.
  return <button type="button" className="btn ghost" ref={button} onClick={(e) => { e.currentTarget.focus(); edit(id); }}>Fix…</button>;
}
