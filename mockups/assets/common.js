/* Dosh mock-ups. Every figure here is invented. Money is integer cents. */
const APP_NAME = 'Dosh';
const RUNNING_VERSION = '0.1.0';                /* invented: the app takes it from the server */
/* The update box above the version, pinned to the foot of the side panel (docs/SPEC.md 4.36, proposed 18 December 2026,
   for the owner to approve). ?update=server | windows shows it; on Windows &step=restarting | failed | updated shows those
   moments, and &role=member a person who is not an administrator. Owner, 18 December 2026: no narrative, one click
   installs. Invented figures. */
const UPDATE_PARAMS = new URLSearchParams(location.search);
const UPDATE_KIND = UPDATE_PARAMS.get('update');
const UPDATE_STEP = UPDATE_PARAMS.get('step');
const UPDATE_MEMBER = UPDATE_PARAMS.get('role') === 'member';
const NEW_VERSION = '0.1.1';
function updateBoxHtml() {
  const notes = `<a href="https://github.com/" target="_blank" rel="noreferrer">What's new</a>`;
  const head = `<p class="ub-head">New version available: <b>${NEW_VERSION}</b></p>`;
  if (UPDATE_KIND === 'server')
    return `<div class="update-box" role="status">${head}<p>${notes}</p></div>`;
  if (UPDATE_KIND !== 'windows' || UPDATE_STEP === 'updated') return '';
  if (UPDATE_MEMBER || mockViewer() !== 'admin') return `<div class="update-box" role="status">${head}<p>${notes}</p></div>`;
  if (UPDATE_STEP === 'failed')
    return `<div class="update-box warn" role="status"><p class="ub-head">${NEW_VERSION} did not install</p><div class="ub-acts"><button class="btn" type="button" data-update="go">Try again</button></div></div>`;
  return `<div class="update-box" role="status">${head}<p>${notes}</p><div class="ub-acts"><button class="btn" type="button" data-update="go">Install</button></div></div>`;
}
/* The panel's foot: the update box (when there is one) above the version, outside the scrolling list; under the version,
   the link to report a problem or an idea (owner, 25 December 2026). */
/* Check for updates beside the version (proposed 19 December 2026, for the owner to approve): an administrator's
   button, a circular arrow. On Windows the page asks the tray; on a server the server asks GitHub (at most once a
   minute). &check=checking | uptodate | failed shows those moments; a check that finds one shows the box above. On Windows
   the tray downloads what it found before the box shows: &check=downloading (the arrow still spinning) and downloadfailed
   (review, 19 December 2026; both sentences confirmed by the owner, 19 December 2026). */
const UPDATE_CHECK = UPDATE_PARAMS.get('check');
const CHECK_ICON = '<svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true"><path d="M13 8a5 5 0 1 1-1.5-3.55" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"/><path d="M13.2 2.6v2.9h-2.9" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"/></svg>';
function checkHtml() {
  if (UPDATE_MEMBER || mockViewer() !== 'admin') return '';
  const checking = UPDATE_CHECK === 'checking' || UPDATE_CHECK === 'downloading';
  const said = UPDATE_CHECK === 'uptodate' ? '<span class="vcheck-said" role="status">Up to date</span>'
    : UPDATE_CHECK === 'failed' ? '<span class="vcheck-said vcheck-fail" role="status">Could not check for updates. Try again later.</span>'
    : UPDATE_CHECK === 'downloadfailed' ? '<span class="vcheck-said vcheck-fail" role="status">Could not download the update. Try again later.</span>'
    : UPDATE_CHECK === 'downloading' ? '<span class="vcheck-said" role="status">Update found. Downloading\u2026</span>'
    : checking ? '<span class="vcheck-said" role="status">Checking\u2026</span>' : '';
  return `<button type="button" class="vcheck${checking ? ' spinning' : ''}" aria-label="Check for updates" title="Check for updates"${checking ? ' aria-disabled="true"' : ''} data-check>${CHECK_ICON}</button>${said}`;
}
function panelFootHtml() {
  const version = UPDATE_STEP === 'updated' ? NEW_VERSION : RUNNING_VERSION;
  return `<div class="acct-foot">${updateBoxHtml()}<p class="version">Version ${version}${checkHtml()}</p><p class="version"><a href="https://github.com/" target="_blank" rel="noreferrer">Report a problem or idea</a></p></div>`;
}
document.addEventListener('click', e => {
  if (!e.target.closest('[data-check]')) return;
  const q = new URLSearchParams(location.search);
  if (q.get('check') === 'checking' || q.get('check') === 'downloading') return;
  q.set('check', 'checking'); location.search = q.toString();
});
document.addEventListener('DOMContentLoaded', () => {
  // The mock-up plays a check through: after a moment it is up to date, unless ?update= says one was found.
  if (UPDATE_CHECK !== 'checking') return;
  setTimeout(() => { const q = new URLSearchParams(location.search); q.set('check', UPDATE_KIND ? 'found' : 'uptodate'); if (UPDATE_KIND) q.delete('check'); location.search = q.toString(); }, 1800);
});
/* Installing: a screen of its own while Dosh restarts. Each step follows what the page can see (docs/SPEC.md 4.36):
   Closing until the server stops answering, Installing while it does not answer (the new version also upgrades the
   budget then), Opening once it answers with the new version, then the page reloads. &phase=closing | installing |
   opening | slow holds one moment; without it the mock-up plays them through. */
const UPDATE_STEPS = [
  ['closing', 'Closing Dosh'],
  ['installing', `Installing ${NEW_VERSION}`],
  ['opening', 'Opening your budget'],
];
function updatingScreenHtml(phase) {
  const at = UPDATE_STEPS.findIndex(([k]) => k === (phase === 'slow' ? 'installing' : phase));
  const items = UPDATE_STEPS.map(([k, label], i) => {
    const state = i < at ? 'done' : i === at ? 'now' : 'later';
    const mark = state === 'done' ? '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3.5 8.5l3 3 6-7" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/></svg>'
      : state === 'now' ? '<span class="spin" aria-hidden="true"></span>' : '<span class="us-wait" aria-hidden="true"></span>';
    return `<li class="${state}"${state === 'now' ? ' aria-current="step"' : ''}>${mark}<span>${label}</span></li>`;
  }).join('');
  const slow = phase === 'slow' ? `<p class="us-slow">This is taking longer than usual. Dosh may be upgrading a large budget; it opens as soon as it is ready.</p>` : '';
  return `<div class="update-screen" role="dialog" aria-modal="true" aria-labelledby="us-t"><div class="us-card"><img class="us-logo" src="assets/favicon.svg" alt=""><h1 id="us-t">Updating to ${NEW_VERSION}</h1><ol class="us-steps" aria-live="polite">${items}</ol><p class="us-safe">Your budget is copied before the new version opens it.</p>${slow}</div></div>`;
}
function updatingVeilHtml() {
  if (UPDATE_KIND !== 'windows' || UPDATE_STEP !== 'restarting') return '';
  return updatingScreenHtml(UPDATE_PARAMS.get('phase') || 'closing');
}
document.addEventListener('click', e => {
  const b = e.target.closest && e.target.closest('[data-update]');
  if (!b) return;
  const go = { go: 'restarting' }[b.dataset.update];
  const q = new URLSearchParams(location.search);
  if (go) q.set('step', go); else q.delete('step');
  location.search = q.toString();
});
document.addEventListener('DOMContentLoaded', () => {
  if (UPDATE_KIND === 'windows' && UPDATE_STEP === 'restarting') {
    document.body.insertAdjacentHTML('beforeend', updatingVeilHtml());
    if (!UPDATE_PARAMS.get('phase')) {
      // Plays the three steps through, then the page "reloads" on the new version.
      const show = phase => document.querySelector('.update-screen').outerHTML = updatingScreenHtml(phase);
      setTimeout(() => show('installing'), 1500);
      setTimeout(() => show('opening'), 5500);
      setTimeout(() => { const q = new URLSearchParams(location.search); q.set('step', 'updated'); location.search = q.toString(); }, 7000);
    }
  }
  if (UPDATE_KIND === 'windows' && UPDATE_STEP === 'updated') setTimeout(() => toast(`Dosh is now ${NEW_VERSION}`), 300);
});
const LABELS = { unallocated: 'Unallocated', needed: 'Needed', allocated: 'Allocated', spent: 'Spent', available: 'Available' };

/* The "i" that opens a short explanation (assets/infotip.js; src/web/src/ui/InfoTip.tsx). `parts` are its short
   paragraphs, already escaped. The account dialog drawn here uses one on every page, so infotip.js is loaded once the
   page has been read, unless the page links it itself. */
function infoTipHtml(id, label, parts) {
  return `<button type="button" class="infotip" aria-label="${label}" title="${label}" aria-expanded="false" aria-controls="${id}"><svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true"><circle cx="8" cy="8" r="6.6" fill="none" stroke="currentColor" stroke-width="1.4"/><path d="M8 7.2v4.3" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round"/><circle cx="8" cy="4.9" r="1" fill="currentColor"/></svg></button><span class="infotip-pop" id="${id}" hidden>${parts.map(p => `<span>${p}</span>`).join('')}</span>`;
}
document.addEventListener('DOMContentLoaded', () => {
  if (document.querySelector('script[src$="infotip.js"]')) return;
  const s = document.createElement('script');
  s.src = 'assets/infotip.js';
  document.head.appendChild(s);
});

const TODAY = new Date(2026, 11, 10);          // Thursday 10 December 2026
const WEEKS_IN_MONTH = 4;                      // December 2026 has 4 Fridays
const WEEKS_TO_PAY = 3;                        // Fridays left before 30 December
const FUNDED_WEEKS = 6;                        // funded-ahead measure
const DIVISOR = { week: 52, fortnight: 26, month: 12, year: 1 };
const PERIOD_LABEL = { week: 'This week, 7 to 13 Dec', fortnight: 'This fortnight, 7 to 20 Dec', month: 'December 2026', year: '2026' };

/* group: cash | credit | loan | tracking. Tracking accounts are not part of the budget.
   attention: how many transactions wait to be approved or given a category (the server's attentionCount). */
const ACCOUNTS = [
  { id: 'everyday', name: 'Everyday', group: 'cash', balance: 481240, hasTxns: true, attention: 3 },
  { id: 'bills', name: 'Bills account', group: 'cash', balance: 295000, hasTxns: true },
  { id: 'offset', name: 'Offset', group: 'cash', balance: 2150000, hasTxns: true },
  { id: 'card', name: 'Credit card', group: 'credit', balance: -128455, hasTxns: true, attention: 1 },
  /* owingToday: the server's owingTodayCents (SPEC 4.2), from rows dated today or earlier; balance counts future-dated rows too. */
  { id: 'mortgage', name: 'Home loan', group: 'loan', balance: -41230000, owingToday: 41230000, hasTxns: true, rate: '5.50', repay: '3200.00', every: 'Monthly', nextDue: '2026-12-21', offset: 'offset' },
  { id: 'super-a', name: 'Super, Alex', group: 'tracking', sub: 'Super', balance: 8420000 },
  { id: 'super-j', name: 'Super, Jordan', group: 'tracking', sub: 'Super', balance: 6175000 },
  { id: 'home', name: 'Home, valuation', group: 'tracking', sub: 'Property', balance: 78000000 },
  { id: 'oldsave', name: 'Old savings', group: 'cash', balance: 0, hasTxns: true, closed: true },
];

/* A tracking account's valuations (proposal, owner 13 December 2026: tracking accounts show their history like an account).
   The home's last three match the reports mock-up; the super accounts' month ends are worked out on the tracking page. */
const VALUATIONS = {
  home: [['2018-05-14', 61000000], ['2020-06-30', 64000000], ['2022-06-30', 71200000], ['2024-06-30', 73800000],
    ['2025-12-31', 75000000], ['2026-03-31', 76200000], ['2026-09-30', 78000000]],
};
const isoDays = s => { const [y, m, d] = s.split('-').map(Number); return Date.UTC(y, m - 1, d) / 864e5; };
/* Growth a year between two valuations, as the server would answer it (compound, by days). */
function yearGrowth(fromCents, toCents, fromIso, toIso) {
  const days = isoDays(toIso) - isoDays(fromIso);
  return days > 0 && fromCents > 0 ? Math.pow(toCents / fromCents, 365.25 / days) - 1 : null;
}
const pctText = (f, signed) => f === null ? '–' : `${signed && f > 0 ? '+' : ''}${(f * 100).toFixed(1)}%`;

/* ---------- Bank feed (SPEC 4.18): invented throughout; no real bank is named ----------
   Everyday is fed from Example Bank ••1234; its state is the mock-only choice in its account dialog (the pencil beside it),
   also ?feed=<state>&as=member on any page, kept for every page so the side panel's red dot follows it. The Credit card's feed is always stopped
   (Sharing was stopped at openfeed), so every page shows one red dot beside a teal one. */
const MOCK_WHO = ['admin', 'member', 'viewer'];
const FEED_STATES = ['working', 'reconnectNeeded', 'sharingStopped', 'creditsOut', 'notUpdating', 'noLongerShared'];
const FEED_TROUBLE_SINCE = '9 Dec, 4:02 pm';
/* The words the server sends with each state (SPEC 4.18, "When openfeed refuses"). "Working." is the mock's own. */
const FEED_WORDS = {
  working: 'Working.',
  reconnectNeeded: 'Reconnect needed.',
  sharingStopped: 'Sharing was stopped at openfeed.',
  creditsOut: 'openfeed credits ran out. Top up at openfeed.',
  notUpdating: `Not updating since ${FEED_TROUBLE_SINCE}.`,
  noLongerShared: 'This account is no longer shared.',
};
const FEED_PAUSED = 'An administrator can fix this.';
const FEED_STOPPED_TEXT = 'Bank feed stopped';
const GROUP_FEED = 'Holds an account whose bank feed stopped';
/* Everyday's feed state: one of FEED_STATES, 'busy' (working, and Sync now answers bank_feed_busy) or 'none' (not fed). */
function mockFeed() { try { const v = localStorage.getItem('mock-feed'); return FEED_STATES.includes(v) || v === 'busy' || v === 'none' ? v : 'working'; } catch (e) { return 'working'; } }
function applyMockFeed(v) { const a = ACCOUNTS.find(x => x.id === 'everyday'); a.feed = v === 'busy' ? 'working' : v === 'none' ? null : v; a.feedLink = v === 'none' ? null : 'ba-1234'; }
function setMockFeed(v) { try { localStorage.setItem('mock-feed', v); } catch (e) {} applyMockFeed(v); }
applyMockFeed(mockFeed());
(() => { const q = new URLSearchParams(location.search);
  if (FEED_STATES.includes(q.get('feed')) || ['busy', 'none'].includes(q.get('feed'))) setMockFeed(q.get('feed'));
  if (MOCK_WHO.includes(q.get('as'))) setMockViewer(q.get('as')); })();
/* What the account read's bankFeed view carries for an administrator (SPEC 4.18): the state, the last sync and the bank's
   figures as last read. Nothing more (owner, 7 December 2026: a status and the last sync time are plenty). The account page
   does not show them: the account dialog's Bank feed box does. */
const FEED_DETAIL = {
  'ba-1234': { lastSyncAt: 'today, 8:02 am', currentCents: 482310, availableCents: 471285, limitCents: null },
  'ba-7781': { lastSyncAt: '9 Dec, 4:02 pm', currentCents: -64220, availableCents: 935780, limitCents: 1000000 },
};
let feedBusyShown = false;
ACCOUNTS.find(a => a.id === 'card').feed = 'sharingStopped';
ACCOUNTS.find(a => a.id === 'card').feedLink = 'ba-7781';
/* The account list's bankFeedStopped: the connection or the link is not working. */
const feedStopped = a => !!a.feed && a.feed !== 'working';
/* POST /bank-feed/bank-accounts: the bank accounts of working connections not yet linked in this budget, with each live
   balance as served. The two linked ones are listed here only so the dialog can name an account's own link. */
const BANK_ACCOUNTS = [
  { connectionId: 'c-1', bankAccountId: 'ba-4410', name: 'Bills Saver', maskedNumber: '••4410', institution: 'Example Bank', currentCents: 295000, availableCents: 295000, limitCents: null, balanceReadAt: 'today, 9:14 am' },
  { connectionId: 'c-1', bankAccountId: 'ba-9032', name: 'Low Rate Card', maskedNumber: '••9032', institution: 'Example Bank', currentCents: -128455, availableCents: 871545, limitCents: 1000000, balanceReadAt: 'today, 9:14 am' },
];
const LINKED_BANK_ACCOUNTS = [
  { connectionId: 'c-1', bankAccountId: 'ba-1234', name: 'Everyday', maskedNumber: '••1234', institution: 'Example Bank' },
  { connectionId: 'c-2', bankAccountId: 'ba-7781', name: 'Rewards Card', maskedNumber: '••7781', institution: 'Example Bank' },
];
const bankLabel = b => `${b.institution} · ${b.name} · ${b.maskedNumber}`;
/* Words for a refused connect, shown in the Bank feed box on return (?bankFeedError=<code>). Only these codes get words. */
const BANK_FEED_ERRORS = {
  declined: 'Bank not connected. Nothing changed.',
  state_invalid: 'That connection attempt expired or was already used. Connect again.',
  issuer_mismatch: 'The reply did not come from openfeed and was ignored. Connect again.',
  exchange_failed: 'openfeed did not finish the connection. Try again in a few minutes.',
  not_admin: 'Only an administrator can connect a bank.',
  reconnect_needed: 'openfeed no longer accepts this connection attempt. Connect the bank again.',
};
const BANK_FEED_CONNECTED = 'Bank connected. Choose one of its accounts below.';
/* The server's refusals the box shows (SPEC 4.18, Endpoints). */
const BANK_FEED_NOT_SET_UP = 'Set up the bank feed in Settings first.';
const BANK_FEED_NO_BALANCE = 'The bank did not give a current balance for this account. Try again later, or create the account without a bank feed.';

const PAYS = [
  { who: 'Jordan', amount: 245000, rule: 'Every fortnight on Thursday', perYear: 26, next: '2026-12-17', dates: ['2026-12-17', '2026-12-31', '2027-01-14', '2027-01-28', '2027-02-11'] },
  { who: 'Alex', amount: 790000, rule: 'Wednesday after the last Friday of the month', perYear: 12, next: '2026-12-30', dates: ['2026-12-30', '2027-02-03', '2027-03-03'] },
];

/* kind: weekly | fortnightly (half perFortnight for each Friday in the month, rounded up) | monthly | bill (a need by a date) | system. assigned and monthsLeft: a need by a date's cycle, from the server. need/allocated/spent/available are December figures. cover = weeks funded from today. A group with system: true is the card and loan payment group (the server's SystemKind), never deleted. */
const GROUPS = [
  { id: 'bills', name: 'Bills', items: [
    { id: 'utilities', name: 'Utilities', children: [
      { id: 'power', name: 'Electricity', kind: 'bill', amount: 42000, everyMonths: 3, due: '2027-01-19', need: 14000, allocated: 14000, spent: 0, available: 28000, cover: 9, assigned: 28000, monthsLeft: 2 },
      { id: 'gas', name: 'Gas', kind: 'bill', amount: 16000, everyMonths: 2, due: '2026-12-22', need: 8000, allocated: 8000, spent: 0, available: 16000, cover: 10, assigned: 16000, monthsLeft: 1 },
      { id: 'water', name: 'Water', kind: 'bill', amount: 31000, everyMonths: 3, due: '2027-02-08', need: 10334, allocated: 6000, spent: 0, available: 16332, cover: 5, assigned: 16332, monthsLeft: 3 },
      { id: 'internet', name: 'Internet', kind: 'bill', amount: 8900, everyMonths: 1, due: '2026-12-18', need: 8900, allocated: 8900, spent: 0, available: 8900, cover: 5, assigned: 8900, monthsLeft: 1 },
    ] },
    { id: 'rates', name: 'Council rates', kind: 'bill', amount: 114000, everyMonths: 6, due: '2027-02-15', need: 19000, allocated: 19000, spent: 0, available: 76000, cover: 7, assigned: 76000, monthsLeft: 3 },
    { id: 'insurance', name: 'Home and car insurance', kind: 'bill', amount: 18600, everyMonths: 1, due: '2026-12-28', need: 18600, allocated: 18600, spent: 0, available: 18600, cover: 6, assigned: 18600, monthsLeft: 1 },
    { id: 'streaming', name: 'Streaming', kind: 'bill', amount: 2299, everyMonths: 1, due: '2026-12-14', need: 2299, allocated: 2299, spent: 0, available: 2299, cover: 8, assigned: 2299, monthsLeft: 1 },
    { id: 'phones', name: 'Phones', kind: 'bill', amount: 6500, everyMonths: 1, due: '2026-12-09', need: 6500, allocated: 6500, spent: 6500, available: 0, cover: 4, assigned: 6500, monthsLeft: 1 },
    { id: 'rego', name: 'Car registration', kind: 'bill', amount: 78000, everyMonths: 12, due: '2027-05-03', need: 6500, allocated: 0, spent: 0, available: 45500, cover: 3, assigned: 45500, monthsLeft: 6 },
  ] },
  { id: 'living', name: 'Living', items: [
    { id: 'groceries', name: 'Groceries', kind: 'weekly', perWeek: 40000, need: 160000, allocated: 160000, spent: 43280, available: 116720, cover: 3 },
    { id: 'fuel', name: 'Fuel', kind: 'weekly', perWeek: 7000, need: 28000, allocated: 28000, spent: 9415, available: 18585, cover: 3 },
    { id: 'eating', name: 'Eating out', kind: 'weekly', perWeek: 8000, need: 32000, allocated: 32000, spent: 36550, available: -4550, cover: 0 },
    { id: 'household', name: 'Household', kind: 'monthly', perMonth: 15000, need: 15000, allocated: 10000, spent: 3900, available: 6100, cover: 2 },
    { id: 'gym', name: 'Gym', kind: 'monthly', perMonth: 0, need: 0, allocated: 0, spent: 0, available: 0, cover: 0, hidden: true },
  ] },
  { id: 'debt', name: 'Loans and cards', system: true, items: [
    { id: 'homeloan', name: 'Home loan repayment', kind: 'system', perMonth: 320000, due: '2026-12-21', need: 320000, allocated: 320000, spent: 0, available: 320000, cover: 6, note: 'Owned by the Home loan account. Splits into about $1,890 interest and $1,310 principal at 5.5%.' },
    { id: 'cardpay', name: 'Credit card payment', kind: 'system', perMonth: 0, need: 0, allocated: 0, spent: 0, available: 123905, cover: 6, note: 'Owned by the Credit card account. Fills itself when you spend on the card from a funded category. $45.50 of the card balance is not covered: Eating out went over.' },
  ] },
  { id: 'later', name: 'Later', items: [
    { id: 'holiday', name: 'Holiday', kind: 'monthly', perMonth: 30000, need: 30000, allocated: 30000, spent: 0, available: 184000, cover: 6 },
    { id: 'buffer', name: 'Rainy day', kind: 'monthly', perMonth: 20000, need: 20000, allocated: 20000, spent: 0, available: 310000, cover: 6 },
    { id: 'gifts', name: 'Christmas and gifts', kind: 'monthly', perMonth: 10000, need: 10000, allocated: 10000, spent: 21480, available: 38520, cover: 6 },
  ] },
];

const state = { scale: 'month', mode: 'now', unallocated: 34200, sel: 'groceries', open: { utilities: true } };
/* The budget table is the month only (owner, 3 December 2026): a stored scale from before is ignored. */
try { const kept = JSON.parse(localStorage.getItem('mock-state') || '{}'); if (kept.mode) state.mode = kept.mode; } catch (e) {}
function save() { try { localStorage.setItem('mock-state', JSON.stringify({ mode: state.mode })); } catch (e) {} }

/* ---------- helpers ---------- */
const $ = (s, el = document) => el.querySelector(s);
const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
function fmt(c, whole) {
  const neg = c < 0, a = Math.abs(c);
  const d = Math.floor(a / 100).toLocaleString('en-AU');
  return (neg ? '−$' : '$') + d + (whole ? '' : '.' + String(a % 100).padStart(2, '0'));
}
const iso = s => { const [y, m, d] = s.split('-').map(Number); return new Date(y, m - 1, d); };
const day = (d, opt) => d.toLocaleDateString('en-AU', opt || { weekday: 'short', day: 'numeric', month: 'short' });
const addDays = (d, n) => new Date(d.getFullYear(), d.getMonth(), d.getDate() + n);
const addMonths = (d, n) => new Date(d.getFullYear(), d.getMonth() + n, d.getDate());

function leaves(it) { return it.children ? it.children.flatMap(leaves) : [it]; }
function allItems() { return GROUPS.flatMap(g => g.items); }
function find(id) { for (const it of allItems()) { if (it.id === id) return it; for (const c of it.children || []) if (c.id === id) return c; } }
function annual(it) {
  if (it.kind === 'weekly') return it.perWeek * 52;
  if (it.kind === 'fortnightly') return it.perFortnight * 26;
  if (it.kind === 'bill') return Math.round(it.amount * 12 / it.everyMonths);
  return (it.perMonth || 0) * 12;
}
/* Plan: annualise, then divide. Now: the real current period. */
function planNeed(it, scale) { return Math.round(annual(it) / DIVISOR[scale]); }
function nowFactor(scale) { return { week: 1 / WEEKS_IN_MONTH, fortnight: 2 / WEEKS_IN_MONTH, month: 1, year: 12 }[scale]; }
function nowNeed(it, scale) {
  if (scale === 'year') return annual(it);
  if (it.kind === 'weekly') return it.perWeek * { week: 1, fortnight: 2, month: WEEKS_IN_MONTH }[scale];
  if (it.kind === 'fortnightly') return Math.ceil(it.perFortnight * { week: 1, fortnight: 2, month: WEEKS_IN_MONTH }[scale] / 2);
  return Math.round(it.need * nowFactor(scale));
}
function figures(it) {
  const ls = leaves(it), sum = f => ls.reduce((t, l) => t + f(l), 0);
  const sf = { week: 0.3, fortnight: 0.55, month: 1, year: 11.4 }[state.scale];
  return {
    plan: sum(l => planNeed(l, state.scale)),
    need: sum(l => nowNeed(l, state.scale)),
    allocated: sum(l => Math.round(l.allocated * nowFactor(state.scale))),
    spent: sum(l => Math.round(l.spent * sf)),
    available: sum(l => l.available),
    monthNeed: sum(l => l.need), monthAllocated: sum(l => l.allocated),
  };
}
function status(it) {
  const f = figures(it);
  if (f.available < 0) return 'over';
  if (f.monthAllocated < f.monthNeed) return 'short';
  return 'ok';
}
const STATUS_TEXT = { over: 'Overspent', short: 'Short this month', ok: 'Covered' };
function cadence(it) {
  if (it.children) return it.children.length + ' line items';
  if (it.kind === 'weekly') return fmt(it.perWeek, true) + ' a week';
  if (it.kind === 'fortnightly') return fmt(it.perFortnight, true) + ' a fortnight';
  if (it.kind === 'monthly') return fmt(it.perMonth, true) + ' a month';
  if (it.kind === 'system') return it.perMonth ? fmt(it.perMonth, true) + ' a month' : 'Fills from card spending';
  const every = { 1: 'every month', 2: 'every 2 months', 3: 'every 3 months', 6: 'every 6 months', 12: 'every year' }[it.everyMonths];
  return fmt(it.amount) + ' ' + every;
}
function dueText(it) { return it.due ? 'Due ' + day(iso(it.due)) : ''; }
function planIncome(scale) { return Math.round(PAYS.reduce((t, p) => t + p.amount * p.perYear, 0) / DIVISOR[scale]); }
function planCosts(scale) { return GROUPS.flatMap(g => g.items).flatMap(leaves).reduce((t, l) => t + planNeed(l, scale), 0); }
function fundedUntil() { return addDays(TODAY, FUNDED_WEEKS * 7); }

/* Amount entry with sums: "+23.15" adds to what is there, "-10" takes away, "*2" doubles, "450" or "400+50" sets it.
   Mock-up only: the real client parses to integer cents without floating point. */
function applyEntry(text, currentCents) {
  let t = String(text).replace(/[$,\s]/g, '').replace(/^=/, '');
  if (!t || !/^[\d.+\-*\/()]+$/.test(t)) return null;
  if (/^[+\-*\/]/.test(t)) t = '(' + (currentCents / 100) + ')' + t;
  try { const v = Function('"use strict";return (' + t + ')')(); return Number.isFinite(v) ? Math.round(v * 100) : null; } catch (e) { return null; }
}

function toast(msg) {
  let t = $('#toast'); if (!t) { t = document.createElement('div'); t.id = 'toast'; t.setAttribute('role', 'status'); document.body.appendChild(t); }
  t.textContent = msg; t.classList.add('show'); clearTimeout(toast.h); toast.h = setTimeout(() => t.classList.remove('show'), 2200);
}

/* ---------- budgets: an instance can hold several (SPEC 4.10) ---------- */
/* The mock-up has one set of invented figures, so every budget shows the same numbers; only the name changes. */
let BUDGETS = [
  { id: 'home', name: 'Household', weekday: 'Friday' },
  { id: 'test', name: 'Trying things out', weekday: 'Thursday' },
];
const budgetMenu = { open: null };   /* null, or where the open menu is: 'side' or 'page' */
function currentBudget() {
  let id = null; try { id = localStorage.getItem('mock-budget'); } catch (e) {}
  const mine = myBudgets();
  return mine.find(b => b.id === id) || mine[0] || null;
}
function chooseBudget(id) { try { localStorage.setItem('mock-budget', id); } catch (e) {} }
/* Who the mock-up is viewed as. Settings and Budget settings have a mock-only switch for it. */
/* admin: Alex. member: Jordan, who can edit Household and only view Trying things out. viewer: Morgan, a financial planner
   who can only view Household (proposed 20 December 2026, for the owner to approve). ?as= on any page chooses, kept for every page. */
function mockWho() { try { const v = localStorage.getItem('mock-viewer'); return MOCK_WHO.includes(v) ? v : 'admin'; } catch (e) { return 'admin'; } }
/* View only is a member's access to one budget, not a role: a person who only views is a member in every other way. */
const mockViewer = () => mockWho() === 'admin' ? 'admin' : 'member';
/* The app takes this from the server, with the budget (GET /budgets). The server refuses every write; leaving the controls
   out is a courtesy. */
function viewOnly() { const b = currentBudget(); return mockWho() === 'viewer' || (mockWho() === 'member' && !!b && b.id === 'test'); }
const myBudgets = () => mockWho() === 'viewer' ? BUDGETS.filter(b => b.id === 'home') : BUDGETS;
function setMockViewer(v) { try { localStorage.setItem('mock-viewer', v); } catch (e) {} }

/* The wordmark. When the name begins with D the mark stands in for that letter; any other name is plain text. */
function wordmarkHtml(name) {
  if (!/^d/i.test(name)) return esc(name);
  /* As the client draws it: the mark and the rest of the name are hidden from screen readers, which read the whole name. */
  return `<span class="wm"><svg class="wm-d" viewBox="12 11 40 42" aria-hidden="true"><rect x="13" y="12" width="9.5" height="40" rx="4.75" fill="currentColor"/><path d="M30 13.5A18.5 18.5 0 0 1 30 50.5" fill="none" stroke="currentColor" stroke-opacity=".6" stroke-width="9.5"/><path d="M30 13.5A18.5 18.5 0 0 1 44.17 43.89" fill="none" stroke="currentColor" stroke-width="9.5"/><circle cx="31" cy="32" r="5" fill="currentColor"/></svg><span aria-hidden="true">${esc(name.slice(1))}</span><span class="sr-only">${esc(name)}</span></span>`;
}

/* ---------- shared chrome ---------- */
function navHtml(active) {
  const links = [['budget.html', 'Budget'], ['register.html', 'Accounts'], ['loan-simulator.html', 'Loan simulator'], ['reports.html', 'Reports'], ['index.html', 'All mock-ups'], ['settings.html', 'Settings'], ['login.html', 'Sign out']];
  return `<header class="nav"><a class="brand" href="index.html">${wordmarkHtml(APP_NAME)}</a><nav>${links.map(([h, t]) =>
    `<a href="${h}"${t === 'Settings' ? ' class="right"' : ''}${t === active ? ' aria-current="page"' : ''}>${t}</a>`).join('')}</nav><span class="fake">${viewOnly() ? `Mock-up, as ${mockWho() === 'viewer' ? 'Morgan' : 'Jordan'}. <a href="?as=admin" style="color:inherit">Back to administrator</a>` : 'Mock-up, invented figures'}</span></header>`;
}

/* The budget menu (SPEC 4.10): the current budget's name at the top of the side panel, on every page that has the
   panel. It opens a menu: this budget's settings, then its Categories, Income and Payees, each a window over the page
   (assets/windows.js, owner 2 December 2026), the other budgets to switch to, and for an administrator
   New budget. Where the side panel is not beside the page (a phone, or the budget page on a narrow screen) the same
   menu sits at the top of the page instead: `where` is 'side' or 'page', and the stylesheet shows one of the two. */
function budgetMenuHtml(where) {
  const cur = currentBudget();
  if (!cur) return '';
  const open = budgetMenu.open === where, id = 'bm-' + where;
  const page = location.pathname.split('/').pop();
  /* Switching goes to the same page of the other budget: Budget settings to its Budget settings, anything else to its Budget page. */
  const switchTo = page === 'budget-settings.html' ? 'budget-settings.html' : 'budget.html';
  const others = myBudgets().filter(b => b.id !== cur.id), view = viewOnly();
  /* View only: the tag beside the name is the one thing that says so, on every page. The menu keeps only the other budgets;
     with none, the name is plain text. */
  const viewTag = view ? '<span class="tag viewtag">View only</span>' : '';
  /* Phone version (SPEC 4.44), last: this browser's choice from now on, and it opens the phone version. Only on a phone's screen (a touch
     screen of phone width, which the stylesheet also checks); any other has This device in Settings. With nothing else to
     offer (view only, one budget), the menu holds it alone, so a phone on the website can always go back. */
  const phone = matchMedia('(max-width: 760px) and (pointer: coarse)').matches, alone = view && !others.length;
  if (alone && !phone) return `<div class="budgetpick"><p class="budgetname plain"><span>${esc(cur.name)}</span>${viewTag}</p></div>`;
  const menu = !open ? '' : `<div class="budgetmenu" id="${id}">
      ${view ? '' : `<div role="group" aria-labelledby="${id}-this"><h3 id="${id}-this">This budget</h3>
        <a href="budget-settings.html">Budget settings</a>
        <button type="button" class="bmwin" data-win-open="accounts" aria-haspopup="dialog">Accounts</button><button type="button" class="bmwin" data-win-open="categories" aria-haspopup="dialog">Categories</button><button type="button" class="bmwin" data-win-open="income" aria-haspopup="dialog">Income</button><button type="button" class="bmwin" data-win-open="payees" aria-haspopup="dialog">Payees</button>
        <a href="budget.html?open">Getting started</a></div>`}
      ${others.length ? `<div role="group" aria-labelledby="${id}-switch"><h3 id="${id}-switch">Switch to</h3>${others.map(b =>
        `<a href="${switchTo}" data-budget-go="${b.id}">${esc(b.name)}</a>`).join('')}</div>` : ''}
      ${mockViewer() === 'admin' ? `<div class="bmfoot"><a href="settings.html#budget-new">New budget</a></div>` : ''}
      ${phone ? `<div class="${alone ? 'bmphone' : 'bmfoot bmphone'}"><a href="phone/index.html" data-phone-version>Phone version</a></div>` : ''}</div>`;
  return `<div class="budgetpick"><button type="button" class="budgetname" id="${id}-btn" aria-expanded="${open}" aria-controls="${id}" data-budget-menu="${where}"
      aria-label="${esc(cur.name)}${view ? ', view only' : ''}: budget menu"><span>${esc(cur.name)}</span>${viewTag}<span aria-hidden="true">▾</span></button>${menu}</div>`;
}
document.addEventListener('click', e => { if (e.target.closest && e.target.closest('[data-phone-version]')) { try { localStorage.setItem('phone-site', 'phone'); } catch { /* nothing kept */ } } });
/* The copy of the menu that sits at the top of the page content. */
const budgetBarHtml = () => `<div class="budgetbar">${budgetMenuHtml('page')}</div>`;
document.addEventListener('click', e => {
  const btn = e.target.closest('[data-budget-menu]'), go = e.target.closest('[data-budget-go]'), inMenu = e.target.closest('.budgetmenu');
  if (go) chooseBudget(go.dataset.budgetGo);
  if (inMenu) { budgetMenu.open = null; if (e.target.closest('[data-win-open]') && typeof render === 'function') render(); return; /* a link goes on to its page; a window opens over this one */ }
  if (btn) budgetMenu.open = budgetMenu.open === btn.dataset.budgetMenu ? null : btn.dataset.budgetMenu;
  else if (budgetMenu.open) budgetMenu.open = null;
  else return;
  if (typeof render === 'function') render();
  if (budgetMenu.open) { const first = $('#bm-' + budgetMenu.open + ' a'); if (first) first.focus(); }
}, true);
document.addEventListener('keydown', e => {
  if (e.key !== 'Escape' || !budgetMenu.open) return;
  const where = budgetMenu.open; budgetMenu.open = null; e.stopPropagation();
  if (typeof render === 'function') render();
  const b = $('#bm-' + where + '-btn'); if (b) b.focus();
}, true);

/* Which category groups are collapsed, remembered for each budget. Display only: no figure changes. */
const groupsKey = () => 'mock-groups:' + (currentBudget() || { id: 'none' }).id;
function groupsShut() { try { return JSON.parse(localStorage.getItem(groupsKey()) || '[]'); } catch (e) { return []; } }
const groupShut = id => groupsShut().includes(id);
function toggleGroup(id) {
  const shut = groupsShut(), next = shut.includes(id) ? shut.filter(x => x !== id) : [...shut, id];
  try { localStorage.setItem(groupsKey(), JSON.stringify(next)); } catch (e) {}
}
/* The button on a group's heading row that hides or shows its categories. */
function groupTwist(g) {
  const open = !groupShut(g.id);
  return `<button class="twist" data-gtwist="${g.id}" aria-expanded="${open}" aria-label="${open ? 'Hide' : 'Show'} categories in ${esc(g.name)}">${open ? '▾' : '▸'}</button>`;
}
/* ---------- showing a password (SPEC 4.44) ---------- */
/* Every box a person types a password into is drawn by pwInput, with an eye at its right edge: a real button named Show
   password or Hide password, aria-pressed. A press with a pointer keeps the focus in the box (its mousedown is prevented),
   each box has its own, and a box starts hidden whenever it is drawn afresh. The pasted secrets (the YNAB token, the single
   sign-on client secret) keep no eye. */
const EYE_ICON = '<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path d="M1.5 8S3.9 3.5 8 3.5 14.5 8 14.5 8 12.1 12.5 8 12.5 1.5 8 1.5 8z" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round"/><circle cx="8" cy="8" r="2" fill="none" stroke="currentColor" stroke-width="1.5"/></svg>';
const EYE_OFF_ICON = '<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path d="M1.5 8S3.9 3.5 8 3.5 14.5 8 14.5 8 12.1 12.5 8 12.5 1.5 8 1.5 8z" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round"/><circle cx="8" cy="8" r="2" fill="none" stroke="currentColor" stroke-width="1.5"/><path d="M2.5 2.5l11 11" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round"/></svg>';
const pwInput = attrs => `<span class="pwbox"><input type="password" ${attrs}><button type="button" class="pweye" aria-label="Show password" title="Show password" aria-pressed="false">${EYE_ICON}</button></span>`;
document.addEventListener('mousedown', e => { if (e.target.closest && e.target.closest('.pweye')) e.preventDefault(); });
document.addEventListener('click', e => {
  const eye = e.target.closest && e.target.closest('.pweye'); if (!eye) return;
  const box = eye.parentElement.querySelector('input'), show = box.type === 'password', name = show ? 'Hide password' : 'Show password';
  box.type = show ? 'text' : 'password';
  eye.setAttribute('aria-pressed', String(show)); eye.setAttribute('aria-label', name); eye.title = name;
  eye.innerHTML = show ? EYE_OFF_ICON : EYE_ICON;
});

/* ---------- the six-digit code (SPEC 4.45) ---------- */
/* Six drawn boxes under ONE real input, never six inputs: so a paste, a password manager, a phone's own filling in, Backspace
   and a screen reader all work as in any box. The drawn boxes are hidden from a screen reader; the next one to fill is lit
   while the input has the focus. Anything but a digit is dropped, and the caret stays at the end. */
const digitsOf = text => text.replace(/\D/g, '').slice(0, 6);
const codeCells = text => Array.from({ length: 6 }, (_, i) => `<i class="${i === Math.min(text.length, 5) ? 'on' : ''}">${text[i] || ''}</i>`).join('');
const codeInput = (attrs, value = '') => `<span class="code6"><input type="text" inputmode="numeric" autocomplete="one-time-code" value="${digitsOf(value)}" ${attrs}><span class="cells" aria-hidden="true">${codeCells(digitsOf(value))}</span></span>`;
/* A backup code has letters, so it is typed in one plain box. */
const backupInput = (attrs, value = '') => `<input type="text" class="codebox" autocomplete="off" autocapitalize="none" spellcheck="false" maxlength="24" value="${value}" ${attrs}>`;
document.addEventListener('input', e => {
  if (!e.target.matches || !e.target.matches('.code6 > input')) return;
  const typed = digitsOf(e.target.value);
  if (typed !== e.target.value) e.target.value = typed;
  e.target.nextElementSibling.innerHTML = codeCells(typed);
}, true);
document.addEventListener('selectionchange', () => {
  const box = document.activeElement; if (!box || !box.matches('.code6 > input')) return;
  const end = box.value.length; if (box.selectionStart !== end && box.selectionStart === box.selectionEnd) box.setSelectionRange(end, end);
});

/* ---------- accounts side panel: grouped, collapsible, with add and edit ---------- */
const ACCT_GROUPS = [['cash', 'Cash'], ['credit', 'Credit cards'], ['loan', 'Loans'], ['tracking', 'Tracking'], ['closed', 'Closed']];
const acctOpen = { cash: true, credit: true, loan: true, tracking: true, closed: false };
const PENCIL = '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path d="M3 13l.6-2.9L11 2.7l2.3 2.3-7.4 7.4L3 13z" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linejoin="round"/></svg>';
/* A small dot beside an account with transactions waiting for the person. A collapsed group shows it on its heading.
   The dot is not read itself: its words are the link's or heading's description, so their names stay just the name. */
const attText = n => `${n} transaction${n === 1 ? '' : 's'} to approve or categorise`;
const GROUP_ATT = 'Holds transactions to approve or categorise';
/* A stopped bank feed (SPEC 4.18) turns the same dot red, in the same place (owner, 7 December 2026): one dot, red when the
   feed stopped, teal when there are only rows waiting. Both descriptions are kept, so a screen reader hears both. */
const attDot = (label, stop) => `<span class="att${stop ? ' stop' : ''}" aria-hidden="true" title="${label}"></span>`;
const attNote = (id, label) => `<span id="${id}" class="sr-only">${label}</span>`;
const feedText = () => mockViewer() === 'admin' ? FEED_STOPPED_TEXT : `${FEED_STOPPED_TEXT}. ${FEED_PAUSED}`;
/* The strip at the top of an account's page while its bank feed has stopped (owner, 9 December 2026): an administrator gets
   the server's words and a button to the account's dialog, a member that an admin can fix it. It cannot be dismissed, and
   a closed account has none (its dialog has no Bank feed box). */
function feedBannerHtml(id) {
  const a = ACCOUNTS.find(x => x.id === id);
  if (!feedStopped(a) || a.closed) return '';
  return `<div class="failbox feedstop" role="status">` + (mockViewer() === 'admin'
    ? `<span><b>${FEED_STOPPED_TEXT}.</b> ${esc(FEED_WORDS[a.feed])}</span><button type="button" class="btn ghost" data-feed-fix="${id}">Fix…</button>`
    : `<span>This account’s bank feed has stopped. ${FEED_PAUSED}</span>`) + `</div>`;
}
function accountsHtml(activeId) {
  const groups = ACCT_GROUPS.map(([g, label]) => {
    const list = ACCOUNTS.filter(a => g === 'closed' ? a.closed : !a.closed && a.group === g);
    if (!list.length) return '';
    const total = list.reduce((t, a) => t + a.balance, 0), open = acctOpen[g];
    /* The teal dot is a job to do, so a person who only views has none. A stopped feed's red one stays: the figures may be old. */
    const waits = !viewOnly() && !open && list.some(a => a.attention);
    /* A collapsed group shows a stopped feed on its heading too: the same dot, red. */
    const stops = !open && list.some(feedStopped);
    const gDesc = [stops ? `feed-g-${g}` : '', waits ? `att-g-${g}` : ''].filter(Boolean).join(' ');
    return `<button class="grp" data-grp="${g}" aria-expanded="${open}"${gDesc ? ` aria-describedby="${gDesc}"` : ''}><span>${open ? '▾' : '▸'} ${label}${waits || stops ? attDot([stops ? GROUP_FEED : '', waits ? GROUP_ATT : ''].filter(Boolean).join('. '), stops) : ''}</span>${g === 'closed' ? '' : `<b class="${total < 0 ? 'neg' : ''}">${fmt(total)}</b>`}</button>${waits ? attNote(`att-g-${g}`, GROUP_ATT) : ''}${stops ? attNote(`feed-g-${g}`, GROUP_FEED) : ''}` +
      (open ? list.map(real => {
        const view = viewOnly(), a = view ? { ...real, attention: 0 } : real;
        const stop = feedStopped(a), desc = [stop ? `feed-a-${a.id}` : '', a.attention ? `att-a-${a.id}` : ''].filter(Boolean).join(' ');
        const title = [stop ? feedText() : '', a.attention ? attText(a.attention) : ''].filter(Boolean).join('. ');
        return `<div class="acct${a.id === activeId ? ' on' : ''}" data-acct-row="${a.id}"><a href="${a.group === 'tracking' ? `tracking.html?acct=${a.id}` : 'register.html'}"${a.id === activeId ? ' aria-current="page"' : ''} draggable="false"${view ? (desc ? ` aria-describedby="${desc}"` : '') : ` aria-haspopup="dialog" aria-describedby="${desc ? desc + ' ' : ''}acct-menu-hint"`}>${title ? attDot(title, stop) : ''}<span class="nm">${esc(a.name)}</span></a>${stop ? attNote(`feed-a-${a.id}`, feedText()) : ''}${a.attention ? attNote(`att-a-${a.id}`, attText(a.attention)) : ''}${view ? '' : `<button class="pen" tabindex="-1" aria-label="Edit ${esc(a.name)}"${title ? ` title="${title}"` : ''}>${PENCIL}</button>`}<b class="${a.balance < 0 ? 'neg' : ''}">${fmt(a.balance)}</b></div>`;
      }).join('') : '');
  }).join('');
  /* All accounts (owner, 2 December 2026): one register across every open account, the first row under the heading, above the
     groups. No figure: a sum of cash, cards, loans and tracking reads as nothing in particular. No dot (owner, 4 December 2026): each account that waits has its own. */
  const allOn = activeId === 'all';
  const all = `<div class="acct all${allOn ? ' on' : ''}"><a href="all-accounts.html"${allOn ? ' aria-current="page"' : ''}><span class="nm">All accounts</span></a></div>`;
  /* The running version (owner, 5 December 2026), at the panel's foot: the app reads it from the server
     (GET /api/version, SPEC 4.16); nothing else is said about it. */
  return `<div class="acct-list${viewOnly() ? ' viewing' : ''}"><div class="panelgrip" role="separator" aria-orientation="vertical" tabindex="0" aria-label="Resize the accounts panel" aria-controls="accounts-panel" ${gripAttrs(GRIPS.panel)} data-grip="--panel-w"></div>${budgetMenuHtml('side')}${viewOnly() ? '' : attNote('acct-menu-hint', 'Right-click, long-press or press Shift+F10 to edit the account')}<div class="acct-scroll"><h2>Accounts</h2>${all}${groups}${viewOnly() ? '' : '<button class="btn ghost addacct" data-acct-add="1">+ Add account</button>'}</div>${panelFootHtml()}</div>`;
}

/* The add and edit window. form: null, or the account being added or edited. */
let acctForm = null;
const KIND_OPTS = [['cash', 'Everyday, savings or offset', 'In the budget'], ['credit', 'Credit card', 'In the budget'], ['loan', 'Home loan or personal loan', 'In the budget'],
  ['Property', 'Property', 'Tracking only'], ['Super', 'Super', 'Tracking only'], ['Investment', 'Shares or investments', 'Tracking only'], ['Other', 'Other', 'Tracking only']];
const kindOf = a => a.group === 'tracking' ? a.sub : a.group;
/* The Bank feed box (SPEC 4.18, 4.22): administrators only, open accounts only: cash accounts, cards, and a loan that already
   exists (a new loan is added first, then linked from its own dialog). Never a tracking account.
   f.feedPick: '' (None) or a bank account id. f.feedMock picks what the invented server answers (mock only):
   list (two bank accounts), loading (the list is still on its way), empty (none yet), connected (back from openfeed, connected), declined (back from openfeed,
   refused), notsetup (Connect a bank… refused) or nobalance (the chosen account's balance not given). */
const takesFeed = f => mockViewer() === 'admin' && (f.group === 'cash' || f.group === 'credit' || (f.group === 'loan' && !!f.id)) && !f.closed;
const feedChosen = f => takesFeed(f) && f.feedPick && f.feedPick !== f.feedLink ? BANK_ACCOUNTS.find(b => b.bankAccountId === f.feedPick) : null;
const isoDay = s => iso(s).toLocaleDateString('en-AU', { day: 'numeric', month: 'short', year: 'numeric' });
function feedBoxHtml(f) {
  if (!takesFeed(f)) return '';
  const mode = f.feedMock || 'list', isNew = !f.id;
  const own = f.feedLink ? LINKED_BANK_ACCOUNTS.find(b => b.bankAccountId === f.feedLink) : null;
  /* A link whose bank account is no longer shared can be pointed at another bank account; a working link only stopped. */
  const lost = own && f.feed === 'noLongerShared';
  const listed = (own && !lost) || ['loading', 'empty', 'declined', 'notsetup'].includes(mode) ? [] : BANK_ACCOUNTS;
  const opt = (v, text) => `<option value="${v}" ${v === (f.feedPick || '') ? 'selected' : ''}>${esc(text)}</option>`;
  const options = own && !lost ? opt(own.bankAccountId, bankLabel(own)) + opt('', 'None')
    : (own ? opt(own.bankAccountId, bankLabel(own) + ' (no longer shared)') : '') + opt('', 'None') + (mode === 'loading' ? '<option disabled>Loading bank accounts, please wait…</option>' : '') + listed.map(b => opt(b.bankAccountId, bankLabel(b))).join('') + opt('connect', 'Connect a bank…');
  const notice = mode === 'connected' ? `<div class="okbox" role="status">${BANK_FEED_CONNECTED}</div>`
    : mode === 'declined' ? `<div class="failbox" role="alert">${BANK_FEED_ERRORS.declined}</div>` : '';
  const b = feedChosen(f);
  let below = '';
  if (lost && f.feedPick === f.feedLink) below = `<p class="note">This account is no longer shared. Choose another bank account, connect the bank again, or choose None to stop the feed.</p>`;
  else if (own && f.feedPick === f.feedLink) below = feedStateHtml(f);
  else if (own && !f.feedPick) below = `<p class="note">Saving stops this account's bank feed. The transactions it brought in stay.</p>`;
  else if (b) {
    const unavailable = mode === 'nobalance';
    const figs = unavailable ? `<p class="note">The bank did not give a balance for this account just now.</p>`
      : `<dl class="feedfigs"><div><dt>Current balance</dt><dd>${fmt(b.currentCents)}</dd></div><div><dt>Available</dt><dd>${fmt(b.availableCents)}</dd></div>${b.limitCents === null ? '' : `<div><dt>Limit</dt><dd>${fmt(b.limitCents)}</dd></div>`}</dl>
         <small>Read ${b.balanceReadAt}.</small>`;
    const opening = isNew || !f.hasTxns
      ? 'The starting balance comes from the bank, dated the day before the start date.'
      : 'No starting balance is added; a reconcile settles any difference. '
        + (f.group === 'loan' ? "Choose a date after your last transaction here, or the bank's will show twice." : 'Transactions typed here that the bank also sends will show twice.');
    below = `<div>${figs}</div>
      <div class="field sm"><label for="af-feedStart">Start date</label><input id="af-feedStart" type="date" data-af="feedStart" value="${esc(f.feedStart || '2026-12-01')}">
        <small>Transactions the bank posted from this date come in, waiting for approval.</small></div>
      <p class="note">${opening}</p>`;
  } else if (!listed.length && !own && mode !== 'loading') below = `<p class="note">No bank accounts to choose yet. Connect a bank to list its accounts.</p>`;
  const mocks = [['list', 'Two bank accounts'], ['loading', 'Loading'], ['empty', 'None yet'], ['connected', 'Back: connected'], ['declined', 'Back: refused'], ['notsetup', 'Not set up'], ['nobalance', 'No balance']];
  /* Mock only, so styled inline: nothing here is ported. */
  const mockLine = own ? (f.id === 'everyday' ? feedStateMockLine() : '') : `<div class="setting later" style="padding:10px 0 0">Mock only, what the server answers: <span class="seg" role="group" aria-label="What the server answers" style="flex-wrap:wrap;margin-top:4px">${mocks.map(([v, t]) =>
    `<button type="button" data-af-go="mock:${v}" aria-pressed="${v === mode}" style="white-space:nowrap;padding:3px 9px;font-size:calc(13px * var(--type-scale))">${t}</button>`).join('')}</span></div>`;
  return `<fieldset class="feedbox"><legend>Bank feed</legend>${notice}
    <div class="field sm"><label for="af-feedPick">Bank account</label><select id="af-feedPick" data-af="feedPick">${options}</select></div>
    ${f.feedErr ? `<p class="err" role="alert">${esc(f.feedErr)}</p>` : ''}${below}${mockLine}</fieldset>`;
}
/* An existing link's state, the bank's figures and the last sync, with one action for each state (SPEC 4.18): Reconnect, a link to
   openfeed to top up, or (no longer shared) choosing another bank account in the box above; Sync now while it can run. */
function feedStateHtml(f) {
  const d = FEED_DETAIL[f.feedLink], state = f.feed || 'working', words = FEED_WORDS[state], stopped = state !== 'working';
  /* Not updating is temporary trouble the next run may clear: amber. Everything else that is not working: red. */
  const line = !stopped ? `<span class="pill on">${esc(words)}</span>` : `<div class="${state === 'notUpdating' ? 'warnbox' : 'failbox'}" role="status">${esc(words)}</div>`;
  const action = { reconnectNeeded: `<button type="button" class="btn blue sm" data-af-go="reconnect">Reconnect</button>`, sharingStopped: `<button type="button" class="btn blue sm" data-af-go="reconnect">Reconnect</button>`,
    creditsOut: `<a class="btn blue sm" href="https://app.openfeed.au/" target="_blank" rel="noopener">Top up at openfeed</a>` }[state] || '';
  const sync = state === 'working' || state === 'notUpdating' ? `<button type="button" class="btn ghost sm" data-af-go="sync">Sync now</button>` : '';
  return `<div>${line}</div>
    <dl class="feedfigs"><div><dt>Bank's current balance</dt><dd>${fmt(d.currentCents)}</dd></div><div><dt>Available</dt><dd>${fmt(d.availableCents)}</dd></div>${d.limitCents === null ? '' : `<div><dt>Limit</dt><dd>${fmt(d.limitCents)}</dd></div>`}</dl>
    <p class="note">Last synced ${d.lastSyncAt}.</p>
    ${feedBusyShown ? `<p class="err" role="alert">This bank feed is already being updated.</p>` : ''}
    ${action || sync ? `<div class="btnrow" style="margin:0">${action}${sync}</div>` : ''}`;
}
/* Mock only, so styled inline: Everyday's state, which the side panel's dot follows on every page. */
function feedStateMockLine() {
  const states = [['working', 'Working'], ['busy', 'Already updating'], ['reconnectNeeded', 'Reconnect needed'], ['sharingStopped', 'Sharing stopped'], ['creditsOut', 'Credits ran out'],
    ['notUpdating', 'Not updating'], ['noLongerShared', 'No longer shared']];
  return `<div class="setting later" style="padding:10px 0 0">Mock only, this feed's state: <span class="seg" role="group" aria-label="This feed's state" style="flex-wrap:wrap;margin-top:4px">${states.map(([v, t]) =>
    `<button type="button" data-af-go="feed:${v}" aria-pressed="${v === mockFeed()}" style="white-space:nowrap;padding:3px 9px;font-size:calc(13px * var(--type-scale))">${t}</button>`).join('')}</span></div>`;
}
function acctFormHtml() {
  const f = acctForm; if (!f) return '';
  const isNew = !f.id, kind = kindOf(f), locked = !isNew && f.hasTxns;
  /* A tracking account stays tracking (SPEC 4.29, owner 21 December 2026): only the tracking kinds are offered. */
  const tracked = !isNew && (ACCOUNTS.find(a => a.id === f.id) || {}).group === 'tracking';
  const inp = (key, label, attrs = '') => `<div class="field sm"><label for="af-${key}">${label}</label><input id="af-${key}" data-af="${key}" value="${esc(f[key] || '')}" ${attrs}></div>`;
  const sections = (tracked ? ['Tracking only'] : ['In the budget', 'Tracking only']).map(sec => `<optgroup label="${sec}">${KIND_OPTS.filter(k => k[2] === sec).map(k => `<option value="${k[0]}" ${k[0] === kind ? 'selected' : ''}>${k[1]}</option>`).join('')}</optgroup>`).join('');
  const amountLabel = { cash: 'Balance today', credit: 'Amount owing today', loan: 'Amount owing today' }[f.group] || 'Value today';
  /* A new account with a bank account chosen takes its starting balance from the bank, so it asks for none. */
  const opening = isNew && feedChosen(f) ? ''
    : isNew
    ? `<div class="two">${inp('amount', amountLabel, 'inputmode="decimal" placeholder="0.00"')}${inp('asAt', 'As at', 'type="date"')}</div>
       <p class="note">${f.group === 'tracking' ? 'Saved as the first valuation. Never part of the budget.' : 'Saved as a starting transaction on that date.'}</p>`
    : `<p class="note">${f.group === 'tracking' ? `Valued at ${fmt(f.balance)}. Add a new valuation from the account page.` : `Balance ${fmt(f.balance)}. ${infoTipHtml('tip-af-balance', 'About the balance', ["It comes from the account's transactions, so it is not edited here."])} If it is wrong, reconcile the account.`}</p>`;
  const extra = f.group === 'credit' ? (isNew ? '<p class="note">Creates a payment category in the budget, named after the card.</p>' : '')
    : f.group === 'loan' ? `<div class="two">${inp('rate', 'Interest rate, % a year', 'inputmode="decimal" placeholder="0.00"')}${isNew ? '' : inp('rateFrom', 'Rate applies from', 'type="date"')}</div>
        <div class="two">${inp('repay', 'Repayment', 'inputmode="decimal" placeholder="0.00"')}
          <div class="field sm"><label for="af-every">How often</label><select id="af-every" data-af="every">${['Weekly', 'Fortnightly', 'Monthly'].map(o => `<option ${o === (f.every || 'Monthly') ? 'selected' : ''}>${o}</option>`).join('')}</select></div></div>
        <div class="two">${inp('nextDue', 'Next repayment', 'type="date"')}
          <div class="field sm"><label for="af-offset">Linked offset account</label><select id="af-offset" data-af="offset"><option value="">None</option>${ACCOUNTS.filter(a => a.group === 'cash' && !a.closed).map(a => `<option value="${a.id}" ${a.id === f.offset ? 'selected' : ''}>${esc(a.name)}</option>`).join('')}</select></div></div>
        <p class="note">${isNew ? 'Creates a payment category in the budget.' : 'Has a payment category in the budget. Changing the rate keeps the old rate for earlier repayments.'}</p>`
    : '';
  const closeBtn = isNew ? '' : f.closed ? `<button class="btn ghost" data-af-go="reopen">Reopen account</button>`
    : `<button class="btn ghost" data-af-go="close" ${f.balance ? 'disabled' : ''}>Close account</button>`;
  return `<div class="veil"><div class="dialog" role="dialog" aria-modal="true" aria-label="${isNew ? 'Add an account' : 'Edit ' + esc(f.name)}">
    <h2>${isNew ? 'Add an account' : 'Edit account'}</h2>
    ${inp('name', 'Name', 'placeholder="For example, Everyday"')}
    <div class="field sm"><label for="af-kind">Kind of account</label><select id="af-kind" data-af="kind" ${locked ? 'disabled' : ''}>${sections}</select></div>
    ${tracked ? '<p class="note">A tracking account stays a tracking account. To make it another kind, close it and add a new account.</p>'
      : locked ? '<p class="note">The kind cannot change once the account has transactions.</p>' : ''}
    ${opening}${extra}${feedBoxHtml(f)}
    ${!isNew && f.balance && !f.closed ? '<p class="note">Close account needs a zero balance.</p>' : ''}
    <div class="btnrow"><button class="btn blue" data-af-go="save">${isNew ? 'Add account' : 'Save changes'}</button><button class="btn ghost" data-af-go="cancel">Cancel</button><span style="margin-left:auto">${closeBtn}</span></div>
  </div></div>`;
}
/* Opened from the Accounts window (SPEC 4.32): the dialog draws over it, and on closing the window shows the list again and the
   focus goes back to the Edit… or Add account pressed. */
let acctFormBack = null;
function drawAcctForm(focus) {
  let m = $('#modal');
  if (!acctForm && acctFormBack) { const back = acctFormBack; acctFormBack = null; setTimeout(() => { if (typeof window.winRedraw === 'function') window.winRedraw(back); }); }
  if (m) document.body.appendChild(m);
  if (!m) {
    m = document.createElement('div'); m.id = 'modal'; document.body.appendChild(m);
    /* Keep clicks and keys inside the window away from the page behind it. */
    m.addEventListener('keydown', e => { e.stopPropagation(); if (e.key === 'Escape') { acctForm = null; drawAcctForm(); } if (e.key === 'Enter' && e.target.matches('input')) acctGo('save'); });
    m.addEventListener('click', e => { e.stopPropagation(); const g = e.target.closest('[data-af-go]'); if (g) acctGo(g.dataset.afGo); else if (e.target.classList.contains('veil')) { acctForm = null; drawAcctForm(); } });
    m.addEventListener('change', e => { const k = e.target.dataset.af; if (!k) return;
      if (k === 'kind') { const v = e.target.value; if (['cash', 'credit', 'loan'].includes(v)) { acctForm.group = v; acctForm.sub = null; } else { acctForm.group = 'tracking'; acctForm.sub = v; } drawAcctForm(); }
      else if (k === 'feedPick') { feedPicked(e.target.value); drawAcctForm(); $('#af-feedPick').focus(); }
      else acctForm[k] = e.target.value; });
    m.addEventListener('input', e => { const k = e.target.dataset.af; if (k && k !== 'kind') acctForm[k] = e.target.value; });
  }
  m.innerHTML = acctFormHtml();
  if (acctForm && focus) $('#af-name').focus();
}
/* Connect a bank… starts Connect (POST /bank-feed/connect with returnTo this page) and goes to openfeed; on return the
   dialog opens again with the answer. The mock goes nowhere: it shows the return at once. */
/* The new-account dialog: the side panel's + Add account and the Accounts window's Add account open the same one. */
function openAcctAdd(back) { acctFormBack = back || null; acctForm = { name: '', group: 'cash', asAt: '2026-12-10', every: 'Monthly', feedPick: '', feedStart: '2026-12-01' }; drawAcctForm(true); }
function feedPicked(v) {
  const f = acctForm; f.feedErr = '';
  if (v !== 'connect') { f.feedPick = v; return; }
  f.feedPick = '';
  if (f.feedMock === 'notsetup') { f.feedErr = BANK_FEED_NOT_SET_UP; return; }
  f.feedMock = 'connected'; toast('Mock only: here the page goes to openfeed and comes back to this window');
}
function openAcctForm(id, back) { acctFormBack = back || null;
  openAcctForm1(id); }
function openAcctForm1(id) { const a = ACCOUNTS.find(x => x.id === id); feedBusyShown = false; acctForm = { ...a, feedPick: a.feedLink || '', feedStart: '2026-12-01' }; drawAcctForm(true); }
function acctGo(what) {
  const f = acctForm; if (!f) return;
  if (what.startsWith('mock:')) { f.feedMock = what.slice(5); f.feedErr = ''; if (f.feedPick && !BANK_ACCOUNTS.concat(LINKED_BANK_ACCOUNTS).some(b => b.bankAccountId === f.feedPick)) f.feedPick = ''; if (['loading', 'empty', 'declined', 'notsetup'].includes(f.feedMock) && f.feedPick !== f.feedLink) f.feedPick = ''; return drawAcctForm(); }
  /* The feed's own actions act at once and keep the dialog open; Save and Cancel are for the rest of the form. */
  const redraw = sel => { drawAcctForm(); if (typeof render === 'function') render(); const el = sel && $(sel); if (el) el.focus(); };
  if (what.startsWith('feed:')) { const v = what.slice(5); setMockFeed(v); f.feed = ACCOUNTS.find(a => a.id === 'everyday').feed; f.feedPick = f.feedLink; feedBusyShown = false; return redraw(`[data-af-go="${what}"]`); }
  /* POST /accounts/{id}/bank-link/sync: the link view, or 409 bank_feed_busy while a pull for its connection is running. */
  if (what === 'sync') {
    if (f.id === 'everyday' && mockFeed() === 'busy') feedBusyShown = true;
    else { FEED_DETAIL[f.feedLink].lastSyncAt = 'today, just now'; toast('Bank feed updated'); }
    return redraw('[data-af-go="sync"]');
  }
  /* Reconnect runs Connect again (returnTo this page); the mock goes nowhere and comes back working. */
  if (what === 'reconnect') {
    toast('Mock only: here the page goes to openfeed and comes back reconnected');
    f.feed = 'working'; if (f.id === 'everyday') setMockFeed('working'); else ACCOUNTS.find(a => a.id === f.id).feed = 'working';
    return redraw('#af-feedPick');
  }
  if (what === 'save') {
    if (!f.name || !f.name.trim()) return toast('Give the account a name');
    const chosen = feedChosen(f);
    /* POST /accounts with bankLink (one write), or PUT and DELETE /accounts/{id}/bank-link for an existing account. */
    if (chosen && !f.id && f.feedMock === 'nobalance') { f.feedErr = BANK_FEED_NO_BALANCE; return drawAcctForm(); }
    if (chosen) { f.feed = 'working'; f.feedLink = chosen.bankAccountId; if (f.id === 'everyday') setMockFeed('working'); }
    else if (f.feedLink && takesFeed(f) && !f.feedPick) { f.feed = null; f.feedLink = null; if (f.id === 'everyday') setMockFeed('none'); }
    if (chosen && !f.id) { f.id = 'new' + Date.now(); f.balance = chosen.currentCents; f.hasTxns = true; ACCOUNTS.push(f); acctOpen[f.group] = true; toast(f.name + ' added with its bank feed'); }
    else if (!f.id) {
      const cents = applyEntry(f.amount || '0', 0); if (cents === null) return toast('Could not read that amount');
      f.id = 'new' + Date.now(); f.balance = f.group === 'credit' || f.group === 'loan' ? -Math.abs(cents) : cents; f.hasTxns = f.group !== 'tracking' && cents !== 0;
      ACCOUNTS.push(f); acctOpen[f.group] = true; toast(f.name + ' added');
    } else { Object.assign(ACCOUNTS.find(a => a.id === f.id), f); toast(f.name + ' saved'); }
  } else if (what === 'close' || what === 'reopen') { const a = ACCOUNTS.find(x => x.id === f.id); a.closed = what === 'close'; acctOpen.closed = true; toast(a.name + (a.closed ? ' closed' : ' reopened')); }
  acctForm = null; drawAcctForm(); if (typeof render === 'function') render();
}
document.addEventListener('click', e => {
  const g = e.target.closest('[data-grp]'), add = e.target.closest('[data-acct-add]');
  if (g) { acctOpen[g.dataset.grp] = !acctOpen[g.dataset.grp]; if (typeof render === 'function') render(); }
  else if (add) openAcctAdd();
});
/* Editing an account (owner, 8 December 2026; no menu): a right-click anywhere on the row, a long press (about 500 ms, touch), the
   Menu key or Shift+F10 on the link, or the pencil that stands in the dot's place on hover, opens the Edit account dialog at
   once. A plain click or tap still opens the register. The focus goes to the link first, so the dialog gives it back there. */
function editAcctFromRow(row) { const a = row.querySelector('a'); if (a) a.focus(); openAcctForm(row.dataset.acctRow); }
let pressAt = 0;   /* when a long press last opened the dialog: the browser's own contextmenu just after it is ignored */
let menuKey = { held: new Set(), upAt: 0 };   /* the Menu key (or Shift+F10), tracked by code: the browser's own contextmenu is kept away while one is held and 150 ms after the last comes up, never longer; a key up under a code nothing tracked is taken to be the release */
document.addEventListener('contextmenu', e => { if (menuKey.held.size > 0 || Date.now() - menuKey.upAt < 150) e.preventDefault(); }, true);
document.addEventListener('keyup', e => { if (menuKey.held.size === 0) return; if (!menuKey.held.delete(e.code || e.key)) menuKey.held.clear(); if (menuKey.held.size === 0) menuKey.upAt = Date.now(); }, true);
window.addEventListener('blur', () => { menuKey.held.clear(); });
document.addEventListener('contextmenu', e => {
  const row = e.target.closest('[data-acct-row]'); if (!row || viewOnly()) return;   /* view only: the browser's own menu */
  e.preventDefault();
  if (press || Date.now() - pressAt < 1000) return;
  editAcctFromRow(row);
});
document.addEventListener('keydown', e => {
  const link = e.target.closest('[data-acct-row] > a');
  if (link && !viewOnly() && (e.key === 'ContextMenu' || (e.key === 'F10' && e.shiftKey && !e.ctrlKey && !e.metaKey && !e.altKey))) {
    e.preventDefault(); menuKey.held.add(e.code || e.key); if (!e.repeat) editAcctFromRow(link.parentElement);
  }
}, true);
document.addEventListener('click', e => { const b = e.target.closest('[data-acct-row] > .pen'); if (b) editAcctFromRow(b.parentElement); });
document.addEventListener('click', e => { const b = e.target.closest('[data-feed-fix]'); if (b) openAcctForm(b.dataset.feedFix); });
let press = null;   /* a long press on an account row: 500 ms still, one finger, then the dialog; the lifting finger opens nothing */
document.addEventListener('touchstart', e => {
  clearTimeout(press && press.timer); press = null;
  const row = e.target.closest('[data-acct-row]'); if (!row || viewOnly() || e.touches.length !== 1) return;
  const t = e.touches[0];
  press = { x: t.clientX, y: t.clientY, fired: false, timer: setTimeout(() => { press.fired = true; pressAt = Date.now(); editAcctFromRow(row); }, 500) };
}, { passive: true });
document.addEventListener('touchmove', e => {
  if (!press || press.fired) return;
  const t = e.touches[0];
  if (e.touches.length > 1 || Math.hypot(t.clientX - press.x, t.clientY - press.y) > 10) { clearTimeout(press.timer); press = null; }
}, { passive: true });
document.addEventListener('touchend', e => { if (!press) return; clearTimeout(press.timer); const fired = press.fired; press = null; if (fired) e.preventDefault(); });
document.addEventListener('touchcancel', () => { if (press) clearTimeout(press.timer); press = null; });
/* The side panels' widths (owner, 8 December 2026): the handle on the accounts panel's right edge sets --panel-w (200 to 420 px), and the one
   on the budget page's category panel's left edge sets --detail-w (260 to 520 px); each is kept in this browser under its own key. ONE authority:
   the width SHOWN is the stored (or usual) width limited by what the window leaves (the cap), worked out here and set as the property; the
   stylesheet only reads it. The handle works on the width shown: a change is kept only if it is a width shown (wider at the cap does nothing and
   writes nothing), a stored width above the cap is never touched, and under the range's least the handle is aria-disabled. */
const GRIPS = {
  panel: { min: 200, max: 420, usual: 264, key: 'accounts-panel-width', prop: '--panel-w', toward: 1, box: g => g.closest('.accounts'),
    cap: vw => document.querySelector('main.shell.budget') ? Math.max(170, Math.floor((vw - 532) * .45)) : Math.max(170, vw - 40 - 16 - 600) },
  detail: { min: 260, max: 520, usual: 320, key: 'detail-panel-width', prop: '--detail-w', toward: -1, box: g => g.previousElementSibling,
    cap: vw => Math.max(200, Math.floor((vw - 532) * .55)) },
};
const gripRead = G => { try { const v = JSON.parse(localStorage.getItem(G.key)); return typeof v === 'number' && isFinite(v) && v >= G.min && v <= G.max ? Math.round(v) : null; } catch (e) { return null; } };
for (const G of Object.values(GRIPS)) G.stored = gripRead(G);
const gripCap = G => G.cap(innerWidth);
const gripShown = G => Math.round(Math.min(G.stored === null ? G.usual : G.stored, gripCap(G)));
const gripMax = G => Math.min(G.max, gripCap(G));
const gripOff = G => gripCap(G) < G.min;
const panelW = () => gripShown(GRIPS.panel);
/* The property and every handle's attributes follow the width shown; run on load, on resize and after a change. */
function gripApply() {
  for (const G of Object.values(GRIPS)) {
    const w = gripShown(G);
    if (G.stored === null && w === G.usual) document.documentElement.style.removeProperty(G.prop); else document.documentElement.style.setProperty(G.prop, w + 'px');
    document.querySelectorAll('[data-grip="' + G.prop + '"]').forEach(g => {
      g.setAttribute('aria-valuenow', w); g.setAttribute('aria-valuemax', gripMax(G)); g.setAttribute('aria-valuemin', gripOff(G) ? w : G.min);
      if (gripOff(G)) g.setAttribute('aria-disabled', 'true'); else g.removeAttribute('aria-disabled');
    });
  }
}
gripApply(); addEventListener('resize', gripApply);
/* The pages draw themselves: whether the page is the budget page (a different cap) is known only once drawn, so the widths follow every draw. */
new MutationObserver(gripApply).observe(document.documentElement, { childList: true, subtree: true });
let gripDirty = null;   /* the grip whose width changed and is not stored yet: written once, on release, key up or blur */
function gripSet(G, px, store) {
  if (gripOff(G)) return false;
  const w = Math.round(Math.min(gripMax(G), Math.max(G.min, px)));
  if (w === gripShown(G)) return false;
  G.stored = w === G.usual ? null : w; gripDirty = G; gripApply();
  if (store) gripWrite(G);
  return true;
}
function gripWrite(G) { gripDirty = null; try { if (G.stored === null) localStorage.removeItem(G.key); else localStorage.setItem(G.key, JSON.stringify(G.stored)); } catch (e) { /* private mode */ } }
const gripOf = e => { const g = e.target.closest && e.target.closest('[data-grip]'); return g ? [g, Object.values(GRIPS).find(G => G.prop === g.dataset.grip)] : [null, null]; };
const gripStart = (g, G) => { const b = G.box(g); return (b && Math.round(b.getBoundingClientRect().width)) || gripShown(G); };
const gripAttrs = G => `aria-valuemin="${gripOff(G) ? gripShown(G) : G.min}" aria-valuemax="${gripMax(G)}" aria-valuenow="${gripShown(G)}"${gripOff(G) ? ' aria-disabled="true"' : ''}`;
/* The detail panel's handle, drawn in the budget page's grid after the panel. */
const detailGripHtml = () => `<div class="panelgrip detailgrip" role="separator" aria-orientation="vertical" tabindex="0" aria-label="Resize the category panel" aria-controls="category-panel" ${gripAttrs(GRIPS.detail)} data-grip="--detail-w"></div>`;
let gripDrag = null;
document.addEventListener('pointerdown', e => {
  const [g, G] = gripOf(e); if (!g || e.button > 0 || gripOff(G)) return;
  e.preventDefault(); g.setPointerCapture && g.setPointerCapture(e.pointerId);
  gripDrag = { G, x: e.clientX, w: gripStart(g, G) };
});
document.addEventListener('pointermove', e => { if (gripDrag) gripSet(gripDrag.G, gripDrag.w + gripDrag.G.toward * (e.clientX - gripDrag.x), false); });
const gripEnd = () => { if (gripDrag) { const G = gripDrag.G; gripDrag = null; if (gripDirty === G) gripWrite(G); } };
document.addEventListener('pointerup', gripEnd); document.addEventListener('pointercancel', gripEnd);
document.addEventListener('dblclick', e => { const [g, G] = gripOf(e); if (g && !gripOff(G)) { G.stored = null; gripApply(); gripWrite(G); } });
document.addEventListener('keydown', e => {
  const [g, G] = gripOf(e); if (!g || e.key === 'Tab' || e.ctrlKey || e.metaKey || e.altKey || gripOff(G)) return;
  e.stopPropagation();
  const big = e.shiftKey ? 32 : 8, w = gripStart(g, G), widen = G.toward > 0 ? 'ArrowRight' : 'ArrowLeft', narrow = G.toward > 0 ? 'ArrowLeft' : 'ArrowRight';
  const next = e.key === widen ? w + big : e.key === narrow ? w - big : e.key === 'Home' ? G.min : e.key === 'End' ? G.max : null;
  if (next !== null) { e.preventDefault(); gripSet(G, next, false); }
}, true);
const gripSettle = () => { if (gripDirty) gripWrite(gripDirty); };
document.addEventListener('keyup', e => { if (gripOf(e)[0]) gripSettle(); });
document.addEventListener('focusout', e => { if (gripOf(e)[0]) gripSettle(); });
function segHtml(name, opts, cur) {
  return `<div class="seg" role="group" aria-label="${name}">${opts.map(([v, t]) =>
    `<button data-${name}="${v}" aria-pressed="${v === cur}">${t}</button>`).join('')}</div>`;
}

/* An invented, generic glyph standing in for an icon an administrator uploaded for the single sign-on button
   (SPEC 4.1c). It is no real provider's logo. */
const EXAMPLE_SSO_ICON = 'data:image/svg+xml,' + encodeURIComponent(
  '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 20 20"><rect width="20" height="20" rx="5" fill="#2f6f62"/>' +
  '<circle cx="10" cy="7.6" r="3.1" fill="#fff"/><path d="M4.4 16.2c.9-3 3-4.5 5.6-4.5s4.7 1.5 5.6 4.5z" fill="#fff"/></svg>');
/* The icon sits before the label on every single sign-on button (20 px, empty alt: the label already names the
   button). With no icon the button is as it was. */
const ssoIcon = url => url ? `<img class="ssoicon" src="${url}" alt="" width="20" height="20">` : '';
const ssoClass = url => url ? ' sso' : '';
